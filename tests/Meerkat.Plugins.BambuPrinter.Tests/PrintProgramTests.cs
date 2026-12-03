using System.Collections.Concurrent;
using System.Diagnostics;
using Meerkat.Plugins.BambuPrinter.Printing;

namespace Meerkat.Plugins.BambuPrinter.Tests;

/// <summary>The real runner, with small shell scripts of the test. None of them reaches anything.</summary>
public sealed class PrintProgramTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly ConcurrentQueue<string> _lines = new();

    public void Dispose() => _folder.Dispose();

    private Task<int> RunAsync(string script, CancellationToken cancellationToken, params string[] arguments) =>
        new ProcessPrintProgram().RunAsync(script, arguments, _lines.Enqueue, cancellationToken);

    [Fact]
    public async Task ArgumentsArriveAsTheyAre_AsNoShellReadsThem()
    {
        var script = _folder.Script("print-file", "for argument in \"$@\"; do echo \"[$argument]\"; done\necho oops >&2\nexit 3");
        var marker = _folder.File("marker");

        var exit = await RunAsync(script, CancellationToken.None, "/tmp/my part; touch " + marker + " $(id) *.3mf", "--yes");

        Assert.Equal(3, exit);
        Assert.Contains("[/tmp/my part; touch " + marker + " $(id) *.3mf]", _lines);
        Assert.Contains("[--yes]", _lines);
        Assert.Contains("oops", _lines);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task AQuestionOfTheProgramReadsTheEndOfItsInput_AndNeighboursAreFound()
    {
        _folder.Script("helper-next-to-it", "echo helped");
        var script = _folder.Script("print-file", "if read answer; then echo answered; else echo nobody; fi\nhelper-next-to-it");

        Assert.Equal(0, await RunAsync(script, CancellationToken.None));

        Assert.Equal(["nobody", "helped"], _lines);
    }

    [Fact]
    public async Task AHelperLeftRunningDoesNotHoldUpTheEnd()
    {
        var script = _folder.Script("print-file", "sleep 20 &\necho done");
        var clock = Stopwatch.StartNew();

        Assert.Equal(0, await RunAsync(script, CancellationToken.None));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10));
        Assert.Contains("done", _lines);
    }

    [Fact]
    public async Task Cancelling_EndsTheProgramAndWhatItStarted()
    {
        var marker = _folder.File("marker");
        var script = _folder.Script("print-file", "echo begun\nsh -c 'sleep 1; touch \"$0\"' \"$1\"\n");
        using var cancel = new CancellationTokenSource();
        var run = RunAsync(script, cancel.Token, marker);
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
        Assert.Contains("no file", PrintProgramPath.Problem(_folder.File("missing")));
        Assert.Contains("not executable", PrintProgramPath.Problem(_folder.File("plain")));
        Assert.Null(PrintProgramPath.Problem(_folder.Script("print-file", "true")));
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "bin/print-file"),
            PrintProgramPath.Expand("~/bin/print-file"));
    }
}
