using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>
/// Turns what Skyline provides into the pipeline's inputs: the precursor report split into the
/// identified-peptide and MS1-feature CSVs, GPF data files and isolation windows from .sky files.
/// </summary>
public static class SkylineInputs
{
    private static readonly CultureInfo CI = CultureInfo.InvariantCulture;

    /// <summary>Invariant column names of the precursor report the tool exports.</summary>
    public static readonly string[] ReportColumns =
    {
        "ProteinName", "PeptideModifiedSequence", "PrecursorMz", "PrecursorCharge", "BestRetentionTime",
        "AverageMeasuredRetentionTime", "IsotopeDotProduct", "TotalAreaMs1", "TotalAreaFragment", "IsDecoy",
        "ReplicateName",
    };

    /// <summary>
    /// Split the exported precursor report: rows with a peptide sequence -> identified peptides
    /// (PEPTIDE_CSV), rows without (Feature Detection molecules) -> MS1 features (MS1_CSV). Decoys dropped.
    /// Output headers are the names the pipeline's CSV readers look for.
    /// </summary>
    public static (int Peptides, int Ms1Features) SplitPrecursorReport(string reportCsv, string peptideCsv, string ms1Csv)
    {
        var t = CsvReader.Read(reportCsv);
        int Col(string n)
        {
            int i = Array.FindIndex(t.Header, h => string.Equals(h.Trim(), n, StringComparison.OrdinalIgnoreCase));
            if (i < 0) throw new InvalidDataException($"Report column '{n}' missing (got: {string.Join(", ", t.Header)})");
            return i;
        }
        int seq = Col("PeptideModifiedSequence"), mz = Col("PrecursorMz"), z = Col("PrecursorCharge"),
            best = Col("BestRetentionTime"), avg = Col("AverageMeasuredRetentionTime"), idp = Col("IsotopeDotProduct"),
            ms1 = Col("TotalAreaMs1"), dec = Col("IsDecoy");
        string C(string[] r, int i) => i < r.Length ? r[i] : "";
        int nP = 0, nM = 0;
        using var wp = new StreamWriter(peptideCsv, false, new UTF8Encoding(false));
        using var wm = new StreamWriter(ms1Csv, false, new UTF8Encoding(false));
        wp.WriteLine("PeptideModifiedSequence,PrecursorMz,PrecursorCharge,AverageMeasuredRetentionTime,IsotopeDotProduct");
        wm.WriteLine("PrecursorMz,PrecursorCharge,BestRetentionTime,IsotopeDotProduct,TotalAreaMs1");
        foreach (string[] r in t.Rows)
        {
            if (string.Equals(C(r, dec), "True", StringComparison.OrdinalIgnoreCase)) continue;
            if (C(r, seq).Length > 0)
            {
                wp.WriteLine(string.Join(",", Csv.Field(C(r, seq)), C(r, mz), C(r, z), C(r, avg), C(r, idp)));
                nP++;
            }
            else
            {
                wm.WriteLine(string.Join(",", C(r, mz), C(r, z), C(r, best), C(r, idp), C(r, ms1)));
                nM++;
            }
        }
        return (nP, nM);
    }

