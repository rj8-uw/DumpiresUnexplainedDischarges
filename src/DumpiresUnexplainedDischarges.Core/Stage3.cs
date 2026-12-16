using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace DumpiresUnexplainedDischarges.Core;

public sealed class PrecursorFeature
{
    public double PrecursorMz, Rt, Area, Dotp;
    public int Charge;
}

public sealed class Ms2Feature
{
    public string Molecule = "";
    public double PrecursorMz, Rt;
    public int Charge;
}

public sealed class Stage3Match
{
    public Ms2Feature Ms2 = null!;
    public PrecursorFeature Ms1 = null!;
    public double Ms2Rt, Ms1Rt, RtDelta, WinStart, WinEnd;
    public int NCandidates;
}

public sealed class Stage3Unassigned
{
    public Ms2Feature Ms2 = null!;
    public string Reason = "";
}

/// <summary>Stage 3: assign Hardklor/Bullseye MS1 precursors to MS2 features; averagine formulas.</summary>
public static class Stage3
{
    private static readonly CultureInfo CI = CultureInfo.InvariantCulture;

    // ── averagine ──────────────────────────────────────────────────────────
    private static readonly string[] Elements = { "C", "H", "N", "O", "S" };
    private static readonly double[] Averagine = { 4.9384, 7.7583, 1.3577, 1.4773, 0.0417 };
    private static readonly double[] MonoMass = { 12.000000, 1.0078250319, 14.0030740052, 15.9949146221, 31.97207069 };
    private static readonly double AvgUnitMass = SeqSum(Enumerable.Range(0, 5).Select(i => Averagine[i] * MonoMass[i]));
    public const double Proton = 1.00727646677;

    private static double SeqSum(IEnumerable<double> xs) { double s = 0; foreach (double x in xs) s += x; return s; }

    public static double NeutralMass(double mz, int charge) => mz * charge - charge * Proton;

    /// <summary>Peptide-like elemental formula for a neutral mass, with a [+delta] mass remainder (Python: _averagine_formula).</summary>
    public static string AveragineFormula(double mz, int charge)
    {
        double neutral = NeutralMass(mz, charge);
        double units = neutral / AvgUnitMass;
        var counts = new long[5];
        for (int i = 0; i < 5; i++) counts[i] = Math.Max(0, (long)Math.Round(Averagine[i] * units, MidpointRounding.ToEven));
        double formulaMass = 0;
        for (int i = 0; i < 5; i++) formulaMass += counts[i] * MonoMass[i];
        double delta = neutral - formulaMass;
        var sb = new StringBuilder();
        for (int i = 0; i < 5; i++) if (counts[i] > 0) sb.Append(Elements[i]).Append(counts[i].ToString(CI));
        if (Math.Abs(delta) > 0.0001) sb.Append('[').Append(delta >= 0 ? "+" : "").Append(PyNumber.Fixed(delta, 4)).Append(']');
        return sb.ToString();
    }

    public static string AdductSkyline(int charge) => charge == 1 ? "[M+H]" : $"[M+{charge}H]";

    // ── CSV inputs ─────────────────────────────────────────────────────────
    private static string Norm(string s) => string.Concat(s.ToLowerInvariant().Where(c => !char.IsWhiteSpace(c)));

    private static int? FindCol(string[] header, params string[] names)
    {
        var map = new Dictionary<string, int>();
        for (int i = 0; i < header.Length; i++) map[Norm(header[i])] = i;    // last duplicate wins, like Python
        foreach (string n in names) if (map.TryGetValue(Norm(n), out int i)) return i;
        return null;
    }

