using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meerkat.Abstractions;
using Meerkat.Plugins.BambuPrinter.Connection;
using Meerkat.Plugins.BambuPrinter.Printing;
using Meerkat.Plugins.BambuPrinter.Protocol;
using Meerkat.Plugins.BambuPrinter.Settings;

namespace Meerkat.Plugins.BambuPrinter.ViewModels;

public enum PrintPhase
{
    /// <summary>No file that could be printed is chosen.</summary>
    NoFile,
    Chosen,

    /// <summary>The program is asked about the file; nothing is started.</summary>
    Preparing,
    Prepared,

    /// <summary>The program was told to start; the printer does not show the job yet.</summary>
    Starting,

    /// <summary>The printer has the job; its first layer was not seen yet.</summary>
    Accepted,

    /// <summary>The printer prints.</summary>
    Confirmed,
    Failed,

    /// <summary>Whether the print runs could not be seen.</summary>
    Unconfirmed,
}

/// <summary>What the widget knows about the printer at a moment.</summary>
/// <param name="Connection">Numbers the open connection; 0 while there is none.</param>
/// <param name="Activity">Unknown while there is no connection or nothing was heard for long.</param>
public sealed record PrinterSnapshot(string Serial, int Connection, PrinterActivity Activity, PrinterReport Report);

/// <summary>
/// Starting a print: choose a sliced file, let the print program prepare, agree to the start, and watch the
/// printer until it really prints. The widget sends no start command itself. UI thread only.
/// </summary>
public sealed partial class PrintStartViewModel : ObservableObject
{
    // A program may need long to prepare, for example if it waits for another computer.
    internal static readonly TimeSpan PrepareTimeout = TimeSpan.FromMinutes(6);

    /// <summary>How long after the program ended well the printer may take to show the job.</summary>
    internal static readonly TimeSpan JobAfterProgram = TimeSpan.FromMinutes(2);

    /// <summary>Upload, heating and levelling are over by then; the program is ended if it still runs.</summary>
    internal static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(30);

    private const int MaxOutputLines = 30;
    private const int MaxOutputLineLength = 200;

    private readonly PrinterSettingsSource _settings;
    private readonly IPrintProgram _program;
    private readonly PrinterLog _log;
    private readonly TimeProvider _time;
    private readonly Action _changed;
    private readonly Action _asking;
    private readonly Action _askForStatus;
    private readonly List<string> _lines = [];

    private PrinterSnapshot _snapshot = new(string.Empty, 0, PrinterActivity.Unknown, new PrinterReport());
    private SlicedFile? _file;
    private string? _chosenPath;
    private string _outcome = string.Empty;
    private string _note = string.Empty;

    // Stays, whatever the printer says afterwards.
    private string _programNote = string.Empty;
    private (string Program, string Argument, bool ExternalSpool) _preparedWith;
    private int _choice;
    private bool _isReading;
    private bool _isChecking;
    private int _askedConnection;

    // The run of the program whose lines and end still count.
    private Action? _stopPreparing;
    private CancellationTokenSource? _starting;
    private CancellationTokenSource? _current;
    private bool _isStartRunning;

    // What is watched after a start.
    private string _serialAtStart = string.Empty;
    private PrinterActivity _activityBefore;
    private int? _layerBefore;
    private DateTimeOffset _startedAt;
    private DateTimeOffset? _endedWellAt;
    private bool _wasJobSeen;
    private bool _wasLayerZeroSeen;

    public PrintStartViewModel(
        PrinterSettingsSource settings,
        IPrintProgram program,
        PrinterLog log,
        TimeProvider time,
        Action changed,
        Action asking,
        Action askForStatus)
    {
        _settings = settings;
        _program = program;
        _log = log;
        _time = time;
        _changed = changed;
        _asking = asking;
        _askForStatus = askForStatus;
    }

    public PrintPhase Phase { get; private set; }

    /// <summary>The start is under way: the printer has to be watched even while nobody looks.</summary>
    public bool NeedsClock => Phase is PrintPhase.Starting or PrintPhase.Accepted;

