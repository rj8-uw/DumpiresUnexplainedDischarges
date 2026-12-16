using System.Diagnostics;
using DumpiresUnexplainedDischarges.Core;

// Headless entry point (Core only, cross-platform). Used to check the C# port against the Python
// reference: settings come from a Python feature-maker parameters txt; command-line options override.
//
//   DumpiresUnexplainedDischarges.Cli stage1 --params <python _parameters.txt> [--input-dir <dir>]
//                                       [--windows <csv>] --out-dir <dir> [--name <stem>]
//   writes <out-dir>/<stem>_stage1.blib and <stem>_stage1report.csv
//
//   DumpiresUnexplainedDischarges.Cli docs --diann <sky|blib> --features <sky|csv> --skyline-dir <dir> --out-dir <dir>
//                                     [--params <txt>] [--name <stem>] [--windows <csv>] [--umpire-params <file>]
//   the Skyline tool's Run without Skyline's window (DocumentWorkflow)

static int Usage()
{
    Console.Error.WriteLine("usage: DumpiresUnexplainedDischarges.Cli stage1 --params <txt> --out-dir <dir> [--input-dir <dir>] [--windows <csv>] [--name <stem>]");
    Console.Error.WriteLine("       DumpiresUnexplainedDischarges.Cli run    --params <txt> --out-dir <dir> [--name <stem>] [--iso-center x]");
    Console.Error.WriteLine("       DumpiresUnexplainedDischarges.Cli docs   --diann <sky|blib> --features <sky|csv> --skyline-dir <dir> --out-dir <dir>");
    Console.Error.WriteLine("                                           [--params <txt>] [--name <stem>] [--windows <csv>] [--umpire-params <file>]");
    return 2;
}

if (args.Length == 0 || args[0] is "-h" or "--help") return Usage();

var opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (int i = 1; i + 1 < args.Length; i += 2) opts[args[i].TrimStart('-')] = args[i + 1];

var settings = new FeatureMakerSettings();
if (opts.TryGetValue("params", out string? txt))
    Console.WriteLine($"{settings.ApplyParametersTxt(txt).Count} settings taken from {Path.GetFileName(txt)}");
if (opts.TryGetValue("input-dir", out string? dir)) settings.InputDir = dir;
if (opts.TryGetValue("windows", out string? win)) settings.IsolationWindowsCsv = win;
if (!opts.TryGetValue("out-dir", out string? outDir)) return Usage();
string stem = opts.TryGetValue("name", out string? n) ? n : args[0] == "docs" ? "" : "csharp";
Directory.CreateDirectory(outDir);

switch (args[0])
{
    case "stage1":
    {
        var sw = Stopwatch.StartNew();
        IsolationWindows? windows = settings.IsolationWindowsCsv.Length > 0
            ? IsolationWindows.LoadCsv(settings.IsolationWindowsCsv) : null;
        var (kept, rows) = Stage1.Run(settings, windows, Console.Error.WriteLine);
        string blib = Path.Combine(outDir, $"{stem}_stage1.blib");
        var (written, pk) = Blib.WriteFeatureBlib(kept, blib, settings.NamePrefix, settings);
        Console.WriteLine($"{written:N0} spectra written. Avg {(written > 0 ? (double)pk.Kept / written : 0):F1} peaks/spectrum; " +
                          $"{pk.Suppressed:N0} isotope peaks suppressed.");
        string csv = Path.Combine(outDir, $"{stem}_stage1report.csv");
        int nRows = Stage1.WriteCsv(rows, csv);
        int nDup = rows.Count(r => r.Fate == "duplicate");
        Console.WriteLine($"Stage 1 CSV: {nRows} rows ({nRows - nDup} kept, {nDup} duplicates) -> {csv}");
        Console.WriteLine($"Elapsed {sw.Elapsed.TotalSeconds:F1} s");
        return 0;
    }
    case "run":
    {
        // Full Stages 1-3; every output goes to out-dir as <stem>_*.
        string P(string suffix) => Path.Combine(Path.GetFullPath(outDir), stem + suffix);
        settings.Stage1ReportCsv = P("_stage1report.csv");
        settings.Stage2MatchCsv = P("_stage2matches.csv");
        settings.DedupReportCsv = P("_stage2dedup.csv");
        settings.PrecurAssignCsv = P("_stage3assign.csv");
        settings.OutputBlib = P("_unknown_features.blib");
        settings.FinalOutputMzml = P("_unknown_features.mzML");
        if (settings.IsoCenterMzml.Length > 0 || opts.ContainsKey("iso-center")) settings.IsoCenterMzml = P("_unknown_features_isoCenter.mzML");
        var windows = IsolationWindows.LoadCsv(settings.IsolationWindowsCsv);
        var r = Pipeline.Run(settings, windows, Console.Error.WriteLine);
        Console.WriteLine($"Final entries {r.FinalEntries:N0}; iso-center {r.IsoCenterSpectra:N0}; {r.Elapsed.TotalMinutes:F1} min");
        return 0;
    }
    case "docs":
    {
        if (!opts.TryGetValue("diann", out string? diann) || !opts.TryGetValue("features", out string? feat)
            || !opts.TryGetValue("skyline-dir", out string? skyDir)) return Usage();
        settings.IsolationWindowsCsv = "";           // windows from the data files unless --windows
        settings.NamePrefix = opts.ContainsKey("params") ? settings.NamePrefix : "";
        var t = new ToolSettings
        {
            DiannInput = diann, FeatureInput = feat, OutputFolder = Path.GetFullPath(outDir), RunName = stem,
            IsolationWindowsCsv = opts.TryGetValue("windows", out string? w) ? w : "",
            DiaUmpireParams = opts.TryGetValue("umpire-params", out string? up) ? up : "",
            WriteDiagnosticReports = true, Algorithm = settings,
        };
        string defaultParams = Path.Combine(AppContext.BaseDirectory, "dia-umpire-se-default.params");
        var plan = DocumentWorkflow.Prepare(t, skyDir, defaultParams);
        var r = new DocumentWorkflow(Console.Error.WriteLine).Run(t, plan, CancellationToken.None);
        Console.WriteLine($"Final entries {r.FinalEntries:N0}; iso-center {r.IsoCenterSpectra:N0}");
        return 0;
    }
    default:
        return Usage();
}
