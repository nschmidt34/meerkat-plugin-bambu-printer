using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Meerkat.Plugins.BambuPrinter.Connection;

namespace Meerkat.Plugins.BambuPrinter.Tests;

/// <summary>Against a camera of the test's own on the loopback address.</summary>
public sealed class PrinterCameraTests : IDisposable
{
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 1, 2, 3, 0xFF, 0xD9];

    private readonly X509Certificate2 _certificate = CreateCertificate();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<byte> _received = [];

    public PrinterCameraTests() => _listener.Start();

    private int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Dispose()
    {
        _listener.Stop();
        _certificate.Dispose();
    }

    private PrinterEndpoint Endpoint(string? fingerprint = null) =>
        new("127.0.0.1", Sample.Serial, Sample.AccessCode, fingerprint ?? CertificateFingerprint.Of(_certificate));

    private async Task ServeAsync(params byte[][] pictures)
    {
        using var client = await _listener.AcceptTcpClientAsync();
        using var tls = new SslStream(client.GetStream());
        try
        {
            await tls.AuthenticateAsServerAsync(_certificate);
            var greeting = new byte[80];
            await tls.ReadExactlyAsync(greeting);
            _received.AddRange(greeting);
            foreach (var picture in pictures)
            {
                var header = new byte[16];
                BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)picture.Length);
                await tls.WriteAsync(header);
                await tls.WriteAsync(picture);
            }

            await tls.ShutdownAsync();
        }
        catch (Exception exception) when (exception is IOException or System.Security.Authentication.AuthenticationException)
        {
            // The camera under test refused the certificate.
        }
    }

    [Fact]
    public async Task ThePinnedPrinterIsGreeted_AndItsPicturesArrive()
    {
        var served = ServeAsync(Jpeg, [1, 2, 3], Jpeg);
        var pictures = new List<byte[]>();

        await new TlsPrinterCamera(Port, TimeSpan.FromSeconds(5)).WatchAsync(Endpoint(), pictures.Add, CancellationToken.None);
        await served;

        Assert.Equal([Jpeg, Jpeg], pictures);
        Assert.Equal(0x40u, BinaryPrimitives.ReadUInt32LittleEndian(_received.ToArray()));
        Assert.Equal(0x3000u, BinaryPrimitives.ReadUInt32LittleEndian(_received.ToArray().AsSpan(4)));
        Assert.Equal("bblp", Encoding.ASCII.GetString([.. _received.Skip(16).Take(32)]).TrimEnd('\0'));
        Assert.Equal(Sample.AccessCode, Encoding.ASCII.GetString([.. _received.Skip(48)]).TrimEnd('\0'));
    }

    [Fact]
    public async Task AnotherCertificateGetsNothing()
    {
        var served = ServeAsync(Jpeg);

        var failure = await Assert.ThrowsAsync<PrinterConnectionException>(() => new TlsPrinterCamera(Port, TimeSpan.FromSeconds(5))
            .WatchAsync(Endpoint(new string('A', 64)), _ => Assert.Fail("no picture expected"), CancellationToken.None));
        await served;

        Assert.Equal(PrinterFailure.CertificateChanged, failure.Failure);
        Assert.Empty(_received);
    }

    [Fact]
    public Task TheCameraIsWatchedOnlyWhileThePageCanBeSeen() => Headless.Run(async () =>
    {
        var setup = new Setup();
        await setup.ConnectAsync();
        var camera = setup.ViewModel.Camera;
        Assert.False(camera.IsShown);

        setup.ViewModel.SetAttached(true);
        setup.Overlay.Set(isVisible: true, isPanelOpen: true);
        await Headless.Until(() => camera.IsShown);
        // Folded away: offered, but not read.
        Assert.False(camera.IsOpen);
        Assert.Equal(0, setup.Camera.Watching);

        camera.ToggleCommand.Execute(null);
        await Headless.Until(() => setup.Camera.Watching == 1);

        camera.ToggleCommand.Execute(null);
        await Headless.Until(() => setup.Camera.Watching == 0);
        camera.ToggleCommand.Execute(null);
        await Headless.Until(() => setup.Camera.Watching == 1);

        setup.ViewModel.SetAttached(false);
        await Headless.Until(() => setup.Camera.Watching == 0);
        Assert.False(camera.IsShown);
    });

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={Sample.Serial}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
