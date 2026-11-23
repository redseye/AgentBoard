using System.Text.RegularExpressions;
using AgentBoard.Core.Platform;

namespace AgentBoard.Core.Providers;

/// <summary>Ids of the agent tools, as stored in settings.json and in a task's session.tool.</summary>
public static class ToolIds
{
    public const string Claude = "claude";
    public const string Codex = "codex";
    public const string Antigravity = "antigravity";
    public const string OpenCode = "opencode";

    public static readonly IReadOnlyList<string> All = [Claude, Codex, Antigravity, OpenCode];
}

/// <summary>What a tool can do. Callers check these before relying on the matching provider members.</summary>
/// <param name="ListSessions">Its sessions can be listed (and recorded by a save).</param>
/// <param name="DetectRunning">Whether a session is open right now can be told.</param>
/// <param name="Resume">A recorded session can be reopened.</param>
/// <param name="StartWithPrompt">A new interactive session can be started with a first prompt.</param>
/// <param name="PresetSessionId">The id of a new session can be chosen up front (otherwise it is looked up after launch).</param>
public sealed record ToolCapabilities(bool ListSessions, bool DetectRunning, bool Resume, bool StartWithPrompt, bool PresetSessionId)
{
    public static readonly ToolCapabilities None = new(false, false, false, false, false);
}

public enum ProviderState
{
    Ok,
    /// <summary>The tool cannot do this, cannot do it on this OS, or the input was refused; <see cref="ProviderResult{T}.Reason"/> says why.</summary>
    NotSupported,
}

/// <summary>Reason codes of provider results and warnings; the UI maps them to text.</summary>
public static class ProviderReasons
{
    public const string NotSupported = "tool-not-supported";
    public const string BadExecutable = "bad-executable";
    public const string BadArguments = "bad-arguments";
    public const string NoExecutable = "no-executable";
    public const string BadSessionId = "bad-session-id";
    public const string ReadFailed = "sessions-read-failed";
}

/// <summary>
/// The outcome of one provider capability: a value (possibly with a warning, e.g. "the database could not be read, so
/// no sessions"), or an honest "not supported".
/// </summary>
public sealed class ProviderResult<T>
{
    ProviderResult(ProviderState state, T? value, string reason, string? warning)
    {
        State = state;
        Value = value;
        Reason = reason;
        Warning = warning;
    }

    public ProviderState State { get; }
    public T? Value { get; }
    public string Reason { get; }

    /// <summary>A reason code plus detail ("sessions-read-failed: ...") the UI should show, or null.</summary>
    public string? Warning { get; }

    public bool IsOk => State == ProviderState.Ok;

    public static ProviderResult<T> Ok(T value, string? warning = null) => new(ProviderState.Ok, value, "", warning);
    public static ProviderResult<T> NotSupported(string reason = ProviderReasons.NotSupported) => new(ProviderState.NotSupported, default, reason, null);
}

/// <summary>A session of an agent tool. StartedAtMs (Unix ms) and LastActivity are null when the tool does not tell.</summary>
public sealed record AgentSession(string Tool, string SessionId, string Cwd, string Name, string Status, long? StartedAtMs, DateTime? LastActivity = null);

/// <summary>The session's log, when it was last written, and what could be read from it (null if unreadable).</summary>
public sealed record SessionMaterial(string LogPath, DateTime LastWriteTime, TranscriptInfo? Content);

/// <summary>
/// A new interactive session: the id to give it (ignored by tools that cannot preset one), an extra folder it may read
/// (plus <paramref name="MoreDirectories"/>, e.g. the task's Mission folder), and its first prompt; an empty prompt
/// starts the tool without one, waiting for the user.
/// </summary>
public sealed record NewSessionRequest(string SessionId, string ContextDirectory, string Prompt, IReadOnlyList<string>? MoreDirectories = null)
{
    public bool HasPrompt => Prompt.Length > 0;
}

/// <summary>
/// What was found of a tool on this machine. <paramref name="Detected"/> decides whether it can be enabled; the
/// executable found (PATH or the tool's install folder) and the override are shown as second signals.
/// </summary>
public sealed record ToolDetection(string Tool, bool Detected, string ProfilePath, string? FoundExecutable, string? OverridePath, bool OverrideExists);

/// <summary>
/// One agent tool. Members whose capability is missing return NotSupported. Commands returned by Build* are the
/// command line the pane's shell runs; the terminal launcher wraps them so the pane stays open.
/// </summary>
public interface IAgentProvider
{
    string Id { get; }
    string DisplayName { get; }
    ToolCapabilities Capabilities { get; }

    ToolDetection Detect(string? executableOverride);

    /// <summary>Whether the id may go into a command line (checked before every Build*).</summary>
    bool IsValidSessionId(string sessionId);

