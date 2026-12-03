using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Meerkat.Plugins.BambuPrinter.ViewModels;

namespace Meerkat.Plugins.BambuPrinter.Views;

public partial class PrintStartView : UserControl
{
    private PrintStartViewModel? _viewModel;

    public PrintStartView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Follow(DataContext as PrintStartViewModel);
    }

    /// <summary>Asks the user for a file; null if none was chosen. Tests answer in its place.</summary>
    internal Func<Task<string?>>? PickFile { get; set; }

    private async void OnChoose(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PrintStartViewModel viewModel)
        {
            return;
        }

        string? path;
        try
        {
            path = await (PickFile ?? PickWithDialogAsync)();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            viewModel.StatusText = $"The file could not be chosen: {exception.Message}";
            return;
        }

        if (path is not null)
        {
            await viewModel.ChooseAsync(path);
        }
    }

    private async Task<string?> PickWithDialogAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel)
        {
            return null;
        }

        // The dialog is a window of the desktop and would lie below a window that is kept above all others.
        var window = topLevel as Window;
        var wasTopmost = window?.Topmost ?? false;
        if (window is not null)
        {
            window.Topmost = false;
        }

        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select a sliced file to print",
                FileTypeFilter = [new FilePickerFileType("Sliced 3MF") { Patterns = ["*.3mf"] }],
            });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        }
        finally
        {
            if (window is not null)
            {
                window.Topmost = wasTopmost;
            }
        }
    }

    private void Follow(PrintStartViewModel? viewModel)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelChanged;
        }

        _viewModel = viewModel;
        if (viewModel is not null)
        {
            viewModel.PropertyChanged += OnViewModelChanged;
        }
    }

    // The newest line of the program is the one of interest.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PrintStartViewModel.Output))
        {
            Dispatcher.UIThread.Post(() => OutputScroller.ScrollToEnd(), DispatcherPriority.Background);
        }
    }
}
