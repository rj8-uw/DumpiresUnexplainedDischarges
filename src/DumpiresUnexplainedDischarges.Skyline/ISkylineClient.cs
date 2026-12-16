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
}

/// <summary>
/// Runs an action against a freshly-connected Skyline client. Skyline closes the pipe after each call, so
/// every operation opens its own connection - the executor owns that lifetime.
/// </summary>
public interface ISkylineExecutor
{
    T Execute<T>(Func<ISkylineClient, T> action);

    void Execute(Action<ISkylineClient> action);
}
