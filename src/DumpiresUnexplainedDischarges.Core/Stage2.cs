using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>A blib spectrum with intensities normalised to the base peak (Python: load_spectra_from_blib dict).</summary>
public sealed class BlibSpectrum
{
    public long Id;
    public string PeptideSeq = "", MoleculeName = "";
    public double PrecursorMz;
    public int Charge;
    public int NumPeaks;
    public double? Rt;
    public double[] Mz = Array.Empty<double>(), Ints = Array.Empty<double>();
    public double TotalIntensity;                 // numpy sum of the normalised intensities
}

public sealed class Stage2Match
{
    public string PeptideSeq = "", MoleculeName = "";
    public double? PeptideRt, FeatureRt, RtDelta;
    public double PeptidePrecursorMz, FeaturePrecursorMz, Dotp;
    public int PeptideCharge, FeatureCharge;
    public long PeptideId, FeatureId;
}

public sealed class DedupPair
{
    public BlibSpectrum Kept = null!, Suppressed = null!;
    public double? DeltaRt;
    public double Dotp;
}

/// <summary>Stage 2: remove features matching identified peptides, then merge near-identical features.</summary>
public static class Stage2
{
    private static readonly CultureInfo CI = CultureInfo.InvariantCulture;

    public static List<BlibSpectrum> LoadSpectra(string path)
    {
        using var con = Blib.Open(path, readOnly: true);
        using var cmd = con.CreateCommand();
        cmd.CommandText = @"SELECT r.id, r.peptideSeq, r.moleculeName AS molecule_name,
                      r.precursorMZ, r.precursorCharge, r.numPeaks, r.retentionTime,
                      p.peakMZ, p.peakIntensity
               FROM   RefSpectra r
               JOIN   RefSpectraPeaks p ON p.RefSpectraId = r.id";
        var list = new List<BlibSpectrum>();
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            int n = rd.IsDBNull(5) ? 0 : rd.GetInt32(5);
            var (mz, ints) = Blib.DecodePeaks((byte[])rd[7], (byte[])rd[8], n);
            if (mz.Length == 0) continue;
            double max = ints.Max();
            if (max > 0) for (int i = 0; i < ints.Length; i++) ints[i] /= max;
            list.Add(new BlibSpectrum
            {
                Id = rd.GetInt64(0),
                PeptideSeq = rd.IsDBNull(1) ? "" : rd.GetString(1),
                MoleculeName = rd.IsDBNull(2) ? "" : rd.GetString(2),
                PrecursorMz = rd.GetDouble(3),
                Charge = rd.IsDBNull(4) ? 0 : rd.GetInt32(4),
                NumPeaks = n,
                Rt = rd.IsDBNull(6) ? null : rd.GetDouble(6),
                Mz = mz, Ints = ints,
            });
        }
        return list;
    }

    /// <summary>(rt, index) sorted by rt then index; items without RT left out (Python: build_rt_index).</summary>
    public static List<(double Rt, int Idx)> BuildRtIndex(IReadOnlyList<BlibSpectrum> items)
    {
        var idx = new List<(double, int)>(items.Count);
        for (int i = 0; i < items.Count; i++) if (items[i].Rt is double rt) idx.Add((rt, i));
        idx.Sort((a, b) => a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : a.Item2.CompareTo(b.Item2));
        return idx;
    }

    /// <summary>Indices with |rt - query| &lt;= tol, in index order (Python: candidates_by_rt).</summary>
    public static IEnumerable<int> CandidatesByRt(List<(double Rt, int Idx)> index, double query, double tol)
    {
        int lo = 0, hi = index.Count;
        while (lo < hi) { int mid = (lo + hi) >> 1; if (index[mid].Rt < query - tol) lo = mid + 1; else hi = mid; }
        for (int k = lo; k < index.Count && index[k].Rt <= query + tol; k++) yield return index[k].Idx;
    }

    public static double DotpSpectra(BlibSpectrum a, BlibSpectrum b, double binWidth) =>
        SpectrumMath.Dotp(a.Mz, a.Ints, b.Mz, b.Ints, binWidth);

    /// <summary>Best identified-peptide match per feature (Python: compare_features_to_peptides).</summary>
    public static List<Stage2Match> CompareFeaturesToPeptides(List<BlibSpectrum> id, List<BlibSpectrum> feats,
        double rtTol, double mzTol, double dotpMin, IsolationWindows? windows, Action<string>? log = null)
    {
        var rtIndex = BuildRtIndex(id);
        int nullRt = id.Count(s => s.Rt == null);
        if (nullRt > 0) log?.Invoke($"  !  {nullRt} identified spectra have no RT and will be excluded from matching.");
        var idVecs = new Dictionary<int, double>?[id.Count];
        var matches = new List<Stage2Match>();
        int noRt = 0;
        foreach (BlibSpectrum f in feats)
        {
            if (f.Rt is not double frt) { noRt++; continue; }
            var fv = SpectrumMath.MakeBinVector(f.Mz, f.Ints, mzTol);
            double best = -1; BlibSpectrum? bestPep = null;
            foreach (int i in CandidatesByRt(rtIndex, frt, rtTol))
            {
                BlibSpectrum p = id[i];
                if (windows != null && !windows.SameWindow(f.PrecursorMz, p.PrecursorMz)) continue;
                idVecs[i] ??= SpectrumMath.MakeBinVector(p.Mz, p.Ints, mzTol);
                double score = SpectrumMath.DotpSparse(fv, idVecs[i]!);
                if (score > best) { best = score; bestPep = p; }
            }
            if (best >= dotpMin && bestPep != null)
            {
                matches.Add(new Stage2Match
                {
                    PeptideSeq = bestPep.PeptideSeq, MoleculeName = f.MoleculeName,
                    PeptideRt = bestPep.Rt is double prt && prt != 0 ? PyNumber.Round(prt, 4) : null,
                    PeptidePrecursorMz = bestPep.PrecursorMz, PeptideCharge = bestPep.Charge, PeptideId = bestPep.Id,
                    FeatureId = f.Id, FeatureRt = frt != 0 ? PyNumber.Round(frt, 4) : null,
                    FeaturePrecursorMz = f.PrecursorMz, FeatureCharge = f.Charge,
                    RtDelta = bestPep.Rt is double prt2 && prt2 != 0 ? PyNumber.Round(Math.Abs(frt - prt2), 4) : null,
                    Dotp = PyNumber.Round(best, 4),
                });
            }
        }
        if (noRt > 0) log?.Invoke($"  !  {noRt} features had no RT and were skipped.");
        return matches;
    }

    public static void WriteStage2Csv(List<Stage2Match> matches, string path)
    {
        if (matches.Count == 0) return;
        using var w = new StreamWriter(path, false, new UTF8Encoding(false)) { NewLine = "\n" };
        w.WriteLine("peptide_seq,molecule_name,peptide_rt,peptide_precursor_mz,peptide_charge,peptide_id,feature_id,feature_rt,feature_precursor_mz,feature_charge,rt_delta,dotp");
        static string D(double? v) => v.HasValue ? PyNumber.Repr(v.Value) : "";
        foreach (var m in matches)
            w.WriteLine(string.Join(",", m.PeptideSeq, m.MoleculeName, D(m.PeptideRt), PyNumber.Repr(m.PeptidePrecursorMz),
                m.PeptideCharge.ToString(CI), m.PeptideId.ToString(CI), m.FeatureId.ToString(CI), D(m.FeatureRt),
                PyNumber.Repr(m.FeaturePrecursorMz), m.FeatureCharge.ToString(CI), D(m.RtDelta), PyNumber.Repr(m.Dotp)));
    }

    /// <summary>Copy source to dest and delete the given RefSpectra ids (Python: prune_features / dedup delete).</summary>
    public static int CopyWithout(string source, string dest, IEnumerable<long> ids)
    {
        File.Copy(source, dest, overwrite: true);
        using var con = Blib.Open(dest, readOnly: false);
        var tables = ExistingTables(con);
        int deleted = 0;
        using var tx = con.BeginTransaction();
        foreach (long[] chunk in ids.Chunk(500))
        {
            string ph = string.Join(",", chunk);
            deleted += Exec(con, tx, $"DELETE FROM RefSpectraPeaks WHERE RefSpectraId IN ({ph})", count: false);
            deleted += Exec(con, tx, $"DELETE FROM RefSpectra WHERE id IN ({ph})");
            foreach (string t in new[] { "RetentionTimes", "RefSpectraRetentionTimes", "SpectrumRetentionTimes" })
                if (tables.Contains(t)) Exec(con, tx, $"DELETE FROM {t} WHERE RefSpectraId IN ({ph})", count: false);
        }
        tx.Commit();
        Finalise(con);
        return deleted;
    }

    internal static int Exec(SqliteConnection con, SqliteTransaction? tx, string sql, bool count = true)
    {
        using var c = con.CreateCommand();
        c.Transaction = tx; c.CommandText = sql;
        int n = c.ExecuteNonQuery();
        return count ? n : 0;
    }

    internal static HashSet<string> ExistingTables(SqliteConnection con)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var c = con.CreateCommand();
        c.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
        using var r = c.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    /// <summary>Indexes and RetentionTimes column fixes Skyline needs (Python: finalise_blib).</summary>
    public static void Finalise(SqliteConnection con)
    {
        foreach (string sql in new[]
        {
            "CREATE INDEX IF NOT EXISTS idxPeptide      ON RefSpectra (peptideSeq)",
            "CREATE INDEX IF NOT EXISTS idxPeptideMod   ON RefSpectra (peptideModSeq, precursorCharge)",
            "CREATE INDEX IF NOT EXISTS idxMoleculeName ON RefSpectra (precursorAdduct, moleculeName)",
            "CREATE INDEX IF NOT EXISTS idxInChiKey     ON RefSpectra (inchiKey)",
            "CREATE INDEX IF NOT EXISTS idxRefIdPeaks   ON RefSpectraPeaks (RefSpectraId)",
        }) Exec(con, null, sql, count: false);
        if (ExistingTables(con).Contains("RefSpectraPeakAnnotations"))
            Exec(con, null, "CREATE INDEX IF NOT EXISTS idxRefIdPeakAnnotations ON RefSpectraPeakAnnotations (RefSpectraID)", count: false);

        var cols = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var c = con.CreateCommand())
        {
            c.CommandText = "PRAGMA table_info(RetentionTimes)";
            using var r = c.ExecuteReader();
            while (r.Read()) cols[r.GetString(1)] = r.GetString(1);
        }
        if (cols.TryGetValue("spectrumsourcefileid", out string? old) && !cols.ContainsKey("spectrumsourceid"))
            Exec(con, null, $"ALTER TABLE RetentionTimes RENAME COLUMN {old} TO SpectrumSourceId", count: false);
        foreach (string bad in new[] { "redundantrefspectraidid", "redundantrefspectraid" })
            if (cols.TryGetValue(bad, out string? b))
                try { Exec(con, null, $"ALTER TABLE RetentionTimes DROP COLUMN {b}", count: false); } catch (SqliteException) { }
    }

    /// <summary>
    /// Merge near-identical features (Python: deduplicate_features): most intense first; a later
    /// feature within rtTol, in the same isolation window, with dotp &gt;= dotpMin is suppressed.
    /// Writes dest = source without the suppressed features. Returns kept and pairs.
    /// </summary>
    public static (List<BlibSpectrum> Kept, List<DedupPair> Pairs, int Before) DeduplicateFeatures(
        string source, string dest, double rtTol, double mzTol, double dotpMin, IsolationWindows? windows)
    {
        var spectra = LoadSpectra(source);
        if (spectra.Count == 0) { File.Copy(source, dest, true); return (spectra, new(), 0); }
        foreach (var s in spectra) s.TotalIntensity = PyNumber.NumpySum(s.Ints);
        spectra = spectra.OrderByDescending(s => s.TotalIntensity).ToList();      // stable, like Python
        var rtIndex = BuildRtIndex(spectra);
        var vecs = new Dictionary<int, double>?[spectra.Count];
        Dictionary<int, double> Vec(int i) => vecs[i] ??= SpectrumMath.MakeBinVector(spectra[i].Mz, spectra[i].Ints, mzTol);

        var suppressed = new bool[spectra.Count];
        var kept = new List<BlibSpectrum>(); var pairs = new List<DedupPair>();
        for (int i = 0; i < spectra.Count; i++)
        {
            if (suppressed[i]) continue;
            BlibSpectrum f = spectra[i];
            kept.Add(f);
            if (f.Rt is not double frt) continue;
            foreach (int j in CandidatesByRt(rtIndex, frt, rtTol))
            {
                if (j <= i || suppressed[j]) continue;
                if (windows != null && !windows.SameWindow(f.PrecursorMz, spectra[j].PrecursorMz)) continue;
                double score = SpectrumMath.DotpSparse(Vec(i), Vec(j));
                if (score < dotpMin) continue;
                suppressed[j] = true;
                BlibSpectrum d = spectra[j];
                pairs.Add(new DedupPair
                {
                    Kept = f, Suppressed = d, Dotp = PyNumber.Round(score, 6),
                    DeltaRt = d.Rt is double drt ? PyNumber.Round(Math.Abs(frt - drt), 6) : null,
                });
            }
        }
        CopyWithout(source, dest, pairs.Select(p => p.Suppressed.Id));
        return (kept, pairs, spectra.Count);
    }

    /// <summary>Stage 2 dedup report in the Stage 1 column layout (Python: write_dedup_report).</summary>
    public static void WriteDedupReport(List<BlibSpectrum> kept, List<DedupPair> pairs, string path)
    {
        string[] cols =
        {
            "group", "source_file", "scan_id", "q_tier", "retention_time_min", "precursor_mz", "charge",
            "charge_observed", "n_peaks", "tic", "fate", "match_source_file", "match_scan_id", "match_q_tier",
            "match_rt_min", "match_precursor_mz", "match_charge", "delta_rt_min", "dotp",
        };
        var scanRx = new Regex(@"__scan(\d+)");
        string Scan(string mol, long fallback)
        {
            Match m = scanRx.Match(mol);
            return m.Success ? m.Groups[1].Value.TrimStart('0').PadLeft(1, '0') : fallback.ToString(CI);
        }
        static string F(double? v) => v.HasValue ? PyNumber.G(v.Value) : "";
        static string R6(double? v) => v.HasValue ? PyNumber.G(PyNumber.Round(v.Value, 6)) : "";

        var dups = new Dictionary<long, List<DedupPair>>();
        foreach (var p in pairs)
        {
            if (!dups.TryGetValue(p.Kept.Id, out var l)) dups[p.Kept.Id] = l = new List<DedupPair>();
            l.Add(p);
        }
        // Python: dict keyed by id (last wins), sorted stably by rounded RT ("" -> 0.0)
        var keptById = new Dictionary<long, BlibSpectrum>();
        var order = new List<long>();
        foreach (var s in kept) { if (!keptById.ContainsKey(s.Id)) order.Add(s.Id); keptById[s.Id] = s; }
        var sorted = order.OrderBy(id => keptById[id].Rt is double rt ? PyNumber.Round(rt, 6) : 0.0).ToList();

        using var w = new StreamWriter(path, false, new UTF8Encoding(false)) { NewLine = "\n" };
        w.WriteLine(string.Join(",", cols));
        foreach (long id in sorted)
        {
            var s = keptById[id];
            w.WriteLine(string.Join(",", "", s.MoleculeName, Scan(s.MoleculeName, s.Id), "", R6(s.Rt),
                PyNumber.G(s.PrecursorMz), s.Charge.ToString(CI), "", s.NumPeaks.ToString(CI),
                PyNumber.G(PyNumber.Round(s.TotalIntensity, 1)), "kept", "", "", "", "", "", "", "", ""));
            if (!dups.TryGetValue(id, out var dl)) continue;
            foreach (var p in dl)
            {
                var d = p.Suppressed;
                w.WriteLine(string.Join(",", "", d.MoleculeName, Scan(d.MoleculeName, d.Id), "", R6(d.Rt),
                    PyNumber.G(d.PrecursorMz), d.Charge.ToString(CI), "", d.NumPeaks.ToString(CI),
                    PyNumber.G(PyNumber.Round(PyNumber.Round(d.TotalIntensity, 6), 1)), "duplicate",
                    p.Kept.MoleculeName, Scan(p.Kept.MoleculeName, p.Kept.Id), "", R6(p.Kept.Rt),
                    PyNumber.G(p.Kept.PrecursorMz), p.Kept.Charge.ToString(CI), F(p.DeltaRt), F(p.Dotp)));
            }
        }
    }
}
