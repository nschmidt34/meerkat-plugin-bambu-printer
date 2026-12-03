using Avalonia.Controls;
using Avalonia.VisualTree;
using Meerkat.Abstractions;
using Meerkat.Plugins.BambuPrinter.Connection;
using Meerkat.Plugins.BambuPrinter.Protocol;
using Meerkat.Plugins.BambuPrinter.ViewModels;
using Meerkat.Plugins.BambuPrinter.Views;

namespace Meerkat.Plugins.BambuPrinter.Tests;

public class PrinterWidgetTests
{
    private static (Window Window, PrinterWidgetView View) Show(Setup setup)
    {
        var view = new PrinterWidgetView { DataContext = setup.ViewModel };
        return (Headless.Show(view), view);
    }

    private static IEnumerable<PrinterButtonViewModel> ControlButtons(PrinterWidgetViewModel viewModel) =>
        viewModel.JobButtons.Concat(viewModel.HeatButtons).Append(viewModel.HomeButton).Concat(viewModel.SpeedButtons)
            .Concat(viewModel.Fans.SelectMany(fan => fan.Buttons)).Concat(viewModel.LightButtons);

    [Fact]
    public Task WithoutAPrinter_NothingIsConnected() => Headless.Run(() =>
    {
        var setup = new Setup(isConfigured: false);
        setup.ViewModel.Start();
        var (window, _) = Show(setup);

        Assert.Empty(setup.Transport.Attempts);
        Assert.Null(setup.ViewModel.Status);
        Assert.StartsWith("No printer is set up", setup.ViewModel.SetupHint);
        window.Click(window.ButtonWith("Settings"));
        Assert.Equal(1, setup.Overlay.SettingsOpened);
    });

    [Fact]
    public Task AnUnconfirmedCertificate_MeansNoConnection() => Headless.Run(() =>
    {
        var setup = new Setup(isConfigured: false);
        setup.Store.Save("printer", Sample.Settings with { CertificateSha256 = string.Empty });
        setup.Store.Write(Sample.Settings.SecretKey, Sample.AccessCode);
        setup.Store.EditFile();
        setup.ViewModel.Start();
        Headless.Settle();

        Assert.Empty(setup.Transport.Attempts);
        Assert.Contains("not confirmed", setup.ViewModel.SetupHint);
    });

    [Fact]
    public Task OnConnecting_TheFullStatusIsAskedFor_AndShown() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var changes = 0;
        setup.ViewModel.StatusChanged += (_, _) => changes++;
        var (window, _) = Show(setup);

        var session = await setup.ReportAsync("RUNNING");

        Assert.Contains("pushall", Assert.Single(session.Published));
        var endpoint = Assert.Single(setup.Transport.Attempts);
        Assert.Equal((Sample.Address, 8883, Sample.Serial, Sample.AccessCode, Sample.Fingerprint),
            (endpoint.Address, endpoint.Port, endpoint.Serial, endpoint.AccessCode, endpoint.CertificateSha256));
        Assert.Equal($"device/{Sample.Serial}/report", endpoint.ReportTopic);
        Assert.Equal($"device/{Sample.Serial}/request", endpoint.RequestTopic);
        Assert.Equal(new WidgetStatus("3D-Printer", "42%", WidgetSeverity.Ok), setup.ViewModel.Status);
        Assert.True(changes > 0);
        Assert.Equal("42 % · layer 87 / 210 · 1 h 12 min left", window.Classed<TextBlock>("progressText").Text);
        Assert.Equal("220 / 220 °C", window.Classed<TextBlock>("nozzle").Text);
        Assert.Equal("bracket_v3", window.Classed<TextBlock>("jobName").Text);

