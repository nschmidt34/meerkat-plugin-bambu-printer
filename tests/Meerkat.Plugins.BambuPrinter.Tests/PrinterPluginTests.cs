using Meerkat.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Meerkat.Plugins.BambuPrinter.Tests;

/// <summary>The widget as Meerkat meets it: created from the services of the shell, under the names it always had.</summary>
public class PrinterPluginTests
{
    [Fact]
    public Task Widget_IsCreatedFromWhatMeerkatOffersAndReadsTheSettingsItAlwaysHad() => Headless.Run(async () =>
    {
        var recorder = new RecordingStore();
        var overlay = new SilentOverlay();
        var services = new ServiceCollection()
            .AddSingleton<IWidgetSettingsStore>(recorder)
            .AddSingleton<IWidgetSecretStore>(recorder)
            .AddSingleton<IOverlayState>(overlay)
            .AddSingleton<IOverlayCommands>(overlay)
            .BuildServiceProvider();

        var widget = ActivatorUtilities.CreateInstance<PrinterWidget>(services);

        Assert.Equal(("printer", "3D-Printer"), (widget.Id, widget.Title));
        _ = widget.SettingsPage.CreateView();
        Assert.Contains("printer", recorder.Loaded);
        Assert.Empty(((IOverlayWidget)widget).GetMachineActions(new WidgetMachine("tower", "tower", true)));
        await widget.StopAsync(CancellationToken.None);
    });

    private sealed class RecordingStore : IWidgetSettingsStore, IWidgetSecretStore
    {
        public List<string> Loaded { get; } = [];

        public event EventHandler? Reloaded
        {
            add { }
            remove { }
        }

        public T Load<T>(string widgetId)
            where T : class, new()
        {
            Loaded.Add(widgetId);
            return new T();
        }

        public void Save<T>(string widgetId, T settings)
            where T : class
        {
        }

        public string? Read(string key) => null;

        public void Write(string key, string secret)
        {
        }

        public void Delete(string key)
        {
        }
    }

    private sealed class SilentOverlay : IOverlayState, IOverlayCommands
    {
        public bool IsVisible => false;

        public bool IsPanelOpen => false;

        public string PanelHotkeyText => string.Empty;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public void OpenSettings()
        {
        }

        public void OpenUrl(Uri url)
        {
        }
    }
}
