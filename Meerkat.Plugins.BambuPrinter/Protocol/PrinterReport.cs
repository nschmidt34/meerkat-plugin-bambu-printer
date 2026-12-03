using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Meerkat.Plugins.BambuPrinter.Protocol;

public enum PrinterActivity
{
    /// <summary>The printer has not said what it does, or said something this widget does not know.</summary>
    Unknown,
    Idle,
    Preparing,
    Printing,
    Paused,
    Finished,
    Failed,
}

public static class PrinterActivityExtensions
{
    /// <summary>Whether there is a job on the printer that a command could disturb.</summary>
    public static bool HasJob(this PrinterActivity activity) =>
        activity is PrinterActivity.Preparing or PrinterActivity.Printing or PrinterActivity.Paused;
}

/// <summary>An entry of the health management system of the printer.</summary>
public sealed record HmsCode(uint Attribute, uint Code)
{
    public string Text => string.Create(
        CultureInfo.InvariantCulture,
        $"HMS_{Attribute >> 16:X4}-{Attribute & 0xFFFF:X4}-{Code >> 16:X4}-{Code & 0xFFFF:X4}");

    /// <summary>The firmware did not accept a command, as it does outside of Developer Mode.</summary>
    public bool IsDeveloperModeRefusal => Attribute == 0x05000500 && Code == 0x00010007;
}

/// <param name="Color">As the printer says it: eight hex digits, red, green, blue and opacity.</param>
/// <param name="Remaining">Percent left on the spool, if the printer can tell.</param>
public sealed record PrinterFilament(string Slot, string Material, string? Color, int? Remaining, bool IsActive);

/// <summary>
/// What is known about the printer. A P1S says everything once, when asked, and from then on only what
/// changed, so every report is merged into what is already known.
/// </summary>
public sealed class PrinterReport
{
    private const int ShownValueLength = 60;

    // Change all the time and tell nobody anything.
    private static readonly HashSet<string> Unlogged = ["sequence_id", "command", "msg", "wifi_signal"];

    private readonly JsonObject _print = [];

    public bool IsEmpty => _print.Count == 0;

    public PrinterActivity Activity => Text("gcode_state")?.ToUpperInvariant() switch
    {
        "IDLE" => PrinterActivity.Idle,
        "PREPARE" or "SLICING" => PrinterActivity.Preparing,
        "RUNNING" => PrinterActivity.Printing,
        "PAUSE" => PrinterActivity.Paused,
        "FINISH" => PrinterActivity.Finished,
        "FAILED" => PrinterActivity.Failed,
        _ => PrinterActivity.Unknown,
    };

    public string? JobName => NotEmpty(Text("subtask_name")) ?? NotEmpty(Text("gcode_file"));

    public int? Percent => Integer("mc_percent") is { } percent ? Math.Clamp(percent, 0, 100) : null;

    public int? RemainingMinutes => Integer("mc_remaining_time") is { } minutes and >= 0 ? minutes : null;

    public int? Layer => Integer("layer_num");

    public int? TotalLayers => Integer("total_layer_num");

    public double? Nozzle => Number(_print["nozzle_temper"]);

    public double? NozzleTarget => Number(_print["nozzle_target_temper"]);

    public double? Bed => Number(_print["bed_temper"]);

    public double? BedTarget => Number(_print["bed_target_temper"]);

    public double? Chamber => Number(_print["chamber_temper"]);

    public double? ChamberTarget => Number(_print["chamber_target_temper"]);

    public int? SpeedLevel => Integer("spd_lvl");

    /// <summary>What a printer that is working is busy with; 0 while it prints.</summary>
    public int? Stage => Integer("stg_cur");

    /// <summary>How many AMS units there are; null while the printer has not said.</summary>
    public int? AmsUnits => (_print["ams"] as JsonObject)?["ams"] is JsonArray units ? units.Count : null;

    /// <summary>Where the print head is fed from, as the printer numbers it; null while it has not said.</summary>
    public int? ActiveTray => Number((_print["ams"] as JsonObject)?["tray_now"]) is { } tray and >= 0 and <= 255 ? (int)tray : null;

    /// <summary>What the external spool holds; null while the printer has not been told.</summary>
    public string? ExternalMaterial => NotEmpty(Text((_print["vt_tray"] as JsonObject)?["tray_type"]));

    /// <summary>The material in every slot of every AMS that holds one.</summary>
    public IReadOnlyList<string> AmsMaterials =>
    [
        .. Objects((_print["ams"] as JsonObject)?["ams"])
            .SelectMany(unit => Objects(unit["tray"]))
            .Select(tray => NotEmpty(Text(tray["tray_type"])))
            .OfType<string>(),
    ];

    public int? PartFanPercent => FanPercent("cooling_fan_speed");

    public int? AuxiliaryFanPercent => FanPercent("big_fan1_speed");

    public int? ChamberFanPercent => FanPercent("big_fan2_speed");

    public long PrintError => Number(_print["print_error"]) is { } error and > 0 and <= uint.MaxValue ? (long)error : 0;

    public string PrintErrorText => string.Create(CultureInfo.InvariantCulture, $"{PrintError >> 16:X4}-{PrintError & 0xFFFF:X4}");

    /// <summary>"on", "off" or "flashing"; null while the printer has not said.</summary>
    public string? ChamberLight => Objects(_print["lights_report"])
        .Where(light => Text(light["node"]) == "chamber_light")
        .Select(light => Text(light["mode"]))
        .FirstOrDefault();

