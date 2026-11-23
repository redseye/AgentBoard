using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBoard.Core.Platform;

namespace AgentBoard.Core.Providers;

/// <summary>
/// Codex CLI. Sessions are the rollout files ~\.codex\sessions\YYYY\MM\DD\rollout-&lt;local-ts&gt;-&lt;uuid&gt;.jsonl, whose first
/// record is session_meta (id, cwd, timestamp, source). There is no pid or lock file, so whether a session is open
/// cannot be told; a save records the sessions with source "cli" that were active in the past 24 hours. The id of a
/// new session cannot be chosen up front. Commands come from `codex --help`: `codex resume &lt;id&gt;` and
/// `codex "&lt;prompt&gt;"`, both run in the session's folder (the pane starts there).
/// </summary>
public sealed class CodexProvider(string codexHome, string? localAppData) : IAgentProvider
{
    public const string ExecutableName = "codex";
    public static readonly TimeSpan RecordWindow = TimeSpan.FromHours(24);

    public string Id => ToolIds.Codex;
    public string DisplayName => "Codex";
    public string CodexHome { get; } = codexHome;
    public ToolCapabilities Capabilities { get; } = new(ListSessions: true, DetectRunning: false, Resume: true, StartWithPrompt: true, PresetSessionId: false);

    string SessionsDir => Path.Combine(CodexHome, "sessions");

