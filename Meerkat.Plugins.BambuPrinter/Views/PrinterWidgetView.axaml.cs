using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Meerkat.Plugins.BambuPrinter.ViewModels;

namespace Meerkat.Plugins.BambuPrinter.Views;

public partial class PrinterWidgetView : UserControl
{
    public PrinterWidgetView() => InitializeComponent();

    // The panel only holds the page of the chosen tab, which tells the widget whether anybody can see it.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as PrinterWidgetViewModel)?.SetAttached(true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        (DataContext as PrinterWidgetViewModel)?.SetAttached(false);
    }
}

/// <summary>Marks the filament the printer feeds from.</summary>
public sealed class ActiveText : IValueConverter
{
    public static ActiveText Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? "  in use" : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
