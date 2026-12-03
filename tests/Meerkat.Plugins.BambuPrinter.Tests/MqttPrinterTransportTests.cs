using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Meerkat.Plugins.BambuPrinter.Connection;
using MQTTnet;
using MQTTnet.Protocol;
using MQTTnet.Server;

namespace Meerkat.Plugins.BambuPrinter.Tests;

/// <summary>The real transport against a broker in this process that stands in for a printer, on 127.0.0.1.</summary>
public sealed class MqttPrinterTransportTests : IAsyncLifetime
{
    private readonly X509Certificate2 _certificate = CreateCertificate();
    private readonly List<(string User, string Password)> _signIns = [];
    private readonly TaskCompletionSource<(string Topic, string Payload)> _request = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private MqttServer _broker = null!;
    private int _port;

    private string Fingerprint => CertificateFingerprint.Of(_certificate);

    public async Task InitializeAsync()
    {
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            _port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        var factory = new MqttServerFactory();
        _broker = factory.CreateMqttServer(factory.CreateServerOptionsBuilder()
            .WithoutDefaultEndpoint()
            .WithEncryptedEndpoint()
            .WithEncryptedEndpointBoundIPAddress(IPAddress.Loopback)
            .WithEncryptedEndpointBoundIPV6Address(IPAddress.None)
            .WithEncryptedEndpointPort(_port)
            .WithEncryptionCertificate(_certificate)
            .Build());
        _broker.ValidatingConnectionAsync += args =>
        {
            _signIns.Add((args.UserName, args.Password));
            if (args.Password != Sample.AccessCode)
            {
                args.ReasonCode = MqttConnectReasonCode.NotAuthorized;
            }

            return Task.CompletedTask;
        };
        _broker.InterceptingPublishAsync += args =>
        {
            if (args.ClientId.StartsWith("meerkat-", StringComparison.Ordinal))
            {
                _request.TrySetResult((args.ApplicationMessage.Topic, args.ApplicationMessage.ConvertPayloadToString()));
            }

            return Task.CompletedTask;
        };
        await _broker.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _broker.StopAsync(new MqttServerStopOptions());
        _broker.Dispose();
        _certificate.Dispose();
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={Sample.Serial}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    private PrinterEndpoint Endpoint(string? code = null, string? fingerprint = null) =>
        new("127.0.0.1", Sample.Serial, code ?? Sample.AccessCode, fingerprint ?? Fingerprint, _port);

    private static async Task<PrinterConnectionException> FailureAsync(PrinterEndpoint endpoint) =>
        await Assert.ThrowsAsync<PrinterConnectionException>(
            () => new MqttPrinterTransport(TimeSpan.FromSeconds(5)).ConnectAsync(endpoint, _ => { }, CancellationToken.None));

    [Fact]
    public async Task ThePinnedPrinterIsSignedInTo_ReportsArrive_AndRequestsGoOut()
    {
        var report = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var session = await new MqttPrinterTransport(TimeSpan.FromSeconds(5))
            .ConnectAsync(Endpoint(), payload => report.TrySetResult(payload), CancellationToken.None);

        Assert.Equal(("bblp", Sample.AccessCode), Assert.Single(_signIns));

        await _broker.InjectApplicationMessage(new InjectedMqttApplicationMessage(new MqttApplicationMessageBuilder()
            .WithTopic($"device/{Sample.Serial}/report")
            .WithPayload(Encoding.UTF8.GetBytes(Sample.Status("IDLE")))
            .Build())
        {
            SenderClientId = "printer",
        });
        Assert.Equal(Sample.Status("IDLE"), await report.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        await session.PublishAsync("{\"pushing\":{}}", CancellationToken.None);
        Assert.Equal(($"device/{Sample.Serial}/request", "{\"pushing\":{}}"), await _request.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        await _broker.StopAsync(new MqttServerStopOptions());
        Assert.NotEmpty(await session.Closed.WaitAsync(TimeSpan.FromSeconds(30)));
        await Assert.ThrowsAnyAsync<Exception>(() => session.PublishAsync("{}", CancellationToken.None));
    }

    [Theory]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("")]
    public async Task AnotherCertificate_IsRefusedBeforeTheAccessCodeIsSent(string pinned)
    {
        var failure = await FailureAsync(Endpoint(fingerprint: pinned));

        Assert.Equal(PrinterFailure.CertificateChanged, failure.Failure);
        Assert.Contains("Nothing was sent", failure.Message);
        Assert.Empty(_signIns);
    }

    [Fact]
    public async Task AWrongAccessCodeIsToldApart()
    {
        var failure = await FailureAsync(Endpoint(code: "00000000"));

        Assert.Equal(PrinterFailure.AccessDenied, failure.Failure);
        Assert.DoesNotContain("00000000", failure.Message);
    }

    [Fact]
    public async Task NobodyThere_IsUnreachable()
    {
        await _broker.StopAsync(new MqttServerStopOptions());

        Assert.Equal(PrinterFailure.Unreachable, (await FailureAsync(Endpoint())).Failure);
    }

    [Fact]
    public async Task TheCertificateCanBeReadWithoutSigningIn()
    {
        var read = await new MqttPrinterTransport(TimeSpan.FromSeconds(5)).ReadCertificateAsync("127.0.0.1", _port, CancellationToken.None);

        Assert.Equal(Fingerprint, read);
        Assert.Empty(_signIns);
    }
}
