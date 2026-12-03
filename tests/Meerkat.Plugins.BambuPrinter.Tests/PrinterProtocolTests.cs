using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Meerkat.Abstractions;
using Meerkat.Plugins.BambuPrinter.Connection;
using Meerkat.Plugins.BambuPrinter.Protocol;

namespace Meerkat.Plugins.BambuPrinter.Tests;

public partial class PrinterReportTests
{
    private static PrinterReport Full(string state = "RUNNING", string extra = "")
    {
        var report = new PrinterReport();
        report.Merge(Sample.Print(Sample.Status(state, extra)));
        return report;
    }

    [Fact]
    public void AFullStatusIsRead()
    {
        var report = Full();

        Assert.Equal(PrinterActivity.Printing, report.Activity);
        Assert.Equal("bracket_v3", report.JobName);
        Assert.Equal((42, 72, 87, 210), (report.Percent, report.RemainingMinutes, report.Layer, report.TotalLayers));
        Assert.Equal((220d, 70d, 35d), (report.NozzleTarget, report.BedTarget, report.Chamber));
        Assert.Equal((100, 50, 0), (report.PartFanPercent, report.AuxiliaryFanPercent, report.ChamberFanPercent));
        Assert.Equal("on", report.ChamberLight);
        Assert.Equal(["PETG", "PLA Matte", "empty"], report.Filaments.Select(filament => filament.Material));
        Assert.Equal("AMS 1 · 2", Assert.Single(report.Filaments, filament => filament.IsActive).Slot);
        Assert.Empty(report.ErrorCodes);
    }

    [Fact]
    public void PartialReports_ChangeOnlyWhatTheyName()
    {
        var report = Full();

        var changes = report.Merge(Sample.Print(Sample.Delta("\"mc_percent\":43,\"layer_num\":88")));

        Assert.Equal(["mc_percent=43", "layer_num=88"], changes);
        Assert.Equal((43, 88, 210), (report.Percent, report.Layer, report.TotalLayers));
        Assert.Equal(PrinterActivity.Printing, report.Activity);
        Assert.Equal("bracket_v3", report.JobName);
    }

    [Fact]
    public void TraysAreMergedByTheirNumber_AndASlotReportedBareIsEmpty()
    {
        var report = Full();

        report.Merge(Sample.Print(Sample.Delta("\"ams\":{\"ams\":[{\"id\":\"0\",\"tray\":[{\"id\":\"1\",\"remain\":79}]}]}")));
        Assert.Equal(["PETG", "PLA Matte", "empty"], report.Filaments.Select(filament => filament.Material));
        Assert.Equal(64, report.Filaments[0].Remaining);

        // Two fields: only what changed.
        report.Merge(Sample.Print(Sample.Delta("\"ams\":{\"ams\":[{\"id\":\"0\",\"tray\":[{\"id\":\"1\",\"remain\":78,\"tray_type\":\"PLA\"}]}]}")));
        Assert.Equal(("PLA Matte", 78), (report.Filaments[1].Material, report.Filaments[1].Remaining));

        report.Merge(Sample.Print(Sample.Delta("\"ams\":{\"ams\":[{\"id\":\"0\",\"tray\":[{\"id\":\"0\"}]}]}")));
        Assert.Equal(["empty", "PLA Matte", "empty"], report.Filaments.Select(filament => filament.Material));
    }

    [Fact]
    public void ListsWithoutNumbersAreReplaced()
    {
        var report = Full(extra: "\"vt_tray\":{\"id\":\"254\",\"tray_type\":\"ABS\"}");

        report.Merge(Sample.Print(Sample.Delta("\"hms\":[{\"attr\":50331904,\"code\":65543}]")));
        Assert.Equal(["HMS_0300-0100-0001-0007"], report.ErrorCodes);

        report.Merge(Sample.Print(Sample.Delta("\"hms\":[]")));
        Assert.Empty(report.Hms);
        Assert.Equal("External spool", report.Filaments[^1].Slot);

        // An empty list of numbered entries says that none are left.
        report.Merge(Sample.Print(Sample.Delta("\"ams\":{\"ams\":[]}")));
        Assert.Equal("External spool", Assert.Single(report.Filaments).Slot);
    }

    [Fact]
    public void TemperaturesThatOnlyWaverAreNoChange()
    {
        var report = Full();

        Assert.Empty(report.Merge(Sample.Print(Sample.Delta("\"nozzle_temper\":220.2,\"wifi_signal\":\"-40dBm\""))));
        Assert.Equal(["nozzle_temper=221"], report.Merge(Sample.Print(Sample.Delta("\"nozzle_temper\":220.8"))));
    }

