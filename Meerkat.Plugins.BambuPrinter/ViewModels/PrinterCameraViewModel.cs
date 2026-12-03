using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meerkat.Plugins.BambuPrinter.Connection;

namespace Meerkat.Plugins.BambuPrinter.ViewModels;

/// <summary>The picture of the chamber camera, folded away until asked for and read only while somebody can see it. UI thread only.</summary>
public sealed partial class PrinterCameraViewModel(IPrinterCamera? camera, Func<TimeSpan, CancellationToken, Task> delay) : ObservableObject
{
    internal static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(10);

    private CancellationTokenSource? _watching;
    private PrinterEndpoint? _watched;
    private PrinterEndpoint? _offered;

    [ObservableProperty]
    private bool _isShown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Header))]
    private bool _isOpen;

    [ObservableProperty]
    private Bitmap? _picture;

    [ObservableProperty]
    private string _statusText = string.Empty;

    public string Header => IsOpen ? "▾  Camera" : "▸  Camera";

    /// <summary>The printer whose camera can be looked at now; null while there is none or nobody can see the page.</summary>
    public void Offer(PrinterEndpoint? endpoint)
    {
        _offered = endpoint;
        IsShown = endpoint is not null && camera is not null;
        Watch(IsShown && IsOpen ? endpoint : null);
    }

    [RelayCommand]
    private void Toggle() => IsOpen = !IsOpen;

    partial void OnIsOpenChanged(bool value) => Offer(_offered);

    private void Watch(PrinterEndpoint? endpoint)
    {
        if (ReferenceEquals(endpoint, _watched))
        {
            return;
        }

        _watching?.Cancel();
        _watching = null;
        _watched = endpoint;
        Replace(null);
        if (endpoint is null)
        {
            return;
        }

        StatusText = "Waiting for the camera …";
        var watching = _watching = new CancellationTokenSource();
        var token = watching.Token;
        _ = Task.Run(() => RunAsync(camera!, endpoint, watching, token));
    }

    private async Task RunAsync(IPrinterCamera source, PrinterEndpoint endpoint, CancellationTokenSource watching, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var mayRetry = true;
            string problem;
            try
            {
                await source.WatchAsync(endpoint, bytes => Receive(watching, bytes), token).ConfigureAwait(false);
                problem = "The camera closed the connection.";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                problem = exception.Message;
                mayRetry = exception is not PrinterConnectionException { Failure: PrinterFailure.CertificateChanged };
            }

            var text = mayRetry ? $"{problem} Trying again." : problem;
            Dispatcher.UIThread.Post(() =>
            {
                if (_watching == watching)
                {
                    Replace(null);
                    StatusText = text;
                }
            });
            if (!mayRetry)
            {
                return;
            }

            try
            {
                await delay(RetryAfter, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void Receive(CancellationTokenSource watching, byte[] bytes)
    {
        Bitmap bitmap;
        try
        {
            bitmap = new Bitmap(new MemoryStream(bytes));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A damaged picture is left out; the next one follows.
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_watching != watching)
            {
                bitmap.Dispose();
                return;
            }

            Replace(bitmap);
            StatusText = string.Empty;
        });
    }

    private void Replace(Bitmap? next)
    {
        var previous = Picture;
        Picture = next;
        previous?.Dispose();
    }
}
