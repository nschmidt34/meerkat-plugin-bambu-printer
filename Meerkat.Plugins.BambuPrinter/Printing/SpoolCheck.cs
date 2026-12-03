using System.Globalization;
using Meerkat.Plugins.BambuPrinter.Protocol;

namespace Meerkat.Plugins.BambuPrinter.Printing;

/// <summary>
/// Whether the filament of the printer allows a start. The print program is told nothing but the file, so it
/// cannot be told which spool to use: the settings say whether it prints from the AMS, as a start of a LAN
/// print usually does, or from the external spool. A printer that feeds from the other one fails only after
/// it has started.
/// </summary>
/// <param name="Block">Why no start is offered; null if it is.</param>
/// <param name="Warnings">What the user should know before agreeing.</param>
public sealed record SpoolCheck(string? Block, IReadOnlyList<string> Warnings)
{
    // What the printer says is in the print head: a slot of an AMS from 0, or one of these.
    private const int ExternalSpool = 254;
    private const int NothingLoaded = 255;

    private const string Unknown = "The printer has not said where its filament comes from, so no start is offered.";

    private const string Why = " The print program cannot be told which spool to use and prints from the AMS, which would fail. Start this print on the screen of the printer.";

    public static SpoolCheck For(PrinterReport report, IReadOnlyList<string> materials, bool fromExternalSpool = false)
    {
        if (fromExternalSpool)
        {
            return ForExternalSpool(report, materials);
        }

        if (report.ActiveTray == ExternalSpool)
        {
            return Blocked("The printer feeds from the external spool." + Why);
        }

        if (report.AmsUnits is not { } units)
        {
            return Blocked(Unknown);
        }

        if (units == 0)
        {
            return Blocked("The printer reports no AMS." + Why);
        }

        var loaded = report.AmsMaterials;
        if (loaded.Count == 0)
        {
            return Blocked("Every slot of the AMS is empty.");
        }

        if (report.ActiveTray is not { } tray)
        {
            return Blocked(Unknown);
        }

        var warnings = new List<string>();
        if (tray == NothingLoaded)
        {
            warnings.Add("Nothing is loaded into the print head. The print takes its filament from the AMS, not from the external spool.");
        }

        if (materials.Count == 0)
        {
            warnings.Add("The file does not say which material it was sliced for.");
        }

        var missing = materials.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(material => !loaded.Contains(material, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (missing.Count > 0)
        {
            warnings.Add($"The file was sliced for {string.Join(" and ", missing)}, which no slot of the AMS holds (loaded: {string.Join(", ", loaded.Distinct())}).");
        }

        warnings.Add(materials.Count > 1
            ? $"The file uses {materials.Count} filaments. Which slot serves which cannot be chosen here."
            : "Which slot of the AMS is used cannot be chosen here.");
        return new SpoolCheck(null, warnings);
    }

    private static SpoolCheck ForExternalSpool(PrinterReport report, IReadOnlyList<string> materials)
    {
        if (report.ActiveTray is not { } tray)
        {
            return Blocked(Unknown);
        }

        if (tray is not (ExternalSpool or NothingLoaded))
        {
            return Blocked("A slot of the AMS is loaded into the print head, and the print program prints from the external spool. Unload it first, or start this print on the screen of the printer.");
        }

        if (materials.Count > 1)
        {
            return Blocked(string.Create(CultureInfo.InvariantCulture, $"The file uses {materials.Count} filaments; the external spool holds one."));
        }

        var warnings = new List<string>();
        if (tray == NothingLoaded)
        {
            warnings.Add("Nothing is loaded into the print head. Load the filament of the external spool first.");
        }

        if (materials.Count == 0)
        {
            warnings.Add("The file does not say which material it was sliced for.");
        }

        if (report.ExternalMaterial is not { } loaded)
        {
            warnings.Add("The printer does not say what is on the external spool. Check that it is what the file was sliced for.");
        }
        else if (materials.Count == 1 && !string.Equals(materials[0], loaded, StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"The file was sliced for {materials[0]}, the external spool is set to {loaded}.");
        }

        return new SpoolCheck(null, warnings);
    }

    private static SpoolCheck Blocked(string reason) => new(reason, []);
}
