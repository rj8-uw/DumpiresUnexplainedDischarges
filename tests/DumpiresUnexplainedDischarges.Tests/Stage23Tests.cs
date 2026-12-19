using DumpiresUnexplainedDischarges.Core;
using Xunit;

namespace DumpiresUnexplainedDischarges.Tests;

// Expected values come from the Python reference (DIA_unidentified_feature_maker.py, numpy 1.23).

public class AveragineTests
{
    [Theory]
    [InlineData(500.25, 2, "C44H70N12O13[+23.9669]")]
    [InlineData(998.4317, 3, "C133H209N37O40S1[-4.2446]")]
    [InlineData(412.7, 5, "C92H144N25O27S1[-4.5748]")]
    [InlineData(1200.0, 1, "C53H84N15O16[+12.3707]")]
    public void MatchesPython(double mz, int z, string expected) => Assert.Equal(expected, Stage3.AveragineFormula(mz, z));

    [Theory]
    [InlineData(1, "[M+H]")]
    [InlineData(3, "[M+3H]")]
    public void SkylineAdduct(int z, string expected) => Assert.Equal(expected, Stage3.AdductSkyline(z));
}

public class PyFormatTests
{
    [Theory]
    [InlineData(123456.5, "123456")]          // exact tie -> half even
    [InlineData(0.000123456789, "0.000123457")]
    [InlineData(1234567.0, "1.23457e+06")]
    [InlineData(98.76543210, "98.7654")]
    [InlineData(1e-7, "1e-07")]
    [InlineData(3.0, "3")]
    [InlineData(0.1, "0.1")]
    public void G6(double x, string expected) => Assert.Equal(expected, PyNumber.G(x));

    [Fact]
    public void NumpySumMatchesPairwise()
    {
        var a = Enumerable.Range(1, 29).Select(i => i * 1.1).ToArray();
        Assert.Equal(478.50000000000006, PyNumber.NumpySum(a));
    }
}

public class Stage3UnitTests
{
    private static PrecursorFeature F(double mz, double rt, int z, double dotp = 0.9, double area = 100) =>
        new() { PrecursorMz = mz, Rt = rt, Charge = z, Dotp = dotp, Area = area };

    [Fact]
    public void GpfDedupKeepsBestIdotp()
    {
        var (kept, n) = Stage3.DedupMs1(new() { F(500, 10, 2, 0.85), F(500.001, 10.05, 2, 0.95) }, 5, 0.1);
        Assert.Equal(1, n);
        Assert.Equal(0.95, Assert.Single(kept).Dotp);
    }

    [Fact]
    public void GpfDedupNeedsSameCharge()
    {
        var (kept, n) = Stage3.DedupMs1(new() { F(500, 10, 2), F(500.001, 10.05, 3) }, 5, 0.1);
        Assert.Equal(0, n); Assert.Equal(2, kept.Count);
    }

    [Fact]
    public void PeptideExclusion()
    {
        var (kept, n) = Stage3.ExcludePeptides(new() { F(500, 10, 2), F(600, 10, 2) }, new() { F(500.01, 10.03, 2) }, 0.02, 0.06);
        Assert.Equal(1, n); Assert.Equal(600, Assert.Single(kept).PrecursorMz);
    }

    [Fact]
    public void MatchUsesWindowAndLowerExtension()
    {
        var w = new IsolationWindows(new[] { (500.0, 504.0), (504.0, 508.0) });
        var ms2 = new List<Ms2Feature> { new() { Molecule = "f", PrecursorMz = 505, Rt = 10, Charge = 2 } };
        // 503.7 is below the 504-508 window but within the 0.502 extension; 509 is outside.
        var ms1 = new List<PrecursorFeature> { F(503.7, 10.01, 2), F(506, 10.02, 3), F(509, 10, 2), F(506, 11, 2) };
        var (m, un) = Stage3.Match(ms2, ms1, w, 0.06, 0.502);
        Assert.Empty(un);
        Assert.Equal(new[] { 503.7, 506.0 }, m.Select(x => x.Ms1.PrecursorMz).OrderBy(x => x));
        Assert.All(m, x => Assert.Equal(2, x.NCandidates));
    }

    [Fact]
    public void AssignedEntryKeepsSourceFileOfItsSpectrum()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dud_srcfile_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string input = Path.Combine(dir, "in.blib"), output = Path.Combine(dir, "out.blib");
            var (mzB, intB) = Blib.PackPeaks(new[] { 100.0, 200.0 }, new[] { 1000.0, 500.0 }, compress: true);
            using (var con = Blib.Open(input, readOnly: false))
            {
                using (var c = con.CreateCommand()) { c.CommandText = Blib.Schema; c.ExecuteNonQuery(); }
                using (var c = con.CreateCommand())
                {
                    c.CommandText = "INSERT INTO SpectrumSourceFiles (id, fileName) VALUES (1, 'run20_Q1.mzML'), (2, 'run21_Q2.mzML')";
                    c.ExecuteNonQuery();
                }
                foreach (var (id, name, fid) in new[] { (1L, "feat_A", 1L), (2L, "feat_B", 2L) })
                {
                    using var c = con.CreateCommand();
                    c.CommandText = @"INSERT INTO RefSpectra (id, precursorMZ, precursorCharge, numPeaks, retentionTime, moleculeName, fileID, SpecIDinFile)
                                      VALUES ($id, 500.0, 2, 2, 10.0, $n, $f, $n);
                                      INSERT INTO RefSpectraPeaks (RefSpectraID, peakMZ, peakIntensity) VALUES ($id, $m, $i);";
                    c.Parameters.AddWithValue("$id", id); c.Parameters.AddWithValue("$n", name); c.Parameters.AddWithValue("$f", fid);
                    c.Parameters.AddWithValue("$m", mzB); c.Parameters.AddWithValue("$i", intB);
                    c.ExecuteNonQuery();
                }
            }
            var matches = new[] { "feat_A", "feat_B" }.Select(n => new Stage3Match
            {
                Ms2 = new Ms2Feature { Molecule = n, PrecursorMz = 500, Rt = 10, Charge = 2 },
                Ms1 = new PrecursorFeature { PrecursorMz = 499.75, Rt = 10, Charge = 2 }, Ms1Rt = 10,
            }).ToList();
            Stage3.WriteAssignedBlib(input, output, matches, keepOriginals: true);