    public IReadOnlyList<HmsCode> Hms =>
    [
        .. Objects(_print["hms"])
            .Select(entry => (Attribute: Number(entry["attr"]), Code: Number(entry["code"])))
            .Where(entry => entry is { Attribute: >= 0 and <= uint.MaxValue, Code: >= 0 and <= uint.MaxValue })
            .Select(entry => new HmsCode((uint)entry.Attribute!.Value, (uint)entry.Code!.Value)),
    ];

    /// <summary>The errors that are the printer's, not those about a command it did not accept.</summary>
    public IReadOnlyList<string> ErrorCodes =>
    [
        .. PrintError == 0 ? Array.Empty<string>() : [$"print error {PrintErrorText}"],
        .. Hms.Where(code => !code.IsDeveloperModeRefusal).Select(code => code.Text),
    ];

    /// <summary>The loaded filament: the trays of every AMS and the external spool.</summary>
    public IReadOnlyList<PrinterFilament> Filaments
    {
        get
        {
            var ams = _print["ams"] as JsonObject;
            var active = Number(ams?["tray_now"]);
            var filaments = new List<PrinterFilament>();
            foreach (var unit in Objects(ams?["ams"]))
            {
                var unitNumber = (int)(Number(unit["id"]) ?? 0);
                foreach (var tray in Objects(unit["tray"]))
                {
                    var trayNumber = (int)(Number(tray["id"]) ?? 0);
                    filaments.Add(Filament(
                        string.Create(CultureInfo.InvariantCulture, $"AMS {unitNumber + 1} · {trayNumber + 1}"),
                        tray,
                        active == (unitNumber * 4) + trayNumber));
                }
            }

            if (_print["vt_tray"] is JsonObject external)
            {
                filaments.Add(Filament("External spool", external, active == 254));
            }

            return filaments;
        }
    }

    public void Clear() => _print.Clear();

    /// <summary>Takes over the "print" object of a status report.</summary>
    /// <returns>What changed, as "name=value", for the terminal.</returns>
    public IReadOnlyList<string> Merge(JsonObject delta)
    {
        var changes = new List<string>();
        foreach (var (key, value) in delta)
        {
            var before = Compared(key, _print[key]);
            Merge(_print, key, value);
            var after = Compared(key, _print[key]);
            if (before != after && !Unlogged.Contains(key))
            {
                changes.Add($"{key}={Shorten(after)}");
            }
        }

        return changes;
    }

    // Objects are merged field by field. So are lists whose entries have an id, such as the trays of an AMS;
    // every other list, an empty one included, is replaced as a whole.
    private static void Merge(JsonObject target, string key, JsonNode? value)
    {
        if (value is JsonObject delta && target[key] is JsonObject known)
        {
            foreach (var (name, child) in delta)
            {
                Merge(known, name, child);
            }
        }
        else if (value is JsonArray { Count: > 0 } list && target[key] is JsonArray knownList && HasIds(list) && HasIds(knownList))
        {
            foreach (var entry in list.Cast<JsonObject>())
            {
                var id = entry["id"]?.ToString();
                var index = knownList.Cast<JsonObject>().ToList().FindIndex(other => other["id"]?.ToString() == id);
                if (index < 0)
                {
                    knownList.Add(entry.DeepClone());
                }
                else if (key == "tray" && entry.Count == 1)
                {
                    // A slot that was emptied is reported with nothing but its number.
                    knownList[index] = entry.DeepClone();
                }
                else
                {
                    foreach (var (name, child) in entry)
                    {
                        Merge((JsonObject)knownList[index]!, name, child);
                    }
                }
            }
        }
        else
        {
            target[key] = value?.DeepClone();
        }
    }

    private static bool HasIds(JsonArray list) => list.All(entry => entry is JsonObject item && item.ContainsKey("id"));

    // Temperatures waver by fractions of a degree; only a change of a whole degree is worth a line.
    private static string Compared(string key, JsonNode? value) =>
        key.Contains("temper", StringComparison.Ordinal) && Number(value) is { } degrees
            ? Math.Round(degrees).ToString(CultureInfo.InvariantCulture)
            : value switch
            {
                null => "null",
                JsonValue single when single.TryGetValue(out string? text) => text,
                _ => value.ToJsonString(),
            };

    private static string Shorten(string value) =>
        value.Length > ShownValueLength ? value[..ShownValueLength] + "…" : value;

    private static PrinterFilament Filament(string slot, JsonObject tray, bool isActive)
    {
        var material = NotEmpty(Text(tray["tray_sub_brands"])) ?? NotEmpty(Text(tray["tray_type"]));
        var remaining = Number(tray["remain"]) is { } percent and >= 0 and <= 100 ? (int?)percent : null;
        return new PrinterFilament(slot, material ?? "empty", material is null ? null : NotEmpty(Text(tray["tray_color"])), material is null ? null : remaining, isActive);
    }

    private static IEnumerable<JsonObject> Objects(JsonNode? node) => node is JsonArray list ? list.OfType<JsonObject>() : [];

    private static string? NotEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    // The firmware writes some numbers as text.
    private static double? Number(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.GetValueKind() == JsonValueKind.Number)
        {
            return double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
                ? number
                : null;
        }

        return value.TryGetValue(out string? text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
            ? parsed
            : null;
    }

    private string? Text(string name) => Text(_print[name]);

    private int? Integer(string name) =>
        Number(_print[name]) is { } number and >= int.MinValue and <= int.MaxValue ? (int)number : null;

    // Fans are reported in steps from 0 to 15; the printer itself shows them in tens of a percent.
    private int? FanPercent(string name) =>
        Integer(name) is { } step ? (int)Math.Round(Math.Clamp(step, 0, 15) / 1.5, MidpointRounding.AwayFromZero) * 10 : null;
}
