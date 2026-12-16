using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>
/// Indexed mzML 1.1 output of a blib (Python: write_mzml / write_iso_center_mzml). Scan number =
/// the __scan{N} stamp in the molecule name (else the 1-based position), so search-engine scan
/// numbers map back to features.
/// </summary>
public static class MzmlWriter
{
    private static readonly CultureInfo CI = CultureInfo.InvariantCulture;
    private static readonly Regex ScanRx = new(@"__scan(\d+)");

    private sealed record Row(long Id, string Title, double PrecursorMz, int Charge, double Rt, double[] Mz, double[] Ints);

    private static List<(long Id, string Name, double Mz, int Charge, double? Rt, int N, byte[] Pm, byte[] Pi)> Load(string blib)
    {
        var list = new List<(long, string, double, int, double?, int, byte[], byte[])>();
        using var con = Blib.Open(blib, readOnly: true);
        using var c = con.CreateCommand();
        c.CommandText = @"SELECT r.id, r.moleculeName, r.precursorMZ, r.precursorCharge, r.numPeaks, r.retentionTime,
                                 p.peakMZ, p.peakIntensity
                          FROM RefSpectra r JOIN RefSpectraPeaks p ON p.RefSpectraId = r.id ORDER BY r.id";
        using var r = c.ExecuteReader();
        while (r.Read())
            list.Add((r.GetInt64(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetDouble(2), r.IsDBNull(3) ? 0 : r.GetInt32(3),
                      r.IsDBNull(5) ? null : r.GetDouble(5), r.GetInt32(4), (byte[])r[6], (byte[])r[7]));
        return list;
    }

    /// <summary>All entries, with their own precursor m/z and charge. Returns spectra written.</summary>
    public static int Write(string blib, string mzmlPath, Action<string>? log = null)
    {
        var rows = new List<Row>(); int skipped = 0;
        foreach (var e in Load(blib))
        {
            var (mz, it) = Blib.DecodePeaks(e.Pm, e.Pi, e.N);
            if (mz.Length == 0) { skipped++; continue; }
            rows.Add(new Row(e.Id, e.Name.Length > 0 ? e.Name : $"feature_{e.Id}", e.Mz, e.Charge, e.Rt ?? 0.0, mz, it));
        }
        WriteFile(rows, mzmlPath);
        log?.Invoke($"  +  {rows.Count:N0} spectra written to {mzmlPath}");
        if (skipped > 0) log?.Invoke($"  !  {skipped:N0} spectra skipped (decode failure)");
        return rows.Count;
    }

    /// <summary>
    /// Original DIA-Umpire entries only (no __ms1_ copies), precursor = isolation-window centre,
    /// charge 0, scan numbers as in the main mzML. Returns spectra written.
    /// </summary>
    public static int WriteIsoCenter(string blib, string mzmlPath, IsolationWindows windows, Action<string>? log = null)
    {
        var rows = new List<Row>(); int skipped = 0, ms1 = 0;
        var noWindow = new List<string>();
        foreach (var e in Load(blib))
        {
            if (e.Name.Contains("__ms1_", StringComparison.Ordinal)) { ms1++; continue; }
            var (mz, it) = Blib.DecodePeaks(e.Pm, e.Pi, e.N);
            if (mz.Length == 0) { skipped++; continue; }
            string title = e.Name.Length > 0 ? e.Name : $"feature_{e.Id}";
            double rt = e.Rt ?? 0.0;
            var w = windows.Find(e.Mz);
            double iso;
            if (w == null) { iso = e.Mz; noWindow.Add($"       m/z {PyNumber.Fixed(e.Mz, 4)}  RT {PyNumber.Fixed(rt, 2)} min  {title}"); }
            else iso = (w.Value.Start + w.Value.End) / 2.0;
            rows.Add(new Row(e.Id, title, iso, 0, rt, mz, it));
        }
        if (noWindow.Count > 0)
        {
            log?.Invoke($"  !  {noWindow.Count:N0} spectra had no matching isolation window -- original m/z kept:");
            foreach (string l in noWindow) log?.Invoke(l);
        }
        if (ms1 > 0) log?.Invoke($"     {ms1:N0} MS1-assigned entries omitted (original DIA-Umpire spectra only)");
        WriteFile(rows, mzmlPath);
        log?.Invoke($"  +  {rows.Count:N0} spectra written to {mzmlPath}");
        if (skipped > 0) log?.Invoke($"  !  {skipped:N0} spectra skipped (decode failure)");
        return rows.Count;
    }

    public static string XmlEscape(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    private static string Encode(double[] values)
    {
        var raw = new byte[values.Length * 8];
        for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteDoubleLittleEndian(raw.AsSpan(i * 8), values[i]);
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true)) z.Write(raw);
        return Convert.ToBase64String(ms.ToArray());
    }

