namespace DumpiresUnexplainedDischarges.Core;

public sealed class PeakSelectionStats
{
    public long Suppressed, KeeperTagged, Kept, KeeperY1, KeeperY2, KeeperLadder, KeeperB2A2;
}

/// <summary>
/// Chooses up to MaxPeaks fragment ions for the blib (Python: _select_peaks):
///   1. deisotoping (suppress C13 peaks of z=1/2 fragments), 2. keeper tags (y1/y2, ion ladders,
///   b2/a2 pairs), 3. budget (optionally split above/below the precursor). Returns peaks sorted by m/z.
/// </summary>
public static class PeakSelection
{
    private static readonly double[] ResidueMasses =
    {
        57.02146, 71.03711, 87.03203, 97.05276, 99.06841, 101.04768, 103.00919,
        113.08406, 114.04293, 115.02694, 128.05858, 128.09496, 129.04259,
        131.04049, 137.05891, 147.06841, 156.10111, 163.06333, 186.07931,
    };
    private const double Y1K = 147.11328, Y1R = 175.11895, CoMass = 27.99491;

    public static (double[] Mz, double[] Intensity) Select(
        IReadOnlyList<double> mzIn, IReadOnlyList<double> intIn, int maxPeaks, double precursorMz,
        FeatureMakerSettings s, PeakSelectionStats? stats = null)
    {
        if (mzIn.Count == 0) return (Array.Empty<double>(), Array.Empty<double>());

        // Stable sort by m/z (Python sorted()).
        int[] order = Enumerable.Range(0, Math.Min(mzIn.Count, intIn.Count)).OrderBy(i => mzIn[i]).ToArray();
        double[] mz = order.Select(i => mzIn[i]).ToArray();
        double[] ity = order.Select(i => intIn[i]).ToArray();
        int n = mz.Length;

        (int lo, int hi) Range(double[] arr, double target, double ppm)
        {
            double tol = target * ppm * 1e-6;
            return (LowerBound(arr, target - tol), UpperBound(arr, target + tol));
        }

        // Step 1: deisotoping (only when there is a budget to optimise)
        var suppress = new bool[n];
        if (s.DeisotopeFragments && maxPeaks != 0 && n > 1)
        {
            int[] desc = Enumerable.Range(0, n).OrderByDescending(i => ity[i]).ToArray();
            foreach (int i in desc)
            {
                if (suppress[i]) continue;
                double mzI = mz[i], intI = ity[i];
                if (intI <= 0) continue;
                for (int z = 1; z <= 2; z++)
                {
                    double fragMass = mzI * z - z * 1.007276;
                    if (fragMass < 50) continue;
                    double m1 = 0.000594 * fragMass;
                    double m2 = m1 * m1 / 2.0;
                    foreach (var (step, exp) in new[] { (1, m1), (2, m2) })
                    {
                        double target = mzI + step * 1.003355 / z;
                        var (lo, hi) = Range(mz, target, s.DeisotopeMzPpm);
                        for (int j = lo; j < hi; j++)
                        {
                            if (j == i || suppress[j]) continue;
                            double obs = ity[j] / intI;
                            if (Math.Abs(obs - exp) <= exp * s.DeisotopeIntTol) suppress[j] = true;
                            break;   // first candidate in the window only
                        }
                    }
                }
            }
        }
        if (stats != null) stats.Suppressed += suppress.Count(x => x);

        var activeIdx = Enumerable.Range(0, n).Where(i => !suppress[i]).ToArray();
        if (activeIdx.Length == 0) return (Array.Empty<double>(), Array.Empty<double>());
        mz = activeIdx.Select(i => mz[i]).ToArray();
        ity = activeIdx.Select(i => ity[i]).ToArray();
        n = mz.Length;

        // Step 2: keeper tags
        var kY1 = new bool[n]; var kY2 = new bool[n]; var kLdr = new bool[n]; var kB2 = new bool[n];
        if (s.KeepY1Ions || s.KeepY2Ions)
        {
            foreach (double y1 in new[] { Y1K, Y1R })
            {
                var (lo, hi) = Range(mz, y1, s.LadderMzPpm);
                if (lo >= hi) continue;
                if (s.KeepY1Ions) for (int k = lo; k < hi; k++) kY1[k] = true;
                if (s.KeepY2Ions)
                {
                    double y1Actual = mz[lo];
                    foreach (double res in ResidueMasses)
                    {
                        var (tlo, thi) = Range(mz, y1Actual + res, s.LadderMzPpm);
                        for (int k = tlo; k < thi; k++) kY2[k] = true;
                    }
                }
            }
        }
        if (s.KeepIonLadders)
        {
            double basePeak = ity.Max(); if (basePeak == 0) basePeak = 1.0;
            double floor = s.IonLadderMinInt * basePeak;
            for (int i = 0; i < n; i++)
            {
                if (ity[i] < floor) continue;
                foreach (double res in ResidueMasses)
                {
                    var (lo, hi) = Range(mz, mz[i] + res, s.LadderMzPpm);
                    for (int j = lo; j < hi; j++)
                        if (ity[j] >= floor) { kLdr[i] = true; kLdr[j] = true; }
                }
            }
        }
        if (s.KeepB2A2Pairs)
        {
            for (int i = 0; i < n; i++)
            {
                var (lo, hi) = Range(mz, mz[i] + CoMass, s.LadderMzPpm);
                for (int j = lo; j < hi; j++)
                {
                    double l = Math.Min(ity[i], ity[j]), h = Math.Max(ity[i], ity[j]);
                    if (l > 0 && h / l <= s.B2A2MaxIntRatio) { kB2[i] = true; kB2[j] = true; }
                }
            }
        }
        bool[] keeper = Enumerable.Range(0, n).Select(i => kY1[i] || kY2[i] || kLdr[i] || kB2[i]).ToArray();

        // Step 3: budget
        if (maxPeaks == 0 || n <= maxPeaks)
        {
            if (stats != null)
            {
                stats.Kept += n; stats.KeeperTagged += keeper.Count(x => x);
                stats.KeeperY1 += kY1.Count(x => x); stats.KeeperY2 += kY2.Count(x => x);
                stats.KeeperLadder += kLdr.Count(x => x); stats.KeeperB2A2 += kB2.Count(x => x);
            }
            return (mz, ity);
        }

        List<int> Fill(List<int> idxs, int budget)
        {
            if (idxs.Count == 0 || budget <= 0) return new List<int>();
            var k = idxs.Where(i => keeper[i]).ToList();
            var nk = idxs.Where(i => !keeper[i]).OrderByDescending(i => ity[i]).ToList();
            if (k.Count >= budget)
                return k.OrderByDescending(i => ity[i]).Take(budget).OrderBy(i => i).ToList();
            return k.Concat(nk.Take(budget - k.Count)).OrderBy(i => i).ToList();
        }

        List<int> sel;
        if (s.SplitAboveBelow)
        {
            var below = Enumerable.Range(0, n).Where(i => mz[i] < precursorMz).ToList();
            var above = Enumerable.Range(0, n).Where(i => mz[i] >= precursorMz).ToList();
            int budA = maxPeaks / 2, budB = maxPeaks - budA;
            if (above.Count < budA) { budB = Math.Min(below.Count, budB + (budA - above.Count)); budA = above.Count; }
            if (below.Count < budB) { budA = Math.Min(above.Count, budA + (budB - below.Count)); budB = below.Count; }
            sel = Fill(above, budA).Concat(Fill(below, budB)).OrderBy(i => i).ToList();
        }
        else
        {
            sel = Fill(Enumerable.Range(0, n).ToList(), maxPeaks);
        }

        if (stats != null)
        {
            stats.Kept += sel.Count; stats.KeeperTagged += sel.Count(i => keeper[i]);
            stats.KeeperY1 += sel.Count(i => kY1[i]); stats.KeeperY2 += sel.Count(i => kY2[i]);
            stats.KeeperLadder += sel.Count(i => kLdr[i]); stats.KeeperB2A2 += sel.Count(i => kB2[i]);
        }
        return (sel.Select(i => mz[i]).ToArray(), sel.Select(i => ity[i]).ToArray());
    }

    internal static int LowerBound(double[] a, double x)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi) { int mid = (lo + hi) >> 1; if (a[mid] < x) lo = mid + 1; else hi = mid; }
        return lo;
    }

    internal static int UpperBound(double[] a, double x)
    {
        int lo = 0, hi = a.Length;
        while (lo < hi) { int mid = (lo + hi) >> 1; if (a[mid] <= x) lo = mid + 1; else hi = mid; }
        return lo;
    }
}
