using System.Text.Json;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>Settings of the Skyline tool: where things go plus the feature-maker algorithm settings.</summary>
public sealed class ToolSettings
{
    /// <summary>DIA-NN document (.sky) or its exported peptide library (.blib).</summary>
    public string DiannInput { get; set; } = "";
    /// <summary>Feature Detection document (.sky) or its MS1 feature report (.csv).</summary>
    public string FeatureInput { get; set; } = "";
    /// <summary>Output folder; empty = &lt;Feature Detection input folder&gt;\unidentified_features.</summary>
    public string OutputFolder { get; set; } = "";
    /// <summary>Prefix of every output file; empty = the DIA-NN input name.</summary>
    public string RunName { get; set; } = "";
    /// <summary>DIA-Umpire .params file; empty = the copy shipped with the tool.</summary>
    public string DiaUmpireParams { get; set; } = "";
    /// <summary>Two-column isolation-window CSV; empty = read the windows from the GPF data files.</summary>
    public string IsolationWindowsCsv { get; set; } = "";
    /// <summary>m/z added below the lowest and above the highest window when windows come from the data files.</summary>
    public double WindowEdgeExtension { get; set; } = 5.0;
    public bool WriteIsoCenterMzml { get; set; } = true;
    /// <summary>Stage 1-3 diagnostic CSVs (large).</summary>
    public bool WriteDiagnosticReports { get; set; } = false;
    public FeatureMakerSettings Algorithm { get; set; } = new();
    /// <summary>Skyline Import tab: set up the open document and import the GPF files after the run.</summary>
    public SkylineImportSettings Import { get; set; } = new();

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DumpiresUnexplainedDischarges", "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Settings files of earlier names (Dumpire Unexplained Discharges, Unidentified Feature Maker), newest first;
    /// the first one found is read once, if there is no settings file under the current name yet.</summary>
    private static IEnumerable<string> OldDefaultPaths =>
        new[] { "DumpireUnexplainedDischarges", "UnidentifiedFeatureMaker" }.Select(d =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), d, "settings.json"));

    public static ToolSettings Load(string? path = null)
    {
        if (path == null && !File.Exists(DefaultPath)) path = OldDefaultPaths.FirstOrDefault(File.Exists);
        path ??= DefaultPath;
        try { return File.Exists(path) ? JsonSerializer.Deserialize<ToolSettings>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }
}