    private static void WriteFile(List<Row> rows, string path)
    {
        string id = Path.GetFileNameWithoutExtension(path), name = Path.GetFileName(path);
        string now = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CI);
        var b = new StringBuilder();
        b.Append("  <mzML xmlns=\"http://psi.hupo.org/ms/mzml\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" ")
         .Append("xsi:schemaLocation=\"http://psi.hupo.org/ms/mzml http://psidev.info/files/ms/mzML/xsd/mzML1.1.0.xsd\" ")
         .Append($"id=\"{XmlEscape(id)}\" version=\"1.1.0\">\n");
        b.Append("    <cvList count=\"2\">\n");
        b.Append("      <cv id=\"MS\" fullName=\"Proteomics Standards Initiative Mass Spectrometry Ontology\" version=\"4.1.136\" URI=\"https://raw.githubusercontent.com/HUPO-PSI/psi-ms-CV/master/psi-ms.obo\"/>\n");
        b.Append("      <cv id=\"UO\" fullName=\"Unit Ontology\" version=\"09:04:2014\" URI=\"https://raw.githubusercontent.com/bio-ontology-research-group/unit-ontology/master/unit.obo\"/>\n");
        b.Append("    </cvList>\n    <fileDescription>\n      <fileContent>\n");
        b.Append("        <cvParam cvRef=\"MS\" accession=\"MS:1000580\" name=\"MSn spectrum\" value=\"\"/>\n");
        b.Append("      </fileContent>\n      <sourceFileList count=\"1\">\n");
        b.Append($"        <sourceFile id=\"RAW1\" name=\"{XmlEscape(name)}\" location=\"file:///\">\n");
        b.Append("          <cvParam cvRef=\"MS\" accession=\"MS:1000768\" name=\"Thermo nativeID format\" value=\"\"/>\n");
        b.Append("        </sourceFile>\n      </sourceFileList>\n    </fileDescription>\n");
        b.Append("    <softwareList count=\"1\">\n      <software id=\"pwiz\" version=\"3.0.24172\">\n");
        b.Append("        <cvParam cvRef=\"MS\" accession=\"MS:1000615\" name=\"ProteoWizard software\" value=\"\"/>\n");
        b.Append("      </software>\n    </softwareList>\n    <dataProcessingList count=\"1\">\n");
        b.Append("      <dataProcessing id=\"pwiz_Reader_conversion\">\n        <processingMethod order=\"0\" softwareRef=\"pwiz\">\n");
        b.Append("          <cvParam cvRef=\"MS\" accession=\"MS:1000544\" name=\"Conversion to mzML\" value=\"\"/>\n");
        b.Append("        </processingMethod>\n      </dataProcessing>\n    </dataProcessingList>\n");
        b.Append($"    <run id=\"{XmlEscape(id)}\" startTimeStamp=\"{now}\" defaultSourceFileRef=\"RAW1\">\n");
        b.Append($"      <spectrumList count=\"{rows.Count}\" defaultDataProcessingRef=\"pwiz_Reader_conversion\">\n");

        var offsets = new List<(string NativeId, int CharOffset)>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            Row s = rows[i];
            string mzB = Encode(s.Mz), inB = Encode(s.Ints);
            Match m = ScanRx.Match(s.Title);
            string scan = m.Success ? int.Parse(m.Groups[1].Value, CI).ToString(CI) : (i + 1).ToString(CI);
            string nativeId = $"controllerType=0 controllerNumber=1 scan={scan}";
            b.Append("        ");
            offsets.Add((nativeId, b.Length));
            b.Append($"<spectrum index=\"{i}\" id=\"{nativeId}\" defaultArrayLength=\"{s.Mz.Length}\">\n");
            b.Append("          <cvParam cvRef=\"MS\" accession=\"MS:1000511\" name=\"ms level\" value=\"2\"/>\n");
            b.Append("          <cvParam cvRef=\"MS\" accession=\"MS:1000130\" name=\"positive scan\" value=\"\"/>\n");
            b.Append("          <cvParam cvRef=\"MS\" accession=\"MS:1000127\" name=\"centroid spectrum\" value=\"\"/>\n");
            b.Append($"          <cvParam cvRef=\"MS\" accession=\"MS:1000796\" name=\"spectrum title\" value=\"{XmlEscape(s.Title)}\"/>\n");
            b.Append("          <scanList count=\"1\">\n");
            b.Append("            <cvParam cvRef=\"MS\" accession=\"MS:1000795\" name=\"no combination\" value=\"\"/>\n");
            b.Append("            <scan>\n");
            b.Append($"              <cvParam cvRef=\"MS\" accession=\"MS:1000016\" name=\"scan start time\" value=\"{PyNumber.Fixed(s.Rt, 6)}\" unitCvRef=\"UO\" unitAccession=\"UO:0000031\" unitName=\"minute\"/>\n");
            b.Append("            </scan>\n          </scanList>\n          <precursorList count=\"1\">\n            <precursor>\n");
            b.Append("              <selectedIonList count=\"1\">\n                <selectedIon>\n");
            b.Append($"                  <cvParam cvRef=\"MS\" accession=\"MS:1000744\" name=\"selected ion m/z\" value=\"{PyNumber.Fixed(s.PrecursorMz, 6)}\"/>\n");
            b.Append($"                  <cvParam cvRef=\"MS\" accession=\"MS:1000041\" name=\"charge state\" value=\"{s.Charge.ToString(CI)}\"/>\n");
            b.Append("                </selectedIon>\n              </selectedIonList>\n            </precursor>\n          </precursorList>\n");
            b.Append("          <binaryDataArrayList count=\"2\">\n");
            b.Append($"            <binaryDataArray encodedLength=\"{mzB.Length}\">\n");
            b.Append("              <cvParam cvRef=\"MS\" accession=\"MS:1000523\" name=\"64-bit float\" value=\"\"/>\n");
            b.Append("              <cvParam cvRef=\"MS\" accession=\"MS:1000574\" name=\"zlib compression\" value=\"\"/>\n");
            b.Append("              <cvParam cvRef=\"MS\" accession=\"MS:1000514\" name=\"m/z array\" value=\"\" unitCvRef=\"MS\" unitAccession=\"MS:1000040\" unitName=\"m/z\"/>\n");
            b.Append($"              <binary>{mzB}</binary>\n            </binaryDataArray>\n");
            b.Append($"            <binaryDataArray encodedLength=\"{inB.Length}\">\n");
            b.Append("              <cvParam cvRef=\"MS\" accession=\"MS:1000523\" name=\"64-bit float\" value=\"\"/>\n");
            b.Append("              <cvParam cvRef=\"MS\" accession=\"MS:1000574\" name=\"zlib compression\" value=\"\"/>\n");
            b.Append("              <cvParam cvRef=\"MS\" accession=\"MS:1000515\" name=\"intensity array\" value=\"\" unitCvRef=\"MS\" unitAccession=\"MS:1000131\" unitName=\"number of detector counts\"/>\n");
            b.Append($"              <binary>{inB}</binary>\n            </binaryDataArray>\n          </binaryDataArrayList>\n        </spectrum>\n");
        }
        b.Append("      </spectrumList>\n    </run>\n  </mzML>\n");

