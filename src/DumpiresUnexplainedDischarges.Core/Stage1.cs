using System.Globalization;
using System.Text;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>One row of the Stage 1 report (Python: diag_rows / write_stage1_csv).</summary>
public sealed class Stage1Row
{
    public string Group = "", SourceFile = "", Fate = "";
    public int ScanId, QTier, Charge, NPeaks;
    public double RetentionTime, PrecursorMz, Tic;
    public bool ChargeObserved;
    public Spectrum? Match;
    public double? MatchDrt, MatchDotp;
    public int? NDuplicates;
    public string DupScanIds = "";
}

/// <summary>Stage 1: read DIA-Umpire spectra, filter, de-duplicate within each run group.</summary>
public static class Stage1
{
    public static readonly string[] CsvColumns =
    {
        "group", "source_file", "scan_id", "q_tier", "retention_time_min",
        "precursor_mz", "charge", "charge_observed", "n_peaks", "tic", "fate",
        "n_duplicates", "dup_scan_ids",
        "match_source_file", "match_scan_id", "match_q_tier", "match_rt_min",
        "match_precursor_mz", "match_charge", "delta_rt_min", "dotp",
    };

    /// <summary>Drop peaks below minIntensity x base peak, in place (0 disables).</summary>
    public static void ApplyMinIntensityFilter(Spectrum s, double minIntensity)
    {
        if (minIntensity <= 0 || s.Intensity.Length == 0) return;
        double floor = s.Intensity.Max() * minIntensity;
        var mz = new List<double>(s.Mz.Length); var it = new List<double>(s.Mz.Length);
        for (int i = 0; i < s.Mz.Length; i++)
            if (s.Intensity[i] >= floor) { mz.Add(s.Mz[i]); it.Add(s.Intensity[i]); }
        s.Mz = mz.ToArray(); s.Intensity = it.ToArray();
    }

    /// <summary>
    /// Read files in order, apply the per-peak intensity floor, MIN_PEAKS and the
    /// fragments-below-precursor filter (Python: load_all_spectra).
    /// </summary>
    public static List<Spectrum> LoadAllSpectra(IEnumerable<string> files, int minPeaks, double minIntensity,
                                                double fragBelowPrecursorPct, Action<string>? log = null)
    {
        var all = new List<Spectrum>();
        foreach (string f in files)
        {
            int fileTier = DiaUmpireFiles.QTier(f);
            log?.Invoke($"  Reading {Path.GetFileName(f)} ({(fileTier != 4 ? $"Q-tier {fileTier}" : "Q-tier per spectrum")}) ...");
            int total = 0, kept = 0, below = 0;
            foreach (Spectrum s in MzmlReader.Read(f))
            {
                total++;
                ApplyMinIntensityFilter(s, minIntensity);
                if (s.NPeaks < minPeaks) continue;
                if (fragBelowPrecursorPct > 0 && s.NPeaks > 0)
                {
                    int nb = s.Mz.Count(m => m < s.PrecursorMz);
                    if ((double)nb / s.NPeaks * 100.0 >= fragBelowPrecursorPct) { below++; continue; }
                }
                kept++;
                all.Add(s);
            }
            string msg = $"    {kept}/{total} spectra passed filters.";
            if (below > 0) msg += $" ({below} rejected: >={PyNumber.Repr(fragBelowPrecursorPct)}% frags below precursor m/z)";
            log?.Invoke(msg);
        }
        return all;
    }