            var files = new Dictionary<string, (long, long)>();
            using (var con = Blib.Open(output, readOnly: true))
            using (var c = con.CreateCommand())
            {
                c.CommandText = @"SELECT r.moleculeName, r.fileID, t.SpectrumSourceID FROM RefSpectra r
                                  JOIN RetentionTimes t ON t.RefSpectraID = r.id WHERE r.moleculeName LIKE '%\_\_ms1\_%' ESCAPE '\'";
                using var r = c.ExecuteReader();
                while (r.Read()) files[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2));
            }
            Assert.Equal((1L, 1L), files["feat_A__ms1_499.7500_z2"]);
            Assert.Equal((2L, 2L), files["feat_B__ms1_499.7500_z2"]);
            Assert.Equal(2, files.Count);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void LikeEscape() => Assert.Equal(@"a\_b\%c\\d", Stage3.LikeEscape(@"a_b%c\d"));
}

public class SkylineInputTests
{
    [Fact]
    public void MergeWindowsJoinsAtMidpointsAndExtendsEdges()
    {
        var raw = new[] { (900.660217285156, 904.660217285156), (904.661987304688, 908.661987304688),
                          (904.661987304688, 908.661987304688) };              // duplicate from another file
        var m = SkylineInputs.MergeWindows(raw, edgeExtension: 5);
        Assert.Equal(2, m.Count);
        Assert.Equal(904.6611, m[0].End);                                      // the hand-made table's boundary
        Assert.Equal(m[0].End, m[1].Start);
        Assert.Equal(Math.Round(900.660217285156, 4) - 5, m[0].Start, 6);
        Assert.Equal(Math.Round(908.661987304688, 4) + 5, m[1].End, 6);
    }

    [Fact]
    public void MergeWindowsKeepsRealGaps()
    {
        var m = SkylineInputs.MergeWindows(new[] { (400.0, 404.0), (500.0, 504.0) });
        Assert.Equal(404.0, m[0].End); Assert.Equal(500.0, m[1].Start);
    }

    [Fact]
    public void SplitReportSeparatesPeptidesMoleculesAndDecoys()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ufm_split_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string rep = Path.Combine(dir, "r.csv");
        File.WriteAllText(rep, string.Join("\n",
            "ProteinName,PeptideModifiedSequence,PrecursorMz,PrecursorCharge,BestRetentionTime,AverageMeasuredRetentionTime,IsotopeDotProduct,TotalAreaMs1,TotalAreaFragment,IsDecoy,ReplicateName",
            "sp|P1|X,PEPTIDEK,500.1,2,10.1,10.2,0.9,1000,500,False,GPF",
            "sp|P1|X,PEPTIDEKX,600.1,2,11.1,11.2,0.9,1000,500,True,GPF",
            "Features,,700.3,3,12.5,,0.85,2000,,False,GPF") + "\n");
        var (p, m) = SkylineInputs.SplitPrecursorReport(rep, Path.Combine(dir, "p.csv"), Path.Combine(dir, "m.csv"));
        Assert.Equal((1, 1), (p, m));
        var peps = Stage3.LoadPeptideCsv(Path.Combine(dir, "p.csv"), 0.0);
        Assert.Equal(10.2, Assert.Single(peps).Rt);                         // average measured RT, as the Nov2026 CSV
        var ms1 = Stage3.LoadMs1Csv(Path.Combine(dir, "m.csv"), 1, 0.8);
        var f = Assert.Single(ms1);
        Assert.Equal((700.3, 3, 12.5, 2000.0), (f.PrecursorMz, f.Charge, f.Rt, f.Area));
    }

    [Fact]
    public void CsvReaderHandlesQuotesAndBom()
    {
        string path = Path.Combine(Path.GetTempPath(), "ufm_csv_" + Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(path, "﻿a,b\r\n\"x,1\",\"he said \"\"hi\"\"\"\r\n\r\n2,3\r\n");
        var t = CsvReader.Read(path);
        Assert.Equal(new[] { "a", "b" }, t.Header);
        Assert.Equal(2, t.Rows.Count);
        Assert.Equal("x,1", t.Rows[0][0]); Assert.Equal("he said \"hi\"", t.Rows[0][1]);
    }
}