    /// <summary>Hardklor/Bullseye MS1 features from a Skyline report (Python: load_ms1_csv).</summary>
    public static List<PrecursorFeature> LoadMs1Csv(string path, double minArea, double minDotp, Action<string>? log = null)
    {
        var rows = CsvReader.Read(path);
        string[] h = rows.Header;
        int? mzC = FindCol(h, "Precursor Mz"), rtC = FindCol(h, "Best Retention Time"), zC = FindCol(h, "Precursor Charge");
        int? dotpC = FindCol(h, "Isotope Dot Product", "Average Isotope Dot Product");
        int? areaC = FindCol(h, "Total Area Ms1", "Total Area MS1");
        var missing = new List<string>();
        if (mzC == null) missing.Add("Precursor Mz");
        if (rtC == null) missing.Add("Best Retention Time");
        if (zC == null) missing.Add("Precursor Charge");
        if (missing.Count > 0) throw new InvalidDataException($"MS1 CSV missing required columns: {string.Join(", ", missing)} (available: {string.Join(", ", h)})");
        if (minDotp > 0 && dotpC == null) log?.Invoke($"  !  MIN_MS1_DOTP={PyNumber.Repr(minDotp)} set but no 'Isotope Dot Product' column found -- dotp filter not applied.");
        if (minArea > 0 && areaC == null) log?.Invoke($"  !  MIN_MS1_AREA={PyNumber.Repr(minArea)} set but no 'Total Area MS1' column found -- every row treated as area=0 and rejected.");
        var list = new List<PrecursorFeature>();
        int nArea = 0, nDotp = 0;
        foreach (string[] r in rows.Rows)
        {
            if (!PyParse.TryFloat(Cell(r, mzC!.Value), out double mz) || !PyParse.TryFloat(Cell(r, rtC!.Value), out double rt)
                || !PyParse.TryFloat(Cell(r, zC!.Value), out double zf)) continue;
            double area = 0;
            if (areaC != null)
            {
                string a = Cell(r, areaC.Value);
                if (a.Length > 0 && !PyParse.TryFloat(a, out area)) continue;
            }
            if (minArea > 0 && area < minArea) { nArea++; continue; }
            double dotp = 0;
            if (dotpC != null && !PyParse.TryFloat(Cell(r, dotpC.Value), out dotp)) dotp = 0;
            if (minDotp > 0 && dotp < minDotp) { nDotp++; continue; }
            list.Add(new PrecursorFeature { PrecursorMz = mz, Rt = rt, Charge = (int)Math.Truncate(zf), Area = area, Dotp = dotp });
        }
        var notes = new List<string>();
        if (nArea > 0) notes.Add($"{nArea:N0} below min area");
        if (nDotp > 0) notes.Add($"{nDotp:N0} below min dotp ({PyNumber.Repr(minDotp)})");
        log?.Invoke($"  Loaded {list.Count:N0} MS1 features from {path}{(notes.Count > 0 ? $"  ({string.Join(", ", notes)} removed)" : "")}");
        return list;
    }

    /// <summary>Identified peptide precursors from a Skyline report (Python: load_peptide_csv).</summary>
    public static List<PrecursorFeature> LoadPeptideCsv(string path, double idotpMin, Action<string>? log = null)
    {
        var rows = CsvReader.Read(path);
        string[] h = rows.Header;
        int? mzC = FindCol(h, "Precursor Mz"), rtC = FindCol(h, "Best Retention Time", "Average Measured Retention Time");
        int? zC = FindCol(h, "Precursor Charge"), idC = FindCol(h, "Isotope Dot Product", "Average Isotope Dot Product");
        if (mzC == null || rtC == null || zC == null)
            throw new InvalidDataException($"Peptide CSV missing required columns (available: {string.Join(", ", h)})");
        if (idotpMin > 0 && idC == null) log?.Invoke($"  !  PEPTIDE_IDOTP_MIN={PyNumber.Repr(idotpMin)} set but no 'Isotope Dot Product' column found -- all rows will be used.");
        var list = new List<PrecursorFeature>();
        int total = 0;
        foreach (string[] r in rows.Rows)
        {
            total++;
            if (!PyParse.TryFloat(Cell(r, mzC.Value), out double mz) || !PyParse.TryFloat(Cell(r, rtC.Value), out double rt)
                || !PyParse.TryFloat(Cell(r, zC.Value), out double zf)) continue;
            if (idotpMin > 0 && idC != null)
                if (!PyParse.TryFloat(Cell(r, idC.Value), out double idp) || idp < idotpMin) continue;
            list.Add(new PrecursorFeature { PrecursorMz = mz, Rt = rt, Charge = (int)Math.Truncate(zf) });
        }
        log?.Invoke($"  Loaded {list.Count:N0}/{total:N0} peptide precursors from {path}");
        return list;
    }

