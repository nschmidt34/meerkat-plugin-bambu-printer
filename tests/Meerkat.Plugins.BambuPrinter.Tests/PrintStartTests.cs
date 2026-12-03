using System.Text.Json.Nodes;
using Avalonia.Controls;
using Meerkat.Abstractions;
using Meerkat.Plugins.BambuPrinter.Printing;
using Meerkat.Plugins.BambuPrinter.Protocol;
using Meerkat.Plugins.BambuPrinter.ViewModels;
using Meerkat.Plugins.BambuPrinter.Views;

namespace Meerkat.Plugins.BambuPrinter.Tests;

/// <summary>Starting a print, with a print program and a printer that are made up: nothing is run or reached.</summary>
public sealed class PrintStartTests : IDisposable
{
    private const string Argument = "--yes";

    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private Setup NewSetup()
    {
        var setup = new Setup();
        setup.Source.UpdateProgram(_folder.Script("print-file", "exit 1"), Argument);
        return setup;
    }

    private static (Window Window, PrinterWidgetView View) Show(Setup setup)
    {
        var view = new PrinterWidgetView { DataContext = setup.ViewModel };
        return (Headless.Show(view), view);
    }

    // The printer is at rest, the file is chosen and the program has prepared.
    private async Task<(Setup Setup, FakeSession Session, string File)> PreparedAsync(string state = "IDLE", Setup? setup = null, string? file = null)
    {
        setup ??= NewSetup();
        var session = await setup.ReportAsync(state);
        file ??= _folder.Sliced();
        await setup.ViewModel.Print.ChooseAsync(file);
        await PrepareAsync(setup);
        return (setup, session, file);
    }

    private static async Task PrepareAsync(Setup setup, int exitCode = 0)
    {
        var before = setup.Program.Runs.Count;
        var preparing = setup.ViewModel.Print.PrepareCommand.ExecuteAsync(null);
        await Headless.Until(() => setup.Program.Runs.Count == before + 1);
        setup.Program.Runs[^1].End(exitCode);
        await preparing;
    }

    private static async Task<FakeRun> StartAsync(Setup setup)
    {
        var before = setup.Program.Runs.Count;
        setup.ViewModel.Print.AskCommand.Execute(null);
        Assert.True(setup.ViewModel.Print.IsAsking);
        await setup.ViewModel.Print.ConfirmCommand.ExecuteAsync(null);
        await Headless.Until(() => setup.Program.Runs.Count == before + 1);
        return setup.Program.Runs[^1];
    }

    private static async Task EndAsync(Setup setup, FakeRun run, int exitCode = 0)
    {
        run.End(exitCode);
        await Headless.Until(() => !setup.ViewModel.Print.IsProgramRunning);
    }

    private static Task Report(Setup setup, string state, int layer, int stage = 0, string name = "bracket_v3") =>
        setup.ReceiveAsync(Sample.Delta($"\"gcode_state\":\"{state}\",\"layer_num\":{layer},\"stg_cur\":{stage},\"mc_percent\":0,\"subtask_name\":\"{name}\""));

    [Fact]
    public Task WithoutAProgram_NothingAboutStartingIsShown() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var (window, _) = Show(setup);
        await setup.ReportAsync("IDLE");

