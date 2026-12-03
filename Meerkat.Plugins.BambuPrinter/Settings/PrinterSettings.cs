using System.Text.Json.Serialization;
using Meerkat.Abstractions;
using Meerkat.Plugins.BambuPrinter.Connection;

namespace Meerkat.Plugins.BambuPrinter.Settings;

/// <summary>What settings.json holds about the printer. The access code is not part of it: it is in the keyring.</summary>
public sealed record PrinterWidgetSettings
{
    private const int MinSerialLength = 8;
    private const int MaxSerialLength = 32;

    public string Address { get; set; } = string.Empty;

    public string Serial { get; set; } = string.Empty;

    /// <summary>The certificate of the printer as the user confirmed it.</summary>
    public string CertificateSha256 { get; set; } = string.Empty;

    /// <summary>The program of the user that starts prints; empty while starting prints is off.</summary>
    public string PrintProgram { get; set; } = string.Empty;

    /// <summary>The argument after the file with which the program starts the print.</summary>
    public string PrintStartArgument { get; set; } = string.Empty;

    /// <summary>Whether the program prints from the external spool; otherwise it prints from the AMS.</summary>
    public bool PrintsFromExternalSpool { get; set; }

    [JsonIgnore]
    public string TrimmedPrintProgram => (PrintProgram ?? string.Empty).Trim();

    [JsonIgnore]
    public string TrimmedStartArgument => (PrintStartArgument ?? string.Empty).Trim();

    // Without the argument, preparing and starting would be the same call.
    [JsonIgnore]
    public bool CanStartPrints => TrimmedPrintProgram.Length > 0 && TrimmedStartArgument.Length > 0;

    /// <summary>Only what the connection depends on.</summary>
    [JsonIgnore]
    public PrinterWidgetSettings Connection => this with { PrintProgram = string.Empty, PrintStartArgument = string.Empty, PrintsFromExternalSpool = false };

    // A settings file written by hand may say null or have blanks around a value.
    [JsonIgnore]
    public string TrimmedAddress => (Address ?? string.Empty).Trim();

    [JsonIgnore]
    public string NormalizedSerial => (Serial ?? string.Empty).Trim().ToUpperInvariant();

    [JsonIgnore]
    public bool HasAddress => TrimmedAddress.Length > 0 && Uri.CheckHostName(TrimmedAddress) != UriHostNameType.Unknown;

    /// <summary>The serial number becomes part of the topics, so nothing but letters and digits is taken.</summary>
    [JsonIgnore]
    public bool HasSerial => NormalizedSerial is { Length: >= MinSerialLength and <= MaxSerialLength } serial && serial.All(char.IsAsciiLetterOrDigit);

    [JsonIgnore]
    public bool HasCertificate => CertificateFingerprint.IsValid(CertificateSha256);

    [JsonIgnore]
    public bool IsComplete => HasAddress && HasSerial && HasCertificate;

    /// <summary>Where the access code is kept in the secret store.</summary>
    [JsonIgnore]
    public string SecretKey => $"printer/access-code/{NormalizedSerial}";
}

public sealed class PrinterSettingsSource
{
    private readonly IWidgetSettingsStore _store;
    private readonly IWidgetSecretStore _secrets;
    private PrinterWidgetSettings? _current;

    public PrinterSettingsSource(IWidgetSettingsStore store, IWidgetSecretStore secrets)
    {
        _store = store;
        _secrets = secrets;
        store.Reloaded += (_, _) =>
        {
            _current = null;
            Changed?.Invoke(this, false);
        };
    }

    /// <summary>Raised with true when the user stored something, with false when the settings file was edited.</summary>
    public event EventHandler<bool>? Changed;

    /// <summary>Raised when the user stored another print program, which leaves the connection alone.</summary>
    public event EventHandler? ProgramChanged;

    public PrinterWidgetSettings Current => _current ??= _store.Load<PrinterWidgetSettings>(PrinterWidget.WidgetId);

    public void UpdateProgram(string program, string startArgument, bool fromExternalSpool = false)
    {
        var settings = Current with { PrintProgram = program, PrintStartArgument = startArgument, PrintsFromExternalSpool = fromExternalSpool };
        if (settings == Current)
        {
            return;
        }

        _store.Save(PrinterWidget.WidgetId, settings);
        _current = settings;
        ProgramChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>May take long, as a locked keyring asks for its password first.</summary>
    public string? ReadAccessCode(PrinterWidgetSettings settings) => _secrets.Read(settings.SecretKey);

    /// <param name="newAccessCode">Replaces the stored access code; null or empty keeps it.</param>
    public void Update(PrinterWidgetSettings settings, string? newAccessCode)
    {
        if (!string.IsNullOrWhiteSpace(newAccessCode))
        {
            _secrets.Write(settings.SecretKey, newAccessCode.Trim());
        }

        var previous = Current;
        if (previous.HasSerial && previous.SecretKey != settings.SecretKey)
        {
            _secrets.Delete(previous.SecretKey);
        }

        _current = settings;
        _store.Save(PrinterWidget.WidgetId, settings);
        Changed?.Invoke(this, true);
    }

    /// <summary>Forgets the printer and its access code.</summary>
    public void Remove()
    {
        if (Current.HasSerial)
        {
            _secrets.Delete(Current.SecretKey);
        }

        _current = new PrinterWidgetSettings();
        _store.Save(PrinterWidget.WidgetId, _current);
        Changed?.Invoke(this, true);
    }
}
