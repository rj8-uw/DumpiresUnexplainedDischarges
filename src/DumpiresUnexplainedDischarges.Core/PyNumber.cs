using System.Globalization;
using System.Numerics;

namespace DumpiresUnexplainedDischarges.Core;

/// <summary>
/// Number formatting that reproduces the Python reference implementation exactly, so reports and
/// molecule names can be compared byte for byte:
///   Fixed(x, n) == Python f"{x:.nf}"  (exact binary value, round half to even)
///   Round(x, n) == Python round(x, n)
///   Repr(x)     == Python repr(x) / str(x) for floats (what csv.writer writes)
/// </summary>
public static class PyNumber
{
    private static readonly CultureInfo CI = CultureInfo.InvariantCulture;

    public static string Fixed(double x, int digits)
    {
        if (double.IsNaN(x)) return "nan";
        if (double.IsInfinity(x)) return x > 0 ? "inf" : "-inf";
        long bits = BitConverter.DoubleToInt64Bits(x);
        bool neg = bits < 0;
        int exp = (int)((bits >> 52) & 0x7FF);
        long man = bits & 0xFFFFFFFFFFFFFL;
        if (exp == 0) exp = 1; else man |= 1L << 52;
        exp -= 1075;                                  // |x| = man * 2^exp exactly

        BigInteger num = new BigInteger(man) * BigInteger.Pow(10, digits);
        BigInteger q;
        if (exp >= 0)
        {
            q = num << exp;
        }
        else
        {
            BigInteger den = BigInteger.One << -exp;
            q = BigInteger.DivRem(num, den, out BigInteger r);
            int c = (r * 2).CompareTo(den);
            if (c > 0 || (c == 0 && !q.IsEven)) q += 1;
        }
        string s = q.ToString(CI).PadLeft(digits + 1, '0');
        if (digits > 0) s = s[..^digits] + "." + s[^digits..];
        return neg ? "-" + s : s;
    }

    /// <summary>|x| as an exact fraction num/den (den a power of two).</summary>
    private static (BigInteger Num, BigInteger Den, bool Neg) Exact(double x)
    {
        long bits = BitConverter.DoubleToInt64Bits(x);
        bool neg = bits < 0;
        int exp = (int)((bits >> 52) & 0x7FF);
        long man = bits & 0xFFFFFFFFFFFFFL;
        if (exp == 0) exp = 1; else man |= 1L << 52;
        exp -= 1075;
        return exp >= 0 ? (new BigInteger(man) << exp, BigInteger.One, neg)
                        : (new BigInteger(man), BigInteger.One << -exp, neg);
    }

    private static BigInteger RoundHalfEven(BigInteger num, BigInteger den)
    {
        BigInteger q = BigInteger.DivRem(num, den, out BigInteger r);
        int c = (r * 2).CompareTo(den);
        if (c > 0 || (c == 0 && !q.IsEven)) q += 1;
        return q;
    }

    /// <summary>Python f"{x:.{p}g}" (exact value, round half to even, trailing zeros stripped).</summary>
    public static string G(double x, int p = 6)
    {
        if (double.IsNaN(x)) return "nan";
        if (double.IsInfinity(x)) return x > 0 ? "inf" : "-inf";
        if (p == 0) p = 1;
        if (x == 0) return double.IsNegative(x) ? "-0" : "0";
        var (num, den, neg) = Exact(x);
        int e = (int)Math.Floor(Math.Log10(Math.Abs(x)));
        // Make e exact: 10^e <= |x| < 10^(e+1)
        while (Compare(num, den, e) < 0) e--;
        while (Compare(num, den, e + 1) >= 0) e++;
        int s = e - p + 1;                               // scale: digits = |x| / 10^s
        BigInteger digits = s <= 0 ? RoundHalfEven(num * BigInteger.Pow(10, -s), den)
                                   : RoundHalfEven(num, den * BigInteger.Pow(10, s));
        if (digits == BigInteger.Pow(10, p)) { digits /= 10; e++; }
        string d = digits.ToString(CI);                  // exactly p digits
        string body;
        if (e >= -4 && e < p)
        {
            int decimals = p - 1 - e;
            if (decimals > 0)
            {
                string padded = d.PadLeft(decimals + 1, '0');
                body = (padded[..^decimals] + "." + padded[^decimals..]).TrimEnd('0').TrimEnd('.');
            }
            else body = d;
        }
        else
        {
            string mant = d.Length > 1 ? (d[0] + "." + d[1..]).TrimEnd('0').TrimEnd('.') : d;
            body = mant + "e" + (e < 0 ? "-" : "+") + Math.Abs(e).ToString("00", CI);
        }
        return neg ? "-" + body : body;
    }

