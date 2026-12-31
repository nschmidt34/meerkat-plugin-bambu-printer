using System.ComponentModel;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meerkat.Abstractions;
using Meerkat.Plugins.BambuPrinter.Connection;
using Meerkat.Plugins.BambuPrinter.Printing;
using Meerkat.Plugins.BambuPrinter.ViewModels;
using Meerkat.Plugins.BambuPrinter.Views;

namespace Meerkat.Plugins.BambuPrinter.Settings;

#pragma warning disable CS0618 // Meerkat still shows such a page; moving to IOverlayWidget.Settings is open.
public sealed class PrinterSettingsPage : IWidgetSettingsPage
#pragma warning restore CS0618
{
    private readonly PrinterSettingsSource _source;
    private readonly IPrinterTransport _transport;
    private readonly PrinterWidgetViewModel _widget;
    private PrinterSettingsPageViewModel? _viewModel;

    public PrinterSettingsPage(PrinterSettingsSource source, IPrinterTransport transport, PrinterWidgetViewModel widget)
    {
        _source = source;
        _transport = transport;
        _widget = widget;

        // One subscription for all views that are ever made: only the latest one is on screen.
        widget.PropertyChanged += (_, e) => _viewModel?.Follow(e.PropertyName);
    }

    public Control CreateView()
    {
        _viewModel = new PrinterSettingsPageViewModel(_source, _transport, _widget);
        return new PrinterSettingsView { DataContext = _viewModel };
    }
}

/// <summary>
/// Entering a printer. Nothing is stored and the access code goes nowhere before the user connects, and the
/// first time, and whenever it changed, confirms the certificate.
/// </summary>
public sealed partial class PrinterSettingsPageViewModel : ObservableObject
{
    private readonly PrinterSettingsSource _source;
    private readonly IPrinterTransport _transport;
    private readonly PrinterWidgetViewModel _widget;

    /// <summary>The certificate the open question is about.</summary>
    private string? _offered;

    [ObservableProperty]
    private string _address;

    [ObservableProperty]
    private string _serial;

