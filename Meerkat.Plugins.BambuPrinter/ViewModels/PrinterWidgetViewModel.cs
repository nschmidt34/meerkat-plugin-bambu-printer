using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meerkat.Abstractions;
using Meerkat.Plugins.BambuPrinter.Connection;
using Meerkat.Plugins.BambuPrinter.Printing;
using Meerkat.Plugins.BambuPrinter.Protocol;
using Meerkat.Plugins.BambuPrinter.Settings;

namespace Meerkat.Plugins.BambuPrinter.ViewModels;

/// <summary>Which part of the page a question belongs to; it is asked next to the buttons that caused it.</summary>
public enum PrinterQuestionPlace
{
    None,
    Job,
    Machine,
    Tuning,
}

/// <param name="Swatch">The color of the filament; null where there is none to show.</param>
public sealed record PrinterFilamentViewModel(string Slot, string Material, string Remaining, IBrush? Swatch, bool IsActive);

/// <summary>
/// Everything the widget knows and does: it keeps the connection, merges what arrives and decides what may
/// be sent. It lives on the UI thread; the connection reports from other threads and is brought over.
/// </summary>
public sealed partial class PrinterWidgetViewModel : ObservableObject
{
    // Without a report for this long, what is known no longer counts: nothing but a refresh is offered then.
    internal static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan QuietBeforeAsking = TimeSpan.FromSeconds(60);

    // The small controller of a P1 printer must not be asked for everything often.
    private static readonly TimeSpan BetweenOwnRefreshes = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(10);

    private readonly PrinterSettingsSource _settingsSource;
    private readonly IPrinterTransport _transport;
    private readonly IOverlayState _overlayState;
    private readonly IOverlayCommands _overlayCommands;
    private readonly TimeProvider _time;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly PrinterReport _report = new();
    private readonly Dictionary<long, (PrinterCommand Command, DateTimeOffset SentAt)> _unanswered = [];
    private readonly Dictionary<string, DateTimeOffset> _problemsSince = [];

    // Starts high and apart from other programs, whose answers arrive on the same topic.
    private long _sequence = 750_000 + Random.Shared.Next(0, 100_000);

    private PrinterLink? _link;
    private volatile PrinterEndpoint? _endpoint;
    private LinkState? _state;
    private Task _lastLinkEnd = Task.CompletedTask;
    private PrinterWidgetSettings? _linkedSettings;
    private DispatcherTimer? _timer;
    private DateTimeOffset? _connectedAt;
    private DateTimeOffset? _lastReportAt;
    private DateTimeOffset? _lastOwnRefresh;
    private bool _wasRefused;
    private bool _isRunning;
    private bool _isSuspended;
    private bool _isAttached;
    private PrinterCommand? _pending;
    private int _pendingConnection;
    private PrinterQuestion? _pendingQuestion;
    private PrinterSummary _summary = PrinterSummary.None;

    public PrinterWidgetViewModel(
        PrinterSettingsSource settingsSource,
        IPrinterTransport transport,
        IPrintProgram printProgram,
        IOverlayState overlayState,
        IOverlayCommands overlayCommands,
        TimeProvider time,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        IPrinterCamera? camera = null)
    {
        _settingsSource = settingsSource;
        _transport = transport;
        _overlayState = overlayState;
        _overlayCommands = overlayCommands;
        _time = time;
        _delay = delay ?? ((pause, cancellationToken) => Task.Delay(pause, time, cancellationToken));
        Log = new PrinterLog(time);
        Camera = new PrinterCameraViewModel(camera, _delay);
        Print = new PrintStartViewModel(settingsSource, printProgram, Log, time, Show, DropQuestionForPrint, AskForStatus);

        JobButtons =
        [
            new("Pause", PrinterCommand.Pause),
            new("Resume", PrinterCommand.Resume),
            new("Stop", PrinterCommand.Stop),
        ];
        HeatButtons =
        [
            .. PrinterCommand.Presets.Select(preset => new PrinterButtonViewModel(preset.Label, PrinterCommand.Preheat(preset))),
            new("Heaters off", PrinterCommand.HeatersOff),
        ];
        HomeButton = new("Home axes", PrinterCommand.Home);
        MachineButtons = [.. HeatButtons, HomeButton];
        SpeedButtons = [.. PrinterCommand.SpeedNames.Select((name, index) => new PrinterButtonViewModel(name, PrinterCommand.Speed(index + 1)))];
        Fans = [.. Enum.GetValues<PrinterFan>().Select(fan => new PrinterFanViewModel(fan))];
        LightButtons = [new("On", PrinterCommand.LightOn), new("Off", PrinterCommand.LightOff)];
        RefreshButton = new("Refresh status", PrinterCommand.Refresh);
        Show();
    }