    // Sign of (num/den) - 10^k
    private static int Compare(BigInteger num, BigInteger den, int k) =>
        k >= 0 ? num.CompareTo(den * BigInteger.Pow(10, k))
               : (num * BigInteger.Pow(10, -k)).CompareTo(den);

    /// <summary>numpy's float64 sum (pairwise, blocks of 8, 128-element leaves).</summary>
    public static double NumpySum(IReadOnlyList<double> a) => Pairwise(a, 0, a.Count);

    private static double Pairwise(IReadOnlyList<double> a, int start, int n)
    {
        if (n < 8)
        {
            double res = 0.0;
            for (int i = 0; i < n; i++) res += a[start + i];
            return res;
        }
        if (n <= 128)
        {
            Span<double> r = stackalloc double[8];
            for (int j = 0; j < 8; j++) r[j] = a[start + j];
            int i = 8;
            for (; i < n - (n % 8); i += 8)
                for (int j = 0; j < 8; j++) r[j] += a[start + i + j];
            double res = ((r[0] + r[1]) + (r[2] + r[3])) + ((r[4] + r[5]) + (r[6] + r[7]));
            for (; i < n; i++) res += a[start + i];
            return res;
        }
        int n2 = n / 2;
        n2 -= n2 % 8;
        return Pairwise(a, start, n2) + Pairwise(a, start + n2, n - n2);
    }

    public static double Round(double x, int digits) =>
        double.IsFinite(x) ? double.Parse(Fixed(x, digits), NumberStyles.Float, CI) : x;

    public static string Repr(double x)
    {
        if (double.IsNaN(x)) return "nan";
        if (double.IsInfinity(x)) return x > 0 ? "inf" : "-inf";
        if (x == 0) return double.IsNegative(x) ? "-0.0" : "0.0";

        string r = x.ToString("R", CI);
        bool neg = r[0] == '-';
        if (neg) r = r[1..];
        int e = 0;
        int ei = r.IndexOfAny(new[] { 'E', 'e' });
        if (ei >= 0) { e = int.Parse(r[(ei + 1)..], NumberStyles.AllowLeadingSign, CI); r = r[..ei]; }
        int dot = r.IndexOf('.');
        string ip = dot < 0 ? r : r[..dot];
        string all = ip + (dot < 0 ? "" : r[(dot + 1)..]);
        int lead = all.Length - all.TrimStart('0').Length;
        int exp10 = ip.Length - 1 - lead + e;        // exponent of the first significant digit
        string digits = all.Trim('0');
        if (digits.Length == 0) digits = "0";

        string body;
        if (exp10 >= -4 && exp10 < 16)
        {
            if (exp10 >= 0)
            {
                string intPart = digits.Length > exp10 + 1 ? digits[..(exp10 + 1)] : digits.PadRight(exp10 + 1, '0');
                string frac = digits.Length > exp10 + 1 ? digits[(exp10 + 1)..] : "0";
                body = intPart + "." + frac;
            }
            else
            {
                body = "0." + new string('0', -exp10 - 1) + digits;
            }
        }
        else
        {
            body = digits[0] + (digits.Length > 1 ? "." + digits[1..] : "")
                   + "e" + (exp10 < 0 ? "-" : "+") + Math.Abs(exp10).ToString("00", CI);
        }
        return neg ? "-" + body : body;
    }
}
