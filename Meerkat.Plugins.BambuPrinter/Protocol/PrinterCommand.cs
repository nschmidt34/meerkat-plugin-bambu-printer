using System.Globalization;
using System.Text.Json.Nodes;

namespace Meerkat.Plugins.BambuPrinter.Protocol;

public enum PrinterCommandKind
{
    Refresh,
    Light,
    Pause,
    Resume,
    Stop,
    Speed,
    Fan,
    Preheat,
    HeatersOff,
    Home,
}

/// <summary>The fans a command can set; the value is the number M106 knows them by.</summary>
public enum PrinterFan
{
    Part = 1,
    Auxiliary = 2,
    Chamber = 3,
}

/// <summary>Temperatures for a material, in degrees Celsius.</summary>
public sealed record PrinterPreset(string Material, int Nozzle, int Bed)
{
    public string Label => $"{Material} {Nozzle}/{Bed}";
}

/// <summary>What is asked before a command is sent.</summary>
public sealed record PrinterQuestion(string Question, string Detail, string ConfirmText);

/// <summary>
/// Everything the widget can ask of a printer. The set is closed: none of it starts a print (that is left
/// to the program of the user), and no text of the user or of the printer ever becomes part of a command.
/// </summary>
public sealed class PrinterCommand
{
    private PrinterCommand(PrinterCommandKind kind, string name, int value = 0, PrinterFan fan = default, PrinterPreset? preset = null)
    {
        Kind = kind;
        Name = name;
        Value = value;
        FanChoice = fan;
        Preset = preset;
    }

    public static IReadOnlyList<PrinterPreset> Presets { get; } =
    [
        new("PLA", 225, 70),
        new("PETG", 255, 70),
        new("ABS", 260, 90),
    ];

    public static IReadOnlyList<string> SpeedNames { get; } = ["Silent", "Standard", "Sport", "Ludicrous"];

    public static IReadOnlyList<int> FanPercentages { get; } = [0, 25, 50, 75, 100];

    public static PrinterCommand Refresh { get; } = new(PrinterCommandKind.Refresh, "refresh status");

    public static PrinterCommand LightOn { get; } = new(PrinterCommandKind.Light, "chamber light on", 1);

    public static PrinterCommand LightOff { get; } = new(PrinterCommandKind.Light, "chamber light off", 0);

    public static PrinterCommand Pause { get; } = new(PrinterCommandKind.Pause, "pause");

    public static PrinterCommand Resume { get; } = new(PrinterCommandKind.Resume, "resume");

    public static PrinterCommand Stop { get; } = new(PrinterCommandKind.Stop, "stop");

    public static PrinterCommand HeatersOff { get; } = new(PrinterCommandKind.HeatersOff, "heaters off");

    public static PrinterCommand Home { get; } = new(PrinterCommandKind.Home, "home axes");

    public PrinterCommandKind Kind { get; }

    /// <summary>What the command does, for the terminal and the questions.</summary>
    public string Name { get; }

    /// <summary>The speed level, the fan percentage, or 1 and 0 for the light.</summary>
    public int Value { get; }

    public PrinterFan FanChoice { get; }

    public PrinterPreset? Preset { get; }

    /// <summary>The part of the printer's answer that carries the result; null if there is no answer to wait for.</summary>
    public string? ReplySection => Kind switch
    {
        PrinterCommandKind.Refresh => null,
        PrinterCommandKind.Light => "system",
        _ => "print",
    };

    public static PrinterCommand Speed(int level)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(level, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(level, SpeedNames.Count);
        return new PrinterCommand(PrinterCommandKind.Speed, $"speed {level} ({SpeedNames[level - 1].ToLowerInvariant()})", level);
    }

    public static PrinterCommand Fan(PrinterFan fan, int percent)
    {
        if (!Enum.IsDefined(fan))
        {
            throw new ArgumentOutOfRangeException(nameof(fan));
        }

        if (!FanPercentages.Contains(percent))
        {
            throw new ArgumentOutOfRangeException(nameof(percent));
        }

        return new PrinterCommand(PrinterCommandKind.Fan, $"{FanName(fan).ToLowerInvariant()} fan {percent} %", percent, fan);
    }

    public static PrinterCommand Preheat(PrinterPreset preset)
    {
        if (!Presets.Contains(preset))
        {
            throw new ArgumentException("Only the fixed presets can be used.", nameof(preset));
        }

        return new PrinterCommand(PrinterCommandKind.Preheat, $"preheat {preset.Label}", preset: preset);
    }