    /// <summary>Data file paths of a .sky document (sample_file/@file_path, multi-sample selector stripped).</summary>
    public static List<string> SampleFiles(string skyPath)
    {
        var files = new List<string>();
        using var r = XmlReader.Create(skyPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        while (r.Read())
            if (r.NodeType == XmlNodeType.Element && r.LocalName == "sample_file" && r.GetAttribute("file_path") is string p)
            {
                int cut = p.IndexOfAny(new[] { '|', '?' });
                string f = cut >= 0 ? p[..cut] : p;
                if (!files.Contains(f, StringComparer.OrdinalIgnoreCase)) files.Add(f);
            }
        return files;
    }

    /// <summary>isolation_window start/end pairs of a .sky (case-insensitive element and attribute names).</summary>
    public static List<(double Start, double End)> IsolationWindowsFromSky(string skyPath)
    {
        var list = new List<(double, double)>();
        using var r = XmlReader.Create(skyPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        while (r.Read())
        {
            if (r.NodeType != XmlNodeType.Element || !r.LocalName.Equals("isolation_window", StringComparison.OrdinalIgnoreCase)) continue;
            string? s = null, e = null;
            for (int i = 0; i < r.AttributeCount; i++)
            {
                r.MoveToAttribute(i);
                if (r.LocalName.Equals("start", StringComparison.OrdinalIgnoreCase)) s = r.Value;
                else if (r.LocalName.Equals("end", StringComparison.OrdinalIgnoreCase)) e = r.Value;
            }
            r.MoveToElement();
            if (s != null && e != null) list.Add((double.Parse(s, CI), double.Parse(e, CI)));
        }
        return list;
    }

    /// <summary>
    /// One window table for all GPF runs: windows sorted, near-duplicates (start within 0.01) merged,
    /// small gaps or overlaps between neighbours (&lt; maxJoin) closed at their midpoint, outer edges
    /// extended by edgeExtension. Reproduces the hand-made 4 m/z GPF table (midpoint boundaries).
    /// </summary>
    public static List<(double Start, double End)> MergeWindows(IEnumerable<(double Start, double End)> windows,
                                                               double edgeExtension = 0, double maxJoin = 0.1)
    {
        var sorted = windows.OrderBy(w => w.Start).ThenBy(w => w.End).ToList();
        var uniq = new List<(double Start, double End)>();
        foreach (var w in sorted)
            if (uniq.Count == 0 || Math.Abs(w.Start - uniq[^1].Start) > 0.01 || Math.Abs(w.End - uniq[^1].End) > 0.01) uniq.Add(w);
        var outList = uniq.Select(w => (w.Start, w.End)).ToList();
        for (int i = 0; i + 1 < outList.Count; i++)
        {
            double gap = outList[i + 1].Start - outList[i].End;
            if (Math.Abs(gap) < maxJoin)
            {
                double mid = Math.Round((outList[i].End + outList[i + 1].Start) / 2.0, 4);
                outList[i] = (outList[i].Start, mid);
                outList[i + 1] = (mid, outList[i + 1].End);
            }
        }
        for (int i = 0; i < outList.Count; i++) outList[i] = (Math.Round(outList[i].Start, 4), Math.Round(outList[i].End, 4));
        if (outList.Count > 0 && edgeExtension > 0)
        {
            outList[0] = (outList[0].Start - edgeExtension, outList[0].End);
            outList[^1] = (outList[^1].Start, outList[^1].End + edgeExtension);
        }
        return outList;
    }

    public static void WriteWindowsCsv(IEnumerable<(double Start, double End)> windows, string path)
    {
        var b = new StringBuilder("start,end\n");
        foreach (var (s, e) in windows) b.Append(s.ToString("R", CI)).Append(',').Append(e.ToString("R", CI)).Append('\n');
        File.WriteAllText(path, b.ToString());
    }

    public static string Sha256(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s));
    }
}