    /// <summary>Raised when the entry of the status bar or the alerts changed.</summary>
    public event EventHandler? StatusChanged;

    public PrinterLog Log { get; }

    /// <summary>Starting a print through the program of the user.</summary>
    public PrintStartViewModel Print { get; }

    public PrinterCameraViewModel Camera { get; }

    public WidgetStatus? Status => _summary.Status;

    public IReadOnlyList<WidgetAlert> Alerts { get; private set; } = [];

    public LinkState? Link => _state;

    public PrinterActivity Activity =>
        _state?.Phase == LinkPhase.Connected && !IsStale ? _report.Activity : PrinterActivity.Unknown;

    public IReadOnlyList<PrinterButtonViewModel> JobButtons { get; }

    public IReadOnlyList<PrinterButtonViewModel> HeatButtons { get; }

    public PrinterButtonViewModel HomeButton { get; }

    /// <summary>Heating and homing, in the order they are shown.</summary>
    public IReadOnlyList<PrinterButtonViewModel> MachineButtons { get; }

    public IReadOnlyList<PrinterButtonViewModel> SpeedButtons { get; }

    public IReadOnlyList<PrinterFanViewModel> Fans { get; }

    public IReadOnlyList<PrinterButtonViewModel> LightButtons { get; }

    public PrinterButtonViewModel RefreshButton { get; }

    public ObservableCollection<PrinterFilamentViewModel> Filaments { get; } = [];

    public ObservableCollection<string> ErrorCodes { get; } = [];

    [ObservableProperty]
    private bool _isConfigured;

    [ObservableProperty]
    private string _setupHint = string.Empty;

    [ObservableProperty]
    private string _headerText = string.Empty;

    [ObservableProperty]
    private string _connectionText = string.Empty;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _hasConnectionProblem;

    [ObservableProperty]
    private string _problemTitle = string.Empty;

    [ObservableProperty]
    private string _problemDetail = string.Empty;

    [ObservableProperty]
    private bool _canReconnect;

    [ObservableProperty]
    private bool _showsDeveloperHint;

    /// <summary>Whether there is anything to show about the printer: only while connected and once it reported.</summary>
    [ObservableProperty]
    private bool _hasReport;

    [ObservableProperty]
    private string _stateText = string.Empty;

    [ObservableProperty]
    private bool _isPrintFailed;

    [ObservableProperty]
    private bool _isPrintPaused;

    [ObservableProperty]
    private bool _hasJob;

    [ObservableProperty]
    private string _jobName = string.Empty;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private string _nozzleText = "–";

    [ObservableProperty]
    private string _bedText = "–";

    [ObservableProperty]
    private string _chamberText = "–";

    [ObservableProperty]
    private string _speedText = "–";

    [ObservableProperty]
    private string _lightText = "–";

    [ObservableProperty]
    private bool _hasFilaments;

    [ObservableProperty]
    private bool _hasErrorCodes;

    [ObservableProperty]
    private PrinterQuestionPlace _questionPlace;

    [ObservableProperty]
    private string _questionText = string.Empty;

    [ObservableProperty]
    private string _questionDetail = string.Empty;

    [ObservableProperty]
    private string _confirmText = string.Empty;

