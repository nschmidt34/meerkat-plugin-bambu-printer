using Avalonia.Controls;
using Meerkat.Plugins.BambuPrinter.Connection;
using Meerkat.Plugins.BambuPrinter.Settings;
using Meerkat.Plugins.BambuPrinter.Views;

namespace Meerkat.Plugins.BambuPrinter.Tests;

public class PrinterSettingsPageTests
{
    private static (Window Window, PrinterSettingsPageViewModel Page, PrinterSettingsView View) Show(Setup setup)
    {
        var settingsPage = new PrinterSettingsPage(setup.Source, setup.Transport, setup.ViewModel);
        var view = (PrinterSettingsView)settingsPage.CreateView();
        return (Headless.Show(view), (PrinterSettingsPageViewModel)view.DataContext!, view);
    }

    private static void Enter(PrinterSettingsView view)
    {
        view.FindControl<TextBox>("AddressBox")!.Text = Sample.Address;
        view.FindControl<TextBox>("SerialBox")!.Text = Sample.Serial.ToLowerInvariant();
        view.FindControl<TextBox>("AccessCodeBox")!.Text = Sample.AccessCode;
        Headless.Settle();
    }

    [Fact]
    public Task TheCertificateIsConfirmedBeforeAnythingIsStoredOrSent() => Headless.Run(async () =>
    {
        var setup = new Setup(isConfigured: false);
        setup.ViewModel.Start();
        var (window, page, view) = Show(setup);
        Enter(view);

        window.Click(window.ButtonWith("Connect"));
        await Headless.Until(() => page.IsAsking);

        Assert.Equal(CertificateFingerprint.Display(Sample.Fingerprint), view.FindControl<SelectableTextBlock>("FingerprintText")!.Text);
        Assert.Empty(setup.Transport.Attempts);
        Assert.Empty(setup.Store.Json);
        Assert.Empty(setup.Store.Secrets);

        window.Click(window.ButtonWith("Trust and connect"));
        await Headless.Until(() => setup.ViewModel.IsConnected);

        Assert.Equal(Sample.AccessCode, setup.Store.Secrets["printer/access-code/" + Sample.Serial]);
        Assert.DoesNotContain(Sample.AccessCode, setup.Store.Json["printer"]);
        Assert.Contains(Sample.Fingerprint, setup.Store.Json["printer"]);
        Assert.Equal(string.Empty, view.FindControl<TextBox>("AccessCodeBox")!.Text);
        Assert.True(page.ShowStoredCodePlaceholder);
        Assert.StartsWith("Connected", view.FindControl<TextBlock>("ConnectionText")!.Text);
        await setup.ViewModel.StopAsync();
    });

    [Fact]
    public Task RefusingTheCertificate_StoresAndSendsNothing() => Headless.Run(async () =>
    {
        var setup = new Setup(isConfigured: false);
        setup.ViewModel.Start();
        var (window, page, view) = Show(setup);
        Enter(view);
        window.Click(window.ButtonWith("Connect"));
        await Headless.Until(() => page.IsAsking);

        window.Click(window.ButtonWith("Cancel"));

        Assert.False(page.IsAsking);
        Assert.Empty(setup.Transport.Attempts);
        Assert.Empty(setup.Store.Secrets);
        Assert.Empty(setup.Store.Json);
    });

    [Fact]
    public Task AChangedCertificateIsAskedAboutAgain_WhileNoOtherConnectionIsOpen() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var first = await setup.ConnectAsync();
        var (window, page, _) = Show(setup);
        await page.Initialization;
        setup.Transport.Certificate = new string('B', 64);

        window.Click(window.ButtonWith("Connect"));
        await Headless.Until(() => page.IsAsking);

        Assert.True(page.IsReplacing);
        Assert.Equal(0, setup.Transport.OpenWhileReading);
        Assert.True(first.IsDisposed);

