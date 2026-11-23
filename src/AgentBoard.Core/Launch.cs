using System.Globalization;
using System.Text.RegularExpressions;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Core;

/// <summary>Skip and error reason codes of restoring and starting tasks, plus the ones the tool providers add.</summary>
public static class LaunchReasons
{
    public const string NoSession = "no-session";
    public const string BadSessionId = "bad-session-id";
    public const string AlreadyRunning = "already-running";
    public const string CwdMissing = "cwd-missing";
    public const string TranscriptMissing = "transcript-missing";
    public const string UnknownTool = "unknown-tool";
    public const string TerminalUnsupported = "terminal-unsupported";
    public const string UnknownTask = "unknown-task";
    public const string NotPending = "not-pending";
    public const string NoCwd = "no-cwd";
    public const string BadRoot = "bad-root";
    public const string NoShell = "no-shell";
}

/// <summary>One per-task line of a restore: OPEN, SKIP (with a reason) or UNKNOWN.</summary>
public sealed record RestoreLine(string Kind, string TaskId, string Detail);

/// <summary>Restore: which tasks to re-open, why the others are skipped, and the terminal command.</summary>
public sealed class RestorePlan
{
    public List<RestoreLine> Lines { get; } = [];
    public List<PmTask> Open { get; } = [];
    public List<PaneSpec> Panes { get; } = [];
    public PaneLayout Layout { get; init; }

    /// <summary>The command line that would be started ("wt ..."), or null when nothing is opened.</summary>
    public string? Command { get; set; }

    /// <summary>Set when the panes cannot be opened at all (e.g. no terminal implementation on this OS).</summary>
    public string? Error { get; set; }

    /// <summary>The plan as text lines: one per task, then NOTHING-TO-OPEN or COMMAND and the command line.</summary>
    public IEnumerable<string> ScriptLines()
    {
        foreach (var l in Lines)
            yield return l.Kind == "UNKNOWN" ? $"UNKNOWN {l.TaskId}" : $"{l.Kind} {l.TaskId} | {l.Detail}";
        if (Open.Count == 0) yield return "NOTHING-TO-OPEN";
        else if (Command is not null) yield return "COMMAND " + Command;
    }
}

public static class RestorePlanner
{
    static readonly Regex SessionIdPattern = new(@"^[\w-]+$");

    /// <summary>Ids such as "a,b": split on commas, trimmed, empty parts dropped.</summary>
    public static List<string> SplitIds(IEnumerable<string> ids) =>
        ids.SelectMany(i => i.Split(',')).Select(i => i.Trim()).Where(i => i.Length > 0).ToList();

    /// <summary>
    /// The tasks named by <paramref name="ids"/> (in that order), or by default every active task that has a session,
    /// oldest first. Skip reasons are checked in a fixed order; the first that applies is the one reported.
    /// </summary>
    public static RestorePlan Plan(TaskStore store, IReadOnlyList<string>? ids, PaneLayout layout, ProviderRegistry providers,
        AppSettings settings, RunningSessions running, ITerminalLauncher terminal, PaneShell? shell = PaneShell.Pwsh)
    {
        var plan = new RestorePlan { Layout = layout };
        var tasks = new List<PmTask>();
        if (ids is { Count: > 0 })
        {
            foreach (var id in SplitIds(ids))
            {
                if (store.Load(id) is { } t) tasks.Add(t);
                else plan.Lines.Add(new RestoreLine("UNKNOWN", id, ""));
            }
        }
        else
        {
            tasks.AddRange(store.LoadAll()
                .Where(t => PmStatus.Is(t, PmStatus.Active) && t.HasSession)
                .OrderBy(t => t.CreatedAt, StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true)));
        }