        const string preamble = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<indexedmzML xmlns=\"http://psi.hupo.org/ms/mzml\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" " +
            "xsi:schemaLocation=\"http://psi.hupo.org/ms/mzml http://psidev.info/files/ms/mzML/xsd/mzML1.1.2_idx.xsd\">\n";
        var utf8 = new UTF8Encoding(false);
        string body = b.ToString();
        int preLen = utf8.GetByteCount(preamble);
        // Byte offsets (correct for non-ASCII titles too): bytes of the body up to each char offset.
        var idx = new StringBuilder();
        idx.Append("  <indexList count=\"1\">\n    <index name=\"spectrum\">\n");
        int prevChar = 0; long prevBytes = 0;
        foreach (var (nid, off) in offsets)
        {
            prevBytes += utf8.GetByteCount(body.AsSpan(prevChar, off - prevChar));
            prevChar = off;
            idx.Append($"      <offset idRef=\"{nid}\">{(preLen + prevBytes).ToString(CI)}</offset>\n");
        }
        idx.Append("    </index>\n  </indexList>\n");
        long indexListOffset = preLen + utf8.GetByteCount(body) + 2;

        using var fs = new StreamWriter(path, false, utf8) { NewLine = "\n" };
        fs.Write(preamble);
        fs.Write(body);
        fs.Write(idx.ToString());
        fs.Write($"  <indexListOffset>{indexListOffset.ToString(CI)}</indexListOffset>\n");
        fs.Write("</indexedmzML>\n");
    }
}