    [Fact]
    public void NonsenseIsNotKnownRatherThanAnError()
    {
        var report = new PrinterReport();

        report.Merge((JsonObject)JsonNode.Parse(
            "{\"gcode_state\":7,\"mc_percent\":\"many\",\"nozzle_temper\":{},\"ams\":[1],\"hms\":[{\"attr\":-1,\"code\":2},5],\"lights_report\":{}}")!);

        Assert.Equal(PrinterActivity.Unknown, report.Activity);
        Assert.Null(report.Percent);
        Assert.Null(report.Nozzle);
        Assert.Null(report.ChamberLight);
        Assert.Empty(report.Hms);
        Assert.Empty(report.Filaments);
    }

    [Theory]
    [InlineData("IDLE", PrinterActivity.Idle, "idle", WidgetSeverity.Ok)]
    [InlineData("PREPARE", PrinterActivity.Preparing, "preparing", WidgetSeverity.Ok)]
    [InlineData("RUNNING", PrinterActivity.Printing, "42%", WidgetSeverity.Ok)]
    [InlineData("PAUSE", PrinterActivity.Paused, "paused", WidgetSeverity.Warning)]
    [InlineData("FINISH", PrinterActivity.Finished, "done", WidgetSeverity.Ok)]
    [InlineData("FAILED", PrinterActivity.Failed, "failed", WidgetSeverity.Error)]
    [InlineData("SOMETHING", PrinterActivity.Unknown, "…", WidgetSeverity.Ok)]
    public void TheStateBecomesTheEntryOfTheStatusBar(string state, PrinterActivity activity, string summary, WidgetSeverity severity)
    {
        var report = Full(state);

        var mapped = PrinterStatusMapper.Map(new LinkState(LinkPhase.Connected, 1), report);

        Assert.Equal(activity, report.Activity);
        Assert.Equal(new WidgetStatus("3D-Printer", summary, severity), mapped.Status);
        Assert.Equal(severity == WidgetSeverity.Ok, mapped.Problems.Count == 0);
    }

    [Theory]
    [InlineData("IDLE", "\"print_error\":50348044", "error")]
    [InlineData("RUNNING", "\"hms\":[{\"attr\":50331904,\"code\":65543}]", "42%")]
    [InlineData("PAUSE", "\"print_error\":50348044", "paused")]
    public void APrinterErrorIsAnError(string state, string extra, string summary)
    {
        var report = Full(state);
        report.Merge(Sample.Print(Sample.Delta(extra)));

        var mapped = PrinterStatusMapper.Map(new LinkState(LinkPhase.Connected, 1), report);

        Assert.Equal((summary, WidgetSeverity.Error), (mapped.Status!.Summary, mapped.Status.Severity));
        Assert.Contains(mapped.Problems, problem => problem.Title == "Printer error" && problem.Severity == WidgetSeverity.Error);
    }

    [Fact]
    public void ARefusedCommandIsAHintAndNoPrinterError()
    {
        var report = Full("IDLE");
        report.Merge(Sample.Print(Sample.Delta("\"hms\":[{\"attr\":83887360,\"code\":65543}]")));

        var code = Assert.Single(report.Hms);

        Assert.Equal("HMS_0500-0500-0001-0007", code.Text);
        Assert.True(code.IsDeveloperModeRefusal);
        Assert.Equal(WidgetSeverity.Ok, PrinterStatusMapper.Map(new LinkState(LinkPhase.Connected, 1), report).Status!.Severity);
    }

    [Theory]
    [InlineData(LinkPhase.Connecting, "…", WidgetSeverity.Ok, 0)]
    [InlineData(LinkPhase.Reconnecting, "off", WidgetSeverity.Ok, 0)]
    [InlineData(LinkPhase.AccessDenied, "refused", WidgetSeverity.Error, 1)]
    [InlineData(LinkPhase.CertificateChanged, "certificate", WidgetSeverity.Error, 1)]
    [InlineData(LinkPhase.NoAccessCode, "setup", WidgetSeverity.Warning, 1)]
    public void TheConnectionBecomesTheEntryOfTheStatusBar(LinkPhase phase, string summary, WidgetSeverity severity, int problems)
    {
        // What was known before says nothing about a printer that is not connected.
        var mapped = PrinterStatusMapper.Map(new LinkState(phase), Full("FAILED"));

        Assert.Equal(new WidgetStatus("3D-Printer", summary, severity), mapped.Status);
        Assert.Equal(problems, mapped.Problems.Count);
    }

