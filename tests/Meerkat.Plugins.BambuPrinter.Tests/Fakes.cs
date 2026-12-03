using System.Text.Json;
using System.Text.Json.Nodes;
using Meerkat.Abstractions;
using Meerkat.Plugins.BambuPrinter.Connection;
using Meerkat.Plugins.BambuPrinter.Printing;
using Meerkat.Plugins.BambuPrinter.Settings;
using Meerkat.Plugins.BambuPrinter.ViewModels;

namespace Meerkat.Plugins.BambuPrinter.Tests;

/// <summary>A made-up printer. Nothing here reaches anything: address, serial number and code are invented.</summary>
internal static class Sample
{
    public const string Address = "192.0.2.50";
    public const string Serial = "01P00A000000000";
    public const string AccessCode = "11223344";
    public static readonly string Fingerprint = new('A', 64);

    public static PrinterWidgetSettings Settings => new() { Address = Address, Serial = Serial, CertificateSha256 = Fingerprint };

    public static string Status(string state, string extra = "") =>
        "{\"print\":{\"command\":\"push_status\",\"msg\":0,\"sequence_id\":\"1\",\"gcode_state\":\"" + state + "\","
        + "\"subtask_name\":\"bracket_v3\",\"mc_percent\":42,\"mc_remaining_time\":72,\"layer_num\":87,\"total_layer_num\":210,"
        + "\"nozzle_temper\":219.6,\"nozzle_target_temper\":220,\"bed_temper\":69.9,\"bed_target_temper\":70,\"chamber_temper\":35,"
        + "\"spd_lvl\":2,\"cooling_fan_speed\":\"15\",\"big_fan1_speed\":\"7\",\"big_fan2_speed\":\"0\",\"print_error\":0,\"hms\":[],"
        + "\"lights_report\":[{\"node\":\"chamber_light\",\"mode\":\"on\"}],"
        + "\"ams\":{\"tray_now\":\"1\",\"ams\":[{\"id\":\"0\",\"tray\":["
        + "{\"id\":\"0\",\"tray_type\":\"PETG\",\"tray_color\":\"1E88E5FF\",\"remain\":64},"
        + "{\"id\":\"1\",\"tray_type\":\"PLA\",\"tray_sub_brands\":\"PLA Matte\",\"tray_color\":\"F5F5F5FF\",\"remain\":81},"
        + "{\"id\":\"2\"}]}]}"
        + (extra.Length == 0 ? string.Empty : "," + extra) + "}}";

    public static string Delta(string fields) => "{\"print\":{\"command\":\"push_status\",\"msg\":1," + fields + "}}";

    public static JsonObject Print(string message) => (JsonObject)JsonNode.Parse(message)!["print"]!;
}

internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => _now;

    public override long GetTimestamp() => _now.Ticks;

    public void Advance(TimeSpan by) => _now += by;
}

internal sealed class FakeOverlay : IOverlayState, IOverlayCommands
{
    public bool IsVisible { get; private set; } = true;

    public bool IsPanelOpen { get; private set; }

    public string PanelHotkeyText => "Ctrl+Alt+M";

    public int SettingsOpened { get; private set; }

    public event EventHandler? Changed;

    public void Set(bool isVisible, bool isPanelOpen)
    {
        IsVisible = isVisible;
        IsPanelOpen = isPanelOpen;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void OpenSettings() => SettingsOpened++;

    public void OpenUrl(Uri url)
    {
    }
}

/// <summary>Settings and secrets as the application keeps them, in memory.</summary>
internal sealed class FakeStore : IWidgetSettingsStore, IWidgetSecretStore
{
    public Dictionary<string, string> Json { get; } = [];

    public Dictionary<string, string> Secrets { get; } = [];

    public event EventHandler? Reloaded;

    public T Load<T>(string widgetId)
        where T : class, new() => Json.TryGetValue(widgetId, out var json) ? JsonSerializer.Deserialize<T>(json)! : new T();

    public void Save<T>(string widgetId, T settings)
        where T : class => Json[widgetId] = JsonSerializer.Serialize(settings);

    public void EditFile() => Reloaded?.Invoke(this, EventArgs.Empty);

    public string? Read(string key) => Secrets.GetValueOrDefault(key);

    public void Write(string key, string secret) => Secrets[key] = secret;

    public void Delete(string key) => Secrets.Remove(key);
}

internal sealed class FakeSession(Action<string> onReport) : IPrinterSession
{
    private readonly TaskCompletionSource<string> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<string> _published = [];

    public Task<string> Closed => _closed.Task;

    public bool IsDisposed { get; private set; }

    public IReadOnlyList<string> Published
    {
        get
        {
            lock (_published)
            {
                return [.. _published];
            }
        }
    }

    /// <summary>What was sent apart from asking for the status.</summary>
    public IReadOnlyList<string> Commands => [.. Published.Where(payload => !payload.Contains("pushall", StringComparison.Ordinal))];

    public Task PublishAsync(string payload, CancellationToken cancellationToken)
    {
        if (_closed.Task.IsCompleted)
        {
            throw new InvalidOperationException("Not connected.");
        }

        lock (_published)
        {
            _published.Add(payload);
        }

        return Task.CompletedTask;
    }

    public void Report(string payload) => onReport(payload);

    public void Drop() => _closed.TrySetResult("The connection was lost.");

