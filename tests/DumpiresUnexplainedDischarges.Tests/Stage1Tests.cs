using System.Buffers.Binary;
using DumpiresUnexplainedDischarges.Core;
using Xunit;

namespace DumpiresUnexplainedDischarges.Tests;

// Ports of the Python Stage 1 tests (tests/test_DIA_unidentified_feature_maker.py).

public class QTierTests
{
    [Theory]
    [InlineData("sample_GPF500_Q1.mzML", 1)]
    [InlineData("sample_GPF500_Q2.mgf", 2)]
    [InlineData("sample.Q3.mzML", 3)]
    [InlineData("sample_GPF500.mzML", 4)]
    [InlineData("run_Q1.mgf", 1)]
    [InlineData("mySQ1sample.mzML", 4)]
    public void QTier(string name, int tier) => Assert.Equal(tier, DiaUmpireFiles.QTier(name));
}

public class RunBaseNameTests
{
    [Theory]
    [InlineData("Sample_GPF500_Q1.mzML", "SAMPLE_GPF500_")]
    [InlineData("Sample_GPF500_Q2.mzML", "SAMPLE_GPF500_")]
    [InlineData("Sample_GPF500_Q3.mzML", "SAMPLE_GPF500_")]
    [InlineData("sample.mzML", "SAMPLE")]
    public void StripsTier(string name, string expected) => Assert.Equal(expected, DiaUmpireFiles.RunBaseName(name));

    [Fact]
    public void DifferentGpfWindowsDiffer() =>
        Assert.NotEqual(DiaUmpireFiles.RunBaseName("run_GPF400_Q1.mzML"), DiaUmpireFiles.RunBaseName("run_GPF500_Q1.mzML"));
}

public class AdductTests
{
    [Theory]
    [InlineData(1, "[M+H]+")]
    [InlineData(2, "[M+2H]2+")]
    [InlineData(3, "[M+3H]3+")]
    public void Dumpire(int z, string expected) => Assert.Equal(expected, Blib.AdductDumpire(z));
}

public class SelectPeaksTests
{
    private static FeatureMakerSettings AllOff() => new()
    {
        SplitAboveBelow = false, DeisotopeFragments = false, KeepY1Ions = false, KeepY2Ions = false,
        KeepIonLadders = false, KeepB2A2Pairs = false,
    };

    private static double[] Sel(double[] mz, double[] it, int max, double prec, FeatureMakerSettings s) =>
        PeakSelection.Select(mz, it, max, prec, s).Mz;

    [Fact] public void NoTruncationBelowMax() =>
        Assert.Equal(new[] { 100.0, 200.0, 300.0 }, Sel(new[] { 100.0, 200.0, 300.0 }, new[] { 1.0, 2.0, 3.0 }, 5, 1000, AllOff()));

    [Fact] public void TruncatesToTopNByIntensity() =>
        Assert.Equal(new[] { 200.0, 300.0 }, Sel(new[] { 100.0, 200.0, 300.0, 400.0 }, new[] { 1.0, 100.0, 50.0, 2.0 }, 2, 1000, AllOff()));

    [Fact] public void OutputSortedByMz()
    {
        var o = Sel(new[] { 400.0, 100.0, 300.0, 200.0 }, new[] { 90.0, 80.0, 70.0, 60.0 }, 3, 1000, AllOff());
        Assert.Equal(o.OrderBy(x => x), o);
    }

    [Fact] public void MaxPeaksZeroKeepsAll() =>
        Assert.Equal(2, Sel(new[] { 100.0, 200.0 }, new[] { 1.0, 2.0 }, 0, 500, AllOff()).Length);

    [Fact] public void SplitTakesEqualFromEachSide()
    {
        var s = AllOff(); s.SplitAboveBelow = true;
        var o = Sel(new[] { 100.0, 150.0, 200.0, 300.0, 350.0, 400.0 }, new[] { 10.0, 20, 30, 40, 50, 60 }, 4, 250, s);
        Assert.Equal(2, o.Count(m => m < 250)); Assert.Equal(2, o.Count(m => m >= 250));
    }

    [Fact] public void SplitDeficitAbsorbed()
    {
        var s = AllOff(); s.SplitAboveBelow = true;
        Assert.Equal(4, Sel(new[] { 50.0, 100, 150, 200, 250 }, new[] { 1.0, 2, 3, 4, 5 }, 4, 600, s).Length);
    }

