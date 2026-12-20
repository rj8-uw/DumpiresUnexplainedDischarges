using System.Diagnostics;
using DumpiresUnexplainedDischarges.Core;

namespace DumpiresUnexplainedDischarges.Skyline;

/// <summary>
/// The tool's Run inside Skyline. The work is DocumentWorkflow (Core), which reads the DIA-NN and Feature
/// Detection documents with SkylineCmd; the live connection says where Skyline (SkylineCmd, msconvert) is
/// installed and, for the Skyline Import tab, sets up the open document: before the run a clean blank document is
/// opened in its place under the chosen name, with the transition settings; after the run the feature blib is added as its library, the
/// molecules are added (Library Explorer > Add All, which has no command-line equivalent: the tool drives the dialog over
/// JSON-RPC and asks the user to do it by hand if that fails), and the GPF files are imported as one replicate.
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
        DocumentWorkflow.Heading(_log, "Skyline: new feature document and its settings");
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
    /// After the run: add the feature blib, add its molecules (Library Explorer > Add All, driven by the tool; if that
    /// fails, <paramref name="askAddAll"/> asks the user to do it and returns false if the user stops), import the GPF
    /// files, save.
    /// Returns false when stopped before the import.
    /// </summary>
    public bool ImportFeatures(SkylineImportSettings s, string docPath, string featureBlib, string libraryName,
                               IReadOnlyList<string> dataFiles, Func<string, bool> askAddAll, CancellationToken cancel)
    {
        var st = Status();
        if (!string.Equals(Path.GetFullPath(st.DocumentPath ?? ""), Path.GetFullPath(docPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Skyline now has a different document open ({st.DocumentPath}); expected {docPath}. Open it and add the library by hand.");
        DocumentWorkflow.Heading(_log, "Skyline: feature library and Add All");
        Command(SkylineImportSettings.AddLibraryArgs(featureBlib, libraryName), $"Skyline: adding the library {libraryName} ({featureBlib})");
        Command(SkylineImportSettings.SaveArgs(), "Skyline: saving");

        try
        {
            if (AddAllFromLibrary(libraryName, cancel))
                st = Status();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log($"  automatic Add All did not work ({ex.Message}); asking you to do it in Skyline.");
            CloseLibraryExplorer();
            st = Status();
        }
        if (st.Molecules > 0) return ImportGpf(s, dataFiles, st, cancel);

        string msg = $"In Skyline, add the features to the document:\n\n" +
                     $"1. View > Libraries > Library Explorer (library \"{libraryName}\").\n" +
                     "2. Click Add All, then Add All on the message that counts the molecules.\n" +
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
        return ImportGpf(s, dataFiles, st, cancel);
    }

    private bool ImportGpf(SkylineImportSettings s, IReadOnlyList<string> dataFiles, SkylineTool.DocumentStatus st, CancellationToken cancel)
    {
        _log($"  {st.Molecules:N0} molecules, {st.Precursors:N0} precursors, {st.Transitions:N0} transitions");
        cancel.ThrowIfCancellationRequested();

        DocumentWorkflow.Heading(_log, "Skyline: importing the GPF files");
        var sw = Stopwatch.StartNew();
        Command(SkylineImportSettings.ImportArgs(dataFiles, s.ReplicateName),
                $"Skyline: importing {dataFiles.Count} GPF files as the replicate \"{s.ReplicateName.Trim()}\" (Skyline shows the progress) ...");
        _log($"  import: {sw.Elapsed.TotalMinutes:F1} min");
        Command(SkylineImportSettings.SaveArgs(), "Skyline: saving");
        st = Status();
        _log($"Skyline document: {st.DocumentPath}  ({st.Molecules:N0} molecules, {st.Replicates} replicate)");
        return true;
    }

    // ── Library Explorer > Add All, driven over JSON-RPC (SkylineCmd has no command for it) ──

    private const string ExplorerType = "ViewLibraryDlg";
    private const string ConfirmType = "MultiButtonMsgDlg";

    /// <summary>A control on a form, as Skyline's PerformAction finds it (type + label or index among that type).</summary>
    private static SkylineTool.UiElementPath Control(string formId, string type, string text = null, int? index = null) => new()
    {
        Parent = new SkylineTool.UiElementPath { Parent = new SkylineTool.UiElementPath { Text = formId, Type = "Form" } },
        Text = text, Index = index, Type = type,
    };

    private SkylineTool.FormInfo[] OpenForms() => _skyline.Execute(c => c.GetOpenForms()) ?? Array.Empty<SkylineTool.FormInfo>();

    /// <summary>
    /// Opens View > Libraries > Library Explorer, selects <paramref name="libraryName"/>, clicks Add All, accepts
    /// the confirmation that counts the molecules, waits for Skyline to add them and closes the explorer.
    /// Checked on Skyline-daily 26.1.2.343 (2026-12-20): 80,528 molecules, about a minute of "Matching
    /// molecules". Throws when a step does not go as expected; the caller
    /// then asks the user to do it by hand.
    /// </summary>
    public bool AddAllFromLibrary(string libraryName, CancellationToken cancel, int maxMinutes = 30)
    {
        var blocking = OpenForms().FirstOrDefault(f => f.DockState == "Dialog" || f.Type == "LongWaitDlg");
        if (blocking != null) throw new InvalidOperationException($"a Skyline dialog is open ({blocking.Title})");

        _log($"Skyline: Library Explorer > Add All (library {libraryName}) ...");
        _skyline.Execute(c => c.ClickMainMenuItem("View > Libraries > Library Explorer"));
        string formId = null;
        for (int i = 0; i < 100 && formId == null; i++)
        {
            formId = OpenForms().FirstOrDefault(f => f.Type == ExplorerType)?.Id;
            if (formId == null) Thread.Sleep(200);
        }
        if (formId == null) throw new InvalidOperationException("the Library Explorer did not open");

        // the list holds every library in Skyline's settings, not only the document's
        var combo = Control(formId, "ComboBox", index: 0);
        string current = _skyline.Execute(c => c.PerformAction(combo, "get_value", null)) ?? "";
        if (current != libraryName)
        {
            _skyline.Execute(c => c.PerformAction(combo, "set_value", libraryName));
            current = _skyline.Execute(c => c.PerformAction(combo, "get_value", null)) ?? "";
            if (current != libraryName) throw new InvalidOperationException($"could not select the library {libraryName} (selected: {current})");
        }

        // The click does not return until its confirmation is answered, and Skyline serves one connection at a
        // time, so the call is dropped after a few seconds (Skyline goes on) and the forms are watched instead.
        string id = formId;
        bool clickReturned = _skyline.Post(c => c.PerformAction(Control(id, "Button", "Add All"), "click", null), 3000);
        var sw = Stopwatch.StartNew();
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            if (sw.Elapsed.TotalMinutes > maxMinutes) throw new TimeoutException($"no confirmation after {maxMinutes} min");
            Thread.Sleep(1000);
            var forms = TryOpenForms();
            if (forms == null) continue; // Skyline busy
            var confirm = forms.FirstOrDefault(f => f.Type == ConfirmType);
            if (confirm != null)
            {
                _log($"  confirming after {sw.Elapsed.TotalSeconds:F0} s");
                _skyline.Post(c => c.PerformAction(Control(confirm.Id, "Button", "Add All"), "click", null), 3000);
                break;
            }
            var other = forms.FirstOrDefault(f => f.DockState == "Dialog" && f.Type is not (ExplorerType or "LongWaitDlg"));
            if (other != null) throw new InvalidOperationException($"Skyline showed \"{other.Title}\" ({other.Type})");
            if (clickReturned || !forms.Any(f => f.Type == "LongWaitDlg") && sw.Elapsed.TotalSeconds > 60)
                throw new InvalidOperationException("Add All finished without the confirmation");
        }

        // Skyline adds the molecules after the confirmation; wait until no dialog but the explorer is open and the
        // document has them
        SkylineTool.DocumentStatus st = null;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            if (sw.Elapsed.TotalMinutes > maxMinutes) throw new TimeoutException($"Skyline was still adding the molecules after {maxMinutes} min");
            Thread.Sleep(1000);
            var forms = TryOpenForms();
            if (forms == null || forms.Any(f => f.Type is "LongWaitDlg" or ConfirmType)) continue;
            try { st = Status(); } catch (Exception e) when (e is TimeoutException or IOException) { continue; }
            if (st.Molecules > 0) break;
        }
        CloseLibraryExplorer();
        _log($"  added in {sw.Elapsed.TotalSeconds:F0} s");
        return true;
    }

    /// <summary>The open forms, or null when Skyline does not answer in time (busy).</summary>
    private SkylineTool.FormInfo[] TryOpenForms()
    {
        try { return OpenForms(); }
        catch (Exception e) when (e is TimeoutException or IOException) { return null; }
    }

    /// <summary>Closes a confirmation left open and the Library Explorer, if they are open; never throws.</summary>
    public void CloseLibraryExplorer()
    {
        try
        {
            foreach (var f in OpenForms().Where(f => f.Type is ConfirmType or ExplorerType)
                                         .OrderBy(f => f.Type == ExplorerType ? 1 : 0))
                _skyline.Execute(c => c.DismissWithCancelButton(f.Id));
        }
        catch (Exception ex)
        {
            _log($"  could not close the Library Explorer ({ex.Message}); close it in Skyline.");
        }
    }
}