        foreach (var t in tasks)
        {
            var s = t.Session;
            string? reason = null;
            string? command = null;
            if (!t.HasSession || s is null) reason = LaunchReasons.NoSession;
            else if (!SessionIdPattern.IsMatch(s.SessionId)) reason = LaunchReasons.BadSessionId;
            else if (providers.Get(s.Tool) is not { } provider) reason = LaunchReasons.UnknownTool;
            else if (!provider.Capabilities.Resume) reason = ProviderReasons.NotSupported;
            else if (!provider.IsValidSessionId(s.SessionId)) reason = LaunchReasons.BadSessionId;
            else
            {
                var resume = provider.BuildResumeCommand(s.SessionId, settings.For(provider.Id));
                if (!resume.IsOk) reason = resume.Reason;
                // A tool that cannot tell whether a session is open never skips it as already running.
                else if (provider.Capabilities.DetectRunning && running.Contains(provider.Id, s.SessionId)) reason = LaunchReasons.AlreadyRunning;
                else if (t.Cwd.Length == 0 || !Directory.Exists(t.Cwd)) reason = LaunchReasons.CwdMissing;
                else
                {
                    var log = provider.FindSessionLog(s.SessionId);
                    if (!log.IsOk) reason = log.Reason;
                    else if (log.Value is null) reason = LaunchReasons.TranscriptMissing;
                    else command = resume.Value;
                }
            }
            if (reason is not null)
            {
                plan.Lines.Add(new RestoreLine("SKIP", t.Id, reason));
                continue;
            }
            plan.Lines.Add(new RestoreLine("OPEN", t.Id, $"{s!.Name} | {t.Cwd} | {s.SessionId}"));
            plan.Open.Add(t);
            plan.Panes.Add(new PaneSpec(s.Name, t.Cwd, command!, shell ?? PaneShell.Pwsh));
        }

        if (plan.Open.Count > 0)
        {
            if (!terminal.IsSupported) plan.Error = LaunchReasons.TerminalUnsupported;
            else if (shell is null) plan.Error = LaunchReasons.NoShell;
            else plan.Command = terminal.Describe(plan.Panes, layout);
        }
        return plan;
    }
}

/// <summary>Start task: a new interactive session for one pending task, with a brief, in a new terminal tab.</summary>
public sealed class StartPlan
{
    public string? Error { get; init; }
    public PmTask? Task { get; init; }
    public string Tool { get; init; } = ToolIds.Claude;
    public string Cwd { get; init; } = "";
    public string SessionId { get; init; } = "";
    public string BriefPath { get; init; } = "";
    public string Brief { get; init; } = "";

    /// <summary>Whether the session gets the brief as its first prompt (settings autoStartBrief); otherwise it opens and waits.</summary>
    public bool AutoStart { get; init; }

    /// <summary>The task's Mission folder (full path) when it has one; the session may read it and is told about it.</summary>
    public string? MissionDir { get; init; }
    public PaneSpec? Pane { get; init; }
    public string Command { get; init; } = "";

    /// <summary>The plan as text lines: ERROR and the reason, or OPEN and COMMAND.</summary>
    public IEnumerable<string> ScriptLines()
    {
        if (Error is not null) { yield return "ERROR " + Error; yield break; }
        yield return $"OPEN {Task!.Id} | {Cwd} | {SessionId}";
        yield return "COMMAND " + Command;
    }
}