    /// <summary>codex on PATH, else the newest %LOCALAPPDATA%\OpenAI\Codex\bin\*\codex.exe (the folder name changes on update).</summary>
    public string? FindExecutable()
    {
        if (ExecutableLocator.FindOnPath(ExecutableName) is { } onPath) return onPath;
        if (string.IsNullOrEmpty(localAppData)) return null;
        var bin = Path.Combine(localAppData, "OpenAI", "Codex", "bin");
        if (!Directory.Exists(bin)) return null;
        return Directory.EnumerateDirectories(bin)
            .Select(d => Path.Combine(d, "codex.exe"))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    public ToolDetection Detect(string? executableOverride) => ToolDetector.Detect(Id, [CodexHome], FindExecutable(), executableOverride);

    public bool IsValidSessionId(string sessionId) => LaunchValidation.IsUuid(sessionId);

    public ProviderResult<IReadOnlyList<AgentSession>> ListRunningSessions() => ProviderResult<IReadOnlyList<AgentSession>>.NotSupported();

    /// <summary>cli sessions active in the past 24 hours (running state cannot be detected).</summary>
    public ProviderResult<IReadOnlyList<AgentSession>> ListSessionsToRecord(DateTime now) => ListSessionsSince(now - RecordWindow);

    /// <summary>cli sessions whose rollout file was written at or after <paramref name="since"/>.</summary>
    public ProviderResult<IReadOnlyList<AgentSession>> ListSessionsSince(DateTime since)
    {
        var sessions = new List<AgentSession>();
        if (!Directory.Exists(SessionsDir)) return ProviderResult<IReadOnlyList<AgentSession>>.Ok(sessions);
        string? warning = null;
        try
        {
            foreach (var file in Directory.EnumerateFiles(SessionsDir, "rollout-*.jsonl", SearchOption.AllDirectories))
            {
                var lastWrite = File.GetLastWriteTime(file);
                if (lastWrite < since) continue;
                if (CodexRollout.ReadMeta(file) is not { } meta) continue;
                if (!string.Equals(meta.Source, "cli", StringComparison.OrdinalIgnoreCase) || !IsValidSessionId(meta.Id)) continue;
                sessions.Add(new AgentSession(Id, meta.Id, meta.Cwd, "codex-" + meta.Id[..8], "", meta.StartedAtMs, lastWrite));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warning = ProviderReasons.ReadFailed + ": " + PmJson.ShortReason(ex);
        }
        return ProviderResult<IReadOnlyList<AgentSession>>.Ok(sessions, warning);
    }

    public ProviderResult<string?> FindSessionLog(string sessionId)
    {
        if (!IsValidSessionId(sessionId) || !Directory.Exists(SessionsDir)) return ProviderResult<string?>.Ok(null);
        try
        {
            var file = Directory.EnumerateFiles(SessionsDir, $"rollout-*-{sessionId}.jsonl", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            return ProviderResult<string?>.Ok(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ProviderResult<string?>.Ok(null, ProviderReasons.ReadFailed + ": " + PmJson.ShortReason(ex));
        }
    }

    public ProviderResult<SessionMaterial?> ReadSessionMaterial(string sessionId)
    {
        var log = FindSessionLog(sessionId);
        if (log.Value is not { } path) return ProviderResult<SessionMaterial?>.Ok(null, log.Warning);
        TranscriptInfo? info = null;
        try { info = CodexRollout.Read(path); }
        catch (Exception) { }
        return ProviderResult<SessionMaterial?>.Ok(new SessionMaterial(path, File.GetLastWriteTime(path), info));
    }

    public ProviderResult<string> BuildResumeCommand(string sessionId, ToolSettings settings)
    {
        if (!IsValidSessionId(sessionId)) return ProviderResult<string>.NotSupported(ProviderReasons.BadSessionId);
        return LaunchValidation.Compose(settings, DefaultInvocation(settings), $"resume {sessionId}");
    }

    public ProviderResult<string> BuildStartCommand(NewSessionRequest request, ToolSettings settings) =>
        LaunchValidation.Compose(settings, DefaultInvocation(settings), request.HasPrompt ? LaunchValidation.QuotePrompt(request.Prompt) : "");

    string? DefaultInvocation(ToolSettings settings) =>
        settings.ExecutableOverride is not null ? null : LaunchValidation.InvocationFor(ExecutableName, FindExecutable());
}

/// <summary>Reads Codex rollout files: the session_meta line, and prompts / last reply streamed with a cheap pre-filter.</summary>
public static class CodexRollout
{
    public sealed record Meta(string Id, string Cwd, string Source, long? StartedAtMs);

    static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>The first record when it is session_meta, else null.</summary>
    public static Meta? ReadMeta(string path)
    {
        string? line;
        try
        {
            using var reader = new StreamReader(OpenShared(path), Encoding.UTF8);
            line = reader.ReadLine();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        if (line is null || !line.Contains("\"session_meta\"", StringComparison.Ordinal)) return null;
        JsonObject? record;
        try { record = PmJson.Parse(line) as JsonObject; }
        catch (JsonException) { return null; }
        if (record is null || PmJson.Str(record["type"]) != "session_meta" || record["payload"] is not JsonObject p) return null;
        long? started = DateTimeOffset.TryParse(PmJson.Str(p["timestamp"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts)
            ? ts.ToUnixTimeMilliseconds() : null;
        return new Meta(PmJson.Str(p["id"]), PmJson.Str(p["cwd"]), PmJson.Str(p["source"]), started);
    }

    /// <summary>
    /// Prompts: the event_msg/user_message texts in order (consecutive repeats collapsed). Last reply: the last
    /// event_msg/agent_message text, else the last assistant response_item's output_text. Codex has no title.
    /// </summary>
    public static TranscriptInfo Read(string path)
    {
        var prompts = new List<string>();
        string? lastAgentLine = null;
        string? lastAssistantItemLine = null;
        using (var reader = new StreamReader(OpenShared(path), Encoding.UTF8))
        {
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.Contains("\"type\":\"event_msg\"", StringComparison.Ordinal))
                {
                    if (line.Contains("\"type\":\"user_message\"", StringComparison.Ordinal))
                    {
                        var p = PayloadText(line, "user_message");
                        if (p.Length > 0 && (prompts.Count == 0 || prompts[^1] != p)) prompts.Add(p);
                    }
                    else if (line.Contains("\"type\":\"agent_message\"", StringComparison.Ordinal)) lastAgentLine = line;
                }
                else if (line.Contains("\"type\":\"response_item\"", StringComparison.Ordinal) && line.Contains("\"role\":\"assistant\"", StringComparison.Ordinal))
                {
                    lastAssistantItemLine = line;
                }
            }
        }
        var last = lastAgentLine is not null ? PayloadText(lastAgentLine, "agent_message") : "";
        if (last.Length == 0 && lastAssistantItemLine is not null && Parse(lastAssistantItemLine)?["payload"]?["content"] is JsonArray content)
            last = string.Join("\n", content.OfType<JsonObject>().Where(c => PmJson.Str(c["type"]) == "output_text").Select(c => PmJson.Str(c["text"])));
        return new TranscriptInfo("", prompts, last);
    }

    static string PayloadText(string line, string type) =>
        Parse(line)?["payload"] is JsonObject p && PmJson.Str(p["type"]) == type ? PmJson.Str(p["message"]) : "";

    static JsonObject? Parse(string line)
    {
        try { return PmJson.Parse(line) as JsonObject; }
        catch (JsonException) { return null; }
    }
}
