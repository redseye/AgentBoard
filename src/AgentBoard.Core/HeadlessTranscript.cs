using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>
/// One tool call of a headless run and its full result text. When the result was too large for the model, Claude
/// Code saved it to a file and the model only saw a notice; <see cref="SavedFrom"/> is then the file the text was read
/// from (while the run was still going: the harness deletes it at exit), or <see cref="Refused"/> says why it was not.
/// </summary>
public sealed record ToolCall(string Name, JsonObject? Input, string Result, bool IsError, string? SavedFrom = null, string? Refused = null);

/// <summary>The structured answer of a headless run and every tool call it made, in order.</summary>
public sealed record HeadlessTranscript(JsonNode? Answer, IReadOnlyList<ToolCall> Calls);

/// <summary>A headless Claude call whose tool results are needed as well as its answer (stream-json).</summary>
public interface IHeadlessTranscriptRunner
{
    /// <summary>Throws <see cref="HeadlessException"/> on any failure, OperationCanceledException when cancelled.</summary>
    Task<HeadlessTranscript> RunAsync(HeadlessRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Where Claude Code keeps the results it saves for a run: &lt;claude home&gt;\projects\&lt;working folder with every
/// non-alphanumeric character as '-'&gt;\&lt;run id&gt;\tool-results\mcp-*.txt. A path read from a run is only used when
/// it has exactly that shape for that run's working folder; anything else (mail text could try to name any file) is refused.
/// </summary>
public static class HarnessPaths
{
    static readonly Regex RunId = new("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$");
    static readonly Regex ResultFile = new(@"^mcp-[A-Za-z0-9_.-]+\.txt$");
    const int MaxSlugLength = 200;

    /// <summary>CLAUDE_CONFIG_DIR when it is set, else %USERPROFILE%\.claude.</summary>
    public static string ClaudeHome() =>
        Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir ? dir
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    public static string ProjectSlug(string workDirectory) =>
        Regex.Replace(Path.TrimEndingDirectorySeparator(Path.GetFullPath(workDirectory)), "[^A-Za-z0-9]", "-");

    /// <summary>Whether <paramref name="path"/> is a saved tool result of a run in <paramref name="workDirectory"/>.</summary>
    public static bool IsSavedResult(string path, string claudeHome, string workDirectory)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        var projects = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(claudeHome, "projects"))) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(projects, StringComparison.OrdinalIgnoreCase)) return false;
        var parts = full[projects.Length..].Split(Path.DirectorySeparatorChar);
        if (parts.Length != 4 || parts[2] != "tool-results" || !RunId.IsMatch(parts[1]) || !ResultFile.IsMatch(parts[3])) return false;
        var slug = ProjectSlug(workDirectory);
        var slugOk = string.Equals(parts[0], slug, StringComparison.OrdinalIgnoreCase)
            || (slug.Length > MaxSlugLength && parts[0].StartsWith(slug[..MaxSlugLength], StringComparison.OrdinalIgnoreCase));
        if (!slugOk) return false;
        try
        {
            var info = new FileInfo(full);
            return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>
/// Reads Claude Code's stream-json output line by line (as it arrives) into a <see cref="HeadlessTranscript"/>. A
/// result the harness saved to a file is read at once, because the file is gone when the run ends.
/// </summary>
public sealed class TranscriptReader(string claudeHome, string workDirectory, Func<string, string>? readFile = null)
{
    static readonly Regex SavedNotice = new(@"Output has been saved to (?<path>[^\r\n]+?\.txt)\.?\s*(?:\r?\n|$)");
    const long MaxSavedBytes = 200L * 1024 * 1024;

    readonly Func<string, string> _read = readFile ?? (p =>
    {
        if (new FileInfo(p).Length > MaxSavedBytes) throw new IOException("saved result too large");
        return File.ReadAllText(p, PmJson.Utf8NoBom);
    });
    readonly Dictionary<string, (string Name, JsonObject? Input)> _uses = new(StringComparer.Ordinal);
    readonly List<ToolCall> _calls = [];
    JsonObject? _result;

    public void Feed(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        JsonObject? m;
        try { m = PmJson.Parse(line) as JsonObject; }
        catch (JsonException) { return; }
        if (m is null) return;
        switch (PmJson.Str(m["type"]))
        {
            case "assistant":
                foreach (var c in PmJson.Items(m["message"]?["content"]))
                    if (PmJson.Str(c["type"]) == "tool_use")
                        _uses[PmJson.Str(c["id"])] = (PmJson.Str(c["name"]), c["input"] as JsonObject);
                break;
            case "user":
                foreach (var c in PmJson.Items(m["message"]?["content"]))
                    if (PmJson.Str(c["type"]) == "tool_result") AddResult(c);
                break;
            case "result":
                _result = m;
                break;
        }
    }

    void AddResult(JsonNode c)
    {
        _uses.TryGetValue(PmJson.Str(c["tool_use_id"]), out var use);
        var text = c["content"] switch
        {
            JsonValue v => PmJson.Str(v),
            JsonArray a => string.Concat(a.Where(b => PmJson.Str(b?["type"]) == "text").Select(b => PmJson.Str(b!["text"]))),
            _ => "",
        };
        var isError = c["is_error"] is JsonValue e && e.TryGetValue(out bool err) && err;
        string? savedFrom = null, refused = null;
        var notice = SavedNotice.Match(text);
        // Only a short notice can be the harness's; a long text that merely contains the words is the result itself.
        if (notice.Success && text.Length < 20000)
        {
            var path = notice.Groups["path"].Value.Trim();
            if (!HarnessPaths.IsSavedResult(path, claudeHome, workDirectory)) refused = "outside-allowed-folder";
            else
            {
                try { text = _read(path); savedFrom = path; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { refused = "unreadable: " + PmJson.ShortReason(ex); }
            }
        }
        _calls.Add(new ToolCall(use.Name ?? "", use.Input, text, isError, savedFrom, refused));
    }

    /// <summary>The run's answer (structured_output, else the JSON inside result) and its tool calls.</summary>
    public HeadlessTranscript Finish()
    {
        if (_result is null) throw new HeadlessException("no result in the output");
        if (PmJson.IsTrue(_result["is_error"])) throw new HeadlessException($"claude error: {PmJson.OneLine(PmJson.Str(_result["result"]))}");
        var answer = PmJson.IsTrue(_result["structured_output"]) ? _result["structured_output"] : PmJson.ParseLoose(PmJson.Str(_result["result"]));
        return new HeadlessTranscript(answer?.DeepClone(), _calls);
    }
}

/// <summary>The headless call of <see cref="HeadlessClaudeRunner"/> with --output-format stream-json, read line by line.</summary>
public sealed class HeadlessTranscriptRunner(string? claudeHome = null) : IHeadlessTranscriptRunner
{
    public async Task<HeadlessTranscript> RunAsync(HeadlessRequest request, CancellationToken cancellationToken)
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
            if (ClaudeSessionMarkers.IsMarker(key)) psi.Environment.Remove(key);

        cancellationToken.ThrowIfCancellationRequested();
        Process? started;
        try { started = Process.Start(psi); }
        catch (Exception ex) { throw new HeadlessException($"cannot start claude: {ex.GetBaseException().Message}"); }
        if (started is null) throw new HeadlessException("cannot start claude: no process");

        using var proc = started;
        var reader = new TranscriptReader(claudeHome ?? HarnessPaths.ClaudeHome(), request.WorkingDirectory);
        var errTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(0, request.TimeoutSeconds)));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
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
            catch (IOException) { }
            // Each line is handled as it arrives: a saved result must be read before the run ends and deletes it.
            while (await proc.StandardOutput.ReadLineAsync(linked.Token).ConfigureAwait(false) is { } line) reader.Feed(line);
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillTree(proc);
            cancellationToken.ThrowIfCancellationRequested();
            throw new HeadlessException($"timeout after {request.TimeoutSeconds} s");
        }

        var stderr = await errTask.ConfigureAwait(false);
        if (proc.ExitCode != 0)
            throw new HeadlessException($"claude exit {proc.ExitCode}: {stderr.Trim()[..Math.Min(200, stderr.Trim().Length)]}");
        return reader.Finish();
    }

    static void KillTree(Process proc)
    {
        try { proc.Kill(entireProcessTree: true); }
        catch (Exception) { }
    }
}