    /// <summary>Whether a job may be on its way to the printer, which must then not be moved or heated.</summary>
    public bool IsStartUnderWay => NeedsClock || _isStartRunning;

    /// <summary>Whether the program that was told to start has not ended yet.</summary>
    internal bool IsProgramRunning => _isStartRunning;

    [ObservableProperty]
    private bool _isAvailable;

    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private string? _filePath;

    [ObservableProperty]
    private string _facts = string.Empty;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isProblem;

    [ObservableProperty]
    private string _noteText = string.Empty;

    [ObservableProperty]
    private string _blockText = string.Empty;

    [ObservableProperty]
    private string _output = string.Empty;

    [ObservableProperty]
    private bool _canChoose;

    [ObservableProperty]
    private bool _canPrepare;

    [ObservableProperty]
    private bool _showsPrint;

    [ObservableProperty]
    private bool _canPrint;

    [ObservableProperty]
    private bool _canStopPreparing;

    [ObservableProperty]
    private bool _canDismiss;

    [ObservableProperty]
    private bool _isAsking;

    [ObservableProperty]
    private string _questionText = string.Empty;

    [ObservableProperty]
    private string _questionDetail = string.Empty;

    [ObservableProperty]
    private string _confirmText = string.Empty;

    private (string Program, string Argument, bool ExternalSpool) Configured =>
        (_settings.Current.TrimmedPrintProgram, _settings.Current.TrimmedStartArgument, _settings.Current.PrintsFromExternalSpool);

    private string ProgramName => Path.GetFileName(Configured.Program);

    /// <summary>Takes over what is known about the printer and brings everything shown up to date.</summary>
    public void Observe(PrinterSnapshot snapshot)
    {
        _snapshot = snapshot;

        // Another program was entered: what the former one said does not count for it.
        if (Phase == PrintPhase.Prepared && _preparedWith != Configured)
        {
            Phase = PrintPhase.Chosen;
            _lines.Clear();
        }

        if (NeedsClock)
        {
            Watch(snapshot);
        }
        else if (Phase is PrintPhase.Confirmed or PrintPhase.Failed or PrintPhase.Unconfirmed && !_isStartRunning && !IsAvailableNow())
        {
            // Without the card there would be no way to put the outcome away.
            Reset(keepFile: true);
        }
        else if (Phase is PrintPhase.Failed or PrintPhase.Unconfirmed && snapshot.Activity.HasJob())
        {
            _note = "The printer shows a job now. Check it.";
        }

        // A question whose ground is gone, or whose warnings changed, is taken back.
        if (IsAsking && (!IsReady() || snapshot.Connection != _askedConnection || Detail() != QuestionDetail))
        {
            IsAsking = false;
        }

        Show();
    }

    /// <summary>What the status bar and the cards say while a start is under way or did not work.</summary>
    public PrinterSummary Apply(PrinterSummary summary, LinkPhase? link)
    {
        if (summary.Status is not { } status)
        {
            return summary;
        }

        var hasJob = _snapshot.Activity.HasJob();
        switch (Phase)
        {
            case PrintPhase.Starting when link == LinkPhase.Connected:
                return summary with { Status = status with { Summary = "starting" } };
            case PrintPhase.Accepted when _snapshot.Activity is PrinterActivity.Preparing or PrinterActivity.Printing:
                return summary with { Status = status with { Summary = "preparing" } };
            case PrintPhase.Failed:
                return Add(summary, WidgetSeverity.Error, "Print did not start", "start failed");
            case PrintPhase.Unconfirmed:
                return Add(summary, WidgetSeverity.Warning, "Print start not confirmed", "unconfirmed");
            default:
                return summary;
        }

        PrinterSummary Add(PrinterSummary to, WidgetSeverity severity, string title, string text)
        {
            var entry = hasJob ? status : status with { Summary = text };
            var worst = (WidgetSeverity)Math.Max((int)severity, (int)entry.Severity);
            return new PrinterSummary(
                entry with { Severity = worst },
                [new PrinterProblem(severity, title, $"{_file?.Name}: {_outcome}"), .. to.Problems]);
        }
    }

