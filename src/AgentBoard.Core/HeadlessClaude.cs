using System.Diagnostics;
using System.Text.Json.Nodes;

namespace AgentBoard.Core;

/// <summary>One non-interactive Claude Code call: executable, arguments, working folder, the stdin text and a timeout.</summary>
public sealed record HeadlessRequest(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, string Stdin, int TimeoutSeconds);

/// <summary>A failed headless call; the message is the short failure reason that is shown.</summary>
public sealed class HeadlessException(string message) : Exception(message);

/// <summary>Runs a headless Claude call and returns its answer (structured_output, else the JSON inside result).</summary>
public interface IHeadlessRunner
{
    /// <summary>Throws <see cref="HeadlessException"/> on any failure, OperationCanceledException when cancelled.</summary>
    Task<JsonNode?> RunAsync(HeadlessRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The headless call of the save summary and the mail fetch: no window, stdin/stdout/stderr as UTF-8 without BOM, the
/// Claude Code session variables removed, stdin written asynchronously, and on timeout or cancellation the whole
/// process tree is killed.
/// </summary>
public sealed class HeadlessClaudeRunner : IHeadlessRunner
{
    // When this runs inside a Claude Code session, do not let the headless Claude attach to that session as its child.
    // (The app also removes the markers from its own environment at start-up; this keeps the runner safe on its own.)
    public static bool IsStrippedVariable(string name) => ClaudeSessionMarkers.IsMarker(name);

    public async Task<JsonNode?> RunAsync(HeadlessRequest request, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(request.WorkingDirectory);
        var psi = new ProcessStartInfo(request.Executable)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = PmJson.Utf8NoBom,
            StandardOutputEncoding = PmJson.Utf8NoBom,
            StandardErrorEncoding = PmJson.Utf8NoBom,
        };
        foreach (var a in request.Arguments) psi.ArgumentList.Add(a);
        foreach (var key in psi.Environment.Keys.ToList())
            if (IsStrippedVariable(key)) psi.Environment.Remove(key);

        cancellationToken.ThrowIfCancellationRequested();
        Process? started;
        try { started = Process.Start(psi); }
        catch (Exception ex) { throw new HeadlessException($"cannot start claude: {ex.GetBaseException().Message}"); }
        if (started is null) throw new HeadlessException("cannot start claude: no process");

        using var proc = started;
        var outTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(0, request.TimeoutSeconds)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        // Killing the tree also unblocks a stdin write to a claude that stopped reading.
        using var killOnCancel = linked.Token.Register(() => KillTree(proc));
        try
        {
            try
            {
                var bytes = PmJson.Utf8NoBom.GetBytes(request.Stdin);
                await proc.StandardInput.BaseStream.WriteAsync(bytes, linked.Token).ConfigureAwait(false);
                await proc.StandardInput.BaseStream.FlushAsync(linked.Token).ConfigureAwait(false);
                proc.StandardInput.Close();
            }
            catch (IOException) { }   // A claude that exits early breaks the pipe; its exit code says why.
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillTree(proc);
            cancellationToken.ThrowIfCancellationRequested();
            throw new HeadlessException($"timeout after {request.TimeoutSeconds} s");
        }

        var stdout = await outTask.ConfigureAwait(false);
        var stderr = await errTask.ConfigureAwait(false);
        if (proc.ExitCode != 0)
        {
            var detail = stderr.Trim().Length > 0 ? stderr : stdout;
            throw new HeadlessException($"claude exit {proc.ExitCode}: {detail.Substring(0, Math.Min(200, detail.Length))}");
        }
        return ParseEnvelope(stdout);
    }

    /// <summary>
    /// --output-format json returns one envelope; --json-schema puts the validated answer in structured_output and the
    /// same JSON as text in result.
    /// </summary>
    public static JsonNode? ParseEnvelope(string stdout)
    {
        var envelope = PmJson.ParseLoose(stdout) ?? throw new HeadlessException("unparseable claude output");
        if (PmJson.IsTrue(envelope["is_error"])) throw new HeadlessException($"claude error: {PmJson.Str(envelope["result"])}");
        var answer = envelope["structured_output"];
        return PmJson.IsTrue(answer) ? answer : PmJson.ParseLoose(PmJson.Str(envelope["result"]));
    }

    static void KillTree(Process proc)
    {
        try { proc.Kill(entireProcessTree: true); }
        catch (Exception) { }
    }
}

/// <summary>
/// The command-line flags of the headless calls. The Gmail tool names (allowed and
/// denied) come from the configured MCP server (<see cref="GmailTools"/>).
/// </summary>
public static class HeadlessArgs
{
    /// <summary>The save summary: no tools, no MCP servers, nothing persisted.</summary>
    public static IReadOnlyList<string> Summarize(string schema) =>
    [
        "-p", "--model", "sonnet", "--tools", "", "--no-session-persistence", "--strict-mcp-config",
        "--disable-slash-commands", "--output-format", "json", "--json-schema", schema,
    ];

    /// <summary>
    /// The Mission call (and the one that adds new replies to a Mission folder): as <see cref="Mail"/> (same configuration
    /// and denied list, download included), reading the threads and each message with attachments in RAW form; stream-json
    /// so the tool results (the RAW messages) reach the app, not only the answer.
    /// </summary>
    public static IReadOnlyList<string> Mission(string schema, GmailTools tools) =>
    [
        "-p", "--model", "sonnet", "--tools", "", "--allowedTools", tools.Read + "," + tools.Message, "--disallowedTools", tools.DeniedArgument,
        "--permission-mode", "dontAsk", "--permission-prompts", "none", "--no-session-persistence",
        "--disable-slash-commands", "--output-format", "stream-json", "--verbose", "--json-schema", schema,
    ];

    /// <summary>
    /// The mail fetch (search, classify and the reply check). It runs with the user's own Claude Code configuration, because
    /// the claude.ai Gmail connector loads only with it: --strict-mcp-config removes the connector, and so do
    /// --setting-sources project, --restricted and --safe-mode (tried with Claude Code 2.1.336: the claude.ai connectors
    /// never connected). So the user's settings, hooks, plugins and MCP servers load as well. Built-in tools are off; under
    /// dontAsk a tool runs only when it is allowed here or by the user's own permissions.allow rules, and nothing can
    /// prompt. The denied Gmail tools stay denied even when a settings file allows them (a deny rule wins over an allow rule).
    /// </summary>
    public static IReadOnlyList<string> Mail(string allowedTools, string schema, GmailTools tools) =>
    [
        "-p", "--model", "sonnet", "--tools", "", "--allowedTools", allowedTools, "--disallowedTools", tools.DeniedArgument,
        "--permission-mode", "dontAsk", "--permission-prompts", "none", "--no-session-persistence",
        "--disable-slash-commands", "--output-format", "json", "--json-schema", schema,
    ];
}
