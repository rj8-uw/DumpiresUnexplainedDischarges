using System.Text.RegularExpressions;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>DIA-Umpire file naming and discovery (Python: _q_tier, _run_base_name, discover_inputs).</summary>
public static class DiaUmpireFiles
{
    private static readonly Regex TierRx = new(@"[_\-\.]Q([123])(?:[_\-\.]|$)", RegexOptions.CultureInvariant);
    private static readonly Regex BaseRx = new(@"Q[123]([_\-\.].*)?$", RegexOptions.CultureInvariant);

    private static string StemUpper(string path) =>
        Path.GetFileNameWithoutExtension(path).ToUpperInvariant();

    /// <summary>Tier from a Java DIA-Umpire SE file name (_Q1/_Q2/_Q3); 4 when absent.</summary>
    public static int QTier(string fileName)
    {
        Match m = TierRx.Match(StemUpper(fileName));
        return m.Success ? m.Groups[1].Value[0] - '0' : 4;
    }

    /// <summary>Run group key: upper-case stem with a trailing Q1/Q2/Q3(...) removed.</summary>
    public static string RunBaseName(string path) => BaseRx.Replace(StemUpper(path), "", 1);

    /// <summary>All mzML files under directory (recursive), ordered by (run base name, tier, path).</summary>
    public static List<string> DiscoverInputs(string directory)
    {
        var found = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".mzml", StringComparison.OrdinalIgnoreCase)
                        || f.EndsWith(".mzxml", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return found.OrderBy(RunBaseName, StringComparer.Ordinal)
                    .ThenBy(f => QTier(Path.GetFileName(f)))
                    .ThenBy(f => f, StringComparer.Ordinal)
                    .ToList();
    }

    public static List<(string Label, List<string> Files)> GroupFilesByRun(IEnumerable<string> files)
    {
        var groups = new List<(string, List<string>)>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string f in files)
        {
            string key = RunBaseName(f);
            if (!index.TryGetValue(key, out int i))
            {
                index[key] = i = groups.Count;
                groups.Add((key, new List<string>()));
            }
            groups[i].Item2.Add(f);
        }
        return groups;
    }
}
