using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentBoard.Core.Platform;

namespace AgentBoard.Core.Providers;

/// <summary>Claude Code: the session registry (~\.claude\sessions) and transcripts (~\.claude\projects).</summary>
public sealed class ClaudeProvider(string claudeHome, IProcessIdentity processes) : IAgentProvider
{
    public const string DefaultExecutable = "claude";

    static readonly Regex SessionIdPattern = new(@"^[\w-]+$");

    public string Id => ToolIds.Claude;
    public string DisplayName => "Claude Code";
    public string ClaudeHome { get; } = claudeHome;
    public ToolCapabilities Capabilities { get; } = new(ListSessions: true, DetectRunning: true, Resume: true, StartWithPrompt: true, PresetSessionId: true);

    /// <summary>$HOME\.claude.</summary>
    public static string DefaultHome(string userHome) => Path.Combine(userHome, ".claude");

    public ToolDetection Detect(string? executableOverride) =>
        ToolDetector.Detect(Id, [ClaudeHome], ExecutableLocator.FindOnPath(DefaultExecutable), executableOverride);

    /// <summary>Word characters and '-' only.</summary>
    public bool IsValidSessionId(string sessionId) => SessionIdPattern.IsMatch(sessionId);

    /// <summary>One entry per interactive session whose process is really alive.</summary>
    public ProviderResult<IReadOnlyList<AgentSession>> ListRunningSessions()
    {
        if (!processes.IsSupported) return ProviderResult<IReadOnlyList<AgentSession>>.NotSupported();
        var sessions = new List<AgentSession>();
        var dir = Path.Combine(ClaudeHome, "sessions");
        if (!Directory.Exists(dir)) return ProviderResult<IReadOnlyList<AgentSession>>.Ok(sessions);
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            JsonObject? s;
            try { s = PmJson.ReadFile(file) as JsonObject; }
            catch (Exception) { continue; }
            if (s is null) continue;
            var pid = AsInt(s["pid"]);
            var sessionId = PmJson.Str(s["sessionId"]);
            if (pid is null or 0 || sessionId.Length == 0) continue;
            var kind = PmJson.Str(s["kind"]);
            if (kind.Length > 0 && !kind.Equals("interactive", StringComparison.OrdinalIgnoreCase)) continue;
            // The registry file can outlive its process, and the pid can be reused: compare the start time too.
            if (!processes.IsAlive(pid.Value, PmJson.Str(s["procStart"]))) continue;
            sessions.Add(new AgentSession(Id, sessionId, PmJson.Str(s["cwd"]), PmJson.Str(s["name"]), PmJson.Str(s["status"]), AsLong(s["startedAt"])));
        }
        return ProviderResult<IReadOnlyList<AgentSession>>.Ok(sessions);
    }

    /// <summary>A save records the sessions that are open now.</summary>
    public ProviderResult<IReadOnlyList<AgentSession>> ListSessionsToRecord(DateTime now) => ListRunningSessions();

    public ProviderResult<IReadOnlyList<AgentSession>> ListSessionsSince(DateTime since)
    {
        var running = ListRunningSessions();
        if (!running.IsOk) return running;
        var sinceMs = new DateTimeOffset(since).ToUnixTimeMilliseconds();
        return ProviderResult<IReadOnlyList<AgentSession>>.Ok(running.Value!.Where(s => s.StartedAtMs is null || s.StartedAtMs >= sinceMs).ToList());
    }

    public ProviderResult<string?> FindSessionLog(string sessionId) => ProviderResult<string?>.Ok(Transcript.Find(ClaudeHome, sessionId));

    public ProviderResult<SessionMaterial?> ReadSessionMaterial(string sessionId)
    {
        var path = Transcript.Find(ClaudeHome, sessionId);
        if (path is null) return ProviderResult<SessionMaterial?>.Ok(null);
        var lastWrite = File.GetLastWriteTime(path);
        TranscriptInfo? info = null;
        try { info = Transcript.Read(path); }
        catch (Exception) { }
        return ProviderResult<SessionMaterial?>.Ok(new SessionMaterial(path, lastWrite, info));
    }

    /// <summary>claude --resume &lt;id&gt;.</summary>
    public ProviderResult<string> BuildResumeCommand(string sessionId, ToolSettings settings)
    {
        if (!IsValidSessionId(sessionId)) return ProviderResult<string>.NotSupported(ProviderReasons.BadSessionId);
        return LaunchValidation.Compose(settings, DefaultExecutable, $"--resume {sessionId}");
    }

    /// <summary>
    /// claude --add-dir &lt;dir&gt; [&lt;more dirs&gt;] --session-id &lt;id&gt; ['&lt;prompt&gt;']. --add-dir takes
    /// several values, so it goes before --session-id, which ends the list; otherwise it would swallow the prompt as a directory.
    /// </summary>
    public ProviderResult<string> BuildStartCommand(NewSessionRequest request, ToolSettings settings)
    {
        if (!IsValidSessionId(request.SessionId)) return ProviderResult<string>.NotSupported(ProviderReasons.BadSessionId);
        var dirs = string.Concat((request.MoreDirectories ?? []).Select(d => " " + d));
        var prompt = request.HasPrompt ? " " + LaunchValidation.QuotePrompt(request.Prompt) : "";
        return LaunchValidation.Compose(settings, DefaultExecutable, $"--add-dir {request.ContextDirectory}{dirs} --session-id {request.SessionId}{prompt}");
    }

    // "-as [int]" / "-as [long]": numbers and numeric strings convert, anything else is null.
    static int? AsInt(JsonNode? node) => AsLong(node) is long l && l is >= int.MinValue and <= int.MaxValue ? (int)l : null;

    static long? AsLong(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue(out long l)) return l;
        if (v.TryGetValue(out double d)) return d is >= long.MinValue and <= long.MaxValue ? (long)Math.Round(d) : null;
        if (v.TryGetValue(out string? s) && long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return l;
        return null;
    }
}