    [Fact] public void IsotopePeakSuppressed()
    {
        var s = AllOff(); s.DeisotopeFragments = true; s.DeisotopeIntTol = 0.40;
        var o = Sel(new[] { 500.0, 501.003 }, new[] { 1000.0, 297.0 }, 1, 600, s);
        Assert.Contains(500.0, o); Assert.DoesNotContain(501.003, o);
    }

    [Fact] public void NonIsotopeRatioNotSuppressed()
    {
        var s = AllOff(); s.DeisotopeFragments = true; s.DeisotopeIntTol = 0.40;
        Assert.Equal(2, Sel(new[] { 500.0, 501.003 }, new[] { 1000.0, 900.0 }, 2, 600, s).Length);
    }

    [Fact] public void NoDeisotopeWhenMaxPeaksZero()
    {
        var s = AllOff(); s.DeisotopeFragments = true; s.DeisotopeIntTol = 0.40;
        Assert.Equal(2, Sel(new[] { 500.0, 501.003 }, new[] { 1000.0, 297.0 }, 0, 600, s).Length);
    }

    [Theory]
    [InlineData(147.113)]
    [InlineData(175.119)]
    public void Y1Kept(double y1)
    {
        var s = AllOff(); s.KeepY1Ions = true;
        Assert.Contains(y1, Sel(new[] { 100.0, y1, 300.0 }, new[] { 999.0, 1.0, 800.0 }, 1, 500, s));
    }

    [Fact] public void LadderPairKept()
    {
        var s = AllOff(); s.KeepIonLadders = true; s.IonLadderMinInt = 0.05;
        var o = Sel(new[] { 200.0, 271.037, 500.0 }, new[] { 100.0, 100.0, 1000.0 }, 2, 600, s);
        Assert.Contains(200.0, o); Assert.Contains(271.037, o);
    }

    [Fact] public void LadderBelowFloorNotKept()
    {
        var s = AllOff(); s.KeepIonLadders = true; s.IonLadderMinInt = 0.05;
        var o = Sel(new[] { 200.0, 271.037, 500.0 }, new[] { 10.0, 10.0, 1000.0 }, 2, 600, s);
        Assert.Contains(500.0, o); Assert.False(o.Contains(200.0) && o.Contains(271.037));
    }

    [Fact] public void B2A2PairKept()
    {
        var s = AllOff(); s.KeepB2A2Pairs = true; s.B2A2MaxIntRatio = 10;
        var o = Sel(new[] { 222.005, 250.0, 500.0 }, new[] { 100.0, 120.0, 1000.0 }, 2, 600, s);
        Assert.Contains(222.005, o); Assert.Contains(250.0, o);
    }

    [Fact] public void B2A2RejectedByRatio()
    {
        var s = AllOff(); s.KeepB2A2Pairs = true; s.B2A2MaxIntRatio = 10;
        var o = Sel(new[] { 222.005, 250.0, 500.0 }, new[] { 100.0, 1200.0, 1000.0 }, 2, 600, s);
        Assert.Equal(new[] { 250.0, 500.0 }, o);
    }
}

public class MinIntensityFilterTests
{
    private static Spectrum Spec(double[] mz, double[] it) => new("sample_Q1.mgf", 1, 500, 2, 10, mz, it, chargeIsObserved: true);

    [Fact] public void PeaksBelowFloorRemoved()
    {
        var s = Spec(new[] { 100.0, 200.0, 300.0 }, new[] { 499.0, 500.0, 1000.0 });
        Stage1.ApplyMinIntensityFilter(s, 0.5);
        Assert.Equal(new[] { 200.0, 300.0 }, s.Mz); Assert.Equal(new[] { 500.0, 1000.0 }, s.Intensity);
    }

    [Fact] public void FloorRelativeToBasePeak()
    {
        var s = Spec(new[] { 100.0, 200.0, 300.0 }, new[] { 1000.0, 2000.0, 1_000_000.0 });
        Stage1.ApplyMinIntensityFilter(s, 0.01);
        Assert.Equal(new[] { 300.0 }, s.Mz);
    }

    [Fact] public void ZeroDisables()
    {
        var s = Spec(new[] { 100.0, 200.0 }, new[] { 1.0, 1000.0 });
        Stage1.ApplyMinIntensityFilter(s, 0);
        Assert.Equal(2, s.NPeaks);
    }

    [Fact] public void EmptyNoCrash()
    {
        var s = Spec(Array.Empty<double>(), Array.Empty<double>());
        Stage1.ApplyMinIntensityFilter(s, 0.5);
        Assert.Equal(0, s.NPeaks);
    }