    public static string FanName(PrinterFan fan) => fan switch
    {
        PrinterFan.Part => "Part cooling",
        PrinterFan.Auxiliary => "Auxiliary",
        _ => "Chamber",
    };

    /// <summary>
    /// Whether the command may be sent to a printer doing this. Nothing but asking for the status is
    /// allowed while that is not known.
    /// </summary>
    public bool IsAllowed(PrinterActivity activity) => Kind switch
    {
        PrinterCommandKind.Refresh => true,
        _ when activity == PrinterActivity.Unknown => false,
        PrinterCommandKind.Pause => activity is PrinterActivity.Printing or PrinterActivity.Preparing,
        PrinterCommandKind.Resume => activity == PrinterActivity.Paused,
        PrinterCommandKind.Stop => activity.HasJob(),
        PrinterCommandKind.Preheat or PrinterCommandKind.HeatersOff or PrinterCommandKind.Home => !activity.HasJob(),
        _ => true,
    };

    /// <summary>The question to put before the command is sent, or null if it is sent at once.</summary>
    public PrinterQuestion? Ask(PrinterActivity activity) => Kind switch
    {
        PrinterCommandKind.Pause => new("Pause the print?", "The printer stops moving until the print is resumed.", "Pause"),
        PrinterCommandKind.Resume => new("Resume the print?", "The printer starts moving again. Make sure nothing is in its way.", "Resume"),
        PrinterCommandKind.Stop => new("Stop the print?", "A stopped print cannot be resumed. What was printed so far is lost.", "Stop print"),
        PrinterCommandKind.Speed when activity.HasJob() =>
            new($"Change the speed to {SpeedNames[Value - 1].ToLowerInvariant()}?", "This changes the print that is running and can affect its quality.", "Change speed"),
        PrinterCommandKind.Fan when activity.HasJob() =>
            new($"Set the {FanName(FanChoice).ToLowerInvariant()} fan to {Value} %?", "This changes the cooling of the print that is running and can ruin it.", "Set fan"),
        PrinterCommandKind.Preheat =>
            new($"Heat to {Preset!.Label}?", $"Nozzle {Preset.Nozzle} °C, bed {Preset.Bed} °C. Both stay hot until they are switched off.", "Heat"),
        PrinterCommandKind.Home => new("Home the axes?", "The bed must be clear: print head and bed move to their end positions.", "Home"),
        _ => null,
    };

    /// <summary>The message for the request topic of the printer.</summary>
    public string Payload(long sequence)
    {
        var id = sequence.ToString(CultureInfo.InvariantCulture);
        var (section, body) = Kind switch
        {
            PrinterCommandKind.Refresh => ("pushing", new JsonObject
            {
                ["sequence_id"] = id,
                ["command"] = "pushall",
                ["version"] = 1,
                ["push_target"] = 1,
            }),
            PrinterCommandKind.Light => ("system", new JsonObject
            {
                ["sequence_id"] = id,
                ["command"] = "ledctrl",
                ["led_node"] = "chamber_light",
                ["led_mode"] = Value == 1 ? "on" : "off",
                ["led_on_time"] = 500,
                ["led_off_time"] = 500,
                ["loop_times"] = 0,
                ["interval_time"] = 0,
            }),
            PrinterCommandKind.Pause => ("print", Print(id, "pause", string.Empty)),
            PrinterCommandKind.Resume => ("print", Print(id, "resume", string.Empty)),
            PrinterCommandKind.Stop => ("print", Print(id, "stop", string.Empty)),
            PrinterCommandKind.Speed => ("print", Print(id, "print_speed", Value.ToString(CultureInfo.InvariantCulture))),
            _ => ("print", Print(id, "gcode_line", Gcode())),
        };

        return new JsonObject { [section] = body }.ToJsonString();
    }

    private static JsonObject Print(string id, string command, string parameter) =>
        new() { ["sequence_id"] = id, ["command"] = command, ["param"] = parameter };

    // Every line is made of fixed words and of numbers that were checked when the command was built.
    private string Gcode() => Kind switch
    {
        PrinterCommandKind.Fan => string.Create(CultureInfo.InvariantCulture, $"M106 P{(int)FanChoice} S{(int)Math.Round(Value * 255 / 100.0)}\n"),
        PrinterCommandKind.Preheat => string.Create(CultureInfo.InvariantCulture, $"M104 S{Preset!.Nozzle}\nM140 S{Preset.Bed}\n"),
        PrinterCommandKind.HeatersOff => "M104 S0\nM140 S0\n",
        PrinterCommandKind.Home => "G28\n",
        _ => throw new InvalidOperationException($"'{Name}' is no G-code."),
    };
}