public static class StartTaskPlanner
{
    public static StartPlan Plan(TaskStore store, string id, string? cwd, IAgentProvider? provider, AppSettings settings, string briefTemplate,
        ITerminalLauncher terminal, string? sessionId = null, PaneShell? shell = PaneShell.Pwsh)
    {
        var root = store.Root;
        var task = store.Load(id);
        var dir = !string.IsNullOrEmpty(cwd) ? cwd : task?.Cwd ?? "";
        // Root is written unquoted into the pane command, so it must not need quoting.
        string? reason = root.IndexOfAny([' ', '"', '\'', ';']) >= 0 ? LaunchReasons.BadRoot
            : task is null ? LaunchReasons.UnknownTask
            : !PmStatus.Is(task, PmStatus.Pending) || task.HasSession ? LaunchReasons.NotPending
            : dir.Length == 0 ? LaunchReasons.NoCwd
            : !Directory.Exists(dir) ? LaunchReasons.CwdMissing
            : provider is null ? LaunchReasons.UnknownTool
            : !terminal.IsSupported ? LaunchReasons.TerminalUnsupported
            : shell is null ? LaunchReasons.NoShell
            : null;
        if (reason is null && !provider!.Capabilities.StartWithPrompt) reason = ProviderReasons.NotSupported;
        if (reason is not null) return new StartPlan { Error = reason, Task = task };

        dir = Path.GetFullPath(dir);
        var tasksDir = Path.GetFullPath(Path.Combine(root, "tasks"));
        var briefPath = Path.Combine(tasksDir, task!.Id + ".brief.md");
        // Only a tool that accepts a preset id gets one; for the others the id is looked up after launch.
        var newId = provider!.Capabilities.PresetSessionId ? sessionId ?? Guid.NewGuid().ToString() : "";
        // By default the session only opens and waits for the user; with autoStartBrief it is told to follow the brief.
        var prompt = settings.AutoStartBrief ? $"Read the task brief at {briefPath} and follow it." : "";
        // A task with a Mission folder (a valid "mission" field and the folder exists) lets the session use it too.
        var missionDir = MissionFolders.FolderOf(root, task);
        var start = provider.BuildStartCommand(new NewSessionRequest(newId, tasksDir, prompt, missionDir is null ? null : [missionDir]), settings.For(provider.Id));
        if (!start.IsOk) return new StartPlan { Error = start.Reason, Task = task };

        var pane = new PaneSpec(task.Id, dir, start.Value!, shell!.Value);
        return new StartPlan
        {
            Task = task, Tool = provider.Id, Cwd = dir, SessionId = newId, BriefPath = briefPath, AutoStart = settings.AutoStartBrief, MissionDir = missionDir,
            Brief = BriefTemplate.Render(task, briefTemplate, missionDir), Pane = pane, Command = terminal.Describe([pane], PaneLayout.Tabs),
        };
    }

    /// <summary>What happened after a launch: the session the task now holds, or null when none was found in time.</summary>
    public sealed record Outcome(string? SessionId);

    /// <summary>
    /// Writes the brief and opens the tab. With a preset id the task becomes active with it at once. Otherwise the
    /// provider is polled for a new session in that folder that appeared after the launch: found, the task becomes
    /// active with it; not found within <paramref name="findFor"/>, the task stays pending (the next save attaches the
    /// session by the ticket when the session's text names it, e.g. after reading the brief). A tool started without a
    /// prompt may not write its session until the user types something, so it is more likely not to be found in time.
    /// </summary>
    public static async Task<Outcome> ExecuteAsync(StartPlan plan, TaskStore store, ITerminalLauncher terminal, IAgentProvider provider,
        TimeSpan findFor, TimeSpan pollEvery, CancellationToken cancellationToken)
    {
        if (plan.Error is not null || plan.Task is null || plan.Pane is null) throw new InvalidOperationException("The plan has an error.");
        Directory.CreateDirectory(Path.GetDirectoryName(plan.BriefPath)!);
        File.WriteAllText(plan.BriefPath, plan.Brief, PmJson.Utf8NoBom);

        if (provider.Capabilities.PresetSessionId)
        {
            terminal.Launch([plan.Pane], PaneLayout.Tabs);
            Activate(plan, store, plan.SessionId, plan.Task.Id);
            return new Outcome(plan.SessionId);
        }

        var before = provider.ListSessionsSince(DateTime.MinValue);
        var known = new HashSet<string>((before.Value ?? []).Select(s => s.SessionId), StringComparer.OrdinalIgnoreCase);
        var launchedAt = DateTime.Now;
        terminal.Launch([plan.Pane], PaneLayout.Tabs);
        var deadline = launchedAt + findFor;
        var launchedMs = new DateTimeOffset(launchedAt.AddSeconds(-5)).ToUnixTimeMilliseconds();
        while (DateTime.Now < deadline)
        {
            await Task.Delay(pollEvery, cancellationToken).ConfigureAwait(false);
            var listed = provider.ListSessionsSince(launchedAt.AddSeconds(-5));
            var found = (listed.Value ?? []).FirstOrDefault(s => !known.Contains(s.SessionId) && provider.IsValidSessionId(s.SessionId)
                && BoardRules.SameFolder(s.Cwd, plan.Cwd) && (s.StartedAtMs is null || s.StartedAtMs >= launchedMs));
            if (found is not null)
            {
                Activate(plan, store, found.SessionId, found.Name);
                return new Outcome(found.SessionId);
            }
        }
        return new Outcome(null);
    }

