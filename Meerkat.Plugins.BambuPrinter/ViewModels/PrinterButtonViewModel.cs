using CommunityToolkit.Mvvm.ComponentModel;
using Meerkat.Plugins.BambuPrinter.Protocol;

namespace Meerkat.Plugins.BambuPrinter.ViewModels;

/// <summary>A button that stands for one command.</summary>
public sealed partial class PrinterButtonViewModel(string label, PrinterCommand command) : ObservableObject
{
    [ObservableProperty]
    private bool _isEnabled;

    /// <summary>Whether this is what the printer is set to right now.</summary>
    [ObservableProperty]
    private bool _isSelected;

    public string Label { get; } = label;

    public PrinterCommand Command { get; } = command;
}

public sealed partial class PrinterFanViewModel(PrinterFan fan) : ObservableObject
{
    [ObservableProperty]
    private string _speed = "–";

    public PrinterFan Fan { get; } = fan;

    public string Name { get; } = PrinterCommand.FanName(fan);

    public IReadOnlyList<PrinterButtonViewModel> Buttons { get; } =
    [
        .. PrinterCommand.FanPercentages.Select(percent => new PrinterButtonViewModel(
            percent == 0 ? "Off" : $"{percent}",
            PrinterCommand.Fan(fan, percent))),
    ];
}
