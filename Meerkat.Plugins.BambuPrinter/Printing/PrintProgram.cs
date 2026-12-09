using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Meerkat.Plugins.BambuPrinter.Printing;

/// <summary>
/// The program of the user that starts prints. Run with a sliced file alone it only prepares and tells about
/// it; with the file and the start argument it uploads the file and starts the print.
/// </summary>
public interface IPrintProgram
{
    /// <summary>Runs the program and hands over what it writes, line by line, from any thread.</summary>
    /// <returns>The exit code.</returns>
    /// <exception cref="PrintProgramException">The program could not be run.</exception>
    /// <exception cref="OperationCanceledException">It was cancelled, and the program ended by force.</exception>
    Task<int> RunAsync(string path, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken cancellationToken);
}

public sealed class PrintProgramException(string message, Exception? inner = null) : Exception(message, inner);

public static class PrintProgramPath
{
    // On Windows a program is what ends in one of these. A script ("print-file.cmd") is started by cmd.exe,
    // which reads the arguments once more: that is a shell, and the program is never run through one.
    private static readonly string[] WindowsProgramEndings = [".exe", ".com"];

    /// <summary>
    /// "~/" stands for the home folder, as there is no shell to say so; on Windows "~\" does too. There, a name
    /// without the ending of a program stands for the file that has one, as the shell of Windows takes it.
    /// </summary>
    public static string Expand(string path)
    {
        var full = path.StartsWith("~/", StringComparison.Ordinal) || (OperatingSystem.IsWindows() && path.StartsWith("~\\", StringComparison.Ordinal))
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..])
            : path;
        return OperatingSystem.IsWindows() && !File.Exists(full)
            ? WindowsProgramEndings.Select(ending => full + ending).FirstOrDefault(File.Exists) ?? full
            : full;
    }

    /// <summary>Why the program cannot be run; null if it can.</summary>
    public static string? Problem(string path)
    {
        var full = Expand(path);
        if (!Path.IsPathFullyQualified(full))
        {
            return OperatingSystem.IsWindows()
                ? "Enter the full path of the program, for example ~\\bin\\print-file.exe."
                : "Enter the full path of the program, for example ~/bin/print-file.";
        }

        if (!File.Exists(full))
        {
            return "There is no file at the path of the program.";
        }

        if (OperatingSystem.IsWindows())
        {
            return WindowsProgramEndings.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase)
                ? null
                : "The program has to be an .exe or .com file. A script would be started through cmd.exe, which reads the arguments once more.";
        }

        const UnixFileMode Executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return (File.GetUnixFileMode(full) & Executable) == 0 ? "The program is not executable." : null;
    }
}

/// <summary>Runs the program itself, never through a shell: every argument arrives as it is.</summary>
public sealed class ProcessPrintProgram : IPrintProgram
{
    // A helper left running in the background keeps the pipes open; what it writes is not waited for.
    private static readonly TimeSpan OutputAfterExit = TimeSpan.FromSeconds(2);

    public async Task<int> RunAsync(string path, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        // A script may call others that lie next to it, in a folder a desktop session does not search.
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
        {
            info.Environment["PATH"] = info.Environment.TryGetValue("PATH", out var known) && !string.IsNullOrEmpty(known)
                ? $"{known}{Path.PathSeparator}{folder}"
                : folder;
        }

        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new PrintProgramException($"The program could not be run. {exception.Message}", exception);
        }

        // Nobody is there to answer a question; a program that asks one reads the end of its input.
        process.StandardInput.Close();
        var isDone = false;
        void Hand(string line)
        {
            if (!Volatile.Read(ref isDone))
            {
                onLine(line);
            }
        }

        var output = Task.WhenAll(ReadAsync(process.StandardOutput, Hand), ReadAsync(process.StandardError, Hand));
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref isDone, true);
            Kill(process);
            throw;
        }

        await Task.WhenAny(output, Task.Delay(OutputAfterExit, CancellationToken.None)).ConfigureAwait(false);
        Volatile.Write(ref isDone, true);
        return process.ExitCode;
    }

    private static async Task ReadAsync(StreamReader reader, Action<string> onLine)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                onLine(line);
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // The program is gone, and its output with it.
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or AggregateException)
        {
            // It ended by itself meanwhile.
        }
    }
}
