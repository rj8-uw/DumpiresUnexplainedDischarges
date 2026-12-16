using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>
/// Streams MS2 spectra from a DIA-Umpire mzML (Python: parse_mzml). Reads both layouts:
///   Java DIA-Umpire SE  - one file per tier (&lt;run&gt;_Q1/_Q2/_Q3.mzML), ids "... scan=N";
///   ProteoWizard DIA-Umpire (Skyline's msconvert --filter "diaUmpire params=...") - one file per run,
///   ids "merged=N", tier in the per-spectrum userParam "DIA-Umpire quality level".
/// Only MS2 spectra with a precursor m/z &gt; 0 and non-empty m/z + intensity arrays are returned.
/// </summary>
public static class MzmlReader
{
    public const string TierParam = "DIA-Umpire quality level";
    private static readonly Regex ScanRx = new(@"\b(?:scan|merged)=(\d+)", RegexOptions.CultureInvariant);
    private static readonly CultureInfo CI = CultureInfo.InvariantCulture;

    private sealed class ArrayInfo
    {
        public string? Type;              // "mz" | "intensity"
        public string Compression = "zlib";
        public string DType = "float32";
        public string? Data;
    }

    public static IEnumerable<Spectrum> Read(string path)
    {
        string source = Path.GetFileName(path);
        var settings = new XmlReaderSettings { IgnoreWhitespace = true, IgnoreComments = true, DtdProcessing = DtdProcessing.Ignore };
        using var reader = XmlReader.Create(path, settings);

        int scanCounter = 0;
        bool inSpec = false;
        int msLevel = 0; string idStr = ""; int? tier = null;
        double precursorMz = 0, rt = 0; int charge = Spectrum.DefaultCharge; bool chargeObserved = false;
        var arrays = new List<ArrayInfo>();
        ArrayInfo? cur = null;

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "spectrum":
                        inSpec = true; msLevel = 0; idStr = reader.GetAttribute("id") ?? ""; tier = null;
                        precursorMz = 0; rt = 0; charge = Spectrum.DefaultCharge; chargeObserved = false;
                        arrays.Clear(); cur = null;
                        if (reader.IsEmptyElement) inSpec = false;
                        break;
                    case "binaryDataArray" when inSpec:
                        cur = new ArrayInfo();
                        break;
                    case "userParam" when inSpec:
                        if (reader.GetAttribute("name") == TierParam
                            && int.TryParse(reader.GetAttribute("value"), NumberStyles.Integer, CI, out int t))
                            tier = t;
                        break;
                    case "cvParam" when inSpec:
                        ReadCvParam(reader, cur, ref msLevel, ref rt, ref precursorMz, ref charge, ref chargeObserved);
                        break;
                    case "binary" when inSpec && cur != null:
                        if (!reader.IsEmptyElement)
                        {
                            string text = reader.ReadElementContentAsString().Trim();
                            if (text.Length > 0) cur.Data = text;
                            // ReadElementContentAsString leaves the reader on the next node: handle an
                            // end tag right away so it is not skipped by the loop's Read().
                            if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "binaryDataArray")
                            {
                                if (cur.Data != null) arrays.Add(cur);
                                cur = null;
                            }
                        }
                        break;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.LocalName == "binaryDataArray" && inSpec)
                {
                    if (cur?.Data != null) arrays.Add(cur);
                    cur = null;
                }
                else if (reader.LocalName == "spectrum" && inSpec)
                {
                    inSpec = false;
                    if (msLevel != 2 || precursorMz <= 0 || arrays.Count == 0) continue;
                    double[]? mz = null, ints = null;
                    foreach (ArrayInfo a in arrays)
                    {
                        double[] decoded;
                        try { decoded = Decode(a); }
                        catch (Exception) { continue; }
                        if (a.Type == "mz") mz = decoded;
                        else if (a.Type == "intensity") ints = decoded;
                    }
                    if (mz is not { Length: > 0 } || ints is not { Length: > 0 }) continue;
                    scanCounter++;
                    Match m = ScanRx.Match(idStr);
                    int scanId = m.Success ? int.Parse(m.Groups[1].Value, CI) : scanCounter;
                    yield return new Spectrum(source, scanId, precursorMz, charge, rt, mz, ints,
                                              idStr, chargeObserved, tier);
                }
            }
        }
    }

    private static void ReadCvParam(XmlReader r, ArrayInfo? cur, ref int msLevel, ref double rt,
                                    ref double precursorMz, ref int charge, ref bool chargeObserved)
    {
        string acc = r.GetAttribute("accession") ?? "";
        string val = r.GetAttribute("value") ?? "";
        switch (acc)
        {
            case "MS:1000511":
                if (int.TryParse(val, NumberStyles.Integer, CI, out int lvl)) msLevel = lvl;
                break;
            case "MS:1000016":
                if (double.TryParse(val, NumberStyles.Float, CI, out double t))
                {
                    if ((r.GetAttribute("unitName") ?? "").Contains("second", StringComparison.OrdinalIgnoreCase)) t /= 60.0;
                    rt = t;
                }
                break;
            case "MS:1000744":
                if (double.TryParse(val, NumberStyles.Float, CI, out double p)) precursorMz = p;
                break;
            case "MS:1000041":
                if (int.TryParse(val, NumberStyles.Integer, CI, out int z)) { charge = z; chargeObserved = true; }
                break;
            case "MS:1000514": if (cur != null) cur.Type = "mz"; break;
            case "MS:1000515": if (cur != null) cur.Type = "intensity"; break;
            case "MS:1000574": if (cur != null) { cur.Compression = "zlib"; } break;
            case "MS:1000576": if (cur != null) { cur.Compression = "none"; } break;
            case "MS:1000521": if (cur != null) cur.DType = "float32"; break;
            case "MS:1000523": if (cur != null) cur.DType = "float64"; break;
        }
    }

    private static double[] Decode(ArrayInfo a)
    {
        byte[] raw = Convert.FromBase64String(a.Data!);
        if (a.Compression == "zlib") raw = Inflate(raw);
        if (a.DType == "float32")
        {
            var outArr = new double[raw.Length / 4];
            for (int i = 0; i < outArr.Length; i++)
                outArr[i] = BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(i * 4, 4));
            return outArr;
        }
        else
        {
            var outArr = new double[raw.Length / 8];
            for (int i = 0; i < outArr.Length; i++)
                outArr[i] = BinaryPrimitives.ReadDoubleLittleEndian(raw.AsSpan(i * 8, 8));
            return outArr;
        }
    }

    public static byte[] Inflate(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        z.CopyTo(output);
        return output.ToArray();
    }
}
