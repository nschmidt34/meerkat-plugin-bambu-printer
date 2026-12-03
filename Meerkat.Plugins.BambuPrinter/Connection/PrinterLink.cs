using Meerkat.Plugins.BambuPrinter.Protocol;

namespace Meerkat.Plugins.BambuPrinter.Connection;

public enum LinkPhase
{
    /// <summary>The first attempt is under way.</summary>
    Connecting,
    Connected,

    /// <summary>Not reachable or lost; it is tried again after a while.</summary>
    Reconnecting,

    /// <summary>The access code was refused; nothing is tried until it was changed or the user asks.</summary>
    AccessDenied,

    /// <summary>Another certificate than the confirmed one is presented; nothing is sent to it.</summary>
    CertificateChanged,

    /// <summary>The keyring holds no access code.</summary>
    NoAccessCode,
}

/// <param name="Connection">Numbers the open connection; 0 while there is none.</param>
public sealed record LinkState(LinkPhase Phase, int Connection = 0, string? Problem = null, TimeSpan? RetryIn = null);

/// <summary>
/// Keeps one connection to one printer and opens it anew, with growing pauses, when it is lost. Commands go
/// to the connection they were given for or nowhere: nothing waits for a later one.
/// </summary>
public sealed class PrinterLink(
    IPrinterTransport transport,
    Func<PrinterEndpoint?> resolveEndpoint,
    Action<LinkState> onState,
    Action<int, string> onReport,
    Func<TimeSpan, CancellationToken, Task> delay,
    TimeProvider time)
{
    /// <summary>The pauses between attempts; the last one repeats.</summary>
    public static IReadOnlyList<TimeSpan> Backoff { get; } =
        [.. new[] { 2, 4, 8, 16, 30, 60 }.Select(seconds => TimeSpan.FromSeconds(seconds))];

    // A connection that held this long was a good one, and its loss is the first failure again.
    private static readonly TimeSpan StableAfter = TimeSpan.FromSeconds(60);

    private static int _connections;

    private readonly CancellationTokenSource _stop = new();
    private volatile Open? _open;

    /// <summary>Completes when the link has ended and its connection is closed.</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <param name="previous">The end of the link before this one: there is never more than one connection.</param>
    public void Start(Task previous) => Completion = Task.Run(() => RunAsync(previous));

    public Task StopAsync()
    {
        _open = null;
        _stop.Cancel();
        return Completion;
    }

    /// <returns>False if the command was not sent, because that connection is no longer there.</returns>
    public async Task<bool> SendAsync(int connection, string payload)
    {
        if (_open is not { } open || open.Number != connection || open.Session.Closed.IsCompleted)
        {
            return false;
        }

        try
        {
            await open.Session.PublishAsync(payload, _stop.Token);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }

    private async Task RunAsync(Task previous)
    {
        await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        var token = _stop.Token;
        if (token.IsCancellationRequested)
        {
            return;
        }

        PrinterEndpoint? endpoint;
        try
        {
            endpoint = resolveEndpoint();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Report(new LinkState(LinkPhase.NoAccessCode, Problem: exception.Message));
            return;
        }

        if (endpoint is null)
        {
            Report(new LinkState(LinkPhase.NoAccessCode));
            return;
        }

        Report(new LinkState(LinkPhase.Connecting));
        var failures = 0;
        while (!token.IsCancellationRequested)
        {
            var phase = LinkPhase.Reconnecting;
            string problem;
            try
            {
                var number = Interlocked.Increment(ref _connections);
                await using var session = await transport.ConnectAsync(
                    endpoint,
                    payload =>
                    {
                        if (!token.IsCancellationRequested)
                        {
                            onReport(number, payload);
                        }
                    },
                    token);
                token.ThrowIfCancellationRequested();
                var since = time.GetTimestamp();
                _open = new Open(number, session);
                Report(new LinkState(LinkPhase.Connected, number));

                // From now on the printer only says what changes, so everything is asked for once.
                await session.PublishAsync(PrinterCommand.Refresh.Payload(0), token);
                problem = await session.Closed.WaitAsync(token);
                if (time.GetElapsedTime(since) >= StableAfter)
                {
                    failures = 0;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (PrinterConnectionException exception) when (exception.Failure == PrinterFailure.AccessDenied)
            {
                Report(new LinkState(LinkPhase.AccessDenied, Problem: exception.Message));
                return;
            }
            catch (PrinterConnectionException exception) when (exception.Failure == PrinterFailure.CertificateChanged)
            {
                phase = LinkPhase.CertificateChanged;
                problem = exception.Message;
                failures = Backoff.Count - 1;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                problem = exception.Message;
            }
            finally
            {
                _open = null;
            }

            var pause = Backoff[Math.Min(failures, Backoff.Count - 1)];
            failures++;
            Report(new LinkState(phase, Problem: problem, RetryIn: pause));
            try
            {
                await delay(pause, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void Report(LinkState state)
    {
        if (!_stop.IsCancellationRequested)
        {
            onState(state);
        }
    }

    private sealed record Open(int Number, IPrinterSession Session);
}