        await setup.ReceiveAsync(Sample.Delta("\"mc_percent\":50"));
        Assert.Equal("50%", setup.ViewModel.Status!.Summary);
        Assert.Contains(setup.ViewModel.Log.Lines, line => line.EndsWith("← mc_percent=50", StringComparison.Ordinal));
        await setup.ViewModel.StopAsync();
        await Headless.Until(() => session.IsDisposed);
    });

    [Fact]
    public Task Stopping_AsksFirst_SaysItCannotBeResumed_AndSendsOnce() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var (window, _) = Show(setup);
        var session = await setup.ReportAsync("RUNNING");
        Headless.Settle();

        window.Click(window.ButtonWith("Stop"));
        Assert.Equal("Stop the print?", window.Classed<TextBlock>("questionText").Text);
        Assert.Contains("cannot be resumed", window.Classed<TextBlock>("questionDetail").Text);
        Assert.Empty(session.Commands);

        window.Click(window.ButtonWith("Cancel"));
        Assert.False(window.Shows<TextBlock>("questionText"));
        Assert.Empty(session.Commands);

        window.Click(window.ButtonWith("Stop"));
        window.Click(window.ButtonWith("Stop print"));
        await Headless.Until(() => session.Commands.Count == 1);
        Assert.Contains("\"command\":\"stop\"", session.Commands[0]);
        Assert.False(window.Shows<TextBlock>("questionText"));
        Assert.Contains(setup.ViewModel.Log.Lines, line => line.Contains("→ stop", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData("RUNNING", "Pause", "Pause the print?")]
    [InlineData("PAUSE", "Resume", "Resume the print?")]
    [InlineData("RUNNING", "Sport", "Change the speed to sport?")]
    [InlineData("PAUSE", "75", "Set the part cooling fan to 75 %?")]
    [InlineData("IDLE", "PLA 225/70", "Heat to PLA 225/70?")]
    [InlineData("FINISH", "Home axes", "Home the axes?")]
    public Task WhatMoves_Heats_OrDisturbs_IsAskedFirst(string state, string button, string question) => Headless.Run(async () =>
    {
        var setup = new Setup();
        var (window, _) = Show(setup);
        var session = await setup.ReportAsync(state);

        window.Click(window.Buttons(button)[0]);

        Assert.Equal(question, window.Classed<TextBlock>("questionText").Text);
        Assert.Empty(session.Commands);
        window.Click(window.Classed<Button>("confirm"));
        await Headless.Until(() => session.Commands.Count == 1);
    });

    [Theory]
    [InlineData("IDLE", "Sport")]
    [InlineData("IDLE", "Heaters off")]
    [InlineData("RUNNING", "Refresh status")]
    public Task WhatDisturbsNothing_IsSentAtOnce(string state, string button) => Headless.Run(async () =>
    {
        var setup = new Setup();
        var (window, _) = Show(setup);
        var session = await setup.ReportAsync(state);
        var before = session.Published.Count;

        window.Click(window.ButtonWith(button));

        await Headless.Until(() => session.Published.Count == before + 1);
        Assert.False(window.Shows<TextBlock>("questionText"));
    });

    [Fact]
    public Task WhileTheStateIsUnknown_OnlyRefreshIsOffered() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var session = await setup.ConnectAsync();

        // Connected, but nothing heard yet.
        Assert.All(ControlButtons(setup.ViewModel), button => Assert.False(button.IsEnabled));
        Assert.True(setup.ViewModel.RefreshButton.IsEnabled);

        await setup.ReceiveAsync(Sample.Status("IDLE"));
        Assert.True(setup.ViewModel.HomeButton.IsEnabled);
        Assert.False(setup.ViewModel.JobButtons[2].IsEnabled);

        // A state this widget does not know.
        await setup.ReceiveAsync(Sample.Delta("\"gcode_state\":\"OFFLINE\""));
        Assert.All(ControlButtons(setup.ViewModel), button => Assert.False(button.IsEnabled));

        // Called anyway, nothing goes out.
        await setup.ViewModel.RequestCommand.ExecuteAsync(PrinterCommand.LightOn);
        await setup.ViewModel.RequestCommand.ExecuteAsync(PrinterCommand.Stop);
        Assert.Empty(session.Commands);
    });

    [Fact]
    public Task WhileDisconnected_EverythingIsDisabled_AndNothingIsSentLater() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var (window, _) = Show(setup);
        var first = await setup.ReportAsync("RUNNING");
        window.Click(window.ButtonWith("Stop"));

        first.Drop();
        await Headless.Until(() => !setup.ViewModel.IsConnected);

        Assert.All(ControlButtons(setup.ViewModel).Append(setup.ViewModel.RefreshButton), button => Assert.False(button.IsEnabled));
        Assert.False(window.Shows<TextBlock>("questionText"));
        Assert.Equal("off", setup.ViewModel.Status!.Summary);
        Assert.Empty(setup.ViewModel.Alerts);
        await setup.ViewModel.ConfirmCommand.ExecuteAsync(null);
        await setup.ViewModel.RequestCommand.ExecuteAsync(PrinterCommand.Stop);
        await setup.ViewModel.RequestCommand.ExecuteAsync(PrinterCommand.Refresh);

        await Headless.Until(() => setup.Delay.Pauses.Count == 1);
        setup.Delay.Pass();
        await Headless.Until(() => setup.Transport.Sessions.Count == 2 && setup.ViewModel.IsConnected);
        await setup.ReceiveAsync(Sample.Status("RUNNING"));

        Assert.Empty(first.Commands);
        Assert.Empty(setup.Session.Commands);
        Assert.False(window.Shows<TextBlock>("questionText"));
    });

    [Fact]
    public Task AQuestionWhoseGroundIsGone_IsTakenBack() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var (window, _) = Show(setup);
        var session = await setup.ReportAsync("RUNNING");
        window.Click(window.ButtonWith("Pause"));

        await setup.ReceiveAsync(Sample.Delta("\"gcode_state\":\"FINISH\""));

        Assert.False(window.Shows<TextBlock>("questionText"));
        await setup.ViewModel.ConfirmCommand.ExecuteAsync(null);

        // Asked while at rest, answered once a print runs.
        window.Click(window.ButtonWith("Home axes"));
        await setup.ReceiveAsync(Sample.Delta("\"gcode_state\":\"PREPARE\""));
        await setup.ViewModel.ConfirmCommand.ExecuteAsync(null);
        Assert.Empty(session.Commands);
    });

    [Fact]
    public Task WithoutReportsForLong_TheStateCountsNoMore() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var session = await setup.ReportAsync("IDLE");

        setup.Time.Advance(TimeSpan.FromSeconds(61));
        setup.ViewModel.Tick();
        await Headless.Until(() => session.Published.Count == 2);
        Assert.True(setup.ViewModel.HomeButton.IsEnabled);

        setup.Time.Advance(TimeSpan.FromSeconds(60));
        setup.ViewModel.Tick();

        Assert.False(setup.ViewModel.HomeButton.IsEnabled);
        Assert.True(setup.ViewModel.RefreshButton.IsEnabled);
        Assert.StartsWith("Connected, but nothing heard", setup.ViewModel.ConnectionText);

        // The printer is not asked again for a while.
        Assert.Equal(2, session.Published.Count);
        await setup.ReceiveAsync(Sample.Delta("\"mc_percent\":0"));
        Assert.True(setup.ViewModel.HomeButton.IsEnabled);
    });

    [Fact]
    public Task AnswersAreLogged_AndARefusalNamesDeveloperMode() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var (window, _) = Show(setup);
        var session = await setup.ReportAsync("IDLE");
        await setup.ViewModel.RequestCommand.ExecuteAsync(PrinterCommand.LightOff);
        var sequence = System.Text.Json.Nodes.JsonNode.Parse(session.Commands[0])!["system"]!["sequence_id"]!.ToString();
        Assert.False(window.Shows<Border>("developerHint"));

        await setup.ReceiveAsync("{\"system\":{\"command\":\"ledctrl\",\"sequence_id\":\"" + sequence + "\",\"result\":\"failed\",\"reason\":\"mqtt message verify failed\"}}");

        Assert.Contains(setup.ViewModel.Log.Lines, line => line.EndsWith("← ledctrl: failed (mqtt message verify failed)", StringComparison.Ordinal));
        Assert.True(window.Shows<Border>("developerHint"));
    });

    [Fact]
    public Task TheHmsCodeOfARefusalShowsTheHintToo() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var (window, _) = Show(setup);
        await setup.ReportAsync("IDLE");

        await setup.ReceiveAsync(Sample.Delta("\"hms\":[{\"attr\":83887360,\"code\":65543}]"));

        Assert.True(window.Shows<Border>("developerHint"));
        Assert.Empty(setup.ViewModel.Alerts);
    });

    [Fact]
    public Task ACommandWithoutAnswerIsSaid() => Headless.Run(async () =>
    {
        var setup = new Setup();
        await setup.ReportAsync("IDLE");
        await setup.ViewModel.RequestCommand.ExecuteAsync(PrinterCommand.LightOff);

        setup.Time.Advance(TimeSpan.FromSeconds(11));
        setup.ViewModel.Tick();

        Assert.Contains(setup.ViewModel.Log.Lines, line => line.EndsWith("← no answer to: chamber light off", StringComparison.Ordinal));
    });

    [Fact]
    public Task AFailedPrintIsAnAlert_ThatKeepsItsAge() => Headless.Run(async () =>
    {
        var setup = new Setup();
        await setup.ReportAsync("FAILED");
        var first = Assert.Single(setup.ViewModel.Alerts);

        setup.Time.Advance(TimeSpan.FromMinutes(1));
        await setup.ReceiveAsync(Sample.Delta("\"mc_percent\":43"));

        Assert.Equal(("Print failed", "bracket_v3"), (first.Title, first.Detail));
        Assert.Equal(first.Since, Assert.Single(setup.ViewModel.Alerts).Since);
    });

    [Fact]
    public Task ARefusedCodeIsNotTriedAgain_ACertificateChangeIsSaid() => Headless.Run(async () =>
    {
        var setup = new Setup();
        setup.Transport.Failure = new PrinterConnectionException(PrinterFailure.AccessDenied, "The printer refused the access code.");
        var (window, _) = Show(setup);
        setup.ViewModel.Start();
        await Headless.Until(() => setup.ViewModel.Status?.Summary == "refused");
        Assert.Empty(setup.Delay.Pauses);
        Assert.Single(setup.Transport.Attempts);

        setup.Transport.Failure = new PrinterConnectionException(PrinterFailure.CertificateChanged, "Not the confirmed one. Nothing was sent to it.");
        window.Click(window.ButtonWith("Reconnect"));
        await Headless.Until(() => setup.ViewModel.Status?.Summary == "certificate");

        Assert.Equal("The printer's certificate changed", window.Classed<TextBlock>("problemTitle").Text);
        Assert.Equal(WidgetSeverity.Error, Assert.Single(setup.ViewModel.Alerts).Severity);
        await Headless.Until(() => setup.Delay.Pauses.Count == 1);
        Assert.Equal(TimeSpan.FromSeconds(60), setup.Delay.Pauses[0]);
        await setup.ViewModel.StopAsync();
    });

    [Fact]
    public Task AnUnreachablePrinterIsOff_AndTriedWithGrowingPauses() => Headless.Run(async () =>
    {
        var setup = new Setup();
        setup.Transport.Failure = new PrinterConnectionException(PrinterFailure.Unreachable, "No route to host");
        setup.ViewModel.Start();

        for (var attempt = 1; attempt <= 8; attempt++)
        {
            await Headless.Until(() => setup.Delay.Pauses.Count == attempt);
            Assert.Equal(new WidgetStatus("3D-Printer", "off", WidgetSeverity.Ok), setup.ViewModel.Status);
            Assert.Empty(setup.ViewModel.Alerts);
            setup.Delay.Pass();
        }

        await Headless.Until(() => setup.Delay.Pauses.Count == 9);
        Assert.Equal([2, 4, 8, 16, 30, 60, 60, 60, 60], setup.Delay.Pauses.Select(pause => (int)pause.TotalSeconds));

        // One line, not one per attempt.
        Assert.Single(setup.ViewModel.Log.Lines);
        await setup.ViewModel.StopAsync();
    });

    [Fact]
    public Task HidingMeerkat_OrDisablingTheWidget_ClosesTheConnection() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var first = await setup.ConnectAsync();

        setup.Overlay.Set(isVisible: false, isPanelOpen: false);
        await Headless.Until(() => first.IsDisposed);
        Assert.Null(setup.ViewModel.Status);

        setup.Overlay.Set(isVisible: true, isPanelOpen: false);
        await Headless.Until(() => setup.Transport.Sessions.Count == 2 && setup.ViewModel.IsConnected);
        var second = setup.Session;
        await setup.ViewModel.StopAsync();
        Assert.True(second.IsDisposed);
        setup.Overlay.Set(isVisible: true, isPanelOpen: true);
        Headless.Settle();
        Assert.Equal(2, setup.Transport.Attempts.Count);
    });

    [Fact]
    public Task AnEditOfTheSettingsFile_ReconnectsOnlyIfThePrinterChanged() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var first = await setup.ConnectAsync();

        setup.Store.EditFile();
        Headless.Settle();
        Assert.False(first.IsDisposed);

        setup.Store.Save("printer", Sample.Settings with { Address = "192.0.2.51" });
        setup.Store.EditFile();
        await Headless.Until(() => setup.Transport.Sessions.Count == 2 && setup.ViewModel.IsConnected);

        Assert.True(first.IsDisposed);
        Assert.Equal("192.0.2.51", setup.Transport.Attempts[^1].Address);
        await setup.ViewModel.StopAsync();
    });

    [Fact]
    public Task TheTerminalNeverShowsTheAccessCode_AndStaysBounded() => Headless.Run(async () =>
    {
        var setup = new Setup();
        await setup.ReportAsync("IDLE");

        await setup.ReceiveAsync(Sample.Delta("\"subtask_name\":\"x " + Sample.AccessCode + "\\nfake line\""));

        Assert.DoesNotContain(setup.ViewModel.Log.Lines, line => line.Contains(Sample.AccessCode, StringComparison.Ordinal));
        Assert.DoesNotContain(setup.ViewModel.Log.Lines, line => line.Contains('\n'));
        for (var percent = 0; percent < 700; percent++)
        {
            await setup.ReceiveAsync(Sample.Delta($"\"mc_percent\":{percent % 100}"));
        }

        Assert.Equal(PrinterLog.MaxLines, setup.ViewModel.Log.Lines.Count);
    });

    [Fact]
    public Task TheTerminalFollows_UntilTheUserScrollsUp() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var (window, view) = Show(setup);
        await setup.ReportAsync("RUNNING");
        var terminal = view.GetVisualDescendants().OfType<PrinterTerminalView>().Single();
        var scroller = terminal.GetVisualDescendants().OfType<ScrollViewer>().First();
        async Task AddAsync(int from, int count)
        {
            for (var number = from; number < from + count; number++)
            {
                await setup.ReceiveAsync(Sample.Delta($"\"layer_num\":{number}"));
            }
        }

        await AddAsync(100, 40);
        Assert.True(terminal.IsFollowing);
        Assert.Equal(scroller.Extent.Height - scroller.Viewport.Height, scroller.Offset.Y, 1.0);

        scroller.Offset = scroller.Offset.WithY(30);
        Headless.Settle();
        Assert.False(terminal.IsFollowing);
        await AddAsync(200, 5);
        Assert.Equal(30, scroller.Offset.Y, 1.0);

        window.Click(window.ButtonWith("Jump to latest"));
        Assert.True(terminal.IsFollowing);
        await AddAsync(300, 5);
        Assert.Equal(scroller.Extent.Height - scroller.Viewport.Height, scroller.Offset.Y, 1.0);
        Assert.Empty(window.Buttons("Jump to latest"));

        // A full log drops a line for every new one; what is being read stays where it is.
        await AddAsync(1000, PrinterLog.MaxLines);
        scroller.Offset = scroller.Offset.WithY(300);
        Headless.Settle();
        var read = setup.ViewModel.Log.Lines[20];
        await AddAsync(5000, 4);
        Assert.Equal(read, setup.ViewModel.Log.Lines[16]);
        Assert.Equal(240, scroller.Offset.Y, 1.0);
    });
}