    /// <summary>A newly entered access code; empty keeps the stored one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStoredCodePlaceholder))]
    private string _accessCode = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowStoredCodePlaceholder))]
    private bool _hasStoredCode;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string _message = string.Empty;

    [ObservableProperty]
    private bool _isProblem;

    [ObservableProperty]
    private bool _isAsking;

    [ObservableProperty]
    private bool _isReplacing;

    [ObservableProperty]
    private string _question = string.Empty;

    [ObservableProperty]
    private string _offeredFingerprint = string.Empty;

    [ObservableProperty]
    private bool _isStored;

    [ObservableProperty]
    private string _pinnedFingerprint = string.Empty;

    [ObservableProperty]
    private string _printProgram = string.Empty;

    [ObservableProperty]
    private string _printStartArgument = string.Empty;

    [ObservableProperty]
    private bool _printsFromExternalSpool;

    [ObservableProperty]
    private string _programMessage = string.Empty;

    [ObservableProperty]
    private bool _isProgramProblem;

    public PrinterSettingsPageViewModel(PrinterSettingsSource source, IPrinterTransport transport, PrinterWidgetViewModel widget)
    {
        _source = source;
        _transport = transport;
        _widget = widget;
        var current = source.Current;
        _address = current.TrimmedAddress;
        _serial = current.NormalizedSerial;
        _printProgram = current.TrimmedPrintProgram;
        _printStartArgument = current.TrimmedStartArgument;
        _printsFromExternalSpool = current.PrintsFromExternalSpool;
        ShowStored();
        Initialization = current.HasSerial ? ReadStoredCodeAsync(current) : Task.CompletedTask;
    }

    /// <summary>Completes when it is known whether an access code is stored.</summary>
    public Task Initialization { get; }

    /// <summary>The access code itself is never read back into the page; dots stand in for it.</summary>
    public bool ShowStoredCodePlaceholder => HasStoredCode && AccessCode.Length == 0;

    public string ConnectionText => _widget.ConnectionText;

    public bool IsConnected => _widget.IsConnected;

    public bool HasConnectionProblem => _widget.HasConnectionProblem;

    internal void Follow(string? property)
    {
        if (property is nameof(PrinterWidgetViewModel.ConnectionText)
            or nameof(PrinterWidgetViewModel.IsConnected)
            or nameof(PrinterWidgetViewModel.HasConnectionProblem))
        {
            OnPropertyChanged(property);
        }
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        CloseQuestion();
        var settings = Entered();
        var problem = !settings.HasAddress ? "Enter the IP address or host name of the printer."
            : !settings.HasSerial ? "Enter the serial number: letters and digits only."
            : string.IsNullOrWhiteSpace(AccessCode) && !HasStoredCode ? "Enter the access code."
            : null;
        if (problem is not null)
        {
            Say(problem, isProblem: true);
            return;
        }

        IsBusy = true;
        Say("Looking at the certificate of the printer …");
        string fingerprint;
        try
        {
            // The widget lets go of its connection meanwhile: there is never more than one.
            await _widget.SuspendAsync();
            try
            {
                fingerprint = await _transport.ReadCertificateAsync(settings.TrimmedAddress, PrinterEndpoint.DefaultPort, CancellationToken.None);
            }
            finally
            {
                _widget.Resume();
            }
        }
        catch (Exception exception)
        {
            Say($"The printer could not be reached. {exception.Message}", isProblem: true);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        // Edited meanwhile: what was seen belongs to what was entered before.
        if (Entered() != settings)
        {
            Say(string.Empty);
            return;
        }

        var pinned = CertificateFingerprint.Normalize(_source.Current.CertificateSha256);
        if (pinned == fingerprint)
        {
            Store(fingerprint);
            return;
        }

        _offered = fingerprint;
        IsReplacing = _source.Current.HasCertificate;
        Question = IsReplacing
            ? "The certificate is not the one you confirmed before. Trust the new one only if you know why it changed, for example a firmware update."
            : "Trust this certificate? Do so only if you are sure that this address is your printer. The access code is sent to nothing else.";
        OfferedFingerprint = CertificateFingerprint.Display(fingerprint);
        IsAsking = true;
        Say(string.Empty);
    }

    [RelayCommand]
    private void Trust()
    {
        if (_offered is { } fingerprint)
        {
            CloseQuestion();
            Store(fingerprint);
        }
    }

    [RelayCommand]
    private void Distrust()
    {
        CloseQuestion();
        Say("Nothing was stored and the access code was not sent.");
    }

    /// <summary>Stores the print program once both fields hold something that can work, or both are empty.</summary>
    [RelayCommand]
    private void StoreProgram()
    {
        var program = (PrintProgram ?? string.Empty).Trim();
        var argument = (PrintStartArgument ?? string.Empty).Trim();
        var problem = program.Length == 0 && argument.Length == 0 ? null
            : program.Length == 0 ? "Enter the program too, or empty both fields."
            : PrintProgramPath.Problem(program) is { } wrong ? wrong
            : argument.Length == 0 ? "Enter the argument with which the program starts the print. Without it nothing is stored."
            : null;
        if (problem is not null)
        {
            SayAboutProgram(problem, isProblem: true);
            return;
        }

        try
        {
            _source.UpdateProgram(program, argument, PrintsFromExternalSpool);
        }
        catch (Exception exception)
        {
            SayAboutProgram(exception.Message, isProblem: true);
            return;
        }

        SayAboutProgram(program.Length == 0 ? string.Empty : "Stored. The page of the widget now offers to start a print.");
    }

    private void SayAboutProgram(string message, bool isProblem = false)
    {
        ProgramMessage = message;
        IsProgramProblem = isProblem;
    }

    [RelayCommand]
    private void Remove()
    {
        CloseQuestion();
        try
        {
            _source.Remove();
        }
        catch (Exception exception)
        {
            Say(exception.Message, isProblem: true);
            return;
        }

        Address = Serial = AccessCode = string.Empty;
        PrintProgram = PrintStartArgument = string.Empty;
        PrintsFromExternalSpool = false;
        SayAboutProgram(string.Empty);
        HasStoredCode = false;
        ShowStored();
        Say("The printer and its access code were removed.");
    }

    private PrinterWidgetSettings Entered() => _source.Current with
    {
        Address = (Address ?? string.Empty).Trim(),
        Serial = (Serial ?? string.Empty).Trim().ToUpperInvariant(),
    };

    private void Store(string fingerprint)
    {
        var settings = Entered() with { CertificateSha256 = fingerprint };
        try
        {
            _source.Update(settings, string.IsNullOrWhiteSpace(AccessCode) ? null : AccessCode);
        }
        catch (Exception exception)
        {
            Say(exception.Message, isProblem: true);
            return;
        }

        HasStoredCode = HasStoredCode || !string.IsNullOrWhiteSpace(AccessCode);
        AccessCode = string.Empty;
        ShowStored();
        Say("Stored. The connection is shown below.");
    }

    private void ShowStored()
    {
        IsStored = _source.Current.IsComplete;
        PinnedFingerprint = _source.Current.HasCertificate ? CertificateFingerprint.Display(_source.Current.CertificateSha256) : string.Empty;
    }

    private async Task ReadStoredCodeAsync(PrinterWidgetSettings settings)
    {
        try
        {
            HasStoredCode = !string.IsNullOrEmpty(await Task.Run(() => _source.ReadAccessCode(settings)));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Say(exception.Message, isProblem: true);
        }
    }

    private void CloseQuestion()
    {
        _offered = null;
        IsAsking = false;
    }

    private void Say(string message, bool isProblem = false)
    {
        Message = message;
        IsProblem = isProblem;
    }

    partial void OnAddressChanged(string value) => CloseQuestion();

    // A code belongs to one printer: another serial number has none until one is entered.
    partial void OnSerialChanged(string value)
    {
        CloseQuestion();
        var stored = _source.Current;
        var isSame = stored.HasSerial && stored.NormalizedSerial == (value ?? string.Empty).Trim().ToUpperInvariant();
        if (!isSame)
        {
            HasStoredCode = false;
        }
        else if (Initialization is { IsCompleted: true })
        {
            _ = ReadStoredCodeAsync(stored);
        }
    }
}