    static void Activate(StartPlan plan, TaskStore store, string sessionId, string name)
    {
        var task = plan.Task!;
        task.Status = PmStatus.Active;
        task.Cwd = plan.Cwd;
        task.Session = TaskSession.Create(sessionId, name, "", "", "", plan.Tool);
        store.Save(task);
    }
}

/// <summary>
/// The brief of a started task: every {{name}} of the template replaced by the task's value; unknown names stay.
/// {{#name}}...{{/name}} is kept only when the value is not empty, {{^name}}...{{/name}} only when it is (a section
/// whose tags stand on their own lines takes those lines with it).
/// </summary>
public static class BriefTemplate
{
    static readonly Regex Placeholder = new(@"\{\{(\w+)\}\}");
    static readonly Regex BlockSection = new(@"^\{\{([#^])(\w+)\}\}[ \t]*\r?\n(.*?)^\{\{/\2\}\}[ \t]*(\r?\n|\z)", RegexOptions.Singleline | RegexOptions.Multiline);
    static readonly Regex InlineSection = new(@"\{\{([#^])(\w+)\}\}(.*?)\{\{/\2\}\}", RegexOptions.Singleline);

    public static string Render(PmTask task, string template, string? missionDir = null)
    {
        var mail = task.Mail;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ticket"] = task.Ticket,
            ["subject"] = mail is { Subject.Length: > 0 } ? mail.Subject : task.Title,
            ["from"] = mail?.From ?? "",
            ["date"] = mail?.Date ?? "",
            ["category"] = task.Category,
            ["brand"] = task.Brand,
            ["threadId"] = mail?.ThreadId ?? "",
            ["summary"] = mail?.Summary ?? "",
            // Tasks added by hand (brief-template-manual.md).
            ["title"] = task.Title,
            ["description"] = task.Description,
            ["createdAt"] = task.CreatedAt,
            // The Mission folder, when the task has one (made by the mail fetch).
            ["mission"] = missionDir ?? "",
        };
        string Section(Match m)
        {
            var on = values.TryGetValue(m.Groups[2].Value, out var v) && v.Length > 0;
            return (m.Groups[1].Value == "#") == on ? m.Groups[3].Value : "";
        }
        var text = InlineSection.Replace(BlockSection.Replace(template, Section), Section);
        return Placeholder.Replace(text, m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
    }
}

/// <summary>The state shown for an active task: open now, closed, or unknown (its tool cannot detect running sessions).</summary>
public enum RunState { Closed, Running, Unknown }

