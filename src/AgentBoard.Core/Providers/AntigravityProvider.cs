using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using AgentBoard.Core.Platform;

namespace AgentBoard.Core.Providers;

/// <summary>
/// Antigravity through its terminal CLI, agy (not the IDE, which has no resumable terminal sessions). Conversations
/// are rows of ~\.gemini\antigravity-cli\conversation_summaries.db (table conversation_summaries; only nesting_depth 0,
/// the rest are sub-agent children). A live conversation holds presence\&lt;id&gt;.lock open; stale lock files stay behind
/// after exit, so the probe is an exclusive open. The id of a new conversation cannot be chosen up front. Commands come
/// from `agy --help`: `agy --conversation &lt;id&gt;` and `agy -i "&lt;prompt&gt;"`, run in the workspace folder.
/// </summary>
public sealed class AntigravityProvider(string agyHome, IProcessIdentity processes, string? tempRoot = null) : IAgentProvider
{
    public const string ExecutableName = "agy";
    static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(3);

    readonly object _gate = new();
    (DateTime ReadAt, List<AgyConversations.Row> Rows, string? Warning)? _cache;

    public string Id => ToolIds.Antigravity;
    public string DisplayName => "Antigravity (agy)";
    public string AgyHome { get; } = agyHome;
    public ToolCapabilities Capabilities { get; } = new(ListSessions: true, DetectRunning: true, Resume: true, StartWithPrompt: true, PresetSessionId: false);

    public string DatabasePath => Path.Combine(AgyHome, "conversation_summaries.db");
    string PresenceDir => Path.Combine(AgyHome, "presence");

    public ToolDetection Detect(string? executableOverride) =>
        ToolDetector.Detect(Id, [AgyHome], ExecutableLocator.FindOnPath(ExecutableName), executableOverride);

    public bool IsValidSessionId(string sessionId) => LaunchValidation.IsUuid(sessionId);

    /// <summary>Top-level conversations whose presence lock is held by a live process.</summary>
    public ProviderResult<IReadOnlyList<AgentSession>> ListRunningSessions()
    {
        if (!processes.IsSupported) return ProviderResult<IReadOnlyList<AgentSession>>.NotSupported();
        var live = new List<string>();
        if (Directory.Exists(PresenceDir))
        {
            foreach (var file in Directory.EnumerateFiles(PresenceDir, "*.lock"))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (IsValidSessionId(id) && processes.IsLockHeld(file)) live.Add(id);
            }
        }
        if (live.Count == 0) return ProviderResult<IReadOnlyList<AgentSession>>.Ok([]);
        var (rows, warning) = Rows();
        var byId = rows.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
        var sessions = new List<AgentSession>();
        foreach (var id in live)
        {
            byId.TryGetValue(id, out var row);
            if (row is { NestingDepth: > 0 }) continue;
            sessions.Add(ToSession(id, row));
        }
        return ProviderResult<IReadOnlyList<AgentSession>>.Ok(sessions, warning);
    }

    /// <summary>A save records the conversations that are open now, as for Claude Code.</summary>
    public ProviderResult<IReadOnlyList<AgentSession>> ListSessionsToRecord(DateTime now) => ListRunningSessions();

    public ProviderResult<IReadOnlyList<AgentSession>> ListSessionsSince(DateTime since)
    {
        var (rows, warning) = Rows();
        var sessions = rows.Where(r => r.NestingDepth == 0 && r.LastModified is { } m && m.LocalDateTime >= since)
            .Select(r => ToSession(r.Id, r)).ToList();
        return ProviderResult<IReadOnlyList<AgentSession>>.Ok(sessions, warning);
    }

    /// <summary>The database path when it holds this top-level conversation, else null.</summary>
    public ProviderResult<string?> FindSessionLog(string sessionId)
    {
        if (!IsValidSessionId(sessionId)) return ProviderResult<string?>.Ok(null);
        var (rows, warning) = Rows();
        var found = rows.Any(r => r.NestingDepth == 0 && string.Equals(r.Id, sessionId, StringComparison.OrdinalIgnoreCase));
        return ProviderResult<string?>.Ok(found ? DatabasePath : null, warning);
    }

    /// <summary>Only the title and the preview are readable (the step payloads are binary and are not decoded).</summary>
    public ProviderResult<SessionMaterial?> ReadSessionMaterial(string sessionId)
    {
        var (rows, warning) = Rows();
        var row = rows.FirstOrDefault(r => string.Equals(r.Id, sessionId, StringComparison.OrdinalIgnoreCase));
        if (row is null) return ProviderResult<SessionMaterial?>.Ok(null, warning);
        var lastWrite = row.LastModified?.LocalDateTime ?? File.GetLastWriteTime(DatabasePath);
        var info = new TranscriptInfo(row.Title, [], row.Preview == row.Title ? "" : row.Preview);
        return ProviderResult<SessionMaterial?>.Ok(new SessionMaterial(DatabasePath, lastWrite, info), warning);
    }

    public ProviderResult<string> BuildResumeCommand(string sessionId, ToolSettings settings)
    {
        if (!IsValidSessionId(sessionId)) return ProviderResult<string>.NotSupported(ProviderReasons.BadSessionId);
        return LaunchValidation.Compose(settings, DefaultInvocation(settings), $"--conversation {sessionId}");
    }

    public ProviderResult<string> BuildStartCommand(NewSessionRequest request, ToolSettings settings) =>
        LaunchValidation.Compose(settings, DefaultInvocation(settings), request.HasPrompt ? "-i " + LaunchValidation.QuotePrompt(request.Prompt) : "");

    static string? DefaultInvocation(ToolSettings settings) =>
        settings.ExecutableOverride is not null ? null : LaunchValidation.InvocationFor(ExecutableName, null);

    AgentSession ToSession(string id, AgyConversations.Row? row) =>
        new(Id, id, row?.Cwd ?? "", "agy-" + id[..8], "", null, row?.LastModified?.LocalDateTime);

    /// <summary>The conversation rows, read at most every few seconds; a failure gives no rows plus a warning.</summary>
    (List<AgyConversations.Row> Rows, string? Warning) Rows()
    {
        lock (_gate)
        {
            if (_cache is { } c && DateTime.UtcNow - c.ReadAt < CacheFor) return (c.Rows, c.Warning);
            List<AgyConversations.Row> rows = [];
            string? warning = null;
            if (File.Exists(DatabasePath))
            {
                try { rows = AgyConversations.Read(DatabasePath, tempRoot ?? Path.GetTempPath()); }
                catch (Exception ex) { warning = ProviderReasons.ReadFailed + ": " + PmJson.ShortReason(ex); }
            }
            _cache = (DateTime.UtcNow, rows, warning);
            return (rows, warning);
        }
    }
}

