using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Meerkat.Plugins.BambuPrinter.Printing;

public sealed class SlicedFileException(string message) : Exception(message);

/// <summary>What a sliced .3mf file says about its print.</summary>
/// <param name="Sha256">Of the whole file: a file that changed is not the one that was agreed to.</param>
/// <param name="Materials">One entry for every filament the print uses; empty if the file does not say.</param>
/// <param name="Plates">How many sliced plates the file holds.</param>
public sealed partial record SlicedFile(
    string FullPath,
    string Name,
    string Sha256,
    TimeSpan? Duration,
    double? Grams,
    IReadOnlyList<string> Materials,
    int Plates)
{
    private const long MaxBytes = 1L << 30;
    private const int MaxInfoBytes = 1 << 20;
    private const int GcodeHeadBytes = 400_000;
    private const string FirstPlate = "Metadata/plate_1.gcode";

    // Programs behind the print program may put the name into a command line of their own.
    private const string RefusedInNames = "'\"\\`$";

    /// <summary>"1 h 25 min · 25.3 g · PLA", with what the file says.</summary>
    public string Facts => string.Join(" · ", new[]
    {
        Duration is { } time ? Describe(time) : "print time unknown",
        Grams is { } grams ? string.Create(CultureInfo.InvariantCulture, $"{grams:0.#} g") : "filament amount unknown",
        Materials.Count > 0 ? string.Join(" + ", Materials) : "material unknown",
    });

    /// <exception cref="SlicedFileException">It is no file that can be printed; the message says why.</exception>
    public static SlicedFile Read(string path)
    {
        var name = Path.GetFileName(path);
        if (!name.EndsWith(".3mf", StringComparison.OrdinalIgnoreCase))
        {
            throw new SlicedFileException("Only sliced .3mf files can be printed.");
        }

        if (name.Any(character => char.IsControl(character) || RefusedInNames.Contains(character)))
        {
            throw new SlicedFileException("Rename the file first: its name holds a quote, a backslash, a $ or the like, which a program may not take literally.");
        }

        try
        {
            var full = Path.GetFullPath(path);
            using var stream = File.OpenRead(full);
            if (stream.Length > MaxBytes)
            {
                throw new SlicedFileException("The file is larger than 1 GB.");
            }

            var sha256 = Convert.ToHexString(SHA256.HashData(stream));
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var plates = archive.Entries.Count(entry => PlateName().IsMatch(entry.FullName));
            var gcode = archive.GetEntry(FirstPlate)
                ?? throw new SlicedFileException(plates == 0
                    ? "The file is not sliced: it holds no G-code. Slice it and export the sliced file."
                    : "The file holds no sliced first plate.");

            var (duration, grams, materials) = FromSliceInfo(archive);
            var head = Head(gcode, GcodeHeadBytes);
            duration ??= Time(head);
            grams ??= Weight(head);
            if (materials.Count == 0 && MaterialLine().Match(head) is { Success: true } match
                && match.Groups[1].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToList() is [var only])
            {
                materials = [Clean(only)];
            }

            return new SlicedFile(full, name, sha256, duration, grams, materials, plates);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            throw new SlicedFileException("The file cannot be read as a .3mf file.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new SlicedFileException($"The file cannot be read. {exception.Message}");
        }
    }

    /// <summary>The hash of the file as it is now; null if it cannot be read.</summary>
    public static string? Hash(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return stream.Length > MaxBytes ? null : Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string Describe(TimeSpan time)
    {
        var minutes = (int)Math.Round(time.TotalMinutes);
        return minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60:00} min";
    }

    private static (TimeSpan? Duration, double? Grams, IReadOnlyList<string> Materials) FromSliceInfo(ZipArchive archive)
    {
        if (archive.GetEntry("Metadata/slice_info.config") is not { } entry)
        {
            return (null, null, []);
        }

        try
        {
            using var reader = XmlReader.Create(
                new StringReader(Head(entry, MaxInfoBytes)),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var plates = XDocument.Load(reader).Descendants("plate").ToList();
            var plate = plates.FirstOrDefault(candidate => Metadata(candidate, "index") == "1") ?? plates.FirstOrDefault();
            if (plate is null)
            {
                return (null, null, []);
            }

            var seconds = Number(Metadata(plate, "prediction"));
            var weight = Number(Metadata(plate, "weight"));
            return (
                seconds is > 0 and < 10_000_000 ? TimeSpan.FromSeconds(seconds.Value) : null,
                weight > 0 ? weight : null,
                [.. plate.Elements("filament").Select(filament => Clean((string?)filament.Attribute("type") ?? string.Empty)).Where(type => type.Length > 0)]);
        }
        catch (XmlException)
        {
            return (null, null, []);
        }
    }

    private static string? Metadata(XElement plate, string key) =>
        (string?)plate.Elements("metadata").FirstOrDefault(element => (string?)element.Attribute("key") == key)?.Attribute("value");

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;

    // The material is shown to the user, so nothing but a short, plain word is taken from the file.
    private static string Clean(string material) =>
        new([.. material.Where(character => !char.IsControl(character)).Take(24)]);

    private static string Head(ZipArchiveEntry entry, int bytes)
    {
        using var stream = entry.Open();
        var buffer = new byte[bytes];
        var read = stream.ReadAtLeast(buffer, bytes, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    // "; model printing time: 1h 2m 3s; total estimated time: 1h 10m 5s"
    private static TimeSpan? Time(string head)
    {
        var match = TotalTimeLine().Match(head);
        if (!match.Success)
        {
            match = ModelTimeLine().Match(head);
        }

        if (!match.Success)
        {
            return null;
        }

        var total = TimeSpan.Zero;
        foreach (Match part in TimePart().Matches(match.Groups[1].Value))
        {
            var value = int.Parse(part.Groups[1].Value, CultureInfo.InvariantCulture);
            total += part.Groups[2].Value switch
            {
                "d" => TimeSpan.FromDays(value),
                "h" => TimeSpan.FromHours(value),
                "m" => TimeSpan.FromMinutes(value),
                _ => TimeSpan.FromSeconds(value),
            };
        }

        return total > TimeSpan.Zero ? total : null;
    }

    // One value per filament, separated by commas.
    private static double? Weight(string head)
    {
        var match = WeightLine().Match(head);
        if (!match.Success)
        {
            return null;
        }

        var sum = match.Groups[1].Value.Split(',').Sum(value => Number(value.Trim()) ?? 0);
        return sum > 0 ? sum : null;
    }

    [GeneratedRegex(@"^Metadata/plate_[0-9]{1,3}\.gcode$")]
    private static partial Regex PlateName();

    [GeneratedRegex(@"total estimated time: ([0-9dhms ]{1,40})", RegexOptions.None, 1000)]
    private static partial Regex TotalTimeLine();

    [GeneratedRegex(@"^; model printing time: ([0-9dhms ]{1,40})", RegexOptions.Multiline, 1000)]
    private static partial Regex ModelTimeLine();

    [GeneratedRegex(@"([0-9]{1,6})([dhms])")]
    private static partial Regex TimePart();

    [GeneratedRegex(@"^; total filament (?:weight \[g\] :|used \[g\] =) *([0-9., ]{1,200})", RegexOptions.Multiline, 1000)]
    private static partial Regex WeightLine();

    [GeneratedRegex(@"^; filament_type = *([^\r\n]{1,200})", RegexOptions.Multiline, 1000)]
    private static partial Regex MaterialLine();
}