        // Until it is confirmed, the old certificate stays the only one that is trusted.
        await Headless.Until(() => setup.ViewModel.IsConnected);
        Assert.All(setup.Transport.Attempts, endpoint => Assert.Equal(Sample.Fingerprint, endpoint.CertificateSha256));
        window.Click(window.ButtonWith("Cancel"));
        Assert.Equal(Sample.Fingerprint, setup.Source.Current.CertificateSha256);
        await setup.ViewModel.StopAsync();
    });

    [Fact]
    public Task WhatIsMissingIsSaid_AndAnotherSerialNumberNeedsItsOwnCode() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var (window, page, view) = Show(setup);
        await page.Initialization;
        Assert.True(page.ShowStoredCodePlaceholder);

        view.FindControl<TextBox>("SerialBox")!.Text = "a/b#c+defgh";
        window.Click(window.ButtonWith("Connect"));
        Assert.Equal("Enter the serial number: letters and digits only.", page.Message);

        view.FindControl<TextBox>("SerialBox")!.Text = "01P00A999999999";
        window.Click(window.ButtonWith("Connect"));
        Assert.Equal("Enter the access code.", page.Message);
        Assert.Equal(0, setup.Transport.CertificateReads);
    });

    [Fact]
    public Task AnUnreachableAddressIsSaid() => Headless.Run(async () =>
    {
        var setup = new Setup(isConfigured: false);
        setup.Transport.Failure = new PrinterConnectionException(PrinterFailure.Unreachable, "No route to host");
        var (window, page, view) = Show(setup);
        Enter(view);

        window.Click(window.ButtonWith("Connect"));
        await Headless.Until(() => !page.IsBusy);

        Assert.Equal("The printer could not be reached. No route to host", page.Message);
        Assert.Empty(setup.Store.Secrets);
    });

    [Fact]
    public Task TheExampleOfTheProgramIsOneOfTheSystemTheWidgetRunsOn() => Headless.Run(() =>
    {
        var (_, _, view) = Show(new Setup());

        Assert.Equal(
            OperatingSystem.IsWindows() ? @"~\bin\print-file.exe" : "~/bin/print-file",
            view.FindControl<TextBox>("ProgramBox")!.PlaceholderText);
    });

    [Fact]
    public Task RemovingThePrinterForgetsItsCode() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var session = await setup.ConnectAsync();
        var (window, page, _) = Show(setup);

        window.Click(window.ButtonWith("Remove printer"));
        await Headless.Until(() => session.IsDisposed);

        Assert.Empty(setup.Store.Secrets);
        Assert.Null(setup.ViewModel.Status);
        Assert.False(page.IsStored);
    });

    [Fact]
    public Task ThePrintProgramIsStoredOnlyWhenBothFieldsCanWork_WithoutReconnecting() => Headless.Run(async () =>
    {
        using var folder = new TempFolder();
        var program = folder.Program("print-file");
        var setup = new Setup();
        var first = await setup.ConnectAsync();
        var (window, page, view) = Show(setup);
        var programBox = view.FindControl<TextBox>("ProgramBox")!;
        var argumentBox = view.FindControl<TextBox>("StartArgumentBox")!;

        // Each field is stored when it is left.
        window.Click(programBox);
        programBox.Text = folder.File("missing");
        window.Click(argumentBox);
        Assert.Contains("no file", page.ProgramMessage);
        window.Click(programBox);
        programBox.Text = program;
        window.Click(argumentBox);
        Assert.Contains("argument", page.ProgramMessage);
        Assert.True(page.IsProgramProblem);
        Assert.False(setup.Source.Current.CanStartPrints);

        argumentBox.Text = " --yes ";
        window.Click(programBox);

        Assert.Equal((program, "--yes"), (setup.Source.Current.PrintProgram, setup.Source.Current.PrintStartArgument));
        Assert.False(page.IsProgramProblem);
        Assert.True(setup.ViewModel.Print.IsAvailable);
        Assert.False(first.IsDisposed);

        // Connecting again keeps the program, removing the printer forgets it.
        await page.Initialization;
        window.Click(window.ButtonWith("Connect"));
        await Headless.Until(() => page.Message.StartsWith("Stored", StringComparison.Ordinal) && setup.ViewModel.IsConnected);
        Assert.True(setup.Source.Current.CanStartPrints);

        programBox.Text = argumentBox.Text = string.Empty;
        page.StoreProgramCommand.Execute(null);
        Assert.False(setup.ViewModel.Print.IsAvailable);

        page.PrintProgram = program;
        page.PrintStartArgument = "--yes";
        page.StoreProgramCommand.Execute(null);
        page.RemoveCommand.Execute(null);
        Headless.Settle();
        Assert.False(setup.Source.Current.CanStartPrints);
        Assert.Equal(string.Empty, programBox.Text);
        await setup.ViewModel.StopAsync();
    });

    [Fact]
    public Task AnEditOfTheProgramInTheSettingsFile_LeavesTheConnectionAlone() => Headless.Run(async () =>
    {
        var setup = new Setup();
        var first = await setup.ConnectAsync();

        setup.Store.Save("printer", Sample.Settings with { PrintProgram = "/opt/print-file", PrintStartArgument = "--yes" });
        setup.Store.EditFile();
        Headless.Settle();

        Assert.False(first.IsDisposed);
        Assert.True(setup.ViewModel.Print.IsAvailable);
        await setup.ViewModel.StopAsync();
    });
}