/// <summary>
/// Reads agy's conversation_summaries table without touching the original: the database (and its -wal, so recent
/// changes are included) is copied into a private temp folder, read there, and the copy is deleted.
/// </summary>
public static class AgyConversations
{
    public sealed record Row(string Id, string Title, string Preview, DateTimeOffset? LastModified, string Cwd, int NestingDepth);

    public static List<Row> Read(string databasePath, string tempRoot)
    {
        var dir = Path.Combine(tempRoot, "AgentBoard", "agy-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(dir);
        try
        {
            var copy = Path.Combine(dir, "conversations.db");
            CopyShared(databasePath, copy);
            // The -shm index is not copied: SQLite rebuilds it from the -wal on our copy.
            if (File.Exists(databasePath + "-wal")) CopyShared(databasePath + "-wal", copy + "-wal");
            var rows = new List<Row>();
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT conversation_id, title, preview, last_modified_time, workspace_uris, nesting_depth FROM conversation_summaries";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    string Text(int i) => reader.IsDBNull(i) ? "" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "";
                    var id = Text(0);
                    if (id.Length == 0) continue;
                    DateTimeOffset? modified = DateTimeOffset.TryParse(Text(3), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var m) ? m : null;
                    var depth = reader.IsDBNull(5) ? 0 : Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture);
                    rows.Add(new Row(id, Text(1), Text(2), modified, FirstFolder(Text(4)), depth));
                }
            }
            return rows;
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception) { }
        }
    }

    /// <summary>The first file:/// URI of a JSON array as a local folder, or ''.</summary>
    public static string FirstFolder(string workspaceUris)
    {
        try
        {
            if (PmJson.Parse(workspaceUris) is JsonArray uris && uris.Count > 0 &&
                Uri.TryCreate(PmJson.Str(uris[0]), UriKind.Absolute, out var uri) && uri.IsFile)
                return Path.TrimEndingDirectorySeparator(uri.LocalPath);
        }
        catch (JsonException) { }
        return "";
    }

    static void CopyShared(string source, string target)
    {
        using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        from.CopyTo(to);
    }
}
