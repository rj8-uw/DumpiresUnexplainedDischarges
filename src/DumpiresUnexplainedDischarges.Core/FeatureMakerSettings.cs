using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>
/// All parameters of the feature maker. Property names are the Python USER PARAMETERS in PascalCase
/// (MIN_PEAKS -> MinPeaks), so a Python run's parameters txt can be loaded with
/// <see cref="ApplyParametersTxt"/>. Defaults = the Python script's defaults.
/// </summary>
public sealed class FeatureMakerSettings
{
    // Stage 1: input
    public string InputDir { get; set; } = "";
    public string NamePrefix { get; set; } = "";
    public string Stage1ReportCsv { get; set; } = "";
    // Stage 1: algorithm
    public int MinPeaks { get; set; } = 10;
    public int MaxPeaks { get; set; } = 40;
    public double MinIntensity { get; set; } = 0.02;
    public double FragBelowPrecursorPct { get; set; } = 90;
    public bool SplitAboveBelow { get; set; } = false;
    public bool DeisotopeFragments { get; set; } = true;
    public double DeisotopeIntTol { get; set; } = 0.20;
    public bool KeepY1Ions { get; set; } = false;
    public bool KeepY2Ions { get; set; } = false;
    public bool KeepIonLadders { get; set; } = false;
    public double IonLadderMinInt { get; set; } = 0.05;
    public bool KeepB2A2Pairs { get; set; } = false;
    public double B2A2MaxIntRatio { get; set; } = 2.0;
    public double DeisotopeMzPpm { get; set; } = 5.0;
    public double LadderMzPpm { get; set; } = 5.0;
    public string DedupScope { get; set; } = "group";
    public double RtClusterWindow { get; set; } = 0.06;
    public double DotpThreshold { get; set; } = 0.9;
    public double DotpBinWidth { get; set; } = 0.02;
    public bool ExcludeCharge1 { get; set; } = true;
    // Stage 2
    public string IdentifiedBlib { get; set; } = "";
    public string IsolationWindowsCsv { get; set; } = "";
    public string Stage2MatchCsv { get; set; } = "";
    public string DedupReportCsv { get; set; } = "";
    public double MergeRtTol { get; set; } = 0.06;
    public double MzTol { get; set; } = 0.02;
    public double DotpMin { get; set; } = 0.90;
    public double DedupRtTol { get; set; } = 0.04;
    public double DedupMzTol { get; set; } = 0.02;
    public double DedupDotpMin { get; set; } = 0.98;
    // Stage 3
    public string Ms1Csv { get; set; } = "";
    public string PeptideCsv { get; set; } = "";
    public double PeptideIdotpMin { get; set; } = 0.9;
    public double PeptideMzTol { get; set; } = 0.02;
    public double PeptideRtTol { get; set; } = 0.06;
    public string OutputBlib { get; set; } = "";
    public string PrecurAssignCsv { get; set; } = "";
    public string FinalOutputMzml { get; set; } = "";
    public string IsoCenterMzml { get; set; } = "";
    public double AssignRtTol { get; set; } = 0.06;
    public double MinMs1Area { get; set; } = 1;
    public double MinMs1Dotp { get; set; } = 0.8;
    public double Ms1DedupMzTolPpm { get; set; } = 5.0;
    public double Ms1DedupRtTolMin { get; set; } = 0.10;
    public bool KeepOriginals { get; set; } = true;

    /// <summary>MIN_PEAKS -> MinPeaks, MS1_CSV -> Ms1Csv.</summary>
    public static string PascalName(string pythonName) =>
        string.Concat(pythonName.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant()));

    /// <summary>
    /// Read "  NAME : value" lines of a Python feature-maker parameters txt. Returns the Python names
    /// that were applied; unknown names (e.g. WINDOW_LOW_EXT_DA, derived) are ignored.
    /// </summary>
    public List<string> ApplyParametersTxt(string path)
    {
        var applied = new List<string>();
        var rx = new Regex(@"^\s+([A-Z][A-Z0-9_]+)\s+:\s?(.*)$");
        foreach (string line in File.ReadLines(path))
        {
            Match m = rx.Match(line);
            if (!m.Success) continue;
            // Case-insensitive: B2A2_MAX_INT_RATIO -> B2a2MaxIntRatio matches B2A2MaxIntRatio.
            PropertyInfo? p = GetType().GetProperty(PascalName(m.Groups[1].Value),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (p == null || m.Groups[1].Value == "WINDOW_LOW_EXT_DA") continue;
            string text = m.Groups[2].Value.Trim();
            object value = p.PropertyType == typeof(bool) ? text == "True"
                : p.PropertyType == typeof(int) ? (int)double.Parse(text, CultureInfo.InvariantCulture)
                : p.PropertyType == typeof(double) ? double.Parse(text, CultureInfo.InvariantCulture)
                : text;
            p.SetValue(this, value);
            applied.Add(m.Groups[1].Value);
        }
        return applied;
    }
}
