using DumpiresUnexplainedDischarges.Core;
using Xunit;

namespace DumpiresUnexplainedDischarges.Tests;

public class SkylineImportSettingsTests
{
    [Fact]
    public void DefaultsAreTheNov2026Settings()
    {
        var args = new SkylineImportSettings().SettingsArgs();
        Assert.Contains("--instrument-min-mz=250", args);
        Assert.Contains("--instrument-max-mz=2000", args);
        Assert.Contains("--library-match-tolerance=0.05mz", args);
        Assert.Contains("--library-product-ions=12", args);
        Assert.Contains("--library-min-product-ions=4", args);
        Assert.Contains("--library-pick-product-ions=filter", args);
        Assert.Contains("--tran-product-start-ion=ion 3", args);
        Assert.Contains("--full-scan-isolation-scheme=Results only", args);
        Assert.Contains("--full-scan-precursor-threshold=5", args);
        Assert.Contains("--full-scan-precursor-res=25", args);
        Assert.Contains("--full-scan-product-res=25", args);
        Assert.Contains("--full-scan-rt-filter=ms2_ids", args);
        Assert.Contains("--full-scan-rt-filter-tolerance=5", args);
    }

    [Fact]
    public void NumbersUseInvariantCulture()
    {
        var old = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            var args = new SkylineImportSettings { IonMatchTolMz = 0.025, RtWindowMin = 2.5 }.SettingsArgs();
            Assert.Contains("--library-match-tolerance=0.025mz", args);
            Assert.Contains("--full-scan-rt-filter-tolerance=2.5", args);
        }
        finally { Thread.CurrentThread.CurrentCulture = old; }
    }

    [Fact]
    public void ImportPutsEveryFileInOneReplicate()
    {
        var args = SkylineImportSettings.ImportArgs(new[] { @"C:\d\a.mzML", @"C:\d\b.mzML" }, " GPF ");
        Assert.Equal(new[] { @"--import-file=C:\d\a.mzML", @"--import-file=C:\d\b.mzML", "--import-replicate-name=GPF" }, args);
    }

    [Theory]
    [InlineData("", @"C:\out\run_GPF_features.sky")]
    [InlineData(@"D:\x\mine", @"D:\x\mine.sky")]
    [InlineData(@"D:\x\mine.sky", @"D:\x\mine.sky")]
    public void DocumentPath(string given, string expected) =>
        Assert.Equal(expected, new SkylineImportSettings { DocumentPath = given }.ResolveDocumentPath(@"C:\out", "run"));

    [Fact]
    public void ValidateRejectsBadValues()
    {
        Assert.Throws<InvalidOperationException>(() => new SkylineImportSettings { ReplicateName = " " }.Validate());
        Assert.Throws<InvalidOperationException>(() => new SkylineImportSettings { MinMz = 2000, MaxMz = 250 }.Validate());
        Assert.Throws<InvalidOperationException>(() => new SkylineImportSettings { MinLibraryIons = 13 }.Validate());
        new SkylineImportSettings().Validate();
    }

    [Fact]
    public void ErrorLinesAreFound()
    {
        Assert.Empty(SkylineImportSettings.Errors("Saving file...\r\nFile x.sky saved.\r\n"));
        Assert.Equal(new[] { "Error: The file y does not exist." },
                     SkylineImportSettings.Errors("Opening...\r\nError: The file y does not exist.\r\n"));
    }

    [Fact]
    public void OldSettingsFileWithoutImportGetsDefaults()
    {
        string f = Path.GetTempFileName();
        try
        {
            File.WriteAllText(f, "{\"RunName\":\"x\"}");
            var t = ToolSettings.Load(f);
            Assert.True(t.Import.Enabled);
            Assert.Equal("GPF", t.Import.ReplicateName);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void BlankDocumentHasNoLibraryAndNoTargets()
    {
        var x = System.Xml.Linq.XDocument.Parse(BlankDocument.Sky);
        Assert.Equal("srm_settings", x.Root!.Name.LocalName);
        Assert.Empty(x.Descendants("bibliospec_lite_library"));
        Assert.Empty(x.Descendants("peptide_list"));
        Assert.Empty(x.Descendants("measured_results"));
        Assert.Single(x.Descendants("settings_summary"));
    }
}
