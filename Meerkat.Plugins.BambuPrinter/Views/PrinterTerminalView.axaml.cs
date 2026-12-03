using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Meerkat.Plugins.BambuPrinter.ViewModels;

namespace Meerkat.Plugins.BambuPrinter.Views;

/// <summary>
/// Follows the newest line until the user scrolls up, and then stays where it is until the user returns to
/// the end.
/// </summary>
public partial class PrinterTerminalView : UserControl
{
    private const double LineHeight = 15;

    private INotifyCollectionChanged? _lines;

    public PrinterTerminalView()
    {
        InitializeComponent();
        Scroller.ScrollChanged += OnScrollChanged;
    }

    internal bool IsFollowing { get; private set; } = true;

    private double End => Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height);

    private bool IsAtEnd => Scroller.Offset.Y >= End - 1;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lines = (DataContext as PrinterWidgetViewModel)?.Log.Lines;
        if (_lines is not null)
        {
            _lines.CollectionChanged += OnLinesChanged;
        }

        SetFollowing(true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_lines is not null)
        {
            _lines.CollectionChanged -= OnLinesChanged;
            _lines = null;
        }
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // Moving up while nothing got shorter is the user's doing.
        if (e.OffsetDelta.Y < 0 && e.ExtentDelta.Y >= 0 && !IsAtEnd)
        {
            SetFollowing(false);
        }
        else if (e.OffsetDelta.Y > 0 && IsAtEnd)
        {
            SetFollowing(true);
        }

        if (IsFollowing && !IsAtEnd)
        {
            ScrollToEnd();
        }
    }

    // A full log drops its oldest line for every new one, which would move what is being read.
    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!IsFollowing && e is { Action: NotifyCollectionChangedAction.Remove, OldStartingIndex: 0 })
        {
            Scroller.Offset = Scroller.Offset.WithY(Math.Max(0, Scroller.Offset.Y - LineHeight));
        }
    }

    private void SetFollowing(bool isFollowing)
    {
        IsFollowing = isFollowing;
        LatestButton.IsVisible = !isFollowing;
        if (isFollowing)
        {
            ScrollToEnd();
        }
    }

    private void ScrollToEnd() => Scroller.Offset = Scroller.Offset.WithY(End);

    private void OnLatest(object? sender, RoutedEventArgs e) => SetFollowing(true);

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PrinterWidgetViewModel viewModel && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            try
            {
                await clipboard.SetTextAsync(viewModel.Log.Text);
            }
            catch (Exception exception) when (exception is InvalidOperationException or TimeoutException)
            {
                // The clipboard of the desktop may be held by another program; copying again works then.
            }
        }
    }
}
