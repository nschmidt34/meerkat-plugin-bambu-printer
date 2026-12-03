using Meerkat.Abstractions;
using Meerkat.Plugins.BambuPrinter.Connection;

namespace Meerkat.Plugins.BambuPrinter.Protocol;

/// <summary>An alert without the time it was first seen, which only the caller knows.</summary>
public sealed record PrinterProblem(WidgetSeverity Severity, string Title, string Detail);

/// <param name="Status">The entry of the status bar; null while no printer is set up.</param>
public sealed record PrinterSummary(WidgetStatus? Status, IReadOnlyList<PrinterProblem> Problems)
{
    public static PrinterSummary None { get; } = new(null, []);
}

/// <summary>What the status bar and the cards say about the printer.</summary>
public static class PrinterStatusMapper
{
    public const string Label = "3D-Printer";

    /// <summary>The summary of a printer that cannot be reached; the status bar shows it grey.</summary>
    public const string Off = "off";

    public static PrinterSummary Map(LinkState? link, PrinterReport report) => link?.Phase switch
    {
        null => PrinterSummary.None,
        LinkPhase.Connecting => Only("…"),

        // A printer that is switched off is nothing to be told about.
        LinkPhase.Reconnecting => Only(Off),
        LinkPhase.NoAccessCode => Trouble(
            WidgetSeverity.Warning,
            "setup",
            "Printer access code missing",
            "No access code is stored for this printer. Enter it in the settings."),
        LinkPhase.AccessDenied => Trouble(
            WidgetSeverity.Error,
            "refused",
            "Printer refused the access code",
            "Check the access code on the screen of the printer and enter it again."),
        LinkPhase.CertificateChanged => Trouble(
            WidgetSeverity.Error,
            "certificate",
            "Printer certificate changed",
            "Nothing was sent. Check the address and confirm the new certificate in the settings."),
        _ => Connected(report),
    };

    private static PrinterSummary Connected(PrinterReport report)
    {
        var activity = report.Activity;
        var errors = report.ErrorCodes;
        var summary = activity switch
        {
            PrinterActivity.Idle => "idle",
            PrinterActivity.Preparing => "preparing",
            PrinterActivity.Printing => report.Percent is { } percent ? $"{percent}%" : "printing",
            PrinterActivity.Paused => "paused",
            PrinterActivity.Finished => "done",
            PrinterActivity.Failed => "failed",
            _ => "…",
        };

        // A print that is running or paused keeps its figure; a printer at rest says that there is something.
        if (errors.Count > 0 && activity is PrinterActivity.Idle or PrinterActivity.Finished)
        {
            summary = "error";
        }

        var severity = activity == PrinterActivity.Failed || errors.Count > 0 ? WidgetSeverity.Error
            : activity == PrinterActivity.Paused ? WidgetSeverity.Warning
            : WidgetSeverity.Ok;

        var job = report.JobName ?? "no job name";
        var problems = new List<PrinterProblem>();
        if (activity == PrinterActivity.Failed)
        {
            problems.Add(new(WidgetSeverity.Error, "Print failed", job));
        }

        if (errors.Count > 0)
        {
            problems.Add(new(WidgetSeverity.Error, "Printer error", string.Join(", ", errors)));
        }

        if (activity == PrinterActivity.Paused)
        {
            problems.Add(new(WidgetSeverity.Warning, "Print paused", job));
        }

        return new PrinterSummary(new WidgetStatus(Label, summary, severity), problems);
    }

    private static PrinterSummary Only(string summary) => new(new WidgetStatus(Label, summary, WidgetSeverity.Ok), []);

    private static PrinterSummary Trouble(WidgetSeverity severity, string summary, string title, string detail) =>
        new(new WidgetStatus(Label, summary, severity), [new(severity, title, detail)]);
}