    private bool IsStale => (_lastReportAt ?? _connectedAt) is { } last && _time.GetUtcNow() - last >= StaleAfter;

    public void Start()
    {
        if (_isRunning)
        {
            return;
        }

        _isRunning = true;
        _settingsSource.Changed += OnSettingsChanged;
        _settingsSource.ProgramChanged += OnProgramChanged;
        _overlayState.Changed += OnOverlayChanged;
        Connect();
        UpdateTimer();
    }

    public async Task StopAsync()
    {
        if (!_isRunning)
        {
            return;
        }

        _isRunning = false;
        _settingsSource.Changed -= OnSettingsChanged;
        _settingsSource.ProgramChanged -= OnProgramChanged;
        _overlayState.Changed -= OnOverlayChanged;
        Print.Stop();
        UpdateTimer();
        var ended = Disconnect();
        Show();

        // Reading a locked keyring cannot be interrupted; the shell must not wait for it.
        await Task.WhenAny(ended, Task.Delay(TimeSpan.FromSeconds(2)));
    }

    /// <summary>Gives the connection up for a moment, so that the settings can look at the certificate alone.</summary>
    internal async Task SuspendAsync()
    {
        _isSuspended = true;
        var ended = Disconnect();
        Show();
        await Task.WhenAny(ended, Task.Delay(TimeSpan.FromSeconds(2)));
    }

    internal void Resume()
    {
        _isSuspended = false;
        Connect();
    }

    /// <summary>Told by the view: whether it is part of the panel, which it is while its tab is chosen.</summary>
    public void SetAttached(bool isAttached)
    {
        _isAttached = isAttached;
        UpdateTimer();
    }