    /// <summary>Sessions open right now (DetectRunning).</summary>
    ProviderResult<IReadOnlyList<AgentSession>> ListRunningSessions();

    /// <summary>What a save records: the running sessions, or, for a tool that cannot tell, its recently active ones.</summary>
    ProviderResult<IReadOnlyList<AgentSession>> ListSessionsToRecord(DateTime now);

    /// <summary>Sessions with activity at or after <paramref name="since"/> (used to find a session started without a preset id).</summary>
    ProviderResult<IReadOnlyList<AgentSession>> ListSessionsSince(DateTime since);

    /// <summary>Path of the session's log, or null when there is none (a session that cannot be resumed).</summary>
    ProviderResult<string?> FindSessionLog(string sessionId);

    /// <summary>Title, prompts and last reply of a session, or null when it has no log.</summary>
    ProviderResult<SessionMaterial?> ReadSessionMaterial(string sessionId);

    ProviderResult<string> BuildResumeCommand(string sessionId, ToolSettings settings);

    ProviderResult<string> BuildStartCommand(NewSessionRequest request, ToolSettings settings);
}

/// <summary>Checks for values that end up inside the Windows Terminal command line.</summary>
public static class LaunchValidation
{
    // Extra launch arguments: letters, digits, space and _ = - . / : \ only. Anything else (quotes, ';', '&', '|', ...)
    // could split the wt command line and create a pane that exits at once, which crashed Windows Terminal on 2026-11-20.
    static readonly Regex ExtraArgumentsPattern = new(@"^[A-Za-z0-9 _=\-./:\\]*$");

    static readonly char[] ForbiddenInExecutable = [';', '"', '\'', '`', '|', '&', '<', '>', '\r', '\n'];

    static readonly Regex UuidPattern = new("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$");

    public static bool IsValidExtraArguments(string? value) => ExtraArgumentsPattern.IsMatch(value ?? "");

    public static bool IsValidExecutablePath(string? value) => (value ?? "").IndexOfAny(ForbiddenInExecutable) < 0;

    public static bool IsUuid(string? value) => UuidPattern.IsMatch(value ?? "");

    /// <summary>pwsh call of an executable path; the path cannot contain a single quote (checked), so it needs no escaping.</summary>
    public static string CallPath(string path) => $"& '{path}'";

    /// <summary>A prompt as one single-quoted pwsh argument (inside the pane's -Command "...").</summary>
    public static string QuotePrompt(string prompt) => "'" + prompt.Replace("'", "''") + "'";

    /// <summary>
    /// "&lt;exe&gt; [extra arguments] [tail]". The exe is the validated override path, else <paramref name="defaultInvocation"/>
    /// (a bare name or an already-quoted call). Extra arguments are validated again here, whatever the settings page did.
    /// An empty tail (a start without a prompt) leaves no trailing space.
    /// </summary>
    public static ProviderResult<string> Compose(ToolSettings settings, string? defaultInvocation, string tail)
    {
        if (!IsValidExtraArguments(settings.ExtraArguments)) return ProviderResult<string>.NotSupported(ProviderReasons.BadArguments);
        string exe;
        if (settings.ExecutableOverride is { } path)
        {
            if (!IsValidExecutablePath(path)) return ProviderResult<string>.NotSupported(ProviderReasons.BadExecutable);
            exe = CallPath(path);
        }
        else if (defaultInvocation is null) return ProviderResult<string>.NotSupported(ProviderReasons.NoExecutable);
        else exe = defaultInvocation;
        var extra = settings.ExtraArguments.Trim();
        return ProviderResult<string>.Ok(string.Join(" ", new[] { exe, extra, tail }.Where(part => part.Length > 0)));
    }

    /// <summary>The bare name when it is on PATH, else a call of the found path (null when that path is unusable or missing).</summary>
    public static string? InvocationFor(string name, string? foundPath)
    {
        if (ExecutableLocator.FindOnPath(name) is not null) return name;
        return foundPath is not null && IsValidExecutablePath(foundPath) ? CallPath(foundPath) : null;
    }
}

/// <summary>Detection by profile folder (first existing candidate) plus the executable found and an optional override.</summary>
public static class ToolDetector
{
    public static ToolDetection Detect(string tool, IReadOnlyList<string> profileCandidates, string? foundExecutable, string? executableOverride,
        bool executableCountsAsDetected = false)
    {
        var found = profileCandidates.FirstOrDefault(Directory.Exists);
        var overridePath = string.IsNullOrWhiteSpace(executableOverride) ? null : executableOverride.Trim();
        var detected = found is not null || (executableCountsAsDetected && foundExecutable is not null);
        return new ToolDetection(tool, detected, found ?? profileCandidates.FirstOrDefault() ?? "", foundExecutable, overridePath,
            overridePath is not null && File.Exists(overridePath));
    }
}
