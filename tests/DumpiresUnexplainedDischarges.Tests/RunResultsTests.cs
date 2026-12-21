using DumpiresUnexplainedDischarges.Core;
using Xunit;

namespace DumpiresUnexplainedDischarges.Tests;

public class RunResultsTests
{
    [Fact]
    public void RunResultsAppendedAndIgnoredWhenReadingSettings()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dud_runresults_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new FeatureMakerSettings { OutputBlib = Path.Combine(dir, "run_unknown_features.blib") };
            string txt = Pipeline.WriteParametersTxt(s, null);
            Pipeline.AppendRunResults(txt, new PipelineResult
            {
                Stage1Spectra = 109979, Stage2PeptideFeatures = 41647, Stage2Kept = 67283, FinalEntries = 79022,
            });
            string text = File.ReadAllText(txt);
            Assert.Contains("-- Run results --", text);
            Assert.Matches(@"\n  STAGE2_PEPTIDE_FEATURES\s+: 41647\n", text);
            // The run results are not settings: reading the txt back leaves them out.
            var applied = new FeatureMakerSettings().ApplyParametersTxt(txt);
            Assert.DoesNotContain("STAGE2_PEPTIDE_FEATURES", applied);
        }
        finally { Directory.Delete(dir, true); }
    }
}