    /// <summary>What follows from time passing alone. Runs once a second while the page can be seen.</summary>
    internal void Tick()
    {
        var now = _time.GetUtcNow();
        foreach (var (sequence, sent) in _unanswered.Where(entry => now - entry.Value.SentAt >= AnswerTimeout).ToList())
        {
            _unanswered.Remove(sequence);
            Log.Add($"← no answer to: {sent.Command.Name}");
        }

        if (_state?.Phase == LinkPhase.Connected
            && (_lastReportAt ?? _connectedAt) is { } last && now - last >= QuietBeforeAsking
            && (_lastOwnRefresh is not { } asked || now - asked >= BetweenOwnRefreshes))
        {
            _lastOwnRefresh = now;
            Log.Add("no report for a while, asking for the status");
            _ = SendAsync(PrinterCommand.Refresh);
        }

        Show();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RequestAsync(PrinterCommand command)
    {
        if (!IsAllowed(command))
        {
            Show();
            return;
        }

        if (command.Ask(Activity) is { } question)
        {
            Print.CancelCommand.Execute(null);
            _pending = command;
            _pendingQuestion = question;
            _pendingConnection = _state!.Connection;
            Show();
            return;
        }

        DropQuestion();
        Show();
        await SendAsync(command);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ConfirmAsync()
    {
        // The printer may have moved on since the question was asked.
        var command = _pending;
        var isStillMeant = command is not null && IsStillMeant();
        DropQuestion();
        Show();
        if (isStillMeant)
        {
            await SendAsync(command!);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        DropQuestion();
        Show();
    }

    [RelayCommand]
    private void Reconnect()
    {
        Disconnect();
        Connect();
    }

    [RelayCommand]
    private void OpenSettings() => _overlayCommands.OpenSettings();

    private bool IsAllowed(PrinterCommand command) =>
        _state?.Phase == LinkPhase.Connected && command.IsAllowed(Activity)
        // While a start is under way the printer may not show the job yet, which must not be disturbed.
        && !(Print.IsStartUnderWay && command.Kind is PrinterCommandKind.Preheat or PrinterCommandKind.HeatersOff or PrinterCommandKind.Home);

    private void DropQuestionForPrint() => DropQuestion();

    private void AskForStatus() => _ = SendAsync(PrinterCommand.Refresh);

    // The same connection, still allowed, and the same question: not what was agreed to otherwise.
    private bool IsStillMeant() =>
        _pending is { } command && _state?.Connection == _pendingConnection && IsAllowed(command) && command.Ask(Activity) == _pendingQuestion;

    private async Task SendAsync(PrinterCommand command)
    {
        if (_link is not { } link || _state is not { Phase: LinkPhase.Connected } state)
        {
            return;
        }

        var sequence = ++_sequence;
        var payload = command.Payload(sequence);
        Log.Add($"→ {command.Name}  {payload}");
        if (command.ReplySection is not null)
        {
            _unanswered[sequence] = (command, _time.GetUtcNow());
        }

        if (!await link.SendAsync(state.Connection, payload))
        {
            _unanswered.Remove(sequence);
            Log.Add($"← not sent, the connection is gone: {command.Name}");
        }
    }

    private void Connect()
    {
        var settings = _settingsSource.Current;
        _linkedSettings = settings with { };
        if (!_isRunning || _isSuspended || !_overlayState.IsVisible || !settings.IsComplete || _link is not null)
        {
            Show();
            return;
        }

        PrinterLink link = null!;
        var snapshot = settings with { };
        link = new PrinterLink(
            _transport,
            () =>
            {
                var code = _settingsSource.ReadAccessCode(snapshot);
                if (string.IsNullOrWhiteSpace(code))
                {
                    return null;
                }

                Log.Secret = code.Trim();
                return _endpoint = new PrinterEndpoint(snapshot.TrimmedAddress, snapshot.NormalizedSerial, code.Trim(), snapshot.CertificateSha256);
            },
            state => Dispatcher.UIThread.Post(() => Apply(link, state)),
            (connection, payload) => Dispatcher.UIThread.Post(() => Receive(link, connection, payload)),
            _delay,
            _time);
        _link = link;
        link.Start(_lastLinkEnd);
        Show();
    }

    private Task Disconnect()
    {
        if (_link is { } link)
        {
            _link = null;
            _endpoint = null;
            _lastLinkEnd = link.StopAsync();
            if (_state?.Phase == LinkPhase.Connected)
            {
                Log.Add("disconnected");
            }
        }

        _state = null;
        Forget();
        return _lastLinkEnd;
    }

    // Nothing learned or asked on one connection counts on another.
    private void Forget()
    {
        _report.Clear();
        _unanswered.Clear();
        _connectedAt = _lastReportAt = _lastOwnRefresh = null;
        _wasRefused = false;
        DropQuestion();
    }

    private void DropQuestion()
    {
        _pending = null;
        _pendingQuestion = null;
    }

    private void Apply(PrinterLink link, LinkState state)
    {
        if (link != _link)
        {
            return;
        }

        var previous = _state;
        _state = state;
        Forget();
        if (state.Phase == LinkPhase.Connected)
        {
            _connectedAt = _time.GetUtcNow();
            Log.Add("connected, asked for the full status");
        }
        else if (state.Phase != LinkPhase.Connecting && (previous?.Phase != state.Phase || previous.Problem != state.Problem))
        {
            // A printer that stays off would otherwise fill the terminal with one line per attempt.
            Log.Add(state.Phase switch
            {
                LinkPhase.NoAccessCode => "no access code is stored",
                _ => state.Problem ?? "not connected",
            });
        }

        Show();
    }

    private void Receive(PrinterLink link, int connection, string payload)
    {
        if (link != _link || _state?.Phase != LinkPhase.Connected || _state.Connection != connection)
        {
            return;
        }

        try
        {
            if (JsonNode.Parse(payload) is not JsonObject message)
            {
                return;
            }

            foreach (var (section, node) in message)
            {
                if (node is JsonObject body)
                {
                    Receive(section, body);
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            Log.Add("← a message that could not be read");
        }

        Show();
    }

    private void Receive(string section, JsonObject body)
    {
        var command = body["command"]?.ToString() ?? string.Empty;
        if (section == "print" && command is "push_status" or "")
        {
            _lastReportAt = _time.GetUtcNow();
            var wasEmpty = _report.IsEmpty;
            var changes = _report.Merge(body);
            if (wasEmpty)
            {
                Log.Add($"← status with {body.Count} fields: gcode_state={body["gcode_state"]} mc_percent={body["mc_percent"]} " +
                    $"layer_num={body["layer_num"]} subtask_name={body["subtask_name"]}");
            }
            else if (changes.Count > 0)
            {
                Log.Add($"← {string.Join("  ", changes)}");
            }
        }
        else if (body["result"]?.ToString() is { } result)
        {
            ReceiveAnswer(body, command, result);
        }
        else
        {
            Log.Add($"← {section} {command}");
        }
    }

    private void ReceiveAnswer(JsonObject body, string command, string result)
    {
        var reason = body["reason"]?.ToString();
        var succeeded = result.Equals("success", StringComparison.OrdinalIgnoreCase);
        var isOurs = long.TryParse(body["sequence_id"]?.ToString(), CultureInfo.InvariantCulture, out var sequence)
            && _unanswered.Remove(sequence, out var sent);
        var name = isOurs ? command : $"{command} (not sent by Meerkat)";
        Log.Add($"← {name}: {result.ToLowerInvariant()}{(succeeded || string.IsNullOrEmpty(reason) ? string.Empty : $" ({reason})")}");

        if (isOurs)
        {
            // What the firmware says when it wants Developer Mode for a command.
            _wasRefused = !succeeded && reason?.Contains("verify", StringComparison.OrdinalIgnoreCase) == true;
        }
    }

    // Brings everything that is shown up to date with what is known.
    private void Show()
    {
        var settings = _settingsSource.Current;
        IsConfigured = settings.IsComplete;
        SetupHint = settings is { HasAddress: true, HasSerial: true, HasCertificate: false }
            ? "The certificate of the printer is not confirmed yet. Connect in the settings and confirm it; until then nothing is sent to the printer."
            : "No printer is set up yet. Enter address, serial number and access code of a printer in LAN mode in the settings.";

        // A question whose ground is gone is taken back instead of waiting to be agreed to.
        if (_pending is not null && !IsStillMeant())
        {
            DropQuestion();
        }

        QuestionPlace = _pending?.Kind switch
        {
            null => PrinterQuestionPlace.None,
            PrinterCommandKind.Pause or PrinterCommandKind.Resume or PrinterCommandKind.Stop => PrinterQuestionPlace.Job,
            PrinterCommandKind.Preheat or PrinterCommandKind.Home => PrinterQuestionPlace.Machine,
            _ => PrinterQuestionPlace.Tuning,
        };
        QuestionText = _pendingQuestion?.Question ?? string.Empty;
        QuestionDetail = _pendingQuestion?.Detail ?? string.Empty;
        ConfirmText = _pendingQuestion?.ConfirmText ?? string.Empty;

        ShowConnection(settings);
        ShowReport();
        Print.Observe(new PrinterSnapshot(
            settings.NormalizedSerial,
            _state?.Phase == LinkPhase.Connected ? _state.Connection : 0,
            Activity,
            _report));
        ShowButtons();
        ShowSummary();

        // A start that is watched needs the clock also while nobody looks.
        UpdateTimer();
    }

    private void ShowConnection(PrinterWidgetSettings settings)
    {
        var phase = _state?.Phase;
        IsConnected = phase == LinkPhase.Connected;
        ConnectionText = phase switch
        {
            LinkPhase.Connected when _lastReportAt is { } last && IsStale => $"Connected, but nothing heard for {Age(last)}",
            LinkPhase.Connected when _lastReportAt is { } last => $"Connected · last message {Age(last)} ago",
            LinkPhase.Connected => "Connected, waiting for the status. If none comes, check the serial number.",
            LinkPhase.Reconnecting => _state!.RetryIn is { } pause
                ? $"Not reachable, trying again every {(int)pause.TotalSeconds} s. Is the printer on?"
                : "Not reachable, trying again",
            LinkPhase.CertificateChanged => "Not connected: the certificate changed",
            LinkPhase.AccessDenied => "Not connected: access code refused",
            LinkPhase.NoAccessCode => "Not connected: no access code",
            LinkPhase.Connecting => "Connecting …",
            _ => _link is null ? "Not connected" : "Connecting …",
        };
        CanReconnect = _link is not null && phase is not (null or LinkPhase.Connected or LinkPhase.Connecting);

        (ProblemTitle, ProblemDetail) = phase switch
        {
            LinkPhase.CertificateChanged => ("The printer's certificate changed",
                "Another certificate than the confirmed one is presented at this address, so the connection was refused and the access code was not sent. " +
                "A firmware update can replace it; so can another device at the same address. Check, then connect in the settings to confirm the new one."),
            LinkPhase.AccessDenied => ("The printer refused the access code",
                "Look up the access code on the screen of the printer and enter it in the settings."),
            LinkPhase.NoAccessCode => ("No access code",
                _state!.Problem ?? "The keyring holds no access code for this printer. Is it unlocked? Otherwise enter the code in the settings."),
            _ => (string.Empty, string.Empty),
        };
        HasConnectionProblem = ProblemTitle.Length > 0;
        HeaderText = settings.IsComplete ? settings.TrimmedAddress : "not set up";
    }

    private void ShowReport()
    {
        HasReport = IsConnected && !_report.IsEmpty;
        var activity = _report.Activity;
        StateText = activity.ToString();
        IsPrintFailed = activity == PrinterActivity.Failed;
        IsPrintPaused = activity == PrinterActivity.Paused;
        HasJob = activity.HasJob() || activity is PrinterActivity.Finished or PrinterActivity.Failed;
        JobName = _report.JobName ?? "no job name";
        Progress = _report.Percent ?? 0;
        ProgressText = string.Join(" · ", new[]
        {
            _report.Percent is { } percent ? $"{percent} %" : null,
            _report.Layer is { } layer && _report.TotalLayers is > 0 and { } layers ? $"layer {layer} / {layers}" : null,
            activity.HasJob() && _report.RemainingMinutes is { } minutes ? $"{Duration(minutes)} left" : null,
        }.OfType<string>());

        NozzleText = Temperature(_report.Nozzle, _report.NozzleTarget);
        BedText = Temperature(_report.Bed, _report.BedTarget);
        ChamberText = Temperature(_report.Chamber, _report.ChamberTarget);
        SpeedText = _report.SpeedLevel is { } level and >= 1 and <= 4 ? PrinterCommand.SpeedNames[level - 1] : "–";
        LightText = _report.ChamberLight ?? "–";
        Fans[0].Speed = Percentage(_report.PartFanPercent);
        Fans[1].Speed = Percentage(_report.AuxiliaryFanPercent);
        Fans[2].Speed = Percentage(_report.ChamberFanPercent);

        Replace(Filaments, _report.Filaments.Select(filament => new PrinterFilamentViewModel(
            filament.Slot,
            filament.Material,
            filament.Remaining is { } remaining ? $"{remaining} %" : string.Empty,
            Swatch(filament.Color),
            filament.IsActive)));
        HasFilaments = Filaments.Count > 0;
        Replace(ErrorCodes, _report.ErrorCodes);
        HasErrorCodes = ErrorCodes.Count > 0;
        ShowsDeveloperHint = IsConnected && (_wasRefused || _report.Hms.Any(code => code.IsDeveloperModeRefusal));
    }

    private void ShowButtons()
    {
        var speed = _report.SpeedLevel;
        foreach (var button in JobButtons.Concat(HeatButtons).Append(HomeButton).Concat(SpeedButtons)
            .Concat(Fans.SelectMany(fan => fan.Buttons)).Concat(LightButtons).Append(RefreshButton))
        {
            button.IsEnabled = IsAllowed(button.Command);
            button.IsSelected = HasReport && button.Command.Kind switch
            {
                PrinterCommandKind.Speed => button.Command.Value == speed,
                PrinterCommandKind.Light => _report.ChamberLight == (button.Command.Value == 1 ? "on" : "off"),
                _ => false,
            };
        }
    }

    private void ShowSummary()
    {
        var summary = Print.Apply(PrinterStatusMapper.Map(_state, _report), _state?.Phase);
        var now = _time.GetLocalNow();
        var alerts = summary.Problems.Select(problem =>
        {
            if (!_problemsSince.TryGetValue(problem.Title, out var since))
            {
                _problemsSince[problem.Title] = since = now;
            }

            return new WidgetAlert(problem.Severity, problem.Title, problem.Detail, since);
        }).ToList();
        foreach (var title in _problemsSince.Keys.Except(summary.Problems.Select(problem => problem.Title)).ToList())
        {
            _problemsSince.Remove(title);
        }

        var isSame = summary.Status == _summary.Status && alerts.SequenceEqual(Alerts);
        _summary = summary;
        Alerts = alerts;
        if (!isSame)
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // The camera is watched only while its picture can be seen.
    private void UpdateCamera() => Camera.Offer(
        _isRunning && !_isSuspended && _isAttached && _overlayState.IsVisible && _overlayState.IsPanelOpen && _state?.Phase == LinkPhase.Connected
            ? _endpoint
            : null);

    private void UpdateTimer()
    {
        UpdateCamera();
        if (_isRunning && (Print.NeedsClock || (_isAttached && _overlayState.IsVisible && _overlayState.IsPanelOpen)))
        {
            if (_timer is null)
            {
                _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick());
                _timer.Start();
                Tick();
            }
        }
        else
        {
            _timer?.Stop();
            _timer = null;
        }
    }

    private void OnSettingsChanged(object? sender, bool storedByUser)
    {
        // An edit of the settings file that leaves the printer alone leaves its connection alone.
        if (!storedByUser && _settingsSource.Current.Connection == _linkedSettings?.Connection)
        {
            Show();
            return;
        }

        if (_linkedSettings?.NormalizedSerial != _settingsSource.Current.NormalizedSerial)
        {
            Log.Clear();
        }

        Disconnect();
        if (_isSuspended)
        {
            Show();
            return;
        }

        Connect();
    }

    private void OnProgramChanged(object? sender, EventArgs e) => Show();

    private void OnOverlayChanged(object? sender, EventArgs e)
    {
        // Hidden widgets leave their machines alone.
        if (!_overlayState.IsVisible)
        {
            Disconnect();
            Show();
        }
        else if (_link is null)
        {
            Connect();
        }

        UpdateTimer();
    }

    private string Age(DateTimeOffset since)
    {
        var age = _time.GetUtcNow() - since;
        return age < TimeSpan.FromMinutes(1) ? $"{Math.Max(0, (int)age.TotalSeconds)} s" : $"{(int)age.TotalMinutes} min";
    }

    private static string Duration(int minutes) => minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60:00} min";

    private static string Temperature(double? current, double? target) => current is not { } now
        ? "–"
        : target is > 0 and { } goal
            ? string.Create(CultureInfo.InvariantCulture, $"{now:0} / {goal:0} °C")
            : string.Create(CultureInfo.InvariantCulture, $"{now:0} °C");

    private static string Percentage(int? percent) => percent is { } value ? $"{value} %" : "–";

    // The printer writes red, green, blue, opacity.
    private static IBrush? Swatch(string? color) =>
        color is { Length: 6 or 8 } && color.All(char.IsAsciiHexDigit)
            ? new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse($"#{color[..6]}"))
            : null;

    private static void Replace<T>(ObservableCollection<T> collection, IEnumerable<T> items)
    {
        var updated = items.ToList();
        if (collection.SequenceEqual(updated))
        {
            return;
        }

        collection.Clear();
        foreach (var item in updated)
        {
            collection.Add(item);
        }
    }
}
