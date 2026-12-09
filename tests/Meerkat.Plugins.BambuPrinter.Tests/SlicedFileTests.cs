using Meerkat.Plugins.BambuPrinter.Printing;

namespace Meerkat.Plugins.BambuPrinter.Tests;

public sealed class SlicedFileTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void TimeWeightAndMaterialsComeFromTheSliceInfo()
    {
        var file = SlicedFile.Read(_folder.Sliced(sliceInfo: TempFolder.SliceInfo(5100, "25.34", "PLA", "PETG")));

        Assert.Equal("bracket_v3.3mf", file.Name);
        Assert.Equal(TimeSpan.FromMinutes(85), file.Duration);
        Assert.Equal(25.34, file.Grams);
        Assert.Equal(["PLA", "PETG"], file.Materials);
        Assert.Equal(1, file.Plates);
        Assert.Equal("1 h 25 min · 25.3 g · PLA + PETG", file.Facts);
        Assert.Equal(SlicedFile.Hash(file.FullPath), file.Sha256);
    }

    [Theory]
    [InlineData("; model printing time: 1h 2m 3s; total estimated time: 1h 10m 5s\n; total filament weight [g] : 3.70,1.30\n; filament_type = PETG;PETG\n", 4205, 5.0, "PETG")]
    [InlineData("; model printing time: 1d 1m 0s\n; total filament used [g] = 12.5\n", 86460, 12.5, null)]
    public void WithoutSliceInfo_TheHeadOfTheGcodeIsRead(string gcode, int seconds, double grams, string? material)
    {
        var file = SlicedFile.Read(_folder.Zip("part.3mf", ("Metadata/plate_1.gcode", gcode)));

        Assert.Equal(TimeSpan.FromSeconds(seconds), file.Duration);
        Assert.Equal(grams, file.Grams!.Value, 0.001);
        Assert.Equal(material is null ? [] : [material], file.Materials);
    }

    [Fact]
    public void WhatTheFileDoesNotSayIsSaidToBeUnknown()
    {
        var file = SlicedFile.Read(_folder.Zip("part.3mf", ("Metadata/plate_1.gcode", "G28\n"), ("Metadata/slice_info.config", "<config><broken>")));

        Assert.Equal("print time unknown · filament amount unknown · material unknown", file.Facts);
    }

    [Fact]
    public void ASliceInfoWithADocumentTypeIsNotTaken()
    {
        var info = "<?xml version=\"1.0\"?><!DOCTYPE config [<!ENTITY x \"y\">]>" + TempFolder.SliceInfo()[38..];

        Assert.Null(SlicedFile.Read(_folder.Sliced(sliceInfo: info)).Duration);
    }

    [Fact]
    public void SeveralPlatesAreCounted() => Assert.Equal(3, SlicedFile.Read(_folder.Sliced(plates: 3)).Plates);

    [Fact]
    public void WhatCannotBePrintedIsRefusedWithAReason()
    {
        string Refusal(string path) => Assert.Throws<SlicedFileException>(() => SlicedFile.Read(path)).Message;

        Assert.Contains("not sliced", Refusal(_folder.Zip("model.3mf", ("3D/3dmodel.model", "<model/>"))));
        Assert.Contains("first plate", Refusal(_folder.Zip("second.3mf", ("Metadata/plate_2.gcode", "G28"))));
        Assert.Contains("Only sliced .3mf", Refusal(_folder.File("part.stl")));
        Assert.Contains("cannot be read", Refusal(_folder.File("missing.3mf")));
        File.WriteAllText(_folder.File("text.3mf"), "no archive");
        Assert.Contains("cannot be read as a .3mf", Refusal(_folder.File("text.3mf")));
    }

    [Theory]
    [InlineData("it's.3mf")]
    [InlineData("a$(reboot).3mf")]
    [InlineData("a`b`.3mf")]
    [InlineData("two\nlines.3mf")]
    [InlineData("a\"b.3mf")]
    public void ANameThatACommandLineCouldTakeApartIsRefused(string name) =>
        // The name is looked at before the file is opened: some of these cannot be the name of a file on Windows.
        Assert.Contains("Rename the file", Assert.Throws<SlicedFileException>(() => SlicedFile.Read(_folder.File(name))).Message);
}
