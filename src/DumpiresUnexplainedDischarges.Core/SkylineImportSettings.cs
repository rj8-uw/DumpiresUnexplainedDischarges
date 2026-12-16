using System.Globalization;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>
/// The Skyline Import tab: after the run, set up the open (blank) Skyline document for the features and
/// import the GPF files as one replicate. Defaults are the settings of the Nov2026 curated feature document.
/// Each setting is applied with the SkylineCmd flag named in its comment.
/// </summary>
public sealed class SkylineImportSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>Where the open document is saved; empty = &lt;output folder&gt;\&lt;run name&gt;_GPF_features.sky.</summary>
    public string DocumentPath { get; set; } = "";
    /// <summary>--import-replicate-name</summary>
    public string ReplicateName { get; set; } = "GPF";
    /// <summary>--instrument-min-mz / --instrument-max-mz</summary>
    public double MinMz { get; set; } = 250;
    public double MaxMz { get; set; } = 2000;
    /// <summary>--full-scan-precursor-res (centroided, ppm)</summary>
    public double Ms1Ppm { get; set; } = 25;
    /// <summary>--full-scan-product-res (centroided, ppm)</summary>
    public double Ms2Ppm { get; set; } = 25;
    /// <summary>--full-scan-precursor-threshold (Count: isotope peaks from the monoisotope)</summary>
    public int PrecursorIsotopes { get; set; } = 5;
    /// <summary>--full-scan-rt-filter-tolerance (ms2_ids: minutes either side of the library spectrum)</summary>
    public double RtWindowMin { get; set; } = 5;
    /// <summary>--library-match-tolerance (m/z)</summary>
    public double IonMatchTolMz { get; set; } = 0.05;
    /// <summary>--library-product-ions</summary>
    public int LibraryIons { get; set; } = 12;
    /// <summary>--library-min-product-ions</summary>
    public int MinLibraryIons { get; set; } = 4;

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    public static string DefaultDocumentPath(string outputFolder, string runName) =>
        Path.Combine(outputFolder, runName + "_GPF_features.sky");

    public string ResolveDocumentPath(string outputFolder, string runName)
    {
        string p = DocumentPath.Trim();
        if (p.Length == 0) return DefaultDocumentPath(outputFolder, runName);
        return p.EndsWith(".sky", StringComparison.OrdinalIgnoreCase) ? p : p + ".sky";
    }

    /// <summary>Checks the values; throws with the field name.</summary>
    public void Validate()
    {
        if (ReplicateName.Trim().Length == 0) throw new InvalidOperationException("Skyline Import: the replicate name is empty.");
        if (!(MinMz > 0 && MaxMz > MinMz)) throw new InvalidOperationException("Skyline Import: instrument m/z range must have 0 < min < max.");
        if (Ms1Ppm <= 0 || Ms2Ppm <= 0) throw new InvalidOperationException("Skyline Import: mass accuracies must be > 0 ppm.");
        if (PrecursorIsotopes < 1) throw new InvalidOperationException("Skyline Import: precursor isotope count must be at least 1.");
        if (RtWindowMin <= 0) throw new InvalidOperationException("Skyline Import: the retention time window must be > 0 min.");
        if (IonMatchTolMz <= 0) throw new InvalidOperationException("Skyline Import: the ion match tolerance must be > 0.");
        if (LibraryIons < 1 || MinLibraryIons < 0 || MinLibraryIons > LibraryIons)
            throw new InvalidOperationException("Skyline Import: library ions must be at least 1, and the minimum no more than that.");
    }

    // ── SkylineCmd argument lists (run with RunCommand against the open document) ──

    public static string[] SaveAsArgs(string path) => new[] { "--save-as=" + path };

    public static string[] SaveArgs() => new[] { "--save" };

    /// <summary>Transition settings, sent together (Skyline validates the full-scan values as a set).</summary>
    public string[] SettingsArgs() => new[]
    {
        "--instrument-min-mz=" + F(MinMz),
        "--instrument-max-mz=" + F(MaxMz),
        "--tran-product-start-ion=ion 3",
        "--tran-product-end-ion=last ion",
        "--library-match-tolerance=" + F(IonMatchTolMz) + "mz",
        "--library-product-ions=" + LibraryIons.ToString(CultureInfo.InvariantCulture),
        "--library-min-product-ions=" + MinLibraryIons.ToString(CultureInfo.InvariantCulture),
        "--library-pick-product-ions=filter",
        "--full-scan-acquisition-method=DIA",
        "--full-scan-isolation-scheme=Results only",
        "--full-scan-precursor-isotopes=Count",
        "--full-scan-precursor-threshold=" + PrecursorIsotopes.ToString(CultureInfo.InvariantCulture),
        "--full-scan-precursor-analyzer=centroided",
        "--full-scan-precursor-res=" + F(Ms1Ppm),
        "--full-scan-product-analyzer=centroided",
        "--full-scan-product-res=" + F(Ms2Ppm),
        "--full-scan-rt-filter=ms2_ids",
        "--full-scan-rt-filter-tolerance=" + F(RtWindowMin),
    };

    public static string[] AddLibraryArgs(string blib, string name) =>
        new[] { "--add-library-path=" + blib, "--add-library-name=" + name };

    /// <summary>All GPF files into one replicate.</summary>
    public static string[] ImportArgs(IEnumerable<string> dataFiles, string replicate) =>
        dataFiles.Select(f => "--import-file=" + f).Append("--import-replicate-name=" + replicate.Trim()).ToArray();

    /// <summary>Error lines in RunCommand output (SkylineCmd prints "Error: ...").</summary>
    public static List<string> Errors(string output) =>
        output.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("Error", StringComparison.OrdinalIgnoreCase)).ToList();
}