    [Fact]
    public void WithoutAPrinterThereIsNoEntry() => Assert.Null(PrinterStatusMapper.Map(null, new PrinterReport()).Status);
}

public partial class PrinterCommandTests
{
    private static IEnumerable<PrinterCommand> Every() =>
    [
        PrinterCommand.Refresh, PrinterCommand.LightOn, PrinterCommand.LightOff, PrinterCommand.Pause, PrinterCommand.Resume,
        PrinterCommand.Stop, PrinterCommand.HeatersOff, PrinterCommand.Home,
        .. Enumerable.Range(1, 4).Select(PrinterCommand.Speed),
        .. Enum.GetValues<PrinterFan>().SelectMany(fan => PrinterCommand.FanPercentages.Select(percent => PrinterCommand.Fan(fan, percent))),
        .. PrinterCommand.Presets.Select(PrinterCommand.Preheat),
    ];

    private static JsonObject Body(PrinterCommand command, string section) => (JsonObject)JsonNode.Parse(command.Payload(7))![section]!;

    [Fact]
    public void ThePayloadsAreWhatThePrinterExpects()
    {
        Assert.Equal("{\"pushing\":{\"sequence_id\":\"7\",\"command\":\"pushall\",\"version\":1,\"push_target\":1}}", PrinterCommand.Refresh.Payload(7));
        Assert.Equal("{\"print\":{\"sequence_id\":\"7\",\"command\":\"pause\",\"param\":\"\"}}", PrinterCommand.Pause.Payload(7));
        Assert.Equal("{\"print\":{\"sequence_id\":\"7\",\"command\":\"resume\",\"param\":\"\"}}", PrinterCommand.Resume.Payload(7));
        Assert.Equal("{\"print\":{\"sequence_id\":\"7\",\"command\":\"stop\",\"param\":\"\"}}", PrinterCommand.Stop.Payload(7));
        Assert.Equal("{\"print\":{\"sequence_id\":\"7\",\"command\":\"print_speed\",\"param\":\"2\"}}", PrinterCommand.Speed(2).Payload(7));

        var light = Body(PrinterCommand.LightOff, "system");
        Assert.Equal(("ledctrl", "chamber_light", "off"), ((string?)light["command"], (string?)light["led_node"], (string?)light["led_mode"]));
        Assert.Equal("on", (string?)Body(PrinterCommand.LightOn, "system")["led_mode"]);
    }

    [Theory]
    [InlineData(PrinterFan.Part, 100, "M106 P1 S255\n")]
    [InlineData(PrinterFan.Auxiliary, 50, "M106 P2 S128\n")]
    [InlineData(PrinterFan.Chamber, 0, "M106 P3 S0\n")]
    public void FansAreSetWithM106(PrinterFan fan, int percent, string gcode) =>
        Assert.Equal(gcode, (string?)Body(PrinterCommand.Fan(fan, percent), "print")["param"]);

    [Fact]
    public void HeatingAndHomingAreFixedLines()
    {
        Assert.Equal("M104 S225\nM140 S70\n", (string?)Body(PrinterCommand.Preheat(PrinterCommand.Presets[0]), "print")["param"]);
        Assert.Equal("M104 S0\nM140 S0\n", (string?)Body(PrinterCommand.HeatersOff, "print")["param"]);
        Assert.Equal("G28\n", (string?)Body(PrinterCommand.Home, "print")["param"]);
    }

    [Fact]
    public void ThereIsNoWayToStartAPrint_AndNoOtherGcode()
    {
        foreach (var command in Every())
        {
            var message = (JsonObject)JsonNode.Parse(command.Payload(1))!;
            var body = (JsonObject)Assert.Single(message).Value!;
            var name = (string)body["command"]!;
            Assert.Contains(name, new[] { "pushall", "ledctrl", "pause", "resume", "stop", "print_speed", "gcode_line" });
            if (name == "gcode_line")
            {
                Assert.All(((string)body["param"]!).TrimEnd('\n').Split('\n'), line => Assert.Matches(AllowedGcode(), line));
            }
        }

        Assert.All(PrinterCommand.Presets, preset =>
        {
            Assert.InRange(preset.Nozzle, 0, 280);
            Assert.InRange(preset.Bed, 0, 100);
        });
    }