    /// <summary>
    /// Greedy duplicate removal (Python: deduplicate_stage1). Spectra are visited best first
    /// (Q tier, then TIC desc, then peak count desc; stable); a spectrum is a duplicate of an
    /// already-kept one with |dRT| &lt;= rtWindow, the same isolation window (when windows given)
    /// and binned dotp &gt;= threshold. Charges are ignored. Kept spectra are returned sorted by
    /// (precursor m/z, charge).
    /// </summary>
    public static (List<Spectrum> Kept, List<Stage1Row> Rows) Deduplicate(
        List<Spectrum> spectra, double rtWindow, double dotpThreshold, double binWidth,
        string groupLabel = "", IsolationWindows? windows = null, Action<string>? log = null)
    {
        var sorted = spectra.Select(s => (s, tic: s.Tic))
                            .OrderBy(x => x.s.QTier).ThenBy(x => -x.tic).ThenBy(x => -x.s.NPeaks)
                            .Select(x => x.s).ToList();
        var bucketKeys = new List<int>();
        var buckets = new Dictionary<int, List<Spectrum>>();
        var rows = new List<Stage1Row>(sorted.Count);
        var keptRow = new Dictionary<Spectrum, Stage1Row>(ReferenceEqualityComparer.Instance);
        var dupLists = new Dictionary<Spectrum, List<string>>(ReferenceEqualityComparer.Instance);
        int nAccepted = 0, nDropped = 0;

        foreach (Spectrum cand in sorted)
        {
            var cv = cand.BinVector(binWidth);
            Spectrum? match = null; double drtM = 0, dM = 0;
            int centre = (int)(cand.RetentionTime / rtWindow);
            for (int bk = centre - 1; bk <= centre + 1 && match == null; bk++)
            {
                if (!buckets.TryGetValue(bk, out var list)) continue;
                foreach (Spectrum acc in list)
                {
                    double drt = Math.Abs(cand.RetentionTime - acc.RetentionTime);
                    if (drt > rtWindow) continue;
                    if (windows != null && !windows.SameWindow(cand.PrecursorMz, acc.PrecursorMz)) continue;
                    double d = SpectrumMath.DotpSparse(cv, acc.BinVector(binWidth));
                    if (d >= dotpThreshold) { match = acc; drtM = drt; dM = d; break; }
                }
            }

            var row = new Stage1Row
            {
                Group = groupLabel, SourceFile = cand.SourceFile, ScanId = cand.ScanId, QTier = cand.QTier,
                RetentionTime = cand.RetentionTime, PrecursorMz = cand.PrecursorMz, Charge = cand.Charge,
                ChargeObserved = cand.ChargeIsObserved, NPeaks = cand.NPeaks, Tic = cand.Tic,
                Fate = match != null ? "duplicate" : "kept", Match = match,
                MatchDrt = match != null ? drtM : null, MatchDotp = match != null ? dM : null,
            };
            rows.Add(row);

            if (match != null)
            {
                nDropped++;
                if (!dupLists.TryGetValue(match, out var dl)) dupLists[match] = dl = new List<string>();
                dl.Add($"{cand.SourceFile}:{cand.ScanId}");
            }
            else
            {
                int key = (int)(cand.RetentionTime / rtWindow);
                if (!buckets.TryGetValue(key, out var list)) { buckets[key] = list = new List<Spectrum>(); bucketKeys.Add(key); }
                list.Add(cand);
                keptRow[cand] = row;
                nAccepted++;
            }
            int processed = nAccepted + nDropped;
            if (processed % 5000 == 0)
                log?.Invoke($"    ... {processed}/{sorted.Count} processed, {nAccepted} accepted so far");
        }

        foreach (var (spec, row) in keptRow)
        {
            if (dupLists.TryGetValue(spec, out var dl)) { row.NDuplicates = dl.Count; row.DupScanIds = string.Join(";", dl); }
            else row.NDuplicates = 0;
        }

        // Python: buckets in insertion order, then a stable sort by (precursor m/z, charge).
        var kept = bucketKeys.SelectMany(k => buckets[k])
                             .OrderBy(s => s.PrecursorMz).ThenBy(s => s.Charge).ToList();
        log?.Invoke($"  Deduplication: {sorted.Count} in -> {nAccepted} kept ({nDropped} duplicates removed).");
        return (kept, rows);
    }

