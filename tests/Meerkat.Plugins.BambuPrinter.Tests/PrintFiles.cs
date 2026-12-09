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

    /// <summary>A program that can be run, named as a program of the user is; the same on every system.</summary>
    public string Program(string name) => TestTool.CopyTo(Path, name);

    public void Dispose()
    {
        // Windows keeps the file of a program that is just ending, or that was ended by force, for a moment.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(Path, recursive: true);
                return;
            }
            catch (Exception exception) when (attempt < 50 && exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}
