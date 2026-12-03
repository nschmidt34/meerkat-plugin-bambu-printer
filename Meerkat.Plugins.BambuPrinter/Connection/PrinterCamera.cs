using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Meerkat.Plugins.BambuPrinter.Connection;

public interface IPrinterCamera
{
    /// <summary>Hands over pictures (JPEG) until the printer closes the connection or the token is cancelled.</summary>
    Task WatchAsync(PrinterEndpoint endpoint, Action<byte[]> onPicture, CancellationToken cancellationToken);
}

/// <summary>
/// The chamber camera of a P1 or A1 printer: over TLS, a fixed greeting with the access code, then one JPEG
/// after the other, each behind 16 bytes whose first four are its length. The access code is sent only to
/// the printer whose certificate was confirmed.
/// </summary>
public sealed class TlsPrinterCamera(int port = TlsPrinterCamera.DefaultPort, TimeSpan? timeout = null) : IPrinterCamera
{
    public const int DefaultPort = 6000;

    private const int HeaderBytes = 16;
    private const int FieldBytes = 32;
    private const uint MaxPictureBytes = 4 * 1024 * 1024;

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(20);

    public async Task WatchAsync(PrinterEndpoint endpoint, Action<byte[]> onPicture, CancellationToken cancellationToken)
    {
        var isRejected = false;

        // Starts anew with every picture: a camera that falls silent is given up.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(endpoint.Address, port, limit.Token).ConfigureAwait(false);
            using var tls = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await tls.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = endpoint.Address,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    {
                        var matches = CertificateFingerprint.Matches(certificate, endpoint.CertificateSha256);
                        isRejected |= !matches;
                        return matches;
                    },
                },
                limit.Token).ConfigureAwait(false);
            await tls.WriteAsync(Greeting(endpoint.AccessCode), limit.Token).ConfigureAwait(false);

            var header = new byte[HeaderBytes];
            while (await tls.ReadAtLeastAsync(header, HeaderBytes, throwOnEndOfStream: false, limit.Token).ConfigureAwait(false) == HeaderBytes)
            {
                var size = BinaryPrimitives.ReadUInt32LittleEndian(header);
                if (size is 0 or > MaxPictureBytes)
                {
                    throw new PrinterConnectionException(PrinterFailure.Unreachable, "The camera sent something that is no picture.");
                }

                var picture = new byte[size];
                await tls.ReadExactlyAsync(picture, limit.Token).ConfigureAwait(false);
                if (picture is [0xFF, 0xD8, ..])
                {
                    limit.CancelAfter(_timeout);
                    onPicture(picture);
                }
            }
        }
        catch (Exception exception) when (exception is SocketException or IOException or AuthenticationException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (isRejected)
            {
                throw new PrinterConnectionException(
                    PrinterFailure.CertificateChanged,
                    "The camera does not show the certificate that was confirmed. Nothing was sent to it.");
            }

            throw new PrinterConnectionException(
                PrinterFailure.Unreachable,
                exception is OperationCanceledException ? "The camera did not answer in time." : exception.Message);
        }
    }

    internal static byte[] Greeting(string accessCode)
    {
        var greeting = new byte[HeaderBytes + (2 * FieldBytes)];
        BinaryPrimitives.WriteUInt32LittleEndian(greeting, 0x40);
        BinaryPrimitives.WriteUInt32LittleEndian(greeting.AsSpan(4), 0x3000);
        Encoding.ASCII.GetBytes("bblp").CopyTo(greeting, HeaderBytes);
        var code = Encoding.ASCII.GetBytes(accessCode);
        code.AsSpan(0, Math.Min(code.Length, FieldBytes)).CopyTo(greeting.AsSpan(HeaderBytes + FieldBytes));
        return greeting;
    }
}
