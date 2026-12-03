using System.IO.Compression;
using System.Text;

namespace Meerkat.Plugins.BambuPrinter.Tests;

/// <summary>A folder of one test with made-up sliced files and programs in it.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("bambu-printer-test-").FullName;

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public static string SliceInfo(int seconds = 5100, string grams = "25.34", params string[] materials) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?><config><plate>"
        + "<metadata key=\"index\" value=\"1\"/>"
        + $"<metadata key=\"prediction\" value=\"{seconds}\"/>"
        + $"<metadata key=\"weight\" value=\"{grams}\"/>"
        + string.Concat((materials.Length == 0 ? ["PLA"] : materials).Select((type, index) => $"<filament id=\"{index + 1}\" type=\"{type}\" used_g=\"1\"/>"))
        + "</plate></config>";

    public string Sliced(string name = "bracket_v3.3mf", string? sliceInfo = null, string gcode = "; HEADER_BLOCK_START\nG28\n", int plates = 1)
    {
        var entries = new List<(string, string)> { ("Metadata/slice_info.config", sliceInfo ?? SliceInfo()) };
        entries.AddRange(Enumerable.Range(1, plates).Select(plate => ($"Metadata/plate_{plate}.gcode", gcode)));
        return Zip(name, [.. entries]);
    }

    public string Zip(string name, params (string Entry, string Content)[] entries)
    {
        var path = File(name);
        System.IO.File.Delete(path);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, content) in entries)
        {
            using var stream = archive.CreateEntry(entry).Open();
            stream.Write(Encoding.UTF8.GetBytes(content));
        }

        return path;
    }

    /// <summary>A shell script that can be run.</summary>
    public string Script(string name, string body)
    {
        var path = File(name);
        System.IO.File.WriteAllText(path, "#!/bin/sh\n" + body.ReplaceLineEndings("\n") + "\n");
        if (!OperatingSystem.IsWindows())
        {
            System.IO.File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