    [Fact] public void PeakAtExactFloorKept()
    {
        var s = Spec(new[] { 100.0, 200.0 }, new[] { 500.0, 1000.0 });
        Stage1.ApplyMinIntensityFilter(s, 0.5);
        Assert.Equal(2, s.NPeaks);
    }
}

public class BinVectorAndDotpTests
{
    [Fact] public void BasicBinning()
    {
        var v = SpectrumMath.MakeBinVector(new[] { 100.05, 200.05 }, new[] { 5.0, 3.0 }, 0.1);
        Assert.True(v.ContainsKey(1000) && v.ContainsKey(2000));
    }

    [Fact] public void CollisionKeepsMax()
    {
        var v = SpectrumMath.MakeBinVector(new[] { 100.0, 100.05 }, new[] { 2.0, 8.0 }, 0.5);
        Assert.Single(v); Assert.Equal(8.0, v.Values.Single());
    }

    [Fact] public void ZeroIntensityExcluded() =>
        Assert.Single(SpectrumMath.MakeBinVector(new[] { 100.0, 200.0 }, new[] { 0.0, 5.0 }, 0.1));

    [Fact] public void IdenticalIsOne()
    {
        var v = new Dictionary<int, double> { [1] = 3, [2] = 4 };
        Assert.Equal(1.0, SpectrumMath.DotpSparse(v, v), 12);
    }

    [Fact] public void NoSharedBinsIsZero() =>
        Assert.Equal(0.0, SpectrumMath.DotpSparse(new() { [1] = 5 }, new() { [2] = 5 }));

    [Fact] public void ScaledIdenticalIsOne() =>
        Assert.Equal(1.0, SpectrumMath.DotpSparse(new() { [1] = 2, [2] = 4 }, new() { [1] = 1, [2] = 2 }), 12);

    [Fact] public void MismatchedIntensitiesBelowOne()
    {
        double d = SpectrumMath.Dotp(new[] { 100.0, 200.0 }, new[] { 1.0, 4.0 }, new[] { 100.0, 200.0 }, new[] { 4.0, 1.0 }, 0.01);
        Assert.InRange(d, 0.0001, 0.9999);
    }
}

public class IsolationWindowTests
{
    private static readonly IsolationWindows W = new(new[] { (400.0, 404.0), (404.0, 408.0), (500.0, 504.0) });

    [Fact] public void SameWindow() => Assert.True(W.SameWindow(401, 403));
    [Fact] public void DifferentWindows() => Assert.False(W.SameWindow(401, 405));
    [Fact] public void OneOutside() => Assert.False(W.SameWindow(401, 450));

    [Theory]
    [InlineData(401.0, 400.0)]
    [InlineData(399.997, 400.0)]
    [InlineData(397.5, 400.0)]
    [InlineData(396.0, 400.0)]
    [InlineData(507.0, 500.0)]
    [InlineData(508.0, 500.0)]
    public void FindWindow(double mz, double start) => Assert.Equal(start, W.Find(mz)!.Value.Start);

    [Theory]
    [InlineData(450.0)]
    [InlineData(390.0)]
    [InlineData(510.0)]
    public void FindWindowNone(double mz) => Assert.Null(W.Find(mz));
}

public class PyNumberTests
{
    [Theory]
    [InlineData(0.03125, 4, "0.0312")]      // exact binary midpoint -> half even
    [InlineData(12.25, 1, "12.2")]
    [InlineData(12.35, 1, "12.3")]          // 12.35 is stored slightly below .35
    [InlineData(998.43170, 4, "998.4317")]
    [InlineData(-0.00001, 4, "-0.0000")]
    public void Fixed(double x, int n, string expected) => Assert.Equal(expected, PyNumber.Fixed(x, n));

    [Theory]
    [InlineData(5.0, "5.0")]
    [InlineData(0.1, "0.1")]
    [InlineData(1e-05, "1e-05")]
    [InlineData(1e16, "1e+16")]
    [InlineData(123456789.5, "123456789.5")]
    [InlineData(0.0001, "0.0001")]
    [InlineData(-2.5, "-2.5")]
    public void Repr(double x, string expected) => Assert.Equal(expected, PyNumber.Repr(x));
}