    /// <summary>Peptide precursors from the identified blib when no peptide CSV is given (Python: load_peptide_from_blib).</summary>
    public static List<PrecursorFeature> LoadPeptidesFromBlib(string path)
    {
        using var con = Blib.Open(path, readOnly: true);
        using var c = con.CreateCommand();
        c.CommandText = "SELECT precursorMZ, precursorCharge, retentionTime FROM RefSpectra";
        var groups = new Dictionary<(string, int), List<(double Mz, double Rt)>>();
        var order = new List<(string, int)>();
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(0) || r.IsDBNull(1) || r.IsDBNull(2)) continue;
            double mz = r.GetDouble(0); int z = r.GetInt32(1);
            if (mz == 0 || z == 0) continue;
            var key = (PyNumber.Fixed(mz, 4), z);
            if (!groups.TryGetValue(key, out var l)) { groups[key] = l = new(); order.Add(key); }
            l.Add((mz, r.GetDouble(2)));
        }
        return order.Select(k =>
        {
            var m = groups[k].OrderBy(x => x.Rt).ToList()[groups[k].Count / 2];
            return new PrecursorFeature { PrecursorMz = m.Mz, Rt = m.Rt, Charge = k.Item2 };
        }).ToList();
    }

    private static string Cell(string[] r, int i) => i < r.Length ? r[i] : "";

    // ── RT index over precursor features ───────────────────────────────────
    private static List<(double Rt, int Idx)> RtIndex(IReadOnlyList<PrecursorFeature> f)
    {
        var idx = Enumerable.Range(0, f.Count).Select(i => (f[i].Rt, i)).ToList();
        idx.Sort((a, b) => a.Rt != b.Rt ? a.Rt.CompareTo(b.Rt) : a.i.CompareTo(b.i));
        return idx;
    }

    private static IEnumerable<int> Candidates(List<(double Rt, int Idx)> index, double q, double tol)
    {
        int lo = 0, hi = index.Count;
        while (lo < hi) { int mid = (lo + hi) >> 1; if (index[mid].Rt < q - tol) lo = mid + 1; else hi = mid; }
        for (int k = lo; k < index.Count && index[k].Rt <= q + tol; k++) yield return index[k].Idx;
    }

    /// <summary>Collapse the same MS1 feature seen in two overlapping GPF injections (Python: dedup_ms1_features).</summary>
    public static (List<PrecursorFeature> Kept, int Suppressed) DedupMs1(List<PrecursorFeature> f, double mzTolPpm, double rtTol)
    {
        if (f.Count < 2) return (f.ToList(), 0);
        var ranked = f.OrderBy(x => -x.Dotp).ThenBy(x => -x.Area).ToList();
        var index = RtIndex(ranked);
        var sup = new bool[ranked.Count];
        for (int i = 0; i < ranked.Count; i++)
        {
            if (sup[i]) continue;
            var a = ranked[i];
            double tol = a.PrecursorMz * mzTolPpm / 1e6;
            foreach (int j in Candidates(index, a.Rt, rtTol))
            {
                if (j <= i || sup[j]) continue;
                if (ranked[j].Charge != a.Charge) continue;
                if (Math.Abs(ranked[j].PrecursorMz - a.PrecursorMz) <= tol) sup[j] = true;
            }
        }
        return (ranked.Where((_, i) => !sup[i]).ToList(), sup.Count(x => x));
    }

    /// <summary>Drop MS1 features that are a known peptide precursor (Python: filter_ms1_by_peptide_exclusion).</summary>
    public static (List<PrecursorFeature> Kept, int Excluded) ExcludePeptides(List<PrecursorFeature> ms1, List<PrecursorFeature> peps,
                                                                              double mzTol, double rtTol)
    {
        if (peps.Count == 0) return (ms1, 0);
        var index = RtIndex(peps);
        var kept = new List<PrecursorFeature>(); int n = 0;
        foreach (var m in ms1)
        {
            bool excl = Candidates(index, m.Rt, rtTol).Any(i => peps[i].Charge == m.Charge && Math.Abs(peps[i].PrecursorMz - m.PrecursorMz) <= mzTol);
            if (excl) n++; else kept.Add(m);
        }
        return (kept, n);
    }

    public static List<Ms2Feature> LoadMs2FromBlib(string path)
    {
        using var con = Blib.Open(path, readOnly: true);
        using var c = con.CreateCommand();
        c.CommandText = "SELECT moleculeName, precursorMZ, precursorCharge, retentionTime FROM RefSpectra WHERE moleculeName IS NOT NULL AND moleculeName != ''";
        var list = new List<Ms2Feature>();
        using var r = c.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(3)) continue;
            list.Add(new Ms2Feature { Molecule = r.GetString(0), PrecursorMz = r.GetDouble(1), Charge = r.IsDBNull(2) ? 0 : r.GetInt32(2), Rt = r.GetDouble(3) });
        }
        return list;
    }

    /// <summary>
    /// Every MS1 candidate within rtTol whose m/z lies in the MS2 feature's isolation window
    /// (lower edge extended by windowLowExt for C12 recovery) is a match (Python: match_ms1_to_ms2).
    /// </summary>
    public static (List<Stage3Match> Matches, List<Stage3Unassigned> Unassigned) Match(
        List<Ms2Feature> ms2, List<PrecursorFeature> ms1, IsolationWindows windows, double rtTol, double windowLowExt,
        Action<string>? log = null)
    {
        var index = RtIndex(ms1);
        var matches = new List<Stage3Match>(); var un = new List<Stage3Unassigned>();
        int ambiguous = 0;
        foreach (var f in ms2)
        {
            var w = windows.Find(f.PrecursorMz);
            if (w == null)
            {
                log?.Invoke($"  !  No isolation window for MS2 '{f.Molecule}' (m/z {PyNumber.Fixed(f.PrecursorMz, 4)}) -- skipping.");
                un.Add(new Stage3Unassigned { Ms2 = f, Reason = "no_isolation_window" });
                continue;
            }
            var (ws, we) = w.Value;
            var cands = Candidates(index, f.Rt, rtTol).Select(i => ms1[i])
                .Where(m => ws - windowLowExt <= m.PrecursorMz && m.PrecursorMz <= we).ToList();
            if (cands.Count == 0) { un.Add(new Stage3Unassigned { Ms2 = f, Reason = "no_ms1_candidate" }); continue; }
            if (cands.Count > 1) ambiguous++;
            foreach (var m in cands)
                matches.Add(new Stage3Match
                {
                    Ms2 = f, Ms1 = m, Ms2Rt = PyNumber.Round(f.Rt, 4), Ms1Rt = PyNumber.Round(m.Rt, 4),
                    RtDelta = PyNumber.Round(Math.Abs(f.Rt - m.Rt), 4), WinStart = ws, WinEnd = we, NCandidates = cands.Count,
                });
        }
        int nAssigned = matches.Select(m => m.Ms2.Molecule).Distinct().Count();
        log?.Invoke($"  MS2 features total       : {ms2.Count:N0}");
        log?.Invoke($"  MS2 with >= 1 MS1 match  : {nAssigned:N0}");
        log?.Invoke($"  MS2 unassigned           : {un.Count:N0}");
        log?.Invoke($"  MS2 with > 1 MS1 match   : {ambiguous:N0}  (each candidate gets its own blib entry)");
        log?.Invoke($"  Total MS2/MS1 pairs      : {matches.Count:N0}");
        return (matches, un);
    }

    // ── blib writing ───────────────────────────────────────────────────────
    private sealed class SourceRow
    {
        public long FileId; public string SpecId = ""; public int NumPeaks; public byte[] Mz = null!, Ints = null!;
    }

    /// <summary>Averagine formula for every entry that has none (Python: _apply_averagine_to_blib).</summary>
    public static int ApplyAveragine(SqliteConnection con, SqliteTransaction? tx)
    {
        var todo = new List<(long, double, int)>();
        using (var c = con.CreateCommand())
        {
            c.Transaction = tx;
            c.CommandText = "SELECT id, precursorMZ, precursorCharge FROM RefSpectra WHERE chemicalFormula IS NULL OR chemicalFormula = ''";
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                double mz = r.IsDBNull(1) ? 0 : r.GetDouble(1); int z = r.IsDBNull(2) ? 0 : r.GetInt32(2);
                if (mz != 0 && z != 0) todo.Add((r.GetInt64(0), mz, z));
            }
        }
        using var u = Blib.Cmd(con, tx, "UPDATE RefSpectra SET chemicalFormula = $f WHERE id = $id", "$f", "$id");
        foreach (var (id, mz, z) in todo) { u.Parameters["$f"].Value = AveragineFormula(mz, z); u.Parameters["$id"].Value = id; u.ExecuteNonQuery(); }
        return todo.Count;
    }

    /// <summary>
    /// Copy input to output, add an entry per (MS2 feature, MS1 precursor) named
    /// &lt;feature&gt;__ms1_&lt;mz&gt;_z&lt;z&gt; with the MS1 m/z, charge and RT and the feature's peaks
    /// (Python: write_assigned_blib). Returns (n original formulas, n written).
    /// </summary>
    public static (int Formulas, int Written) WriteAssignedBlib(string input, string output, List<Stage3Match> matches,
                                                               bool keepOriginals, Action<string>? log = null)
    {
        // First entry per molecule name, in load order (Python: load_blib_spectra_for_assignment)
        var src = new Dictionary<string, SourceRow>(StringComparer.Ordinal);
        using (var con = Blib.Open(input, readOnly: true))
        using (var c = con.CreateCommand())
        {
            c.CommandText = @"SELECT r.moleculeName, r.numPeaks, r.fileID, r.SpecIDinFile, p.peakMZ, p.peakIntensity
                              FROM RefSpectra r JOIN RefSpectraPeaks p ON p.RefSpectraId = r.id";
            using var r = c.ExecuteReader();
            while (r.Read())
            {
                string name = r.IsDBNull(0) ? "" : r.GetString(0);
                if (src.ContainsKey(name)) continue;
                string spec = r.IsDBNull(3) ? "" : r.GetString(3);
                src[name] = new SourceRow
                {
                    NumPeaks = r.GetInt32(1), FileId = r.IsDBNull(2) ? 0 : r.GetInt64(2),
                    SpecId = spec.Length > 0 ? spec : name, Mz = (byte[])r[4], Ints = (byte[])r[5],
                };
            }
        }

        File.Copy(input, output, overwrite: true);
        using var db = Blib.Open(output, readOnly: false);
        var tables = Stage2.ExistingTables(db);
        long fallbackFile;   // looked up before the transaction
        using (var c = db.CreateCommand()) { c.CommandText = "SELECT id FROM SpectrumSourceFiles ORDER BY id LIMIT 1"; fallbackFile = c.ExecuteScalar() is long l ? l : 1; }
        using var tx = db.BeginTransaction();
        int nFormula = ApplyAveragine(db, tx);
        using var ins = Blib.Cmd(db, tx, @"INSERT INTO RefSpectra (peptideSeq, precursorMZ, precursorCharge, peptideModSeq, prevAA, nextAA,
                copies, numPeaks, retentionTime, fileID, SpecIDinFile, score, scoreType, moleculeName, precursorAdduct,
                chemicalFormula, inchiKey, otherKeys, totalIonCurrent, startTime, endTime, ionMobility,
                collisionalCrossSectionSqA, ionMobilityHighEnergyOffset, ionMobilityType)
            VALUES ('', $mz, $z, '', NULL, NULL, 1, $n, $rt, $fid, $sid, 0, 0, $name, $adduct, $formula, '', '', 0,
                    NULL, NULL, NULL, NULL, NULL, 0);
            SELECT last_insert_rowid();", "$mz", "$z", "$n", "$rt", "$fid", "$sid", "$name", "$adduct", "$formula");
        using var insP = Blib.Cmd(db, tx, "INSERT INTO RefSpectraPeaks (RefSpectraID, peakMZ, peakIntensity) VALUES ($id,$m,$i)", "$id", "$m", "$i");
        using var insRt = Blib.Cmd(db, tx, "INSERT INTO RetentionTimes (RefSpectraID, SpectrumSourceID, retentionTime, bestSpectrum) VALUES ($id,$fid,$rt,1)", "$id", "$fid", "$rt");
        using var insProt = tables.Contains("RefSpectraProteins")
            ? Blib.Cmd(db, tx, "INSERT INTO RefSpectraProteins (RefSpectraId, ProteinId) VALUES ($id,1)", "$id") : null;

        var seen = new HashSet<(string, string, int)>();
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        int written = 0, skipped = 0;
        foreach (var m in matches)
        {
            string mol = m.Ms2.Molecule;
            if (!seen.Add((mol, PyNumber.Fixed(m.Ms1.PrecursorMz, 4), m.Ms1.Charge))) continue;
            if (!src.TryGetValue(mol, out var s)) { log?.Invoke($"  !  Molecule '{mol}' not found in blib -- skipping."); skipped++; continue; }
            int z = m.Ms1.Charge;
            // Python looks the file id up under the wrong key, so every MS1-assigned entry gets the
            // first source file; kept identical for now (see session notes).
            long fid = fallbackFile;
            ins.Parameters["$mz"].Value = m.Ms1.PrecursorMz;
            ins.Parameters["$z"].Value = z;
            ins.Parameters["$n"].Value = s.NumPeaks;
            ins.Parameters["$rt"].Value = m.Ms1Rt;
            ins.Parameters["$fid"].Value = fid;
            ins.Parameters["$sid"].Value = s.SpecId;
            ins.Parameters["$name"].Value = $"{mol}__ms1_{PyNumber.Fixed(m.Ms1.PrecursorMz, 4)}_z{z}";
            ins.Parameters["$adduct"].Value = AdductSkyline(z);
            ins.Parameters["$formula"].Value = z > 0 ? AveragineFormula(m.Ms1.PrecursorMz, z) : "";
            long id = (long)ins.ExecuteScalar()!;
            insP.Parameters["$id"].Value = id; insP.Parameters["$m"].Value = s.Mz; insP.Parameters["$i"].Value = s.Ints; insP.ExecuteNonQuery();
            insRt.Parameters["$id"].Value = id; insRt.Parameters["$fid"].Value = fid; insRt.Parameters["$rt"].Value = m.Ms1Rt; insRt.ExecuteNonQuery();
            if (insProt != null) { insProt.Parameters["$id"].Value = id; insProt.ExecuteNonQuery(); }
            assigned.Add(mol);
            written++;
        }

        if (!keepOriginals && assigned.Count > 0)
        {
            foreach (string[] chunk in assigned.Chunk(500))
            {
                using var d1 = db.CreateCommand(); d1.Transaction = tx;
                using var d2 = db.CreateCommand(); d2.Transaction = tx;
                var names = string.Join(",", chunk.Select((_, k) => "$n" + k));
                d1.CommandText = $"DELETE FROM RefSpectraPeaks WHERE RefSpectraId IN (SELECT id FROM RefSpectra WHERE moleculeName IN ({names}) AND moleculeName NOT LIKE '%__ms1_%')";
                d2.CommandText = $"DELETE FROM RefSpectra WHERE moleculeName IN ({names}) AND moleculeName NOT LIKE '%__ms1_%'";
                for (int k = 0; k < chunk.Length; k++) { d1.Parameters.AddWithValue("$n" + k, chunk[k]); d2.Parameters.AddWithValue("$n" + k, chunk[k]); }
                d1.ExecuteNonQuery(); d2.ExecuteNonQuery();
            }
            log?.Invoke($"  Removed original entries for {assigned.Count:N0} assigned features.");
        }
        Stage2.Exec(db, tx, "UPDATE LibInfo SET numSpecs = (SELECT COUNT(*) FROM RefSpectra)", count: false);
        tx.Commit();
        Stage2.Finalise(db);
        log?.Invoke($"  New MS1-assigned entries written : {written:N0}");
        if (skipped > 0) log?.Invoke($"  Entries skipped (not in blib)    : {skipped:N0}");
        int nNew = matches.Count == 0 ? 0 : written;
        log?.Invoke($"  Averagine formula applied to {nFormula:N0} original + {nNew:N0} MS1-assigned entries ({nFormula + nNew:N0} total).");
        return (nFormula, written);
    }

    /// <summary>Copy input to output and give every entry an averagine formula (no MS1 matches / no MS1 CSV).</summary>
    public static int CopyWithAveragine(string input, string output)
    {
        File.Copy(input, output, overwrite: true);
        using var db = Blib.Open(output, readOnly: false);
        using var tx = db.BeginTransaction();
        int n = ApplyAveragine(db, tx);
        tx.Commit();
        return n;
    }

    /// <summary>Stage 3 report (Python: write_report).</summary>
    public static void WriteReport(List<Stage3Match> matches, List<Stage3Unassigned> un, string path)
    {
        using var w = new StreamWriter(path, false, new UTF8Encoding(false)) { NewLine = "\r\n" };
        w.WriteLine("ms2_molecule,ms2_rt,ms2_rt_source,ms2_precursor_mz,ms2_charge,ms1_precursor_mz,ms1_rt,ms1_charge,ms1_area,ms1_dotp,rt_delta,isolation_window_start,isolation_window_end,n_candidates,status");
        static string R(double v) => PyNumber.Repr(v);
        foreach (var m in matches)
            w.WriteLine(string.Join(",", Csv.Field(m.Ms2.Molecule), R(m.Ms2Rt), "blib", R(m.Ms2.PrecursorMz), m.Ms2.Charge.ToString(CI),
                R(m.Ms1.PrecursorMz), R(m.Ms1Rt), m.Ms1.Charge.ToString(CI), R(m.Ms1.Area), R(m.Ms1.Dotp), R(m.RtDelta),
                R(m.WinStart), R(m.WinEnd), m.NCandidates.ToString(CI), m.NCandidates > 1 ? "ambiguous" : "assigned"));
        foreach (var u in un)
            w.WriteLine(string.Join(",", Csv.Field(u.Ms2.Molecule), R(u.Ms2.Rt), "blib", R(u.Ms2.PrecursorMz), u.Ms2.Charge.ToString(CI),
                "", "", "", "", "", "", "", "", "0", u.Reason));
    }

    /// <summary>
    /// Delete every charge-1 entry, and any original whose only MS1 assignments were charge 1
    /// (Python: _remove_charge1_from_blib). Returns (charge-1 removed, originals removed).
    /// </summary>
    public static (int Charge1, int Orphans) RemoveCharge1(string path)
    {
        using var db = Blib.Open(path, readOnly: false);
        var tables = Stage2.ExistingTables(db);
        var bases = new HashSet<string>(StringComparer.Ordinal);
        foreach (string n in Strings(db, "SELECT moleculeName FROM RefSpectra WHERE precursorCharge = 1 AND moleculeName LIKE '%__ms1_%'"))
        {
            int k = n.IndexOf("__ms1_", StringComparison.Ordinal);
            bases.Add(k >= 0 ? n[..k] : n);
        }
        var ids = Longs(db, "SELECT id FROM RefSpectra WHERE precursorCharge = 1");
        if (ids.Count == 0) return (0, 0);
        using var tx = db.BeginTransaction();
        void Delete(List<long> idList)
        {
            foreach (long[] chunk in idList.Chunk(500))
            {
                string ph = string.Join(",", chunk);
                Stage2.Exec(db, tx, $"DELETE FROM RefSpectraPeaks WHERE RefSpectraId IN ({ph})", false);
                Stage2.Exec(db, tx, $"DELETE FROM RefSpectra WHERE id IN ({ph})", false);
                foreach (string t in new[] { "RetentionTimes", "RefSpectraRetentionTimes", "SpectrumRetentionTimes" })
                    if (tables.Contains(t)) Stage2.Exec(db, tx, $"DELETE FROM {t} WHERE RefSpectraId IN ({ph})", false);
            }
        }
        Delete(ids);
        var orphans = new List<long>();
        using var cnt = Blib.Cmd(db, tx, "SELECT COUNT(*) FROM RefSpectra WHERE moleculeName LIKE $p ESCAPE '\\' AND precursorCharge != 1", "$p");
        using var orig = Blib.Cmd(db, tx, "SELECT id FROM RefSpectra WHERE moleculeName = $b AND moleculeName NOT LIKE '%__ms1_%'", "$b");
        foreach (string b in bases)
        {
            cnt.Parameters["$p"].Value = LikeEscape(b + "__ms1_") + "%";
            if ((long)cnt.ExecuteScalar()! != 0) continue;
            orig.Parameters["$b"].Value = b;
            using var r = orig.ExecuteReader();
            while (r.Read()) orphans.Add(r.GetInt64(0));
        }
        if (orphans.Count > 0) Delete(orphans);
        Stage2.Exec(db, tx, "UPDATE LibInfo SET numSpecs = (SELECT COUNT(*) FROM RefSpectra)", false);
        tx.Commit();
        return (ids.Count, orphans.Count);
    }

    public static string LikeEscape(string s) => s.Replace("\\", "\\\\").Replace("_", "\\_").Replace("%", "\\%");

    /// <summary>Append __scan{N} (N = 1-based position by id) to every molecule name (Python: _stamp_scan_numbers).</summary>
    public static int StampScanNumbers(string path)
    {
        using var db = Blib.Open(path, readOnly: false);
        var rows = new List<(long, string)>();
        using (var c = db.CreateCommand())
        {
            c.CommandText = "SELECT id, moleculeName FROM RefSpectra ORDER BY id";
            using var r = c.ExecuteReader();
            while (r.Read()) rows.Add((r.GetInt64(0), r.IsDBNull(1) ? "" : r.GetString(1)));
        }
        var rx = new Regex(@"__scan\d+$");
        using var tx = db.BeginTransaction();
        using var u = Blib.Cmd(db, tx, "UPDATE RefSpectra SET moleculeName = $n WHERE id = $id", "$n", "$id");
        int scan = 0;
        foreach (var (id, name) in rows)
        {
            scan++;
            u.Parameters["$n"].Value = $"{rx.Replace(name, "", 1)}__scan{scan}";
            u.Parameters["$id"].Value = id;
            u.ExecuteNonQuery();
        }
        tx.Commit();
        return rows.Count;
    }

    private static List<string> Strings(SqliteConnection db, string sql)
    {
        var l = new List<string>();
        using var c = db.CreateCommand(); c.CommandText = sql;
        using var r = c.ExecuteReader();
        while (r.Read()) l.Add(r.IsDBNull(0) ? "" : r.GetString(0));
        return l;
    }

    private static List<long> Longs(SqliteConnection db, string sql)
    {
        var l = new List<long>();
        using var c = db.CreateCommand(); c.CommandText = sql;
        using var r = c.ExecuteReader();
        while (r.Read()) l.Add(r.GetInt64(0));
        return l;
    }
}

