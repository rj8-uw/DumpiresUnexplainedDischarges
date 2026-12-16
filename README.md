# Dumpire's Unexplained Discharges (Skyline external tool)

C# port of `DIA_unidentified_feature_maker` as a Skyline tool. From two saved Skyline documents built on the
same GPF DIA runs - one searched with DIA-NN, one run through Feature Detection (Hardklor/Bullseye) - it runs
DIA-Umpire (ProteoWizard, via Skyline's msconvert) and Stages 1-3, and writes a peptide blib, a feature blib and
feature mzML(s). Outputs are identical to the Python script on the Nov2026 data.

The name: "Dumpire" is DIA-Umpire, which the tool runs; the "unexplained discharges" are the signals nothing
identified. Earlier versions were called Unidentified Feature Maker, then Dumpire Unexplained Discharges.

User guide: https://claude.ai/artifact/RfN4DuB65MYdKQ6aRru3Cb

## Projects

| Project | Contents |
| --- | --- |
| `Core` (net8.0) | Stages 1-3, blib/mzML IO, `Pipeline`, `DocumentWorkflow` (SkylineCmd / msconvert driving) |
| `Cli` | Headless runs: `stage1`, `run` (Python parity), `docs` (the tool's Run without Skyline's window) |
| `Skyline` | JSON-RPC client; `ToolWorkflow` finds the running Skyline's folder |
| `App` (WPF) | The tool window: Run / Parameters (+ Advanced) / Log tabs |
| `tests` | xUnit tests |

## Build, test, package

Needs the .NET 8 SDK.

```bash
dotnet test DumpiresUnexplainedDischarges.sln
pwsh build/package-and-verify.ps1     # test, publish, zip, launch-verify -> publish/DumpiresUnexplainedDischarges.zip
```

Install the zip in Skyline with Tools > Tool Store > Install from file.