/// <summary>Runs the external programs that ship with Skyline (SkylineCmd, msconvert).</summary>
public static class ExternalTools
{
    /// <summary>Run a program, streaming each output line to log; throws on non-zero exit or cancel.</summary>
    public static int Run(string exe, IEnumerable<string> args, Action<string>? log, CancellationToken cancel,
                          Func<string, bool>? keepLine = null, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        void Line(object _, DataReceivedEventArgs e) { if (e.Data != null && (keepLine?.Invoke(e.Data) ?? true)) log?.Invoke("    " + e.Data); }
        p.OutputDataReceived += Line; p.ErrorDataReceived += Line;
        p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
        var started = DateTime.UtcNow;
        while (!p.WaitForExit(500))
        {
            if (timeout != null && DateTime.UtcNow - started > timeout)
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw new TimeoutException($"{Path.GetFileName(exe)} did not finish in {timeout.Value.TotalMinutes:0.#} min and was stopped.");
            }
            if (cancel.IsCancellationRequested)
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                cancel.ThrowIfCancellationRequested();
            }
        }
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(exe)} exited with code {p.ExitCode}");
        return p.ExitCode;
    }

    /// <summary>
    /// Isolation windows of a DIA data file, read by SkylineCmd into a throwaway document (never the
    /// user's): --in=&lt;BlankDocument copy&gt; + --full-scan-isolation-scheme=&lt;data file&gt; (not --new: see BlankDocument).
    /// </summary>
    public static List<(double Start, double End)> IsolationWindows(string skylineCmd, string dataFile, string scratchDir,
                                                                   Action<string>? log, CancellationToken cancel)
    {
        Directory.CreateDirectory(scratchDir);
        string doc = Path.Combine(scratchDir, $"isolation_{Guid.NewGuid():N}.sky");
        try
        {
            File.WriteAllText(doc, BlankDocument.Sky);
            Run(skylineCmd, new[]
            {
                "--in=" + doc, "--full-scan-acquisition-method=DIA",
                "--full-scan-isolation-scheme=" + dataFile, "--save",
            }, null, cancel, timeout: TimeSpan.FromMinutes(5));
            var w = SkylineInputs.IsolationWindowsFromSky(doc);
            log?.Invoke($"    {Path.GetFileName(dataFile)}: {w.Count} windows, {PyNumber.Fixed(w.Min(x => x.Start), 2)}-{PyNumber.Fixed(w.Max(x => x.End), 2)} m/z");
            return w;
        }
        finally
        {
            foreach (string f in Directory.EnumerateFiles(scratchDir, Path.GetFileNameWithoutExtension(doc) + "*"))
                try { File.Delete(f); } catch (IOException) { }
        }
    }

    /// <summary>
    /// ProteoWizard DIA-Umpire (msconvert --filter "diaUmpire params=...") for each data file into outDir.
    /// An output is reused when it is newer than its input and was made with the same params file
    /// (hash recorded in outDir/dia_umpire_params.sha256).
    /// </summary>
    public static List<string> RunDiaUmpire(string msconvert, IReadOnlyList<string> dataFiles, string paramsFile, string outDir,
                                            Action<string>? log, CancellationToken cancel)
    {
        Directory.CreateDirectory(outDir);
        string hashFile = Path.Combine(outDir, "dia_umpire_params.sha256");
        string hash = SkylineInputs.Sha256(paramsFile);
        bool sameParams = File.Exists(hashFile) && File.ReadAllText(hashFile).Trim() == hash;
        if (!sameParams)
        {
            File.Copy(paramsFile, Path.Combine(outDir, "dia_umpire.params"), true);
            File.WriteAllText(hashFile, hash);
        }
        var outputs = new List<string>();
        foreach (string f in dataFiles)
        {
            string output = Path.Combine(outDir, Path.GetFileNameWithoutExtension(f) + ".mzML");
            outputs.Add(output);
            if (sameParams && File.Exists(output) && File.GetLastWriteTimeUtc(output) > File.GetLastWriteTimeUtc(f))
            {
                log?.Invoke($"  DIA-Umpire: reusing {Path.GetFileName(output)} (same params, newer than input)");
                continue;
            }
            log?.Invoke($"  DIA-Umpire: {Path.GetFileName(f)} ...");
            var sw = Stopwatch.StartNew();
            // Written next to (not inside) outDir: Stage 1 reads every mzML under outDir.
            string tmpDir = Path.GetFullPath(outDir).TrimEnd('\\', '/') + "_in_progress";
            Directory.CreateDirectory(tmpDir);
            Run(msconvert, new[]
            {
                f, "-o", tmpDir, "--mzML", "--zlib",
                "--filter", $"diaUmpire params={Path.GetFullPath(paramsFile)}",
            }, log, cancel, l => l.StartsWith("writing", StringComparison.OrdinalIgnoreCase) || l.Contains("error", StringComparison.OrdinalIgnoreCase));
            string tmp = Path.Combine(tmpDir, Path.GetFileNameWithoutExtension(f) + ".mzML");
            if (!File.Exists(tmp)) throw new FileNotFoundException($"msconvert did not write {tmp}");
            if (File.Exists(output)) File.Delete(output);
            File.Move(tmp, output);
            try { Directory.Delete(tmpDir); } catch (IOException) { }
            log?.Invoke($"    done in {sw.Elapsed.TotalMinutes:F1} min");
        }
        return outputs;
    }
}