    /// <summary>Run Stage 1 over INPUT_DIR as main() does: per run group (or all), then sort.</summary>
    public static (List<Spectrum> Kept, List<Stage1Row> Rows) Run(FeatureMakerSettings s, IsolationWindows? windows,
                                                                  Action<string>? log = null)
    {
        if (!Directory.Exists(s.InputDir)) throw new DirectoryNotFoundException($"INPUT_DIR not found: {s.InputDir}");
        List<string> files = DiaUmpireFiles.DiscoverInputs(s.InputDir);
        if (files.Count == 0) throw new FileNotFoundException($"No mzML files found in {s.InputDir}");
        string scope = s.DedupScope.Trim().ToLowerInvariant();
        if (scope != "group" && scope != "all") throw new ArgumentException($"DEDUP_SCOPE must be 'group' or 'all', got '{s.DedupScope}'");
        var groups = DiaUmpireFiles.GroupFilesByRun(files);
        log?.Invoke($"Found {files.Count} file(s) in {groups.Count} run group(s).");
        double fragPct = s.ExcludeCharge1 ? s.FragBelowPrecursorPct : 0.0;

        var kept = new List<Spectrum>(); var rows = new List<Stage1Row>();
        if (scope == "group")
        {
            foreach (var (label, gFiles) in groups)
            {
                log?.Invoke($"  --- Group '{(label.Length > 0 ? label : "(unnamed)")}' ({gFiles.Count} file(s)) ---");
                var spectra = LoadAllSpectra(gFiles, s.MinPeaks, s.MinIntensity, fragPct, log);
                if (spectra.Count == 0) continue;
                var (k, r) = Deduplicate(spectra, s.RtClusterWindow, s.DotpThreshold, s.DotpBinWidth, label, windows, log);
                kept.AddRange(k); rows.AddRange(r);
            }
        }
        else
        {
            var spectra = LoadAllSpectra(files, s.MinPeaks, s.MinIntensity, fragPct, log);
            if (spectra.Count == 0) throw new InvalidDataException("No spectra passed quality filters.");
            (kept, rows) = Deduplicate(spectra, s.RtClusterWindow, s.DotpThreshold, s.DotpBinWidth, "all", windows, log);
        }
        if (kept.Count == 0) throw new InvalidDataException("No spectra survived deduplication.");
        kept = kept.OrderBy(x => x.PrecursorMz).ThenBy(x => x.Charge).ToList();
        return (kept, rows);
    }

    /// <summary>Stage 1 report, sorted by (group, source_file, scan_id); same text as Python's csv.writer.</summary>
    public static int WriteCsv(IEnumerable<Stage1Row> rows, string path)
    {
        var sorted = rows.OrderBy(r => r.Group, StringComparer.Ordinal)
                         .ThenBy(r => r.SourceFile, StringComparer.Ordinal)
                         .ThenBy(r => r.ScanId).ToList();
        using var w = new StreamWriter(path, false, new UTF8Encoding(false));
        w.NewLine = "\r\n";
        w.WriteLine(string.Join(",", CsvColumns));
        foreach (Stage1Row r in sorted)
        {
            Spectrum? m = r.Match;
            string[] f =
            {
                Csv.Field(r.Group), Csv.Field(r.SourceFile), Inv(r.ScanId), Inv(r.QTier),
                PyNumber.Repr(PyNumber.Round(r.RetentionTime, 4)), PyNumber.Repr(PyNumber.Round(r.PrecursorMz, 4)),
                Inv(r.Charge), r.ChargeObserved ? "True" : "False", Inv(r.NPeaks),
                PyNumber.Repr(PyNumber.Round(r.Tic, 1)), r.Fate,
                r.NDuplicates.HasValue ? Inv(r.NDuplicates.Value) : "", Csv.Field(r.DupScanIds),
                m != null ? Csv.Field(m.SourceFile) : "", m != null ? Inv(m.ScanId) : "",
                m != null ? Inv(m.QTier) : "",
                m != null ? PyNumber.Repr(PyNumber.Round(m.RetentionTime, 4)) : "",
                m != null ? PyNumber.Repr(PyNumber.Round(m.PrecursorMz, 4)) : "",
                m != null ? Inv(m.Charge) : "",
                r.MatchDrt.HasValue ? PyNumber.Repr(PyNumber.Round(r.MatchDrt.Value, 4)) : "",
                r.MatchDotp.HasValue ? PyNumber.Repr(PyNumber.Round(r.MatchDotp.Value, 4)) : "",
            };
            w.WriteLine(string.Join(",", f));
        }
        return sorted.Count;
    }

    private static string Inv(int v) => v.ToString(CultureInfo.InvariantCulture);
}

/// <summary>Minimal CSV quoting compatible with Python's csv module (QUOTE_MINIMAL).</summary>
public static class Csv
{
    public static string Field(string s) =>
        s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
}
