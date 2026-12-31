using Avalonia.Controls;
using Meerkat.Abstractions;
using Meerkat.Plugins.BambuPrinter.Connection;
using Meerkat.Plugins.BambuPrinter.Printing;
using Meerkat.Plugins.BambuPrinter.Settings;
using Meerkat.Plugins.BambuPrinter.ViewModels;
using Meerkat.Plugins.BambuPrinter.Views;

namespace Meerkat.Plugins.BambuPrinter;

/// <summary>
/// Watches a Bambu Lab printer in LAN mode and controls the job that runs on it. A job is started through a
/// program the user names, if one is named; the widget itself sends no command that starts one.
/// </summary>
public sealed class PrinterWidget : IOverlayWidget
{
    public const string WidgetId = "printer";

    private readonly PrinterWidgetViewModel _viewModel;
    private readonly PrinterSettingsPage _settingsPage;
    private PrinterWidgetView? _view;
    private PrinterHeaderView? _headerView;

    /// <summary>Meerkat creates the widget of a plugin with the services it offers; the rest is built here.</summary>
    public PrinterWidget(IWidgetSettingsStore settingsStore, IWidgetSecretStore secretStore, IOverlayState overlayState, IOverlayCommands overlayCommands)
    {
        var settings = new PrinterSettingsSource(settingsStore, secretStore);
        var transport = new MqttPrinterTransport();
        _viewModel = new PrinterWidgetViewModel(settings, transport, new ProcessPrintProgram(), overlayState, overlayCommands, TimeProvider.System, camera: new TlsPrinterCamera());
        _settingsPage = new PrinterSettingsPage(settings, transport, _viewModel);
    }

    public event EventHandler? StatusChanged
    {
        add => _viewModel.StatusChanged += value;
        remove => _viewModel.StatusChanged -= value;
    }

    public string Id => WidgetId;

    public string Title => "3D-Printer";

    public string Icon => "";

    public Control View => _view ??= new PrinterWidgetView { DataContext = _viewModel };

    public Control HeaderView => _headerView ??= new PrinterHeaderView { DataContext = _viewModel };

#pragma warning disable CS0618 // Meerkat still shows such a page; moving to IOverlayWidget.Settings is open.
    public IWidgetSettingsPage SettingsPage => _settingsPage;
#pragma warning restore CS0618

    public WidgetStatus? Status => _viewModel.Status;

    public IReadOnlyList<WidgetAlert> Alerts => _viewModel.Alerts;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _viewModel.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => _viewModel.StopAsync();
}