        Assert.False(setup.ViewModel.Print.IsAvailable);
        Assert.Empty(window.Buttons("Choose file …"));
    });

    [Fact]
    public Task AProgramWithoutAStartArgumentIsNotUsed() => Headless.Run(async () =>
    {
        var setup = new Setup();
        setup.Source.UpdateProgram(_folder.Script("print-file", "true"), string.Empty);
        await setup.ReportAsync("IDLE");

        Assert.False(setup.ViewModel.Print.IsAvailable);
    });

    [Fact]
    public Task ChoosingShowsTimeAndFilament_AndRunsNothing() => Headless.Run(async () =>
    {
        var setup = NewSetup();
        var (window, view) = Show(setup);
        var session = await setup.ReportAsync("IDLE");
        var file = _folder.Sliced();
        view.All<PrintStartView>().Single().PickFile = () => Task.FromResult<string?>(file);

        window.Click(window.ButtonWith("Choose file …"));
        await Headless.Until(() => setup.ViewModel.Print.Phase == PrintPhase.Chosen);

        Assert.Equal("bracket_v3.3mf", window.Classed<TextBlock>("fileName").Text);
        Assert.Equal("1 h 25 min · 25.3 g · PLA", window.Classed<TextBlock>("facts").Text);
        Assert.StartsWith("Prepare runs print-file without starting", window.Classed<TextBlock>("status").Text);
        Assert.Empty(window.Buttons("Print …"));
        Assert.Empty(setup.Program.Runs);
        Assert.Empty(session.Commands);
    });

    [Fact]
    public Task AFileThatCannotBePrintedIsSaid() => Headless.Run(async () =>
    {
        var setup = NewSetup();
        await setup.ReportAsync("IDLE");

        await setup.ViewModel.Print.ChooseAsync(_folder.Zip("model.3mf", ("3D/3dmodel.model", "<model/>")));

        Assert.Equal(PrintPhase.NoFile, setup.ViewModel.Print.Phase);
        Assert.Contains("not sliced", setup.ViewModel.Print.StatusText);
        Assert.True(setup.ViewModel.Print.IsProblem);
        Assert.False(setup.ViewModel.Print.CanPrepare);
    });

    [Fact]
    public Task PreparingRunsTheProgramWithTheFileAlone_AndShowsWhatItSaysWithoutTheCode() => Headless.Run(async () =>
    {
        var setup = NewSetup();
        var (window, _) = Show(setup);
        var session = await setup.ReportAsync("IDLE");
        var file = _folder.Sliced();
        await setup.ViewModel.Print.ChooseAsync(file);
        Headless.Settle();

        window.Click(window.ButtonWith("Prepare"));
        await Headless.Until(() => setup.Program.Runs.Count == 1);
        var run = setup.Program.Runs[0];
        Assert.Equal([file], run.Arguments);
        Assert.False(setup.ViewModel.Print.CanChoose);
        run.Write("\u001b[32mhelper ready\u001b[0m");
        run.Write("login " + Sample.AccessCode + " used");
        run.End();
        await Headless.Until(() => setup.ViewModel.Print.Phase == PrintPhase.Prepared);

        Assert.Equal("helper ready\nlogin •••• used", window.Classed<SelectableTextBlock>("output").Text);
        Assert.DoesNotContain(setup.ViewModel.Log.Lines, line => line.Contains(Sample.AccessCode, StringComparison.Ordinal));
        Assert.Equal("Prepared. Nothing is started yet.", window.Classed<TextBlock>("status").Text);
        Assert.True(window.ButtonWith("Print …").IsEnabled);
        Assert.Single(setup.Program.Runs);
        Assert.Empty(session.Commands);
    });

    [Fact]
    public Task APreparationThatFails_OffersNoStart() => Headless.Run(async () =>
    {
        var setup = NewSetup();
        await setup.ReportAsync("IDLE");
        await setup.ViewModel.Print.ChooseAsync(_folder.Sliced());

        await PrepareAsync(setup, exitCode: 1);
        Assert.Equal("Preparing failed: the program ended with exit code 1.", setup.ViewModel.Print.StatusText);
        Assert.False(setup.ViewModel.Print.ShowsPrint);

        setup.Program.Failure = new PrintProgramException("The program could not be run.");
        await setup.ViewModel.Print.PrepareCommand.ExecuteAsync(null);
        Assert.Equal("The program could not be run.", setup.ViewModel.Print.StatusText);
        setup.ViewModel.Print.AskCommand.Execute(null);
        Assert.False(setup.ViewModel.Print.IsAsking);
    });

    [Fact]
    public Task PreparingCanBeStopped_ByTheUserOrWithTheWidget() => Headless.Run(async () =>
    {
        var setup = NewSetup();
        var (window, _) = Show(setup);
        await setup.ReportAsync("IDLE");
        await setup.ViewModel.Print.ChooseAsync(_folder.Sliced());
        var preparing = setup.ViewModel.Print.PrepareCommand.ExecuteAsync(null);
        await Headless.Until(() => setup.Program.Runs.Count == 1);

        window.Click(window.ButtonWith("Stop preparing"));
        await preparing;
        Assert.True(setup.Program.Runs[0].WasEnded);
        Assert.Equal("Preparing was stopped.", setup.ViewModel.Print.StatusText);

        preparing = setup.ViewModel.Print.PrepareCommand.ExecuteAsync(null);
        await Headless.Until(() => setup.Program.Runs.Count == 2);
        await setup.ViewModel.StopAsync();
        await preparing;
        Assert.True(setup.Program.Runs[1].WasEnded);
    });

    [Fact]
    public Task TheStartIsAskedFirst_AndOnlyTheAgreedOneRunsWithTheArgument() => Headless.Run(async () =>
    {
        var setup = NewSetup();
        var (window, _) = Show(setup);
        var (_, session, file) = await PreparedAsync(setup: setup);
        Headless.Settle();

        window.Click(window.ButtonWith("Print …"));
        Assert.Equal("Start printing bracket_v3.3mf?", window.Classed<TextBlock>("questionText").Text);
        var detail = window.Classed<TextBlock>("questionDetail").Text!;
        Assert.Contains("1 h 25 min · 25.3 g · PLA", detail);
        Assert.Contains("build plate has to be clear", detail);
        Assert.Contains("cannot be chosen here", detail);
        Assert.Single(setup.Program.Runs);

        window.Click(window.ButtonWith("Cancel"));
        Assert.False(window.Shows<TextBlock>("questionText"));
        await setup.ViewModel.Print.ConfirmCommand.ExecuteAsync(null);
        Assert.Single(setup.Program.Runs);

        window.Click(window.ButtonWith("Print …"));
        window.Click(window.ButtonWith("Start print"));
        await Headless.Until(() => setup.Program.Runs.Count == 2);
        Assert.Equal([file, Argument], setup.Program.Runs[1].Arguments);

        // A second agreement starts nothing more, and the widget itself sends nothing that starts.
        await setup.ViewModel.Print.ConfirmCommand.ExecuteAsync(null);
        setup.ViewModel.Print.AskCommand.Execute(null);
        Assert.False(setup.ViewModel.Print.IsAsking);
        Assert.Equal(2, setup.Program.Runs.Count);
        Assert.Empty(session.Commands);
    });

    [Theory]
    [InlineData("RUNNING", "The printer is busy.")]
    [InlineData("PREPARE", "The printer is busy.")]
    [InlineData("PAUSE", "The printer is busy.")]
    [InlineData("OFFLINE", "The state of the printer is not known, so no start is offered.")]
    public Task ABusyOrUnknownPrinterIsOfferedNoStart(string state, string reason) => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync();

        await setup.ReceiveAsync(Sample.Delta($"\"gcode_state\":\"{state}\""));

        Assert.False(setup.ViewModel.Print.CanPrint);
        Assert.Equal(reason, setup.ViewModel.Print.BlockText);
        setup.ViewModel.Print.AskCommand.Execute(null);
        Assert.False(setup.ViewModel.Print.IsAsking);
        Assert.Single(setup.Program.Runs);
    });

    [Theory]
    [InlineData("FINISH")]
    [InlineData("FAILED")]
    public Task APrinterAtRestIsOfferedTheStart(string state) => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync(state);

        Assert.True(setup.ViewModel.Print.CanPrint);
        setup.ViewModel.Print.AskCommand.Execute(null);
        Assert.Equal(state == "FAILED", setup.ViewModel.Print.QuestionDetail.Contains("last print is reported as failed", StringComparison.Ordinal));
    });

    [Fact]
    public Task WithoutAConnection_OrWithoutNews_NoStartIsOffered() => Headless.Run(async () =>
    {
        var (setup, session, _) = await PreparedAsync();

        setup.Time.Advance(TimeSpan.FromMinutes(3));
        setup.ViewModel.Tick();
        Assert.False(setup.ViewModel.Print.CanPrint);

        await setup.ReceiveAsync(Sample.Delta("\"mc_percent\":0"));
        Assert.True(setup.ViewModel.Print.CanPrint);
        session.Drop();
        await Headless.Until(() => !setup.ViewModel.IsConnected);
        Assert.False(setup.ViewModel.Print.CanPrint);
        Assert.Contains("not known", setup.ViewModel.Print.BlockText);
    });

    [Fact]
    public Task AQuestionIsTakenBack_WhenThePrinterMovesOn_AndOnlyOneIsEverOpen() => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync();
        var print = setup.ViewModel.Print;

        print.AskCommand.Execute(null);
        await setup.ViewModel.RequestCommand.ExecuteAsync(PrinterCommand.Home);
        Assert.False(print.IsAsking);
        Assert.Equal(PrinterQuestionPlace.Machine, setup.ViewModel.QuestionPlace);
        print.AskCommand.Execute(null);
        Assert.True(print.IsAsking);
        Assert.Equal(PrinterQuestionPlace.None, setup.ViewModel.QuestionPlace);

        // Another warning than the one that was read.
        await setup.ReceiveAsync(Sample.Delta("\"ams\":{\"tray_now\":\"255\"}"));
        Assert.False(print.IsAsking);

        print.AskCommand.Execute(null);
        await setup.ReceiveAsync(Sample.Delta("\"gcode_state\":\"RUNNING\""));
        Assert.False(print.IsAsking);
        await print.ConfirmCommand.ExecuteAsync(null);
        Assert.Single(setup.Program.Runs);
    });

    [Theory]
    [InlineData("\"ams\":{\"tray_now\":\"254\"}", "external spool")]
    [InlineData("\"ams\":{\"tray_now\":\"255\",\"ams\":[]}", "reports no AMS")]
    [InlineData("\"ams\":{\"ams\":[{\"id\":\"0\",\"tray\":[{\"id\":\"0\"},{\"id\":\"1\"},{\"id\":\"2\"}]}]}", "Every slot of the AMS is empty")]
    public Task AFeedThatWouldFailBlocksTheStart(string fields, string reason) => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync();
        var (window, _) = Show(setup);
        Assert.True(window.ButtonWith("Print …").IsEnabled);

        await setup.ReceiveAsync(Sample.Delta(fields));

        Assert.False(window.ButtonWith("Print …").IsEnabled);
        Assert.Contains(reason, window.Classed<TextBlock>("spoolBlock").Text);
        setup.ViewModel.Print.AskCommand.Execute(null);
        Assert.False(setup.ViewModel.Print.IsAsking);
    });

    [Theory]
    [InlineData("\"ams\":{\"tray_now\":\"254\",\"ams\":[]}", null, "PETG")]
    [InlineData("\"ams\":{\"tray_now\":\"255\",\"ams\":[]}", null, "PETG")]
    [InlineData("\"ams\":{\"tray_now\":\"1\"}", "A slot of the AMS is loaded", "PETG")]
    [InlineData("\"ams\":{\"tray_now\":\"254\"}", "uses 2 filaments", "PETG,PLA")]
    public void AProgramThatPrintsFromTheExternalSpool_IsCheckedForIt(string fields, string? block, string materials)
    {
        var report = new PrinterReport();
        report.Merge((JsonObject)JsonNode.Parse("{" + fields + "}")!);

        var check = SpoolCheck.For(report, materials.Split(','), fromExternalSpool: true);

        if (block is null)
        {
            Assert.Null(check.Block);
            Assert.Contains(check.Warnings, warning => warning.Contains("does not say what is on the external spool"));
        }
        else
        {
            Assert.Contains(block, check.Block);
        }
    }

    [Fact]
    public void AnotherMaterialOnTheExternalSpool_IsWarnedAbout()
    {
        var report = new PrinterReport();
        report.Merge((JsonObject)JsonNode.Parse("{\"ams\":{\"tray_now\":\"254\"},\"vt_tray\":{\"tray_type\":\"PLA\"}}")!);

        var check = SpoolCheck.For(report, ["PETG"], fromExternalSpool: true);

        Assert.Null(check.Block);
        Assert.Equal("The file was sliced for PETG, the external spool is set to PLA.", Assert.Single(check.Warnings));
    }

    [Fact]
    public Task APrinterThatSaysNothingAboutItsFilament_IsOfferedNoStart() => Headless.Run(async () =>
    {
        var setup = NewSetup();
        await setup.ConnectAsync();
        await setup.ReceiveAsync(Sample.Delta("\"gcode_state\":\"IDLE\""));
        await setup.ViewModel.Print.ChooseAsync(_folder.Sliced());
        await PrepareAsync(setup);

        Assert.False(setup.ViewModel.Print.CanPrint);
        Assert.Contains("has not said where its filament comes from", setup.ViewModel.Print.BlockText);
    });

    [Fact]
    public Task AMaterialNoSlotHolds_SeveralFilamentsAndPlatesAreWarnedAbout() => Headless.Run(async () =>
    {
        var file = _folder.Sliced(sliceInfo: TempFolder.SliceInfo(600, "5", "ABS", "PLA"), plates: 2);
        var (setup, _, _) = await PreparedAsync(file: file);
        await setup.ReceiveAsync(Sample.Delta("\"ams\":{\"tray_now\":\"255\"},\"print_error\":50348044"));

        setup.ViewModel.Print.AskCommand.Execute(null);

        var detail = setup.ViewModel.Print.QuestionDetail;
        Assert.Contains("sliced for ABS, which no slot of the AMS holds (loaded: PETG, PLA)", detail);
        Assert.Contains("Nothing is loaded into the print head", detail);
        Assert.Contains("uses 2 filaments", detail);
        Assert.Contains("2 sliced plates", detail);
        Assert.Contains("The printer reports: print error 0300-400C", detail);
    });

    [Fact]
    public Task AFileThatChangedSincePreparing_IsNotStarted() => Headless.Run(async () =>
    {
        var (setup, _, file) = await PreparedAsync();
        setup.ViewModel.Print.AskCommand.Execute(null);
        _folder.Sliced(gcode: "G28\nG1 X10\n");

        await setup.ViewModel.Print.ConfirmCommand.ExecuteAsync(null);

        Assert.Single(setup.Program.Runs);
        Assert.Equal(PrintPhase.Chosen, setup.ViewModel.Print.Phase);
        Assert.Contains("the file changed", setup.ViewModel.Print.StatusText);
        Assert.True(File.Exists(file));
    });

    [Fact]
    public Task AnotherProgramNeedsAnotherPreparation() => Headless.Run(async () =>
    {
        var (setup, session, _) = await PreparedAsync();

        setup.Source.UpdateProgram(_folder.Script("other-program", "true"), Argument);
        Headless.Settle();

        Assert.Equal(PrintPhase.Chosen, setup.ViewModel.Print.Phase);
        Assert.False(setup.ViewModel.Print.ShowsPrint);
        Assert.False(session.IsDisposed);
    });

    [Fact]
    public Task TheStartIsWatchedUntilTheFirstLayer_AndTheStatusBarShowsIt() => Headless.Run(async () =>
    {
        var (setup, session, _) = await PreparedAsync("FINISH");
        var print = setup.ViewModel.Print;
        var run = await StartAsync(setup);

        Assert.Equal(PrintPhase.Starting, print.Phase);
        Assert.Equal(new WidgetStatus("3D-Printer", "starting", WidgetSeverity.Ok), setup.ViewModel.Status);
        Assert.False(setup.ViewModel.HomeButton.IsEnabled);
        Assert.False(setup.ViewModel.HeatButtons[0].IsEnabled);
        run.Write("Upload ok.");

        await Report(setup, "PREPARE", layer: 87, stage: 2);
        Assert.Equal(PrintPhase.Accepted, print.Phase);
        Assert.Equal("preparing", setup.ViewModel.Status!.Summary);

        // "Running" while heating, and the layer left over from the job before, are not enough.
        await Report(setup, "RUNNING", layer: 87);
        Assert.Equal(PrintPhase.Accepted, print.Phase);
        await Report(setup, "RUNNING", layer: 0, stage: 7);
        await Report(setup, "RUNNING", layer: 1, stage: 14);
        Assert.Equal(PrintPhase.Accepted, print.Phase);
        Assert.Equal("preparing", setup.ViewModel.Status!.Summary);

        var published = session.Published.Count;
        run.End();
        await Headless.Until(() => session.Published.Count == published + 1);
        await Report(setup, "RUNNING", layer: 1);

        Assert.Equal(PrintPhase.Confirmed, print.Phase);
        Assert.Equal("The printer prints: layer 1 is under way.", print.StatusText);
        Assert.Equal("0%", setup.ViewModel.Status!.Summary);
        Assert.Empty(setup.ViewModel.Alerts);
        Assert.Empty(session.Commands);
        Assert.Contains(setup.ViewModel.Log.Lines, line => line.EndsWith("· Upload ok.", StringComparison.Ordinal));
        print.DismissCommand.Execute(null);
        Assert.Equal(PrintPhase.Chosen, print.Phase);
    });

    [Fact]
    public Task AJobUnderAnotherNameIsSaid() => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync();
        await StartAsync(setup);

        await Report(setup, "PREPARE", layer: 0, name: "somebody_else");

        Assert.Contains("It calls the job “somebody_else”", setup.ViewModel.Print.NoteText);
    });

    [Fact]
    public Task AJobThatFailsWhileGettingReady_IsReportedAsFailed() => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync();
        var run = await StartAsync(setup);

        // As a printer does that was told to take filament from an AMS that cannot give it.
        await Report(setup, "RUNNING", layer: 0, stage: 22);
        await EndAsync(setup, run);
        await setup.ReceiveAsync(Sample.Delta("\"gcode_state\":\"FAILED\",\"print_error\":134201347"));

        Assert.Equal(PrintPhase.Failed, setup.ViewModel.Print.Phase);
        Assert.Contains("print error 07FF-C003", setup.ViewModel.Print.StatusText);
        Assert.Equal(WidgetSeverity.Error, setup.ViewModel.Status!.Severity);
        Assert.Equal("start failed", setup.ViewModel.Status.Summary);
        var alert = setup.ViewModel.Alerts[0];
        Assert.Equal("Print did not start", alert.Title);
        Assert.StartsWith("bracket_v3.3mf: The printer reports the print as failed.", alert.Detail);
    });

    [Fact]
    public Task TheFailureOfTheJobBefore_IsNotTakenForOneOfThisStart() => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync("FAILED");
        await StartAsync(setup);

        await setup.ReceiveAsync(Sample.Delta("\"mc_percent\":3"));
        Assert.Equal(PrintPhase.Starting, setup.ViewModel.Print.Phase);

        await Report(setup, "PREPARE", layer: 0);
        await setup.ReceiveAsync(Sample.Delta("\"gcode_state\":\"FAILED\""));
        Assert.Equal(PrintPhase.Failed, setup.ViewModel.Print.Phase);
    });

    [Fact]
    public Task AProgramThatFails_IsReported_UntilDismissed() => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync();
        var (window, _) = Show(setup);
        var run = await StartAsync(setup);
        run.Write("upload refused");

        await EndAsync(setup, run, exitCode: 1);

        Assert.Equal("The program ended with exit code 1. The printer has not shown a job.", window.Classed<TextBlock>("status").Text);
        Assert.Contains("failed", window.Classed<TextBlock>("status").Classes);
        Assert.Equal("upload refused", window.Classed<SelectableTextBlock>("output").Text);
        Assert.Equal(new WidgetStatus("3D-Printer", "start failed", WidgetSeverity.Error), setup.ViewModel.Status);
        Assert.Equal("Print did not start", Assert.Single(setup.ViewModel.Alerts).Title);
        Assert.True(setup.ViewModel.HomeButton.IsEnabled);

        // Should the printer show a job after all, that is said.
        await Report(setup, "PREPARE", layer: 0);
        Assert.Equal("The printer shows a job now. Check it.", setup.ViewModel.Print.NoteText);
        Assert.Equal("preparing", setup.ViewModel.Status!.Summary);

        window.Click(window.ButtonWith("Dismiss"));
        Assert.Equal(PrintPhase.Chosen, setup.ViewModel.Print.Phase);
        Assert.Empty(setup.ViewModel.Alerts);
    });

    [Fact]
    public Task AFailureOfTheProgram_WhileThePrinterHasTheJob_IsSaidWithoutCallingItFailed() => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync();
        var run = await StartAsync(setup);
        await Report(setup, "PREPARE", layer: 0);

        await EndAsync(setup, run, exitCode: 1);

        Assert.Equal(PrintPhase.Accepted, setup.ViewModel.Print.Phase);
        await setup.ReceiveAsync(Sample.Delta("\"mc_percent\":0"));
        Assert.Contains("reported a failure (exit code 1)", setup.ViewModel.Print.NoteText);
        Assert.Empty(setup.ViewModel.Alerts);
        await Report(setup, "RUNNING", layer: 1);
        Assert.Equal(PrintPhase.Confirmed, setup.ViewModel.Print.Phase);
        Assert.Contains("reported a failure", setup.ViewModel.Print.NoteText);
    });

    [Fact]
    public Task AProgramThatCannotBeRunAtTheStart_IsReported_AndTheOutcomeGoesWithTheProgram() => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync();
        setup.Program.Failure = new PrintProgramException("The program could not be run.");
        setup.ViewModel.Print.AskCommand.Execute(null);

        await setup.ViewModel.Print.ConfirmCommand.ExecuteAsync(null);
        await Headless.Until(() => setup.ViewModel.Print.Phase == PrintPhase.Failed);

        Assert.Equal("The program could not be run.", setup.ViewModel.Print.StatusText);
        Assert.Single(setup.ViewModel.Alerts);

        // With starting switched off there is no card to put the outcome away on.
        setup.Source.UpdateProgram(string.Empty, string.Empty);
        Headless.Settle();
        Assert.Empty(setup.ViewModel.Alerts);
    });

    [Fact]
    public Task AProgramThatEndsWellWhileNoJobAppears_IsNotBelieved() => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync();
        var run = await StartAsync(setup);
        await EndAsync(setup, run);

        setup.Time.Advance(TimeSpan.FromSeconds(110));
        await setup.ReceiveAsync(Sample.Delta("\"mc_percent\":0"));
        Assert.Equal(PrintPhase.Starting, setup.ViewModel.Print.Phase);

        setup.Time.Advance(TimeSpan.FromSeconds(11));
        setup.ViewModel.Tick();

        Assert.Equal(PrintPhase.Failed, setup.ViewModel.Print.Phase);
        Assert.Contains("shows no job", setup.ViewModel.Print.StatusText);
    });

    [Fact]
    public Task WhatCannotBeSeenIsCalledUnconfirmed_AndAHangingProgramIsEnded() => Headless.Run(async () =>
    {
        var (setup, session, _) = await PreparedAsync();
        var run = await StartAsync(setup);
        session.Drop();
        await Headless.Until(() => !setup.ViewModel.IsConnected);

        setup.Time.Advance(TimeSpan.FromMinutes(31));
        setup.ViewModel.Tick();
        await Headless.Until(() => run.WasEnded && !setup.ViewModel.Print.IsStartUnderWay);

        Assert.Equal(PrintPhase.Unconfirmed, setup.ViewModel.Print.Phase);
        Assert.Contains("No layer was seen within 30 minutes", setup.ViewModel.Print.StatusText);
        Assert.Contains("may still run", setup.ViewModel.Print.StatusText);
        Assert.Equal("unconfirmed", setup.ViewModel.Status!.Summary);
        Assert.Equal(WidgetSeverity.Warning, setup.ViewModel.Status.Severity);
        Assert.Equal("Print start not confirmed", Assert.Single(setup.ViewModel.Alerts).Title);
    });

    [Fact]
    public Task AnotherPrinterInTheSettings_EndsTheWatch() => Headless.Run(async () =>
    {
        var (setup, _, _) = await PreparedAsync();
        var run = await StartAsync(setup);

        setup.Source.Update(setup.Source.Current with { Serial = "01P00B111111111" }, "87654321");
        Headless.Settle();

        Assert.Equal(PrintPhase.Unconfirmed, setup.ViewModel.Print.Phase);
        Assert.Contains("another printer", setup.ViewModel.Print.StatusText);

        // What was agreed to is not cut off.
        Assert.False(run.WasEnded);
        await setup.ViewModel.StopAsync();
        Assert.False(run.WasEnded);
    });
}
