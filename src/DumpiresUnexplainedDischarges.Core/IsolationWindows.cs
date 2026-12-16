using System.Globalization;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>DIA isolation windows (Python: load_isolation_windows, same_isolation_window, find_window).</summary>
public sealed class IsolationWindows
{
    public IReadOnlyList<(double Start, double End)> Windows { get; }

    public IsolationWindows(IEnumerable<(double Start, double End)> windows)
    {
        Windows = windows.ToList();
        if (Windows.Count == 0) throw new ArgumentException("No isolation windows.");
    }

    /// <summary>Two-column CSV (start,end per row); rows that don't parse are skipped.</summary>
    public static IsolationWindows LoadCsv(string path)
    {
        var list = new List<(double, double)>();
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            string[] parts = line.Split(',');
            if (parts.Length < 2) continue;
            if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double a)
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b))
                list.Add((a, b));
        }
        if (list.Count == 0) throw new InvalidDataException($"No valid isolation windows found in {path}");
        return new IsolationWindows(list);
    }

    public bool SameWindow(double mzA, double mzB)
    {
        foreach (var (s, e) in Windows)
            if (s <= mzA && mzA <= e && s <= mzB && mzB <= e) return true;
        return false;
    }

    /// <summary>
    /// Window containing mz (with tol); an m/z just below the lowest / above the highest window
    /// (at most one window width past the edge) is clamped to that edge window; otherwise null.
    /// </summary>
    public (double Start, double End)? Find(double mz, double tol = 0.005)
    {
        foreach (var w in Windows)
            if (w.Start - tol <= mz && mz <= w.End + tol) return w;
        var lowest = Windows[0]; var highest = Windows[0];
        foreach (var w in Windows)
        {
            if (w.Start < lowest.Start) lowest = w;
            if (w.End > highest.End) highest = w;
        }
        if (mz < lowest.Start - tol && lowest.Start - mz <= lowest.End - lowest.Start) return lowest;
        if (mz > highest.End + tol && mz - highest.End <= highest.End - highest.Start) return highest;
        return null;
    }
}
