using System.Diagnostics;
using System.Text;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>
/// The tool's Run, from two saved Skyline documents (or files exported from them) to the peptide blib,
/// the feature blib and the feature mzML(s). Everything goes through Skyline's own SkylineCmd and msconvert,
/// so the documents do not need to be open.
///   DIA-NN input       : .sky (DIA-NN search)  -> peptide blib + peptide precursors;  or a peptide .blib
///   Feature input      : .sky (Feature Detection) -> MS1 features;  or an MS1 feature .csv (Skyline report)
///   GPF data files     : from the Feature Detection document, else the DIA-NN document
///   then isolation windows, DIA-Umpire (ProteoWizard, via msconvert) and Stages 1-3.
/// The two inputs may be the same .sky (peptides and molecules in one document).
/// </summary>
public sealed class DocumentWorkflow
{
    public const string ReportName = "DumpiresUnexplainedDischarges precursors";

    private readonly Action<string> _log;

    public DocumentWorkflow(Action<string> log) => _log = log;

    public sealed record Plan(string DiannInput, string FeatureInput, string OutputFolder, string RunName,
                              IReadOnlyList<string> DataFiles, string SkylineDir, string DiaUmpireParams,
                              IReadOnlyList<string> Warnings);

    private static bool IsSky(string p) => p.EndsWith(".sky", StringComparison.OrdinalIgnoreCase)
                                        || p.EndsWith(".sky.zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks the settings and inputs; throws with a readable message.</summary>
    public static Plan Prepare(ToolSettings t, string skylineDir, string defaultParamsFile)
    {
        string diann = t.DiannInput.Trim(), feat = t.FeatureInput.Trim();
        if (diann.Length == 0) throw new InvalidOperationException("Choose the DIA-NN document (.sky) or its peptide library (.blib).");
        if (feat.Length == 0) throw new InvalidOperationException("Choose the MS1 Feature Detection document (.sky) or its MS1 feature report (.csv).");
        if (!File.Exists(diann)) throw new FileNotFoundException($"DIA-NN input not found: {diann}");
        if (!File.Exists(feat)) throw new FileNotFoundException($"MS1 Feature Detection input not found: {feat}");
        if (!IsSky(diann) && !diann.EndsWith(".blib", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"DIA-NN input must be a .sky document or a .blib library: {diann}");
        if (!IsSky(feat) && !feat.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"MS1 Feature Detection input must be a .sky document or a .csv report: {feat}");
        if (diann.EndsWith(".sky.zip", StringComparison.OrdinalIgnoreCase) || feat.EndsWith(".sky.zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Extract the .sky.zip first (the tool reads the .sky).");

        var (files, warnings) = DataFiles(IsSky(feat) ? feat : null, IsSky(diann) ? diann : null);
        var missing = files.Where(f => !File.Exists(f)).ToList();
        if (missing.Count > 0) throw new FileNotFoundException("GPF data files not found: " + string.Join("; ", missing));

        foreach (string exe in new[] { "SkylineCmd.exe", "msconvert.exe" })
            if (!File.Exists(Path.Combine(skylineDir, exe))) throw new FileNotFoundException($"{exe} not found in {skylineDir}");

        string paramsFile = t.DiaUmpireParams.Length > 0 ? t.DiaUmpireParams : defaultParamsFile;
        if (!File.Exists(paramsFile)) throw new FileNotFoundException($"DIA-Umpire params file not found: {paramsFile}");
        string outDir = t.OutputFolder.Length > 0 ? t.OutputFolder
                      : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(feat))!, "unidentified_features");
        string name = RunName(t.RunName, diann);
        return new Plan(diann, feat, outDir, name, files, skylineDir, paramsFile, warnings);
    }

    /// <summary>The feature blib the run writes (the library the Skyline import adds).</summary>
    public static string FeatureBlibPath(Plan plan) => Path.Combine(plan.OutputFolder, plan.RunName + "_unknown_features.blib");

    /// <summary>
    /// The run name: the one given, else the DIA-NN input's name; without a trailing underscore, because every
    /// output file name adds its own ("run_" would give "run__unknown_features.blib").
    /// </summary>
    public static string RunName(string given, string diannInput)
    {
        string name = given.Trim().TrimEnd('_');
        if (name.Length == 0) name = DefaultRunName(diannInput).TrimEnd('_');
        if (name.Length == 0) throw new InvalidOperationException("The run name is empty: type one on the Run tab.");
        return name;
    }

    /// <summary>The DIA-NN input's name without extension (and without a trailing _peptides).</summary>
    public static string DefaultRunName(string diannInput)
    {
        string n = Path.GetFileNameWithoutExtension(diannInput);
        return n.EndsWith("_peptides", StringComparison.OrdinalIgnoreCase) ? n[..^"_peptides".Length] : n;
    }

    /// <summary>
    /// GPF data files: from the Feature Detection document, else the DIA-NN document. When both are
    /// documents and their file lists differ (by file name), a warning names the difference.
    /// </summary>
    public static (List<string> Files, List<string> Warnings) DataFiles(string? featureSky, string? diannSky)
    {
        var warnings = new List<string>();
        if (featureSky == null && diannSky == null)
            throw new InvalidOperationException("At least one input must be a .sky document: the tool takes the GPF data files from it.");
        var primary = SkylineInputs.SampleFiles(featureSky ?? diannSky!);
        if (primary.Count == 0)
            throw new InvalidOperationException($"{Path.GetFileName(featureSky ?? diannSky)} has no imported results (GPF runs).");
        if (featureSky != null && diannSky != null && !string.Equals(Path.GetFullPath(featureSky), Path.GetFullPath(diannSky), StringComparison.OrdinalIgnoreCase))
        {
            var other = SkylineInputs.SampleFiles(diannSky);
            var a = primary.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var b = other.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var onlyF = a.Except(b, StringComparer.OrdinalIgnoreCase).ToList();
            var onlyD = b.Except(a, StringComparer.OrdinalIgnoreCase).ToList();
            if (onlyF.Count > 0 || onlyD.Count > 0)
                warnings.Add("The two documents list different data files; DIA-Umpire runs on the MS1 Feature Detection document's files." +
                             (onlyF.Count > 0 ? " Only in MS1 Feature Detection: " + string.Join(", ", onlyF) + "." : "") +
                             (onlyD.Count > 0 ? " Only in DIA-NN: " + string.Join(", ", onlyD) + "." : ""));
        }
        return (primary, warnings);
    }

    /// <summary>The .skyr of the precursor report (one row per precursor x replicate; invariant headers = SkylineInputs.ReportColumns).</summary>
    public static string ReportSkyr()
    {
        string[] paths =
        {
            "Peptide.Protein.Name", "Peptide.ModifiedSequence", "Mz", "Charge",
            "Results!*.Value.BestRetentionTime", "Peptide.AverageMeasuredRetentionTime",
            "Results!*.Value.IsotopeDotProduct", "Results!*.Value.TotalAreaMs1", "Results!*.Value.TotalAreaFragment",
            "IsDecoy", "Results!*.Value.PeptideResult.ResultFile.Replicate.Name",
        };
        var b = new StringBuilder();
        b.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<views>\n");
        b.Append($"  <view name=\"{ReportName}\" rowsource=\"pwiz.Skyline.Model.Databinding.Entities.Precursor\" sublist=\"Results!*\">\n");
        foreach (string p in paths) b.Append($"    <column name=\"{p}\" />\n");
        b.Append("  </view>\n</views>\n");
        return b.ToString();
    }

    /// <summary>
    /// One SkylineCmd call on a saved document (never saved back): the precursor report, and the
    /// peptide library when speclib is given.
    /// </summary>
    public void ExportFromDocument(string skylineCmd, string sky, string reportCsv, string? speclib, CancellationToken cancel)
    {
        string skyr = Path.Combine(Path.GetTempPath(), $"DumpiresUnexplainedDischarges_{Guid.NewGuid():N}.skyr");
        File.WriteAllText(skyr, ReportSkyr());
        try
        {
            if (File.Exists(reportCsv)) File.Delete(reportCsv);
            if (speclib != null && File.Exists(speclib)) File.Delete(speclib);
            var args = new List<string> { "--in=" + sky };
            if (speclib != null) args.Add("--exp-speclib-file=" + speclib);
            args.AddRange(new[]
            {
                "--report-add=" + skyr, "--report-conflict-resolution=overwrite",
                "--report-name=" + ReportName, "--report-file=" + reportCsv, "--report-invariant",
            });
            var output = new List<string>();
            ExternalTools.Run(skylineCmd, args, l => output.Add(l), cancel);
            string detail = string.Join("\n", output.TakeLast(15));
            if (!File.Exists(reportCsv)) throw new InvalidOperationException($"SkylineCmd did not export the report from {sky}:\n{detail}");
            if (speclib != null && !File.Exists(speclib)) throw new InvalidOperationException($"SkylineCmd did not export the peptide library from {sky}:\n{detail}");
        }
        finally
        {
            try { File.Delete(skyr); } catch (IOException) { }
        }
    }

    /// <summary>A section heading in the log, in the style of Pipeline's "Stage 1/2/3" headings.</summary>
    public static void Heading(Action<string> log, string title)
    {
        log(new string('=', 65)); log("  " + title); log(new string('=', 65));
    }

    public PipelineResult Run(ToolSettings t, Plan plan, CancellationToken cancel)
    {
        var sw = Stopwatch.StartNew();
        Directory.CreateDirectory(plan.OutputFolder);
        string P(string suffix) => Path.Combine(plan.OutputFolder, plan.RunName + suffix);
        string cmd = Path.Combine(plan.SkylineDir, "SkylineCmd.exe");
        Heading(_log, "Inputs: peptides and MS1 features from the Skyline documents");
        _log($"DIA-NN input              : {plan.DiannInput}");
        _log($"MS1 Feature Detection input: {plan.FeatureInput}");
        _log($"GPF data files ({plan.DataFiles.Count}):");
        foreach (string f in plan.DataFiles) _log("  " + f);
        foreach (string w in plan.Warnings) _log("WARNING: " + w);
        _log($"Output folder: {plan.OutputFolder}");

        bool sameDoc = IsSky(plan.DiannInput) && IsSky(plan.FeatureInput)
                       && string.Equals(Path.GetFullPath(plan.DiannInput), Path.GetFullPath(plan.FeatureInput), StringComparison.OrdinalIgnoreCase);

        // ── DIA-NN side: peptide blib + peptide precursors ──
        string peptideBlib, peptideCsv = "";
        string ms1Csv = "";
        if (IsSky(plan.DiannInput))
        {
            peptideBlib = P("_peptides.blib");
            string report = P(sameDoc ? "_precursors.csv" : "_peptide_report.csv");
            _log($"Exporting the peptide library and precursor report from {Path.GetFileName(plan.DiannInput)} (SkylineCmd) ...");
            ExportFromDocument(cmd, plan.DiannInput, report, peptideBlib, cancel);
            peptideCsv = P("_peptide_precursors.csv");
            string other = sameDoc ? P("_ms1_features.csv") : Path.Combine(Path.GetTempPath(), $"DumpiresUnexplainedDischarges_{Guid.NewGuid():N}.csv");
            var (nPep, nMol) = SkylineInputs.SplitPrecursorReport(report, peptideCsv, other);
            if (sameDoc) ms1Csv = other; else File.Delete(other);
            _log($"  {peptideBlib}");
            _log($"  {nPep:N0} peptide precursor rows" + (nMol > 0 ? $" ({nMol:N0} molecule rows {(sameDoc ? "used as MS1 features" : "ignored")})" : ""));
            if (nPep == 0) throw new InvalidOperationException($"No peptide precursors in {Path.GetFileName(plan.DiannInput)}: is it the DIA-NN document?");
            if (sameDoc && nMol == 0) throw new InvalidOperationException("No molecules (MS1 features) in the document: run Feature Detection first, or choose its document.");
        }
        else
        {
            peptideBlib = plan.DiannInput;
            _log($"Peptide library: {peptideBlib} (peptide precursors for the MS1 exclusion come from the library)");
        }
        cancel.ThrowIfCancellationRequested();

        // ── Feature Detection side: MS1 features ──
        if (!sameDoc)
        {
            if (IsSky(plan.FeatureInput))
            {
                string report = P("_ms1_report.csv");
                _log($"Exporting the MS1 feature report from {Path.GetFileName(plan.FeatureInput)} (SkylineCmd) ...");
                ExportFromDocument(cmd, plan.FeatureInput, report, null, cancel);
                ms1Csv = P("_ms1_features.csv");
                string other = Path.Combine(Path.GetTempPath(), $"DumpiresUnexplainedDischarges_{Guid.NewGuid():N}.csv");
                var (nPep, nMol) = SkylineInputs.SplitPrecursorReport(report, other, ms1Csv);
                File.Delete(other);
                _log($"  {nMol:N0} MS1 feature rows" + (nPep > 0 ? $" ({nPep:N0} peptide rows ignored)" : ""));
                if (nMol == 0) throw new InvalidOperationException($"No molecules in {Path.GetFileName(plan.FeatureInput)}: is it the MS1 Feature Detection document?");
            }
            else
            {
                ms1Csv = plan.FeatureInput;
                _log($"MS1 features: {ms1Csv}");
            }
        }
        cancel.ThrowIfCancellationRequested();

        // ── isolation windows ──
        Heading(_log, "Isolation windows");
        IsolationWindows windows;
        string windowsCsv;
        if (t.IsolationWindowsCsv.Length > 0)
        {
            windowsCsv = t.IsolationWindowsCsv;
            windows = IsolationWindows.LoadCsv(windowsCsv);
            _log($"Isolation windows: {windows.Windows.Count} from {windowsCsv}");
        }
        else
        {
            _log("Reading isolation windows from the GPF data files (SkylineCmd, scratch document) ...");
            string scratch = Path.Combine(Path.GetTempPath(), "DumpiresUnexplainedDischarges");
            var all = new List<(double, double)>();
            foreach (string f in plan.DataFiles) all.AddRange(ExternalTools.IsolationWindows(cmd, f, scratch, _log, cancel));
            var merged = SkylineInputs.MergeWindows(all, t.WindowEdgeExtension);
            windowsCsv = P("_isolation_windows.csv");
            SkylineInputs.WriteWindowsCsv(merged, windowsCsv);
            windows = new IsolationWindows(merged);
            _log($"  {merged.Count} windows, {PyNumber.Fixed(merged[0].Start, 4)}-{PyNumber.Fixed(merged[^1].End, 4)} m/z -> {windowsCsv}");
        }
        cancel.ThrowIfCancellationRequested();

        // ── DIA-Umpire ──
        string umpireDir = Path.Combine(plan.OutputFolder, "dia_umpire");
        Heading(_log, "DIA-Umpire: pseudo-spectra from the GPF files");
        _log($"DIA-Umpire (ProteoWizard) with {plan.DiaUmpireParams} ...");
        ExternalTools.RunDiaUmpire(Path.Combine(plan.SkylineDir, "msconvert.exe"), plan.DataFiles, plan.DiaUmpireParams,
                                   umpireDir, _log, cancel);

        // ── Stages 1-3 ──
        FeatureMakerSettings s = t.Algorithm;
        s.InputDir = umpireDir;
        if (s.NamePrefix.Length == 0) s.NamePrefix = plan.RunName;
        s.IdentifiedBlib = peptideBlib;
        s.IsolationWindowsCsv = windowsCsv;
        s.PeptideCsv = peptideCsv;
        s.Ms1Csv = ms1Csv;
        s.OutputBlib = FeatureBlibPath(plan);
        s.FinalOutputMzml = P("_unknown_features.mzML");
        s.IsoCenterMzml = t.WriteIsoCenterMzml ? P("_unknown_features_isoCenter.mzML") : "";
        string rep(string x) => t.WriteDiagnosticReports ? P(x) : "";
        s.Stage1ReportCsv = rep("_stage1report.csv");
        s.Stage2MatchCsv = rep("_stage2matches.csv");
        s.DedupReportCsv = rep("_stage2dedup.csv");
        s.PrecurAssignCsv = P("_stage3assign.csv");
        var result = Pipeline.Run(s, windows, _log, cancel);
        Heading(_log, "Feature library and mzML files written");
        _log($"Finished in {sw.Elapsed.TotalMinutes:F1} min.");
        _log($"  Peptide blib : {peptideBlib}");
        _log($"  Feature blib : {s.OutputBlib}  ({result.FinalEntries:N0} entries)");
        _log($"  Feature mzML : {s.FinalOutputMzml}");
        if (s.IsoCenterMzml.Length > 0) _log($"  Iso-center   : {s.IsoCenterMzml}  ({result.IsoCenterSpectra:N0} spectra)");
        return result;
    }
}
