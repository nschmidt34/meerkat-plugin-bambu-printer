namespace Meerkat.Plugins.BambuPrinter.Tests;

/// <summary>Where the stand-in program lies: next to the tests, built with them, the same on every system.</summary>
internal static class TestTool
{
    private const string Name = "Meerkat.Plugins.BambuPrinter.TestTool";

    public static string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, Name + Extension);

    public static string Extension => OperatingSystem.IsWindows() ? ".exe" : string.Empty;

    /// <summary>Puts the program with everything it needs into a folder, under the name of a program the user has.</summary>
    public static string CopyTo(string folder, string fileName)
    {
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, Name + ".*").Where(file => file != Path))
        {
            File.Copy(file, System.IO.Path.Combine(folder, System.IO.Path.GetFileName(file)), true);
        }

        var copy = System.IO.Path.Combine(folder, fileName + Extension);
        File.Copy(Path, copy, true);
        return copy;
    }
}
