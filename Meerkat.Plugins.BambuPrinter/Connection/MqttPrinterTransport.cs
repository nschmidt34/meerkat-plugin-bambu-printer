using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;

namespace Meerkat.Plugins.BambuPrinter.Connection;

/// <summary>
/// MQTT over TLS, as a printer in LAN mode speaks it. The certificate of a printer is signed by nobody this
/// computer knows, so instead of its chain exactly one certificate is accepted: the pinned one. It is checked
/// during the TLS handshake, before the sign-in is written.
/// </summary>
public sealed class MqttPrinterTransport(TimeSpan? timeout = null) : IPrinterTransport
{
    private const string UserName = "bblp";
    private const long MaxReportBytes = 1024 * 1024;

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(10);

    public async Task<IPrinterSession> ConnectAsync(PrinterEndpoint endpoint, Action<string> onReport, CancellationToken cancellationToken)
    {
        var factory = new MqttClientFactory();
        var client = factory.CreateMqttClient();
        var isRejected = false;
        var closed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.DisconnectedAsync += args =>
        {
            closed.TrySetResult(args.Exception?.Message ?? "The printer closed the connection.");
            return Task.CompletedTask;
        };
        client.ApplicationMessageReceivedAsync += args =>
        {
            var message = args.ApplicationMessage;
            if (message.Topic == endpoint.ReportTopic && message.Payload.Length <= MaxReportBytes)
            {
                onReport(message.ConvertPayloadToString());
            }

            return Task.CompletedTask;
        };

        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(endpoint.Address, endpoint.Port)
            .WithClientId($"meerkat-{Guid.NewGuid():N}"[..20])
            .WithProtocolVersion(MqttProtocolVersion.V311)
            .WithCredentials(UserName, endpoint.AccessCode)
            .WithCleanSession()
            .WithTimeout(_timeout)
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(20))
            .WithTlsOptions(tls => tls
                .UseTls(true)
                .WithRevocationMode(X509RevocationMode.NoCheck)
                .WithCertificateValidationHandler(args =>
                {
                    var matches = CertificateFingerprint.Matches(args.Certificate, endpoint.CertificateSha256);
                    isRejected |= !matches;
                    return matches;
                }))
            .Build();

        try
        {
            using var limit = Limit(cancellationToken);
            var result = await client.ConnectAsync(options, limit.Token).ConfigureAwait(false);
            if (result.ResultCode is MqttClientConnectResultCode.BadUserNameOrPassword or MqttClientConnectResultCode.NotAuthorized)
            {
                throw new PrinterConnectionException(PrinterFailure.AccessDenied, "The printer refused the access code.");
            }

            if (result.ResultCode != MqttClientConnectResultCode.Success)
            {
                throw new PrinterConnectionException(PrinterFailure.Unreachable, $"The printer did not accept the connection ({result.ResultCode}).");
            }

            await client.SubscribeAsync(factory.CreateSubscribeOptionsBuilder().WithTopicFilter(endpoint.ReportTopic).Build(), limit.Token).ConfigureAwait(false);
            return new Session(client, endpoint.RequestTopic, closed.Task);
        }
        catch (Exception exception)
        {
            client.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            if (isRejected)
            {
                throw new PrinterConnectionException(
                    PrinterFailure.CertificateChanged,
                    "The certificate of the printer is not the one that was confirmed. Nothing was sent to it.");
            }

            throw exception as PrinterConnectionException
                ?? new PrinterConnectionException(PrinterFailure.Unreachable, exception is OperationCanceledException ? "The printer did not answer in time." : exception.Message);
        }
    }

    public async Task<string> ReadCertificateAsync(string address, int port, CancellationToken cancellationToken)
    {
        string? fingerprint = null;
        try
        {
            using var limit = Limit(cancellationToken);
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(address, port, limit.Token).ConfigureAwait(false);

            // Refusing the certificate ends the handshake once it was seen: no connection comes of it.
            using var tls = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await tls.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = address,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    {
                        fingerprint = certificate is null ? null : CertificateFingerprint.Of(certificate);
                        return false;
                    },
                },
                limit.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is SocketException or IOException or AuthenticationException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fingerprint is null)
            {
                throw new PrinterConnectionException(
                    PrinterFailure.Unreachable,
                    exception is OperationCanceledException ? "The printer did not answer in time." : exception.Message);
            }
        }

        return fingerprint ?? throw new PrinterConnectionException(PrinterFailure.Unreachable, "No certificate was presented.");
    }

    private CancellationTokenSource Limit(CancellationToken cancellationToken)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_timeout);
        return limit;
    }

    private sealed class Session(IMqttClient client, string requestTopic, Task<string> closed) : IPrinterSession
    {
        public Task<string> Closed => closed;

        // At most once: a command must never arrive later than it was meant to.
        public Task PublishAsync(string payload, CancellationToken cancellationToken) => client.PublishAsync(
            new MqttApplicationMessageBuilder()
                .WithTopic(requestTopic)
                .WithPayload(payload)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce)
                .Build(),
            cancellationToken);

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (client.IsConnected)
                {
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build(), limit.Token).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The connection is being given up either way.
            }

            client.Dispose();
        }
    }
}
