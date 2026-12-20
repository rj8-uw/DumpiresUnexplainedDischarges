namespace DumpiresUnexplainedDischarges.Skyline;

/// <summary>
/// The subset of Skyline's JSON-RPC surface this tool uses (a FakeClient can implement it in tests).
/// </summary>
public interface ISkylineClient
{
    string GetDocumentPath();

    string GetVersion();

    string GetProcessId();

    /// <summary>Target, replicate counts and path of the open document (works while a dialog is open).</summary>
    SkylineTool.DocumentStatus GetDocumentStatus();

    /// <summary>Runs a SkylineCmd command line against the live document (one flag per call is safest).</summary>
    string RunCommand(string[] args);

    // Dialog-driving calls, used for Library Explorer > Add All (no command-line equivalent).

    SkylineTool.FormInfo[] GetOpenForms();

    SkylineTool.ActionResult ClickMainMenuItem(string menuPath);

    SkylineTool.ActionResult DismissWithCancelButton(string formId);

    /// <summary>Acts on a control (actions: click, get_value, set_value, get_options, ...).</summary>
    string PerformAction(SkylineTool.UiElementPath path, string action, object value);
}

/// <summary>
/// Runs an action against a freshly-connected Skyline client. Skyline closes the pipe after each call, so
/// every operation opens its own connection - the executor owns that lifetime.
/// </summary>
public interface ISkylineExecutor
{
    T Execute<T>(Func<ISkylineClient, T> action);

    void Execute(Action<ISkylineClient> action);

    /// <summary>
    /// Sends a call that may not return for a long time (a click that opens a modal dialog) and drops the
    /// connection after <paramref name="waitMs"/> if it has not returned. Skyline serves one connection at a time,
    /// so a call left waiting blocks every other call; dropping it lets them through while Skyline keeps doing the
    /// work. Returns true if the call returned in time; rethrows an error it returned with.
    /// </summary>
    bool Post(Action<ISkylineClient> action, int waitMs);
}