/// <summary>Python float() semantics for CSV cells: surrounding whitespace, nan/inf spellings.</summary>
public static class PyParse
{
    public static bool TryFloat(string s, out double v)
    {
        string t = s.Trim();
        switch (t.ToLowerInvariant().TrimStart('+'))
        {
            case "nan": v = double.NaN; return true;
            case "inf": case "infinity": v = t.StartsWith('-') ? double.NegativeInfinity : double.PositiveInfinity; return true;
            case "-nan": v = double.NaN; return true;
            case "-inf": case "-infinity": v = double.NegativeInfinity; return true;
        }
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && t.Length > 0;
    }
}

/// <summary>RFC-4180 CSV reader (quoted fields, doubled quotes, embedded newlines); strips a UTF-8 BOM.</summary>
public static class CsvReader
{
    public sealed record Table(string[] Header, List<string[]> Rows);

    public static Table Read(string path)
    {
        string text = File.ReadAllText(path);
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var rows = new List<string[]>();
        var row = new List<string>(); var field = new StringBuilder();
        bool inQ = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inQ)
            {
                if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; } else inQ = false; }
                else field.Append(c);
            }
            else if (c == '"') inQ = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                if (!(row.Count == 1 && row[0].Length == 0)) rows.Add(row.ToArray());
                row.Clear();
            }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row.ToArray()); }
        if (rows.Count == 0) return new Table(Array.Empty<string>(), new List<string[]>());
        return new Table(rows[0], rows.Skip(1).ToList());
    }
}
