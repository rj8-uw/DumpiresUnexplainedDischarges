using System.Xml.Linq;
using DumpiresUnexplainedDischarges.Core;
using Xunit;

namespace DumpiresUnexplainedDischarges.Tests;

public class DocumentWorkflowTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ufm_docwf_" + Guid.NewGuid().ToString("N"));

    public DocumentWorkflowTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Sky(string name, params string[] files)
    {
        string p = Path.Combine(_dir, name);
        var reps = files.Select(f => new XElement("replicate",
            new XElement("sample_file", new XAttribute("id", Path.GetFileNameWithoutExtension(f)), new XAttribute("file_path", f))));
        new XDocument(new XElement("srm_settings", new XElement("measured_results", reps))).Save(p);
        return p;
    }

    private string Data(string name)
    {
        string p = Path.Combine(_dir, name);
        File.WriteAllText(p, "");
        return p;
    }

    private string FakeSkylineDir()
    {
        string d = Path.Combine(_dir, "skyline");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "SkylineCmd.exe"), "");
        File.WriteAllText(Path.Combine(d, "msconvert.exe"), "");
        return d;
    }

    [Fact]
    public void DataFilesComeFromFeatureDocument()
    {
        var f = Sky("hk.sky", @"C:\raw\a.mzML", @"C:\raw\b.mzML");
        var d = Sky("dn.sky", @"D:\other\a.mzML", @"D:\other\b.mzML");
        var (files, warnings) = DocumentWorkflow.DataFiles(f, d);
        Assert.Equal(new[] { @"C:\raw\a.mzML", @"C:\raw\b.mzML" }, files);
        Assert.Empty(warnings);   // same file names in another folder: no warning
    }

    [Fact]
    public void DifferentFileListsWarn()
    {
        var f = Sky("hk.sky", @"C:\raw\a.mzML", @"C:\raw\b.mzML");
        var d = Sky("dn.sky", @"C:\raw\a.mzML", @"C:\raw\c.mzML");
        var (_, warnings) = DocumentWorkflow.DataFiles(f, d);
        string w = Assert.Single(warnings);
        Assert.Contains("Only in MS1 Feature Detection: b.mzML", w);
        Assert.Contains("Only in DIA-NN: c.mzML", w);
    }

    [Fact]
    public void DataFilesFallBackToDiannDocument()
    {
        var d = Sky("dn.sky", @"C:\raw\a.mzML");
        var (files, _) = DocumentWorkflow.DataFiles(null, d);
        Assert.Equal(new[] { @"C:\raw\a.mzML" }, files);
    }

    [Fact]
    public void NoDocumentIsAnError() =>
        Assert.Throws<InvalidOperationException>(() => DocumentWorkflow.DataFiles(null, null));

    [Fact]
    public void DocumentWithoutResultsIsAnError() =>
        Assert.Throws<InvalidOperationException>(() => DocumentWorkflow.DataFiles(Sky("empty.sky"), null));

    [Theory]
    [InlineData(@"C:\x\Nov2026_GPF_peptides.sky", "Nov2026_GPF")]
    [InlineData(@"C:\x\Nov2026_GPF.sky", "Nov2026_GPF")]
    [InlineData(@"C:\x\lib.blib", "lib")]
    public void DefaultRunName(string input, string expected) =>
        Assert.Equal(expected, DocumentWorkflow.DefaultRunName(input));

    [Theory]
    [InlineData("D_2026_Nov2026_", @"C:\x\other.sky", "D_2026_Nov2026")]
    [InlineData("run__", @"C:\x\other.sky", "run")]
    [InlineData(" run ", @"C:\x\other.sky", "run")]
    [InlineData("", @"C:\x\D_2026_Nov2026_peptides.sky", "D_2026_Nov2026")]
    [InlineData("", @"C:\x\D_2026_Nov2026_.sky", "D_2026_Nov2026")]
    [InlineData("_", @"C:\x\doc.sky", "doc")]
    public void RunNameDropsTrailingUnderscore(string given, string diann, string expected) =>
        Assert.Equal(expected, DocumentWorkflow.RunName(given, diann));

    [Fact]
    public void PrepareDefaults()
    {
        string a = Data("a.mzML"), b = Data("b.mzML");
        var hk = Sky("Nov_MS1features.sky", a, b);
        var dn = Sky("Nov_GPF_peptides.sky", a, b);
        string par = Data("umpire.params");
        var t = new ToolSettings { DiannInput = dn, FeatureInput = hk };
        var plan = DocumentWorkflow.Prepare(t, FakeSkylineDir(), par);
        Assert.Equal(Path.Combine(_dir, "unidentified_features"), plan.OutputFolder);
        Assert.Equal("Nov_GPF", plan.RunName);
        Assert.Equal(new[] { a, b }, plan.DataFiles);
        Assert.Equal(par, plan.DiaUmpireParams);
    }

    [Fact]
    public void PrepareAcceptsExportedFiles()
    {
        string a = Data("a.mzML");
        var dn = Sky("dn.sky", a);
        string csv = Data("ms1.csv");
        var t = new ToolSettings { DiannInput = dn, FeatureInput = csv };
        var plan = DocumentWorkflow.Prepare(t, FakeSkylineDir(), Data("p.params"));
        Assert.Equal(new[] { a }, plan.DataFiles);
    }

    [Fact]
    public void PrepareRejectsWrongKinds()
    {
        string a = Data("a.mzML");
        var dn = Sky("dn.sky", a);
        var t = new ToolSettings { DiannInput = Data("x.csv"), FeatureInput = dn };
        var ex = Assert.Throws<InvalidOperationException>(() => DocumentWorkflow.Prepare(t, FakeSkylineDir(), Data("p.params")));
        Assert.Contains("DIA-NN input", ex.Message);
        t = new ToolSettings { DiannInput = Data("lib.blib"), FeatureInput = Data("ms1.csv") };
        ex = Assert.Throws<InvalidOperationException>(() => DocumentWorkflow.Prepare(t, FakeSkylineDir(), Data("p.params")));
        Assert.Contains(".sky document", ex.Message);
    }

    [Fact]
    public void PrepareNeedsBothInputs()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            DocumentWorkflow.Prepare(new ToolSettings { DiannInput = Sky("dn.sky", Data("a.mzML")) }, FakeSkylineDir(), Data("p.params")));
        Assert.Contains("Feature Detection", ex.Message);
    }

    [Fact]
    public void ReportSkyrIsAPrecursorViewWithTheReportColumns()
    {
        var x = XDocument.Parse(DocumentWorkflow.ReportSkyr());
        var view = x.Root!.Element("view")!;
        Assert.Equal(DocumentWorkflow.ReportName, view.Attribute("name")!.Value);
        Assert.Equal("pwiz.Skyline.Model.Databinding.Entities.Precursor", view.Attribute("rowsource")!.Value);
        Assert.Equal(SkylineInputs.ReportColumns.Length, view.Elements("column").Count());
    }
}