    /// <summary>Shows what the file says. Nothing is run and nothing is sent.</summary>
    public async Task ChooseAsync(string path)
    {
        if (!IsFree())
        {
            return;
        }

        var choice = ++_choice;
        Reset();
        _chosenPath = path;
        _isReading = true;
        _changed();

        SlicedFile? file = null;
        var problem = string.Empty;
        try
        {
            file = await Task.Run(() => SlicedFile.Read(path));
        }
        catch (SlicedFileException exception)
        {
            problem = exception.Message;
        }

        if (choice != _choice)
        {
            return;
        }

        _isReading = false;
        _file = file;
        _outcome = problem;
        Phase = file is null ? PrintPhase.NoFile : PrintPhase.Chosen;
        _changed();
    }

    /// <summary>Gives up what can be given up when the widget stops; a start that was agreed to runs on.</summary>
    public void Stop()
    {
        _stopPreparing?.Invoke();
        IsAsking = false;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PrepareAsync()
    {
        if (!IsFree() || _file is not { } chosen || !IsAvailable)
        {
            return;
        }

        var choice = ++_choice;
        var with = Configured;
        Reset(keepFile: true);
        Phase = PrintPhase.Preparing;
        using var cancel = new CancellationTokenSource(PrepareTimeout, _time);
        var wasStopped = false;
        _stopPreparing = () =>
        {
            wasStopped = true;
            cancel.Cancel();
        };
        _current = cancel;
        _changed();

        string problem;
        try
        {
            // Read anew: what is agreed to later is the file as the program sees it now.
            var file = await Task.Run(() => SlicedFile.Read(chosen.FullPath));
            if (choice != _choice)
            {
                return;
            }

            _file = file;
            problem = PrintProgramPath.Problem(with.Program) ?? string.Empty;
            if (problem.Length == 0)
            {
                _log.Add($"→ print program {Path.GetFileName(with.Program)}: prepare {file.Name} (nothing is started)");
                var exit = await RunProgramAsync(with.Program, [file.FullPath], cancel);
                problem = exit == 0 ? string.Empty : $"Preparing failed: the program ended with exit code {exit}.";
            }
        }
        catch (OperationCanceledException)
        {
            problem = wasStopped ? "Preparing was stopped." : "Preparing took too long and was given up.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            problem = exception.Message;
        }
        finally
        {
            _stopPreparing = null;
        }

        if (choice != _choice)
        {
            return;
        }

        _outcome = problem;
        _preparedWith = with;
        Phase = problem.Length == 0 ? PrintPhase.Prepared : PrintPhase.Chosen;
        _changed();
    }

    [RelayCommand]
    private void StopPreparing() => _stopPreparing?.Invoke();

    [RelayCommand]
    private void Ask()
    {
        if (!IsReady())
        {
            _changed();
            return;
        }

        _asking();
        IsAsking = true;
        _askedConnection = _snapshot.Connection;
        QuestionText = $"Start printing {_file!.Name}?";
        QuestionDetail = Detail();
        ConfirmText = "Start print";
        _changed();
    }

    [RelayCommand]
    private void Cancel()
    {
        IsAsking = false;
        _changed();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ConfirmAsync()
    {
        var asked = QuestionDetail;
        var wasAsking = IsAsking;
        IsAsking = false;
        if (!wasAsking || !IsStillReady(asked))
        {
            _changed();
            return;
        }

        var file = _file!;
        var choice = _choice;
        _isChecking = true;
        _changed();
        var hash = await Task.Run(() => SlicedFile.Hash(file.FullPath));
        _isChecking = false;
        if (choice != _choice)
        {
            return;
        }

        if (hash != file.Sha256)
        {
            Phase = PrintPhase.Chosen;
            _outcome = "Nothing was started: the file changed since it was prepared. Prepare it again.";
        }
        else if (!IsStillReady(asked))
        {
            _outcome = "Nothing was started: the printer or the settings changed meanwhile.";
        }
        else
        {
            Start(file);
        }

        _changed();
    }

    [RelayCommand]
    private void Dismiss()
    {
        if (!IsFree() || Phase is not (PrintPhase.Confirmed or PrintPhase.Failed or PrintPhase.Unconfirmed))
        {
            return;
        }

        Reset(keepFile: true);
        _changed();
    }

    private bool IsFree() => !NeedsClock && !_isStartRunning && !_isChecking && Phase != PrintPhase.Preparing;

    // Never while the printer is busy or its state unknown.
    private bool IsPrinterReady() =>
        _snapshot.Connection != 0
        && _snapshot.Activity is PrinterActivity.Idle or PrinterActivity.Finished or PrinterActivity.Failed;

    private bool IsReady() =>
        Phase == PrintPhase.Prepared && !_isChecking && !_isStartRunning && IsAvailableNow()
        && _preparedWith == Configured && IsPrinterReady() && Spool().Block is null;

    private bool IsStillReady(string asked) => IsReady() && _snapshot.Connection == _askedConnection && Detail() == asked;

    private bool IsAvailableNow() => _settings.Current is { IsComplete: true, CanStartPrints: true };

    private SpoolCheck Spool() => SpoolCheck.For(_snapshot.Report, _file?.Materials ?? [], Configured.ExternalSpool);

    private string Detail()
    {
        if (_file is not { } file)
        {
            return string.Empty;
        }

        var lines = new List<string>
        {
            file.Facts,
            "The file is uploaded and printed at once. The build plate has to be clear.",
        };
        if (_snapshot.Activity == PrinterActivity.Failed)
        {
            lines.Add("• The last print is reported as failed.");
        }

        if (_snapshot.Report.ErrorCodes is { Count: > 0 } errors)
        {
            lines.Add($"• The printer reports: {string.Join(", ", errors)}.");
        }

        if (file.Plates > 1)
        {
            lines.Add($"• The file holds {file.Plates} sliced plates. Which one is printed is up to the program, usually the first.");
        }

        lines.AddRange(Spool().Warnings.Select(warning => $"• {warning}"));
        return string.Join('\n', lines);
    }

    private void Start(SlicedFile file)
    {
        var (program, argument, _) = _preparedWith;
        Phase = PrintPhase.Starting;
        _outcome = _note = _programNote = string.Empty;
        _lines.Clear();
        _serialAtStart = _snapshot.Serial;
        _activityBefore = _snapshot.Activity;
        _layerBefore = _snapshot.Report.Layer;
        _startedAt = _time.GetUtcNow();
        _endedWellAt = null;
        _wasJobSeen = _wasLayerZeroSeen = false;
        _isStartRunning = true;
        // A program that hangs is ended even if nothing is watched any more; the watch gives up first.
        _starting = new CancellationTokenSource(GiveUpAfter + TimeSpan.FromMinutes(1), _time);
        _current = _starting;
        _log.Add($"→ print program {Path.GetFileName(program)}: start {file.Name}");
        _ = WatchProgramAsync(program, [file.FullPath, argument], _starting);
    }

    private async Task<int> RunProgramAsync(string program, IReadOnlyList<string> arguments, CancellationTokenSource run)
    {
        var path = PrintProgramPath.Expand(program);
        void Hand(string line) => Dispatcher.UIThread.Post(() => AddLine(line, run));

        // Starting a process takes a moment and must not hold up the page.
        var exit = await Task.Run(() => _program.RunAsync(path, arguments, Hand, run.Token));

        // The lines posted before the program ended are taken over first.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        return exit;
    }

    private async Task WatchProgramAsync(string program, IReadOnlyList<string> arguments, CancellationTokenSource run)
    {
        int? exit = null;
        var problem = string.Empty;
        try
        {
            exit = await RunProgramAsync(program, arguments, run);
        }
        catch (OperationCanceledException)
        {
            // Given up after a long time; that is said already.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            problem = exception.Message;
        }

        _isStartRunning = false;
        if (exit is { } code)
        {
            _log.Add($"← print program ended with exit code {code}");
        }

        if (problem.Length > 0)
        {
            Fail(problem);
        }
        else if (exit == 0)
        {
            _endedWellAt = _time.GetUtcNow();
            if (NeedsClock)
            {
                _askForStatus();
            }
        }
        else if (exit is { } failure)
        {
            if (NeedsClock && !_wasJobSeen)
            {
                Fail($"The program ended with exit code {failure}. The printer has not shown a job.");
                _askForStatus();
            }
            else if (Phase is PrintPhase.Accepted or PrintPhase.Confirmed)
            {
                _programNote = $"The program reported a failure (exit code {failure}), but the printer shows the job. Check the printer.";
            }
        }

        _changed();
    }

    private void Watch(PrinterSnapshot snapshot)
    {
        if (snapshot.Serial != _serialAtStart)
        {
            Unconfirmed("The settings now name another printer, so this start cannot be watched.");
            return;
        }

        var report = snapshot.Report;
        var errors = report.ErrorCodes.Count > 0 ? $" It reports: {string.Join(", ", report.ErrorCodes)}." : string.Empty;
        switch (snapshot.Activity)
        {
            case var activity when activity.HasJob():
                _wasJobSeen = true;
                Phase = PrintPhase.Accepted;
                _wasLayerZeroSeen |= report.Layer == 0;

                // "Running" begins with heating and loading, which can still fail. A layer of this job, and
                // not the one left over from the job before, is what shows that it prints.
                if (activity == PrinterActivity.Printing
                    && report.Layer is >= 1 and { } layer && (_wasLayerZeroSeen || layer != _layerBefore)
                    && report.Stage is null or 0 or -1 or 255)
                {
                    Confirm($"The printer prints: layer {layer} is under way.");
                }
                else
                {
                    var job = report.JobName is { } name && !IsNameOfFile(name) ? $" It calls the job “{name}”." : string.Empty;
                    _note = activity == PrinterActivity.Paused
                        ? $"The printer paused before the first layer. Check it.{errors}"
                        : $"The printer has the job and gets ready.{job}{errors}";
                }

                break;
            case PrinterActivity.Finished when _wasJobSeen:
                Confirm("The print is finished.");
                break;
            case PrinterActivity.Failed when _wasJobSeen || _activityBefore != PrinterActivity.Failed:
                Fail($"The printer reports the print as failed.{errors}");
                break;
            case PrinterActivity.Idle when _wasJobSeen:
                Fail($"The job ended before its first layer.{errors}");
                break;
        }

        if (!NeedsClock)
        {
            return;
        }

        var now = _time.GetUtcNow();
        if (!_wasJobSeen && _endedWellAt is { } ended && now - ended >= JobAfterProgram)
        {
            if (snapshot.Activity == PrinterActivity.Unknown)
            {
                Unconfirmed("The program ended well, but the printer cannot be seen. Check it.");
            }
            else
            {
                Fail("The program ended well, but the printer shows no job. Is the start argument right, and does the program print on this printer?");
            }
        }
        else if (now - _startedAt >= GiveUpAfter)
        {
            var wasRunning = _isStartRunning;
            _starting?.Cancel();
            Unconfirmed($"No layer was seen within {(int)GiveUpAfter.TotalMinutes} minutes. Check the printer."
                + (wasRunning ? " The program was ended; what it started elsewhere may still run." : string.Empty));
        }
    }

    // Printers and programs add or drop the endings of the file name.
    private bool IsNameOfFile(string job)
    {
        static string Stem(string name)
        {
            name = Path.GetFileName(name);
            foreach (var ending in new[] { ".3mf", ".gcode" })
            {
                if (name.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
                {
                    name = name[..^ending.Length];
                }
            }

            return name;
        }

        return _file is { } file && Stem(job).Equals(Stem(file.Name), StringComparison.OrdinalIgnoreCase);
    }

    private void Confirm(string outcome)
    {
        Phase = PrintPhase.Confirmed;
        _outcome = outcome;
        _note = string.Empty;
        _log.Add($"print start confirmed: {outcome}");
    }

    private void Fail(string outcome)
    {
        Phase = PrintPhase.Failed;
        _outcome = outcome;
        _note = string.Empty;
        _log.Add($"print did not start: {outcome}");
    }

    private void Unconfirmed(string outcome)
    {
        Phase = PrintPhase.Unconfirmed;
        _outcome = outcome;
        _note = string.Empty;
        _log.Add($"print start not confirmed: {outcome}");
    }

    private void AddLine(string line, CancellationTokenSource run)
    {
        if (run != _current)
        {
            return;
        }

        line = AnsiSequence().Replace(line, string.Empty);
        if (_log.Secret is { Length: > 0 } secret)
        {
            line = line.Replace(secret, "••••", StringComparison.Ordinal);
        }

        line = new string([.. line.Select(character => char.IsControl(character) ? ' ' : character)]).TrimEnd();
        if (line.Length == 0)
        {
            return;
        }

        if (line.Length > MaxOutputLineLength)
        {
            line = line[..MaxOutputLineLength] + "…";
        }

        _lines.Add(line);
        if (_lines.Count > MaxOutputLines)
        {
            _lines.RemoveAt(0);
        }

        _log.Add($"· {line}");
        Output = string.Join('\n', _lines);
    }

    private void Reset(bool keepFile = false)
    {
        if (!keepFile)
        {
            _file = null;
            _chosenPath = null;
        }

        Phase = _file is null ? PrintPhase.NoFile : PrintPhase.Chosen;
        _current = null;
        _isReading = false;
        IsAsking = false;
        _outcome = _note = _programNote = string.Empty;
        _lines.Clear();
    }

    private void Show()
    {
        IsAvailable = IsAvailableNow();
        FilePath = _file?.FullPath ?? _chosenPath;
        FileName = FilePath is { } path ? Path.GetFileName(path) : "No file chosen";
        Facts = _file?.Facts ?? string.Empty;
        Output = string.Join('\n', _lines);

        StatusText = Phase switch
        {
            _ when _isReading => "Reading the file …",
            _ when _isChecking => "Checking the file once more …",
            PrintPhase.Preparing => $"Preparing with {ProgramName}; nothing is started. This may take a few minutes …",
            PrintPhase.Prepared when _outcome.Length == 0 => "Prepared. Nothing is started yet.",
            PrintPhase.Chosen when _outcome.Length == 0 => $"Prepare runs {ProgramName} without starting anything.",
            PrintPhase.Starting => $"Uploading and starting with {ProgramName} …",
            PrintPhase.Accepted => "Waiting for the first layer …",
            _ => _outcome,
        };
        IsProblem = Phase is PrintPhase.Failed or PrintPhase.Unconfirmed
            || (Phase is PrintPhase.NoFile or PrintPhase.Chosen or PrintPhase.Prepared && _outcome.Length > 0);
        NoteText = string.Join('\n', new[] { _programNote, _note }.Where(note => note.Length > 0));

        var offers = Phase is PrintPhase.Chosen or PrintPhase.Prepared;
        BlockText = !offers ? string.Empty
            : _snapshot.Activity == PrinterActivity.Unknown ? "The state of the printer is not known, so no start is offered."
            : _snapshot.Activity.HasJob() ? "The printer is busy."
            : Spool().Block ?? string.Empty;

        CanChoose = IsFree();
        CanPrepare = offers && IsFree();
        ShowsPrint = Phase == PrintPhase.Prepared;
        CanPrint = IsReady() && !IsAsking;
        CanStopPreparing = Phase == PrintPhase.Preparing;
        CanDismiss = IsFree() && Phase is PrintPhase.Confirmed or PrintPhase.Failed or PrintPhase.Unconfirmed;
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]{0,16}[ -/]{0,4}[@-~]")]
    private static partial Regex AnsiSequence();
}
