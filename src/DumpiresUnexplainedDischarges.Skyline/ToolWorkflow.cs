using System.Diagnostics;
using DumpiresUnexplainedDischarges.Core;

namespace DumpiresUnexplainedDischarges.Skyline;

/// <summary>
/// The tool's Run inside Skyline. The work is DocumentWorkflow (Core), which reads the DIA-NN and Feature
/// Detection documents with SkylineCmd; the live connection says where Skyline (SkylineCmd, msconvert) is
/// installed and, for the Skyline Import tab, sets up the open document: before the run a clean blank document is
/// opened in its place under the chosen name, with the transition settings; after the run the feature blib is added as its library, the user
/// adds the molecules (Library Explorer > Add All, which has no command-line equivalent), and the GPF files are
/// imported as one replicate.
/// </summary>
public sealed class ToolWorkflow
{
    private readonly ISkylineExecutor _skyline;
    private readonly Action<string> _log;

    public ToolWorkflow(ISkylineExecutor skyline, Action<string> log)
    {
        _skyline = skyline;
        _log = log;
    }

    /// <summary>Folder of the running Skyline exe (SkylineCmd.exe and msconvert.exe are next to it).</summary>
    public string SkylineDir()
    {
        int pid = int.Parse(_skyline.Execute(c => c.GetProcessId()));
        return Path.GetDirectoryName(Process.GetProcessById(pid).MainModule!.FileName)!;
    }

    public DocumentWorkflow.Plan Prepare(ToolSettings t, string defaultParamsFile)
    {
        var plan = DocumentWorkflow.Prepare(t, SkylineDir(), defaultParamsFile);
        if (t.Import.Enabled)
        {
            t.Import.Validate();
            CheckBlankDocument();
        }
        return plan;
    }

    public PipelineResult Run(ToolSettings t, DocumentWorkflow.Plan plan, CancellationToken cancel) =>
        new DocumentWorkflow(_log).Run(t, plan, cancel);

    public SkylineTool.DocumentStatus Status() => _skyline.Execute(c => c.GetDocumentStatus());

    /// <summary>The open document must have no targets and no results (the tool fills it).</summary>
    public void CheckBlankDocument()
    {
        var st = Status();
        if (st.Groups > 0 || st.Molecules > 0 || st.Replicates > 0)
            throw new InvalidOperationException(
                $"The open Skyline document is not blank ({st.Molecules:N0} {st.MoleculesLabel ?? "targets"}, {st.Replicates} replicates). " +
                "Open a new document (File > New) before Run, or turn off the import on the Skyline Import tab.");
    }

    /// <summary>Runs SkylineCmd arguments against the open document; logs the output; throws on an error line.</summary>
    public string Command(string[] args, string what)
    {
        _log(what);
        string output = _skyline.Execute(c => c.RunCommand(args)) ?? "";
        foreach (string line in output.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0 && !l.EndsWith('%')))
            _log("  " + line);
        var errors = SkylineImportSettings.Errors(output);
        if (errors.Count > 0) throw new InvalidOperationException($"Skyline: {errors[0]}");
        return output;
    }

    /// <summary>
    /// Before the run: replace the open (blank) document with a clean one at <paramref name="docPath"/> and apply the
    /// transition settings. Not the open document itself: File > New copies Skyline's saved defaults, which carry the
    /// last document's spectral libraries (and the command line cannot remove a library), so Add All could pick the
    /// wrong one. The clean document (BlankDocument) has no library.
    /// </summary>
    public void SetUpDocument(SkylineImportSettings s, string docPath)
    {
        CheckBlankDocument();
        Directory.CreateDirectory(Path.GetDirectoryName(docPath)!);
        // results and caches of an earlier document under this name would be picked up by the new one
        foreach (string ext in new[] { ".skyd", ".skyl", ".sky.view" })
        {
            string f = Path.ChangeExtension(docPath, null) + ext;
            if (File.Exists(f)) { File.Delete(f); _log($"  deleted the old {Path.GetFileName(f)}"); }
        }
        File.WriteAllText(docPath, BlankDocument.Sky);
        Command(new[] { "--in=" + docPath, "--discard-changes" }, $"Skyline: opening a new blank document {docPath}");
        Command(s.SettingsArgs(), "Skyline: transition settings (instrument, library ions, full-scan)");
        Command(SkylineImportSettings.SaveArgs(), "Skyline: saving");
    }

    /// <summary>
    /// After the run: add the feature blib, wait for the user to add the molecules, import the GPF files,
    /// save. <paramref name="askAddAll"/> shows the instructions and returns false if the user stops.
    /// Returns false when stopped before the import.
    /// </summary>
    public bool ImportFeatures(SkylineImportSettings s, string docPath, string featureBlib, string libraryName,
                               IReadOnlyList<string> dataFiles, Func<string, bool> askAddAll, CancellationToken cancel)
    {
        var st = Status();
        if (!string.Equals(Path.GetFullPath(st.DocumentPath ?? ""), Path.GetFullPath(docPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Skyline now has a different document open ({st.DocumentPath}); expected {docPath}. Open it and add the library by hand.");
        Command(SkylineImportSettings.AddLibraryArgs(featureBlib, libraryName), $"Skyline: adding the library {libraryName} ({featureBlib})");
        Command(SkylineImportSettings.SaveArgs(), "Skyline: saving");

        string msg = $"In Skyline, add the features to the document:\n\n" +
                     $"1. View > Library Explorer (library \"{libraryName}\").\n" +
                     "2. Click Add All, then Add on the message that counts the molecules.\n" +
                     "3. Close the Library Explorer.\n\n" +
                     $"Then click OK here to import the {dataFiles.Count} GPF files as the replicate \"{s.ReplicateName.Trim()}\".\n" +
                     "Cancel stops here (the document keeps its settings and library).";
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            _log("Waiting for Add All in Skyline's Library Explorer ...");
            if (!askAddAll(msg))
            {
                _log("Stopped before the import: add the molecules and import the GPF files in Skyline (File > Import > Results).");
                return false;
            }
            st = Status();
            if (st.Molecules > 0) break;
            msg = "The document has no molecules yet.\n\n" + msg;
        }
        _log($"  {st.Molecules:N0} molecules, {st.Precursors:N0} precursors, {st.Transitions:N0} transitions");
        cancel.ThrowIfCancellationRequested();

        var sw = Stopwatch.StartNew();
        Command(SkylineImportSettings.ImportArgs(dataFiles, s.ReplicateName),
                $"Skyline: importing {dataFiles.Count} GPF files as the replicate \"{s.ReplicateName.Trim()}\" (Skyline shows the progress) ...");
        _log($"  import: {sw.Elapsed.TotalMinutes:F1} min");
        Command(SkylineImportSettings.SaveArgs(), "Skyline: saving");
        st = Status();
        _log($"Skyline document: {st.DocumentPath}  ({st.Molecules:N0} molecules, {st.Replicates} replicate)");
        return true;
    }
}
