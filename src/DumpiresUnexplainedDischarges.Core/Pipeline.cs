using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace DumpiresUnexplainedDischarges.Core;

public sealed class PipelineResult
{
    public int Stage1Spectra, Stage2Matches, Stage2PeptideFeatures, Stage2Kept, Stage3Pairs, Charge1Removed, OrphansRemoved, FinalEntries, IsoCenterSpectra;
    public string ParametersTxt = "", LogFile = "";
    public TimeSpan Elapsed;
}

/// <summary>Stages 1-3 in the order of the Python main(), with the same temp/intermediate handling.</summary>
public static class Pipeline
{
    public const string ToolName = "DumpiresUnexplainedDischarges";

    public static PipelineResult Run(FeatureMakerSettings s, IsolationWindows windows, Action<string>? log = null,
                                     CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(s.FinalOutputMzml)) throw new ArgumentException("FINAL_OUTPUT_MZML must be set.");
        if (string.IsNullOrWhiteSpace(s.OutputBlib)) throw new ArgumentException("OUTPUT_BLIB must be set.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(s.OutputBlib))!);

        var result = new PipelineResult();
        var sw = Stopwatch.StartNew();
        string logPath = Path.ChangeExtension(s.OutputBlib, null) + "_log.txt";
        using var logFile = new StreamWriter(logPath, false, new UTF8Encoding(false));
        void Log(string m) { logFile.WriteLine(m); logFile.Flush(); log?.Invoke(m); }
        result.LogFile = logPath;
        result.ParametersTxt = WriteParametersTxt(s, windows);
        Log($"{ToolName} {typeof(Pipeline).Assembly.GetName().Version?.ToString(3)}  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Log($"  Parameters written to {result.ParametersTxt}");

        var temps = new List<string>();
        string Temp() { string t = Path.Combine(Path.GetTempPath(), $"ufm_{Guid.NewGuid():N}.blib"); temps.Add(t); return t; }
        try
        {
            // ── Stage 1 ──
            Log(new string('=', 65)); Log("  Stage 1: DIA-Umpire -> feature blib"); Log(new string('=', 65));
            var (kept, rows) = Stage1.Run(s, windows, Log);
            cancel.ThrowIfCancellationRequested();
            string featureBlib = Temp();
            Log($"Writing feature blib ({kept.Count:N0} spectra) ...");
            var (n1, pk) = Blib.WriteFeatureBlib(kept, featureBlib, s.NamePrefix, s);
            result.Stage1Spectra = n1;
            Log($"  {n1:N0} spectra written. Avg {(n1 > 0 ? (double)pk.Kept / n1 : 0):F1} peaks/spectrum; {pk.Suppressed:N0} isotope peaks suppressed; " +
                $"{pk.KeeperTagged:N0} keeper-tagged (y1={pk.KeeperY1:N0} y2={pk.KeeperY2:N0} ladders={pk.KeeperLadder:N0} b2/a2={pk.KeeperB2A2:N0}).");
            if (s.Stage1ReportCsv.Length > 0)
            {
                int nCsv = Stage1.WriteCsv(rows, s.Stage1ReportCsv);
                int nDup = rows.Count(r => r.Fate == "duplicate");
                Log($"  Stage 1 CSV: {nCsv} rows ({nCsv - nDup} kept, {nDup} duplicates) -> {s.Stage1ReportCsv}");
            }

            // ── Stage 2 ──
            Log(new string('=', 65)); Log("  Stage 2: Merge features with identified peptide blib"); Log(new string('=', 65));
            string pruned = Temp();
            if (string.IsNullOrWhiteSpace(s.IdentifiedBlib))
            {
                Log("  IDENTIFIED_BLIB is empty -- skipping peptide matching; all features proceed to deduplication.");
                File.Copy(featureBlib, pruned, true);
            }
            else
            {
                var feats = Stage2.LoadSpectra(featureBlib);
                var ids = Stage2.LoadSpectra(s.IdentifiedBlib);
                Log($"  Loaded {ids.Count:N0} identified spectra");
                Log($"  Loaded {feats.Count:N0} feature spectra");
                var matches = Stage2.CompareFeaturesToPeptides(ids, feats, s.MergeRtTol, s.MzTol, s.DotpMin, windows, Log);
                result.Stage2Matches = matches.Count;
                Log($"  Found {matches.Count:N0} feature->peptide matches (dotp >= {PyNumber.Repr(s.DotpMin)}, RT +/-{PyNumber.Repr(s.MergeRtTol)} min)");
                if (s.Stage2MatchCsv.Length > 0 && matches.Count > 0) Stage2.WriteStage2Csv(matches, s.Stage2MatchCsv);
                if (matches.Count > 0)
                {
                    int del = Stage2.CopyWithout(featureBlib, pruned, matches.Select(m => m.FeatureId).Distinct());
                    result.Stage2PeptideFeatures = del;
                    Log($"  +  Pruned {del} matched features");
                }
                else File.Copy(featureBlib, pruned, true);
            }
            cancel.ThrowIfCancellationRequested();
            string deduped = Temp();
            var (keptF, pairs, before) = Stage2.DeduplicateFeatures(pruned, deduped, s.DedupRtTol, s.DedupMzTol, s.DedupDotpMin, windows);
            result.Stage2Kept = keptF.Count;
            Log($"  Features before dedup : {before:N0}");
            Log($"  Features kept         : {keptF.Count:N0}");
            Log($"  Features suppressed   : {pairs.Count:N0}");
            if (s.DedupReportCsv.Length > 0) Stage2.WriteDedupReport(keptF, pairs, s.DedupReportCsv);

            // ── Stage 3 ──
            Log(new string('=', 65)); Log("  Stage 3: MS1 Precursor Assignment"); Log(new string('=', 65));
            if (string.IsNullOrWhiteSpace(s.Ms1Csv))
            {
                Log("  MS1_CSV is empty -- applying averagine formulas and writing output blib.");
                Stage3.CopyWithAveragine(deduped, s.OutputBlib);
            }
            else
            {
                var ms1 = Stage3.LoadMs1Csv(s.Ms1Csv, s.MinMs1Area, s.MinMs1Dotp, Log);
                if (ms1.Count == 0) throw new InvalidDataException("No MS1 features loaded.");
                if (s.Ms1DedupMzTolPpm > 0)
                {
                    (ms1, int nDup) = Stage3.DedupMs1(ms1, s.Ms1DedupMzTolPpm, s.Ms1DedupRtTolMin);
                    Log($"  MS1 GPF dedup ({PyNumber.Repr(s.Ms1DedupMzTolPpm)} ppm, +/-{PyNumber.Repr(s.Ms1DedupRtTolMin)} min): {nDup:N0} duplicates suppressed, {ms1.Count:N0} remaining");
                }
                List<PrecursorFeature>? peps = null;
                if (!string.IsNullOrWhiteSpace(s.PeptideCsv)) peps = Stage3.LoadPeptideCsv(s.PeptideCsv, s.PeptideIdotpMin, Log);
                else if (!string.IsNullOrWhiteSpace(s.IdentifiedBlib)) peps = Stage3.LoadPeptidesFromBlib(s.IdentifiedBlib);
                else Log("  Peptide exclusion disabled (no PEPTIDE_CSV or IDENTIFIED_BLIB).");
                if (peps is { Count: > 0 })
                {
                    (ms1, int nEx) = Stage3.ExcludePeptides(ms1, peps, s.PeptideMzTol, s.PeptideRtTol);
                    Log($"  MS1 features excluded (known peptides) : {nEx:N0}");
                    Log($"  MS1 features remaining                 : {ms1.Count:N0}");
                }
                if (ms1.Count == 0) throw new InvalidDataException("No MS1 candidates remain after peptide exclusion.");
                var ms2 = Stage3.LoadMs2FromBlib(deduped);
                if (ms2.Count == 0) throw new InvalidDataException("No MS2 features loaded.");
                double ext = s.ExcludeCharge1 ? 0.502 : 1.05;
                Log($"  Matching MS1 candidates to MS2 features (window lower ext = {PyNumber.Repr(ext)} Da) ...");
                var (m3, un) = Stage3.Match(ms2, ms1, windows, s.AssignRtTol, ext, Log);
                result.Stage3Pairs = m3.Count;
                if (m3.Count == 0)
                {
                    Log("  No matches found -- writing averagine-only output blib.");
                    Stage3.CopyWithAveragine(deduped, s.OutputBlib);
                }
                else
                {
                    bool keepOriginals = s.KeepOriginals || !string.IsNullOrWhiteSpace(s.IsoCenterMzml);
                    Stage3.WriteAssignedBlib(deduped, s.OutputBlib, m3, keepOriginals, Log);
                    if (s.PrecurAssignCsv.Length > 0) { Stage3.WriteReport(m3, un, s.PrecurAssignCsv); Log($"  Report written to {s.PrecurAssignCsv}"); }
                }
            }
            cancel.ThrowIfCancellationRequested();
            if (s.ExcludeCharge1)
            {
                var (z1, orph) = Stage3.RemoveCharge1(s.OutputBlib);
                result.Charge1Removed = z1; result.OrphansRemoved = orph;
                if (z1 + orph > 0)
                    Log($"  EXCLUDE_CHARGE_1: removed {z1 + orph:N0} entries from output blib: {z1:N0} charge=1 and {orph:N0} original(s) whose only MS1 assignment was charge-1.");
            }
            int stamped = Stage3.StampScanNumbers(s.OutputBlib);
            Log($"  Stamped {stamped:N0} blib entries with mzML scan numbers.");
            result.FinalEntries = MzmlWriter.Write(s.OutputBlib, s.FinalOutputMzml, Log);
            if (!string.IsNullOrWhiteSpace(s.IsoCenterMzml))
                result.IsoCenterSpectra = MzmlWriter.WriteIsoCenter(s.OutputBlib, s.IsoCenterMzml, windows, Log);
            result.Elapsed = sw.Elapsed;
            AppendRunResults(result.ParametersTxt, result);
            Log($"Done. ({sw.Elapsed.TotalMinutes:F1} min)");
            return result;
        }
        finally
        {
            foreach (string t in temps) try { File.Delete(t); } catch (IOException) { }
        }
    }

    /// <summary>
    /// Appends a "-- Run results --" section to the parameters txt.  STAGE2_PEPTIDE_FEATURES
    /// (features removed in Stage 2 because they match a DIA-NN peptide spectrum) is read by
    /// unknown_feature_analyst for its FASTA quality metric.
    /// </summary>
    public static void AppendRunResults(string parametersTxt, PipelineResult r)
    {
        var b = new StringBuilder("\n-- Run results --\n");
        void P(string name, int value) => b.Append("  ").Append(name.PadRight(24)).Append(": ")
                                            .Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
        P("STAGE1_SPECTRA", r.Stage1Spectra);
        P("STAGE2_PEPTIDE_FEATURES", r.Stage2PeptideFeatures);
        P("STAGE2_KEPT", r.Stage2Kept);
        P("FINAL_ENTRIES", r.FinalEntries);
        File.AppendAllText(parametersTxt, b.ToString(), new UTF8Encoding(false));
    }

    private static string V(object? v) => v switch
    {
        bool b => b ? "True" : "False",
        double d => PyNumber.Repr(d),
        int i => i.ToString(CultureInfo.InvariantCulture),
        null => "",
        _ => v.ToString() ?? "",
    };

    /// <summary>
    /// &lt;OUTPUT_BLIB base&gt;_parameters.txt in the Python script's format (unknown_feature_analyst's
    /// preflight finds it by its first line and FINAL_OUTPUT_MZML).
    /// </summary>
    public static string WriteParametersTxt(FeatureMakerSettings s, IsolationWindows? windows)
    {
        string path = Path.ChangeExtension(s.OutputBlib, null) + "_parameters.txt";
        string version = typeof(Pipeline).Assembly.GetName().Version?.ToString(3) ?? "";
        var b = new StringBuilder();
        void P(string name, object? value, int pad = 22) => b.Append("  ").Append(name.PadRight(pad)).Append(": ").Append(V(value)).Append('\n');
        b.Append($"DIA_unidentified_feature_maker ({ToolName} {version}, C#) — Run Parameters\n");
        b.Append($"Run date/time         : {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n");
        b.Append(new string('=', 60)).Append("\n\n-- Stage 1: Input --\n");
        P("INPUT_DIR", s.InputDir); P("NAME_PREFIX", s.NamePrefix); P("STAGE1_REPORT_CSV", s.Stage1ReportCsv);
        b.Append("\n-- Stage 1: Algorithm Parameters --\n");
        foreach (var (n, v) in new (string, object)[]
        {
            ("MIN_PEAKS", s.MinPeaks), ("MAX_PEAKS", s.MaxPeaks), ("MIN_INTENSITY", s.MinIntensity),
            ("FRAG_BELOW_PRECURSOR_PCT", s.FragBelowPrecursorPct), ("SPLIT_ABOVE_BELOW", s.SplitAboveBelow),
            ("DEISOTOPE_FRAGMENTS", s.DeisotopeFragments), ("DEISOTOPE_INT_TOL", s.DeisotopeIntTol),
            ("KEEP_Y1_IONS", s.KeepY1Ions), ("KEEP_Y2_IONS", s.KeepY2Ions), ("KEEP_ION_LADDERS", s.KeepIonLadders),
            ("ION_LADDER_MIN_INT", s.IonLadderMinInt), ("KEEP_B2A2_PAIRS", s.KeepB2A2Pairs),
            ("B2A2_MAX_INT_RATIO", s.B2A2MaxIntRatio), ("DEISOTOPE_MZ_PPM", s.DeisotopeMzPpm), ("LADDER_MZ_PPM", s.LadderMzPpm),
        }) P(n, v, 28);
        P("DEDUP_SCOPE", s.DedupScope); P("RT_CLUSTER_WINDOW", s.RtClusterWindow);
        P("DOTP_THRESHOLD", s.DotpThreshold); P("DOTP_BIN_WIDTH", s.DotpBinWidth);
        b.Append("\n-- Stage 2: Input / Output --\n");
        P("IDENTIFIED_BLIB", s.IdentifiedBlib); P("ISOLATION_WINDOWS_CSV", s.IsolationWindowsCsv);
        P("STAGE2_MATCH_CSV", s.Stage2MatchCsv); P("DEDUP_REPORT_CSV", s.DedupReportCsv);
        b.Append("\n-- Stage 2: Algorithm Parameters --\n");
        P("MERGE_RT_TOL", s.MergeRtTol); P("MZ_TOL", s.MzTol); P("DOTP_MIN", s.DotpMin);
        P("DEDUP_RT_TOL", s.DedupRtTol); P("DEDUP_MZ_TOL", s.DedupMzTol); P("DEDUP_DOTP_MIN", s.DedupDotpMin);
        b.Append("\n-- Stage 3: Input / Output --\n");
        P("MS1_CSV", s.Ms1Csv); P("PEPTIDE_CSV", s.PeptideCsv); P("OUTPUT_BLIB", s.OutputBlib);
        P("PRECUR_ASSIGN_CSV", s.PrecurAssignCsv); P("FINAL_OUTPUT_MZML", s.FinalOutputMzml); P("ISO_CENTER_MZML", s.IsoCenterMzml);
        b.Append("\n-- Stage 3: Algorithm Parameters --\n");
        P("ASSIGN_RT_TOL", s.AssignRtTol);
        b.Append($"  {"WINDOW_LOW_EXT_DA".PadRight(22)}: {(s.ExcludeCharge1 ? "0.502" : "1.05")} (auto: 0.502 when EXCLUDE_CHARGE_1, else 1.05)\n");
        P("MIN_MS1_AREA", s.MinMs1Area); P("MIN_MS1_DOTP", s.MinMs1Dotp); P("MS1_DEDUP_MZ_TOL_PPM", s.Ms1DedupMzTolPpm);
        P("MS1_DEDUP_RT_TOL_MIN", s.Ms1DedupRtTolMin); P("PEPTIDE_IDOTP_MIN", s.PeptideIdotpMin);
        P("PEPTIDE_MZ_TOL", s.PeptideMzTol); P("PEPTIDE_RT_TOL", s.PeptideRtTol);
        P("KEEP_ORIGINALS", s.KeepOriginals); P("EXCLUDE_CHARGE_1", s.ExcludeCharge1);
        if (windows != null)
            b.Append($"\n-- Isolation windows ({windows.Windows.Count}) --\n  ")
             .Append(string.Join(", ", windows.Windows.Select(w => $"{PyNumber.Repr(w.Start)}-{PyNumber.Repr(w.End)}"))).Append('\n');
        File.WriteAllText(path, b.ToString(), new UTF8Encoding(false));
        return path;
    }
}
