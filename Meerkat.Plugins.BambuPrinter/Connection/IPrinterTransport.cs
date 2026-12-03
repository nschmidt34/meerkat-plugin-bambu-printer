namespace Meerkat.Plugins.BambuPrinter.Connection;

/// <summary>Where a printer is and what it takes to talk to it. Never written anywhere: it holds the access code.</summary>
public sealed class PrinterEndpoint(string address, string serial, string accessCode, string certificateSha256, int port = PrinterEndpoint.DefaultPort)
{
    public const int DefaultPort = 8883;

    public string Address { get; } = address;

    public int Port { get; } = port;

    public string Serial { get; } = serial;

    public string AccessCode { get; } = accessCode;

    /// <summary>The certificate the user confirmed; the access code is sent to no other.</summary>
    public string CertificateSha256 { get; } = certificateSha256;

    public string ReportTopic => $"device/{Serial}/report";

    public string RequestTopic => $"device/{Serial}/request";

    public override string ToString() => $"{Address}:{Port}";
}

public enum PrinterFailure
{
    Unreachable,
    CertificateChanged,
    AccessDenied,
}

public sealed class PrinterConnectionException(PrinterFailure failure, string message) : Exception(message)
{
    public PrinterFailure Failure { get; } = failure;
}

/// <summary>One open connection to a printer. Disposing it closes it.</summary>
public interface IPrinterSession : IAsyncDisposable
{
    /// <summary>Completes once the connection is gone, with the reason.</summary>
    Task<string> Closed { get; }

    /// <summary>Sends once or fails; nothing is kept to be sent later.</summary>
    Task PublishAsync(string payload, CancellationToken cancellationToken);
}

public interface IPrinterTransport
{
    /// <summary>
    /// Connects, signs in and listens for reports. Fails with a <see cref="PrinterConnectionException"/>; if
    /// the certificate is not the pinned one, it does so before anything was sent.
    /// </summary>
    Task<IPrinterSession> ConnectAsync(PrinterEndpoint endpoint, Action<string> onReport, CancellationToken cancellationToken);

    /// <summary>The SHA-256 of the certificate presented at an address. Nothing is sent there.</summary>
    Task<string> ReadCertificateAsync(string address, int port, CancellationToken cancellationToken);
}