    [Fact]
    public void ValuesOutsideTheFixedOnesAreRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PrinterCommand.Speed(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PrinterCommand.Speed(5));
        Assert.Throws<ArgumentOutOfRangeException>(() => PrinterCommand.Fan(PrinterFan.Part, 101));
        Assert.Throws<ArgumentOutOfRangeException>(() => PrinterCommand.Fan((PrinterFan)9, 50));
        Assert.Throws<ArgumentException>(() => PrinterCommand.Preheat(new PrinterPreset("Hot", 500, 200)));
    }

    [Fact]
    public void WhileTheStateIsUnknown_OnlyTheStatusCanBeAskedFor() =>
        Assert.Equal([PrinterCommand.Refresh], Every().Where(command => command.IsAllowed(PrinterActivity.Unknown)));

    [Theory]
    [InlineData(PrinterActivity.Idle, false, false, false, true)]
    [InlineData(PrinterActivity.Preparing, true, false, true, false)]
    [InlineData(PrinterActivity.Printing, true, false, true, false)]
    [InlineData(PrinterActivity.Paused, false, true, true, false)]
    [InlineData(PrinterActivity.Finished, false, false, false, true)]
    [InlineData(PrinterActivity.Failed, false, false, false, true)]
    public void WhatIsAllowedFollowsTheState(PrinterActivity activity, bool pause, bool resume, bool stop, bool heatAndHome)
    {
        Assert.Equal(pause, PrinterCommand.Pause.IsAllowed(activity));
        Assert.Equal(resume, PrinterCommand.Resume.IsAllowed(activity));
        Assert.Equal(stop, PrinterCommand.Stop.IsAllowed(activity));
        Assert.Equal(heatAndHome, PrinterCommand.Home.IsAllowed(activity));
        Assert.Equal(heatAndHome, PrinterCommand.HeatersOff.IsAllowed(activity));
        Assert.Equal(heatAndHome, PrinterCommand.Preheat(PrinterCommand.Presets[0]).IsAllowed(activity));
        Assert.True(PrinterCommand.LightOn.IsAllowed(activity));
        Assert.True(PrinterCommand.Speed(1).IsAllowed(activity));
    }

    [Theory]
    [InlineData(PrinterActivity.Preparing)]
    [InlineData(PrinterActivity.Printing)]
    [InlineData(PrinterActivity.Paused)]
    public void WhatDisturbsAJobIsAskedFirst(PrinterActivity activity)
    {
        Assert.NotNull(PrinterCommand.Pause.Ask(activity));
        Assert.Contains("cannot be resumed", PrinterCommand.Stop.Ask(activity)!.Detail);
        Assert.NotNull(PrinterCommand.Speed(4).Ask(activity));
        Assert.NotNull(PrinterCommand.Fan(PrinterFan.Part, 0).Ask(activity));
        Assert.Null(PrinterCommand.LightOff.Ask(activity));
        Assert.Null(PrinterCommand.Refresh.Ask(activity));
    }

    [Fact]
    public void HeatingAndHomingAreAskedFirst_WhatDisturbsNothingIsNot()
    {
        Assert.NotNull(PrinterCommand.Preheat(PrinterCommand.Presets[0]).Ask(PrinterActivity.Idle));
        Assert.Contains("bed must be clear", PrinterCommand.Home.Ask(PrinterActivity.Idle)!.Detail);
        Assert.Null(PrinterCommand.HeatersOff.Ask(PrinterActivity.Idle));
        Assert.Null(PrinterCommand.Speed(1).Ask(PrinterActivity.Idle));
        Assert.Null(PrinterCommand.Fan(PrinterFan.Chamber, 100).Ask(PrinterActivity.Idle));
    }

    [Theory]
    [InlineData("AABB", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("zz0000000000000000000000000000000000000000000000000000000000000000", false)]
    [InlineData("aa:bb:cc:dd:aa:bb:cc:dd:aa:bb:cc:dd:aa:bb:cc:dd:aa:bb:cc:dd:aa:bb:cc:dd:aa:bb:cc:dd:aa:bb:cc:dd", true)]
    public void OnlyAWholeFingerprintCounts(string? fingerprint, bool isValid) => Assert.Equal(isValid, CertificateFingerprint.IsValid(fingerprint));

    [GeneratedRegex("^(M104 S[0-9]{1,3}|M140 S[0-9]{1,3}|M106 P[123] S[0-9]{1,3}|G28)$")]
    private static partial Regex AllowedGcode();
}