public class MzmlReaderTests
{
    private static string B64(params double[] v)
    {
        var b = new byte[v.Length * 8];
        for (int i = 0; i < v.Length; i++) BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(i * 8), v[i]);
        return Convert.ToBase64String(b);
    }

    private static string Spec(int index, string id, int? tier, string unit = "minute", double rt = 12.5) => $@"
      <spectrum index=""{index}"" id=""{id}"">
        <cvParam accession=""MS:1000511"" value=""2""/>
        {(tier is null ? "" : $@"<userParam name=""DIA-Umpire quality level"" value=""{tier}""/>")}
        <cvParam accession=""MS:1000016"" value=""{rt}"" unitName=""{unit}""/>
        <cvParam accession=""MS:1000744"" value=""500.0""/>
        <cvParam accession=""MS:1000041"" value=""2""/>
        <binaryDataArrayList count=""2"">
          <binaryDataArray><cvParam accession=""MS:1000514""/><cvParam accession=""MS:1000576""/><cvParam accession=""MS:1000523""/>
            <binary>{B64(300, 600, 700)}</binary></binaryDataArray>
          <binaryDataArray><cvParam accession=""MS:1000515""/><cvParam accession=""MS:1000576""/><cvParam accession=""MS:1000523""/>
            <binary>{B64(1000, 1000, 1000)}</binary></binaryDataArray>
        </binaryDataArrayList>
      </spectrum>";

    private static string Write(string name, string body)
    {
        string dir = Path.Combine(Path.GetTempPath(), "ufm_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, $@"<?xml version=""1.0"" encoding=""utf-8""?>
<mzML xmlns=""http://psi.hupo.org/ms/mzml""><run><spectrumList count=""1"">{body}</spectrumList></run></mzML>");
        return path;
    }

    [Fact] public void TierFromUserParam()
    {
        var s = MzmlReader.Read(Write("run.mzML", Spec(0, "merged=0", 1) + Spec(1, "merged=1", 2) + Spec(2, "merged=2", 3))).ToList();
        Assert.Equal(new[] { 1, 2, 3 }, s.Select(x => x.QTier));
    }

    [Fact] public void ScanIdFromMergedIndex()
    {
        var s = MzmlReader.Read(Write("run.mzML", Spec(0, "merged=7", 1) + Spec(1, "merged=42", 2))).ToList();
        Assert.Equal(new[] { 7, 42 }, s.Select(x => x.ScanId));
    }

    [Fact] public void FallsBackToFileNameTier()
    {
        var s = MzmlReader.Read(Write("run_Q2.mzML", Spec(0, "controllerType=0 scan=5", null))).Single();
        Assert.Equal(2, s.QTier); Assert.Equal(5, s.ScanId);
    }

    [Fact] public void TierDoesNotLeakToNextSpectrum()
    {
        var s = MzmlReader.Read(Write("run.mzML", Spec(0, "merged=0", 1) + Spec(1, "merged=1", null))).ToList();
        Assert.Equal(new[] { 1, 4 }, s.Select(x => x.QTier));
    }

    [Fact] public void SecondsConvertedToMinutes()
    {
        var s = MzmlReader.Read(Write("run.mzML", Spec(0, "merged=0", 1, "second", 120.0))).Single();
        Assert.Equal(2.0, s.RetentionTime, 12);
        Assert.Equal(new[] { 300.0, 600.0, 700.0 }, s.Mz);
    }

    [Fact] public void DedupPrefersLowerTier()
    {
        var spectra = MzmlReader.Read(Write("run.mzML", Spec(0, "merged=0", 3) + Spec(1, "merged=1", 1))).ToList();
        var (kept, _) = Stage1.Deduplicate(spectra, 0.1, 0.9, 0.02);
        var k = Assert.Single(kept);
        Assert.Equal(1, k.QTier); Assert.Equal(1, k.ScanId);
    }
}

public class FeatureNameTests
{
    private static Spectrum Spec() => new("D_run_20_4mz4-500.mzML", 1623, 399.18734, 2, 5.09, new[] { 100.0 }, new[] { 1.0 });

    [Fact]
    public void PrefixIsJoinedWithOneUnderscore() =>
        Assert.Equal("hYE_399.1873_z2_D_run_20_4mz4-500_1623", Blib.FeatureName("hYE", Spec()));

    [Fact]
    public void TrailingUnderscoreOfPrefixIsNotDoubled() =>
        Assert.Equal("hYE_399.1873_z2_D_run_20_4mz4-500_1623", Blib.FeatureName("hYE_", Spec()));
}
