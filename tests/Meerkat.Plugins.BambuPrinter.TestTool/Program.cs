using System.Diagnostics;

// A stand-in for the program of the user that starts prints. It is the same on every system, instead of
// sh, echo, read and sleep, which are not on every system. It touches no printer and starts no print.
// Without a command it prints "helped", as the helper that lies next to the program does.
switch (args.FirstOrDefault())
{
    case "args":
        foreach (var argument in args.Skip(1))
        {
            Console.Out.Write($"[{argument}]\n");
        }

        Console.Error.Write("oops\n");
        return 3;
    case "ask":
        // Nobody answers: standard input ends at once. Then the helper next to this program is called
        // by its name alone, as a script of the user calls the tools it lies with.
        Console.Out.Write(Console.In.ReadLine() is null ? "nobody\n" : "answered\n");
        Console.Out.Flush();
        using (var helper = Process.Start(new ProcessStartInfo("helper-next-to-it") { UseShellExecute = false }))
        {
            helper!.WaitForExit();
        }

        break;
    case "path":
        Console.Out.Write($"{Environment.GetEnvironmentVariable("PATH")}\n");
        break;
    case "leave":
        // Starts a program (the one named by the next argument, so that no file of the test is held open)
        // that keeps the output open for longer than this one lives. Standard input is redirected so that
        // the other two streams are handed on to it on every system.
        using (var left = Process.Start(new ProcessStartInfo(args[1], ["sleep", "8"])
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
        }))
        {
            left!.StandardInput.Close();
        }

        Console.Out.Write("done\n");
        break;
    case "begin":
        // Starts a program that touches a file after a while, says that it has begun, and waits for it. The
        // program is started first: a test that ends this one as soon as it has begun must find it in the tree.
        using (var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["touch-later", args[1]])
        {
            UseShellExecute = false,
        }))
        {
            Console.Out.Write("begun\n");
            Console.Out.Flush();
            child!.WaitForExit();
        }

        break;
    case "touch-later":
        Thread.Sleep(TimeSpan.FromSeconds(1));
        File.WriteAllText(args[1], "late");
        break;
    case "sleep":
        Thread.Sleep(TimeSpan.FromSeconds(double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture)));
        break;
    default:
        Console.Out.Write("helped\n");
        break;
}

return 0;
