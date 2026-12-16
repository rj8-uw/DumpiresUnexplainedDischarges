namespace DumpiresUnexplainedDischarges.Core;

/// <summary>Binned cosine similarity used by Stages 1-3 (Python: _make_bin_vector, _dotp_sparse).</summary>
public static class SpectrumMath
{
    /// <summary>Sparse {bin index: max intensity}; bin = (int)(mz / binWidth); peaks with intensity &lt;= 0 skipped.</summary>
    public static Dictionary<int, double> MakeBinVector(IReadOnlyList<double> mz, IReadOnlyList<double> intensity,
                                                        double binWidth)
    {
        var vec = new Dictionary<int, double>(mz.Count);
        int n = Math.Min(mz.Count, intensity.Count);
        for (int i = 0; i < n; i++)
        {
            double v = intensity[i];
            if (v <= 0) continue;
            int idx = (int)(mz[i] / binWidth);
            if (!vec.TryGetValue(idx, out double cur) || v > cur) vec[idx] = v;
        }
        return vec;
    }

    /// <summary>
    /// Cosine over the SHARED bins only (both norms restricted to shared bins), as in the Python
    /// reference. Summation runs in ascending bin order; Python sums in set order, so results can
    /// differ in the last bit (never near a decision threshold in practice).
    /// </summary>
    public static double DotpSparse(Dictionary<int, double> a, Dictionary<int, double> b)
    {
        Dictionary<int, double> small = a.Count <= b.Count ? a : b;
        Dictionary<int, double> large = ReferenceEquals(small, a) ? b : a;
        List<int>? shared = null;
        foreach (int k in small.Keys)
            if (large.ContainsKey(k)) (shared ??= new List<int>()).Add(k);
        if (shared == null) return 0.0;
        shared.Sort();
        double dot = 0, na = 0, nb = 0;
        foreach (int k in shared)
        {
            double x = a[k], y = b[k];
            dot += x * y; na += x * x; nb += y * y;
        }
        na = Math.Sqrt(na); nb = Math.Sqrt(nb);
        if (na == 0 || nb == 0) return 0.0;
        return dot / (na * nb);
    }

    public static double Dotp(IReadOnlyList<double> mzA, IReadOnlyList<double> intA,
                              IReadOnlyList<double> mzB, IReadOnlyList<double> intB, double binWidth) =>
        DotpSparse(MakeBinVector(mzA, intA, binWidth), MakeBinVector(mzB, intB, binWidth));
}
