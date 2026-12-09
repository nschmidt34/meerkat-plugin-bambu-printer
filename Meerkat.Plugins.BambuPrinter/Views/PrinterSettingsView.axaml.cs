using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Meerkat.Plugins.BambuPrinter.Settings;

namespace Meerkat.Plugins.BambuPrinter.Views;

public partial class PrinterSettingsView : UserControl
{
    private PrinterSettingsPageViewModel? _viewModel;

    public PrinterSettingsView()
    {
        InitializeComponent();
        if (OperatingSystem.IsWindows())
        {
            ProgramBox.PlaceholderText = @"~\bin\print-file.exe";
        }

        DataContextChanged += (_, _) => Follow(DataContext as PrinterSettingsPageViewModel);
    }

    // The access code is not bound: it only travels from the box to the page, never back into it.
    private void OnAccessCodeChanged(object? sender, TextChangedEventArgs e)
    {
        if (DataContext is PrinterSettingsPageViewModel viewModel)
        {
            viewModel.AccessCode = AccessCodeBox.Text ?? string.Empty;
        }
    }

    // The settings window has no save button: a field is stored when it is left or Enter is pressed.
    private void OnProgramEntered(object? sender, RoutedEventArgs e) =>
        (DataContext as PrinterSettingsPageViewModel)?.StoreProgramCommand.Execute(null);

    private void OnProgramKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OnProgramEntered(sender, e);
        }
    }

    private void Follow(PrinterSettingsPageViewModel? viewModel)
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

    // The page empties the code once it is stored; the box has to follow.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PrinterSettingsPageViewModel.AccessCode)
            && _viewModel is { AccessCode.Length: 0 }
            && !string.IsNullOrEmpty(AccessCodeBox.Text))
        {
            AccessCodeBox.Text = string.Empty;
        }
    }
}