/// <summary>The list rules of the task board (no UI): titles, short folders, sort orders, folder choices, run state.</summary>
public static class BoardRules
{
    static readonly StringComparer Text = StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true);

    /// <summary>
    /// Running / Closed from the running set; Unknown for a session whose tool cannot detect running sessions (or is
    /// not registered). A task without a session id is Closed.
    /// </summary>
    public static RunState StateOf(PmTask task, RunningSessions running, ProviderRegistry providers)
    {
        if (task.Session is not { SessionId.Length: > 0 } s) return RunState.Closed;
        if (providers.Get(s.Tool) is not { Capabilities.DetectRunning: true }) return RunState.Unknown;
        return running.Contains(s.Tool, s.SessionId) ? RunState.Running : RunState.Closed;
    }

    /// <summary>A row can be ticked for opening when it has a session and is not known to be open.</summary>
    public static bool CanTick(PmTask task, RunState state) => state != RunState.Running && task.Session is { SessionId.Length: > 0 };

    /// <summary>Same folder, ignoring case and a trailing separator.</summary>
    public static bool SameFolder(string? a, string? b)
    {
        static string Norm(string p)
        {
            try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)); }
            catch (Exception) { return p.TrimEnd('\\', '/'); }
        }
        return !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>title, else the mail subject, else the session name; null when none (the UI shows "untitled").</summary>
    public static string? TitleOf(PmTask task)
    {
        foreach (var t in new[] { task.Title, task.Mail?.Subject, task.Session?.Name })
            if (!string.IsNullOrEmpty(t)) return t;
        return null;
    }

    /// <summary>Whitespace collapsed, at most 300 characters.</summary>
    public static string OneLine(string? text)
    {
        var t = PmJson.OneLine(text);
        return t.Length > 300 ? t.Substring(0, 300) : t;
    }

    /// <summary>Last two segments of a path, e.g. 'Work\demo-app'.</summary>
    public static string ShortFolder(string? path) =>
        string.Join("\\", (path ?? "").Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).TakeLast(2));

    /// <summary>The status a done task goes back to: active when it has a session to resume, otherwise pending.</summary>
    public static string RestoreStatus(PmTask task) => task.Session is { SessionId.Length: > 0 } ? PmStatus.Active : PmStatus.Pending;

    public static List<PmTask> Active(IEnumerable<PmTask> tasks) => tasks.Where(t => PmStatus.Is(t, PmStatus.Active))
        .OrderByDescending(t => t.Session?.LastActivity ?? "", Text).ThenByDescending(t => t.UpdatedAt, Text).ToList();

    /// <summary>Newest first by <see cref="DateOf"/> (the mail date; for a task without one, the day it was created).</summary>
    public static List<PmTask> Pending(IEnumerable<PmTask> tasks) => tasks.Where(t => PmStatus.Is(t, PmStatus.Pending))
        .OrderByDescending(DateOf, Text).ThenByDescending(t => t.CreatedAt, Text).ToList();

    /// <summary>The date a pending task is listed under: its mail's date, else the yyyy-MM-dd part of createdAt.</summary>
    public static string DateOf(PmTask task) =>
        task.Mail is { Date.Length: > 0 } m ? m.Date : task.CreatedAt.Length > 10 ? task.CreatedAt[..10] : task.CreatedAt;

    public static List<PmTask> Done(IEnumerable<PmTask> tasks) => tasks.Where(t => PmStatus.Is(t, PmStatus.Done))
        .OrderByDescending(t => t.UpdatedAt, Text).ToList();

    /// <summary>The folder choices of a pending task: its cwd, then its candidates, without blanks or repeats.</summary>
    public static List<string> FolderChoices(PmTask task) =>
        new[] { task.Cwd }.Concat(task.CwdCandidates).Where(f => f.Length > 0).Distinct(StringComparer.Ordinal).ToList();
}

/// <summary>Where the data root came from.</summary>
public enum RootSource { None, CommandLine, UserConfig, Legacy }

/// <summary>The data root (null when none), where it came from, and the folder that was named but does not exist.</summary>
public sealed record RootResolution(string? Root, RootSource Source, string? MissingFolder = null);

/// <summary>
/// The data root, in this order: --root; the data folder in the per-user app-config.json; the first folder above the
/// exe that holds repo-config.json (installations from before the per-user file); else none. A folder named by
/// --root or the per-user file that does not exist is an error, never a reason to fall through to another root.
/// Nothing here writes anything.
/// </summary>
public static class RootLocator
{
    public static string? FindFrom(string startDirectory)
    {
        for (var dir = new DirectoryInfo(startDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, RepoConfig.FileName))) return dir.FullName;
        return null;
    }

    public static RootResolution Locate(string? explicitRoot, string? configuredRoot, string exeDirectory)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot)) return Named(explicitRoot, RootSource.CommandLine);
        if (!string.IsNullOrWhiteSpace(configuredRoot)) return Named(configuredRoot, RootSource.UserConfig);
        return FindFrom(exeDirectory) is { } legacy ? new RootResolution(legacy, RootSource.Legacy) : new RootResolution(null, RootSource.None);
    }

    /// <summary>The root, or null when --root names no folder or no folder above the exe has repo-config.json.</summary>
    public static string? Resolve(string? explicitRoot, string exeDirectory) => Locate(explicitRoot, null, exeDirectory).Root;

    static RootResolution Named(string folder, RootSource source)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return Directory.Exists(full) ? new RootResolution(full, source) : new RootResolution(null, source, full);
    }
}
