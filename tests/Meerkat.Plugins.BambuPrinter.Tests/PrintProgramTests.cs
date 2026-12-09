using System.Collections.Concurrent;
using System.Diagnostics;
using Meerkat.Plugins.BambuPrinter.Printing;

namespace Meerkat.Plugins.BambuPrinter.Tests;

/// <summary>The real runner, with a program of the test that is the same on every system. It reaches nothing.</summary>
public sealed class PrintProgramTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly ConcurrentQueue<string> _lines = new();

    public void Dispose() => _folder.Dispose();

    private Task<int> RunAsync(string program, CancellationToken cancellationToken, params string[] arguments) =>
        new ProcessPrintProgram().RunAsync(program, arguments, _lines.Enqueue, cancellationToken);

    [Fact]
    public async Task ArgumentsArriveAsTheyAre_AsNoShellReadsThem()
    {
        var program = _folder.Program("print-file");
        var marker = _folder.File("marker");

        var exit = await RunAsync(program, CancellationToken.None, "args", "/tmp/my part; touch " + marker + " $(id) %PATH% *.3mf", "--yes");

        Assert.Equal(3, exit);
        Assert.Contains("[/tmp/my part; touch " + marker + " $(id) %PATH% *.3mf]", _lines);
        Assert.Contains("[--yes]", _lines);
        Assert.Contains("oops", _lines);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task AQuestionOfTheProgramReadsTheEndOfItsInput_AndNeighboursAreFound()
    {
        TestTool.CopyTo(_folder.Path, "helper-next-to-it");
        var program = _folder.Program("print-file");

        Assert.Equal(0, await RunAsync(program, CancellationToken.None, "ask"));

        Assert.Equal(["nobody", "helped"], _lines);
    }

    [Fact]
    public async Task TheFolderOfTheProgramComesLastInThePath()
    {
        var program = _folder.Program("print-file");

        Assert.Equal(0, await RunAsync(program, CancellationToken.None, "path"));

        var folders = Assert.Single(_lines).Split(Path.PathSeparator);
        Assert.Equal(_folder.Path, folders[^1]);
        Assert.True(folders.Length > 1);
    }

    [Fact]
    public async Task AHelperLeftRunningDoesNotHoldUpTheEnd()
    {
        var program = _folder.Program("print-file");
        var clock = Stopwatch.StartNew();

        Assert.Equal(0, await RunAsync(program, CancellationToken.None, "leave", TestTool.Path));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(6));
        Assert.Contains("done", _lines);
    }

    [Fact]
    public async Task Cancelling_EndsTheProgramAndWhatItStarted()
    {
        var marker = _folder.File("marker");
        var program = _folder.Program("print-file");
        using var cancel = new CancellationTokenSource();
        var run = RunAsync(program, cancel.Token, "begin", marker);
        var clock = Stopwatch.StartNew();
        while (!_lines.Contains("begun"))
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10));
            await Task.Delay(5);
        }

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await Task.Delay(1500);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task AProgramThatCannotBeRunIsSaid()
    {
        File.WriteAllText(_folder.File("plain"), "not a program");

        await Assert.ThrowsAsync<PrintProgramException>(() => RunAsync(_folder.File("plain"), CancellationToken.None));
        await Assert.ThrowsAsync<PrintProgramException>(() => RunAsync(_folder.File("missing"), CancellationToken.None));
    }

    [Fact]
    public void ThePathIsCheckedBeforeItIsStored()
    {
        File.WriteAllText(_folder.File("plain"), "not a program");

        Assert.Contains("full path", PrintProgramPath.Problem("print-file"));
        Assert.Contains("full path", PrintProgramPath.Problem(OperatingSystem.IsWindows() ? "\\bin\\print-file.exe" : "bin/print-file"));
        Assert.Contains("no file", PrintProgramPath.Problem(_folder.File("missing")));
        Assert.NotNull(PrintProgramPath.Problem(_folder.File("plain")));
        Assert.Null(PrintProgramPath.Problem(_folder.Program("print-file")));
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "bin/print-file"),
            PrintProgramPath.Expand("~/bin/print-file"));
    }

    [Fact]
    public void OnLinux_AFileIsAProgramOnlyWhereItCanBeExecuted()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        File.WriteAllText(_folder.File("plain"), "not a program");

        Assert.Contains("not executable", PrintProgramPath.Problem(_folder.File("plain")));
        Assert.Equal("~\\bin", PrintProgramPath.Expand("~\\bin"));
    }

    // A script would be started by cmd.exe, which reads the arguments again: against "never through a shell".
    [Fact]
    public void OnWindows_AProgramHasToBeAnExecutable_NotAScript_AndTheEndingMayBeLeftOut()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        File.WriteAllText(_folder.File("script.cmd"), "@echo off\r\n");
        File.WriteAllText(_folder.File("script.bat"), "@echo off\r\n");
        File.WriteAllText(_folder.File("notes.txt"), "text");
        var program = _folder.Program("print-file");
        var withoutEnding = program[..^".exe".Length];

        Assert.Contains(".exe", PrintProgramPath.Problem(_folder.File("script.cmd")));
        Assert.Contains(".exe", PrintProgramPath.Problem(_folder.File("script.bat")));
        Assert.Contains(".exe", PrintProgramPath.Problem(_folder.File("notes.txt")));
        Assert.Null(PrintProgramPath.Problem(program));
        Assert.Null(PrintProgramPath.Problem(withoutEnding));
        Assert.Equal(program, PrintProgramPath.Expand(withoutEnding));
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "bin\\print-file"),
            PrintProgramPath.Expand("~\\bin\\print-file"));
    }
}