    public ValueTask DisposeAsync()
    {
        IsDisposed = true;
        _closed.TrySetResult("closed");
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeTransport : IPrinterTransport
{
    private readonly List<FakeSession> _sessions = [];
    private readonly List<PrinterEndpoint> _attempts = [];

    public PrinterConnectionException? Failure { get; set; }

    public string Certificate { get; set; } = Sample.Fingerprint;

    public int CertificateReads { get; private set; }

    /// <summary>Sessions that were open when the certificate was read.</summary>
    public int OpenWhileReading { get; private set; }

    public IReadOnlyList<FakeSession> Sessions
    {
        get
        {
            lock (_sessions)
            {
                return [.. _sessions];
            }
        }
    }

    public IReadOnlyList<PrinterEndpoint> Attempts
    {
        get
        {
            lock (_sessions)
            {
                return [.. _attempts];
            }
        }
    }

    public Task<IPrinterSession> ConnectAsync(PrinterEndpoint endpoint, Action<string> onReport, CancellationToken cancellationToken)
    {
        lock (_sessions)
        {
            _attempts.Add(endpoint);
            if (Failure is { } failure)
            {
                return Task.FromException<IPrinterSession>(failure);
            }

            var session = new FakeSession(onReport);
            _sessions.Add(session);
            return Task.FromResult<IPrinterSession>(session);
        }
    }

    public Task<string> ReadCertificateAsync(string address, int port, CancellationToken cancellationToken)
    {
        CertificateReads++;
        OpenWhileReading = Sessions.Count(session => !session.IsDisposed);
        return Failure is { Failure: PrinterFailure.Unreachable } failure ? Task.FromException<string>(failure) : Task.FromResult(Certificate);
    }
}

/// <summary>Pauses between attempts that pass when the test says so.</summary>
internal sealed class FakeDelay
{
    private readonly List<(TimeSpan Pause, TaskCompletionSource Done)> _pauses = [];

    public IReadOnlyList<TimeSpan> Pauses
    {
        get
        {
            lock (_pauses)
            {
                return [.. _pauses.Select(pause => pause.Pause)];
            }
        }
    }

    public Task Wait(TimeSpan pause, CancellationToken cancellationToken)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pauses)
        {
            _pauses.Add((pause, done));
        }

        return done.Task.WaitAsync(cancellationToken);
    }

    public void Pass()
    {
        lock (_pauses)
        {
            _pauses[^1].Done.TrySetResult();
        }
    }
}

/// <summary>Stands for the print program: nothing is run. The test says what it writes and how it ends.</summary>
internal sealed class FakePrintProgram : IPrintProgram
{
    private readonly List<FakeRun> _runs = [];

    public PrintProgramException? Failure { get; set; }

    public IReadOnlyList<FakeRun> Runs
    {
        get
        {
            lock (_runs)
            {
                return [.. _runs];
            }
        }
    }

    public Task<int> RunAsync(string path, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken cancellationToken)
    {
        if (Failure is { } failure)
        {
            return Task.FromException<int>(failure);
        }

        var run = new FakeRun(path, [.. arguments], onLine, cancellationToken);
        lock (_runs)
        {
            _runs.Add(run);
        }

        return run.Exit;
    }
}

internal sealed class FakeRun
{
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action<string> _onLine;

    public FakeRun(string path, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken cancellationToken)
    {
        Path = path;
        Arguments = arguments;
        _onLine = onLine;
        cancellationToken.Register(() =>
        {
            WasEnded = true;
            _exit.TrySetCanceled(cancellationToken);
        });
    }

    public string Path { get; }

    public IReadOnlyList<string> Arguments { get; }

    public bool WasEnded { get; private set; }

    public Task<int> Exit => _exit.Task;

    public void Write(string line) => _onLine(line);

    public void End(int exitCode = 0) => _exit.TrySetResult(exitCode);
}

/// <summary>Stands for the camera: it sends nothing and notes who is watched.</summary>
internal sealed class FakeCamera : IPrinterCamera
{
    private int _watching;

    public int Watching => Volatile.Read(ref _watching);

    public async Task WatchAsync(PrinterEndpoint endpoint, Action<byte[]> onPicture, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _watching);
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _watching);
        }
    }
}

internal sealed class Setup
{
    public Setup(bool isConfigured = true)
    {
        if (isConfigured)
        {
            Store.Save("printer", Sample.Settings);
            Store.Write(Sample.Settings.SecretKey, Sample.AccessCode);
        }

        Source = new PrinterSettingsSource(Store, Store);
        ViewModel = new PrinterWidgetViewModel(Source, Transport, Program, Overlay, Overlay, Time, Delay.Wait, Camera);
    }

    public FakeStore Store { get; } = new();

    public FakePrintProgram Program { get; } = new();

    public FakeTransport Transport { get; } = new();

    public FakeCamera Camera { get; } = new();

    public FakeOverlay Overlay { get; } = new();

    public ManualTime Time { get; } = new();

    public FakeDelay Delay { get; } = new();

    public PrinterSettingsSource Source { get; }

    public PrinterWidgetViewModel ViewModel { get; }

    public FakeSession Session => Transport.Sessions[^1];

    /// <summary>Starts the widget and waits for the connection.</summary>
    public async Task<FakeSession> ConnectAsync()
    {
        var before = Transport.Sessions.Count;
        ViewModel.Start();
        await Headless.Until(() => Transport.Sessions.Count > before && ViewModel.IsConnected);
        return Session;
    }

    /// <summary>Connects and lets the printer report that it does this.</summary>
    public async Task<FakeSession> ReportAsync(string state, string extra = "")
    {
        var session = await ConnectAsync();
        await ReceiveAsync(Sample.Status(state, extra));
        return session;
    }

    public Task ReceiveAsync(string message)
    {
        Session.Report(message);
        Headless.Settle();
        return Task.CompletedTask;
    }
}
