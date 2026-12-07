using System.Globalization;
using System.Text.Json.Nodes;
using AgentBoard.Core.Providers;

namespace AgentBoard.Core;

/// <summary>A tool whose running sessions could not be recorded, and why (a provider reason code).</summary>
public sealed record SkippedTool(string Tool, string Reason);

/// <summary>Snapshot: records the running sessions (except the one in Root) into Root\records\claude-sessions_&lt;yyyyMMdd_HHmm&gt;.json.</summary>
public static class Snapshot
{
    public sealed record Result(string RecordPath, int Count, IReadOnlyList<SkippedTool> Skipped, IReadOnlyList<SkippedTool> Warnings);

    /// <summary>
    /// Records what each provider says a save should record (running sessions; for a tool that cannot detect running
    /// ones, its recently active sessions). A tool that cannot list sessions is reported as skipped; a read problem as a
    /// warning (its sessions then count as none).
    /// </summary>
    public static Result Take(string root, IEnumerable<IAgentProvider> providers, DateTime now, int lastPrompts = 3, int maxChars = 1500)
    {
        var rootKey = root.TrimEnd('\\', '/');
        var skipped = new List<SkippedTool>();
        var warnings = new List<SkippedTool>();
        var alive = new List<(IAgentProvider Provider, AgentSession Session)>();
        foreach (var provider in providers)
        {
            if (!provider.Capabilities.ListSessions) { skipped.Add(new SkippedTool(provider.Id, ProviderReasons.NotSupported)); continue; }
            var listed = provider.ListSessionsToRecord(now);
            if (listed.Warning is not null) warnings.Add(new SkippedTool(provider.Id, listed.Warning));
            if (!listed.IsOk || listed.Value is null) { skipped.Add(new SkippedTool(provider.Id, listed.Reason)); continue; }
            foreach (var s in listed.Value)
                if (!string.Equals(s.Cwd.TrimEnd('\\', '/'), rootKey, StringComparison.OrdinalIgnoreCase)) alive.Add((provider, s));
        }
        // Sort-Object { $_.startedAt -as [long] }: sessions without a start time first, then oldest first.
        alive = alive.OrderBy(a => a.Session.StartedAtMs ?? long.MinValue).ToList();

        var sessions = new JsonArray(PmJson.NodeOptions);
        foreach (var (provider, s) in alive)
        {
            var material = provider.ReadSessionMaterial(s.SessionId);
            var m = material.IsOk ? material.Value : null;
            var info = m?.Content;
            var prompts = info?.Prompts ?? [];
            sessions.Add(new JsonObject(PmJson.NodeOptions)
            {
                ["name"] = s.Name,
                ["cwd"] = s.Cwd,
                ["sessionId"] = s.SessionId,
                ["status"] = s.Status,
                ["startedAt"] = s.StartedAtMs is long ms and not 0 ? PmTime.Format(DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime) : "",
                ["lastActivity"] = m is null ? "" : PmTime.Format(m.LastWriteTime),
                ["title"] = info?.Title ?? "",
                ["firstPrompt"] = prompts.Count > 0 ? Transcript.Compress(prompts[0], 400) : "",
                ["lastPrompts"] = PmJson.Array(prompts.Skip(Math.Max(0, prompts.Count - lastPrompts)).Select(p => Transcript.Compress(p, 400))),
                ["lastAssistant"] = info is null ? "" : Transcript.Compress(info.LastAssistant, maxChars),
                ["transcript"] = m?.LogPath ?? "",
                ["tool"] = s.Tool,
            });
        }

        var recordDir = Path.Combine(root, "records");
        Directory.CreateDirectory(recordDir);
        var recordPath = Path.Combine(recordDir, "claude-sessions_" + now.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture) + ".json");
        PmJson.WriteFile(recordPath, new JsonObject(PmJson.NodeOptions) { ["recordedAt"] = PmTime.Format(now), ["sessions"] = sessions });
        return new Result(recordPath, sessions.Count, skipped, warnings);
    }
}

/// <summary>
/// Summary: asks a headless Claude (sonnet, no tools, nothing persisted) to write topic/progress/next for every
/// session of a record, following summarize-prompt.md, and writes { sessions: [ { sessionId, topic, progress, next } ] }.
/// On any failure nothing is written and the reason is returned.
/// </summary>
public sealed class Summarizer(IHeadlessRunner runner)
{
    public const string Schema = "{\"type\":\"object\",\"properties\":{\"sessions\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"n\":{\"type\":\"integer\"},\"topic\":{\"type\":\"string\"},\"progress\":{\"type\":\"string\"},\"next\":{\"type\":\"string\"}},\"required\":[\"n\",\"topic\",\"progress\",\"next\"]}}},\"required\":[\"sessions\"]}";

    /// <summary>Returns null on success, otherwise the one-line failure reason.</summary>
    public async Task<string?> RunAsync(string recordPath, string notesPath, string root, string promptPath, string executable,
        int timeoutSeconds, CancellationToken cancellationToken)
    {
        try
        {
            var data = PmJson.ReadFile(recordPath);
            var sessions = PmJson.Items(data?["sessions"]);
            if (sessions.Count == 0)
            {
                File.WriteAllText(notesPath, "{ \"sessions\": [] }" + Environment.NewLine, PmJson.Utf8NoBom);
                return null;
            }

            // The model only sees n = 1..N; it never handles session ids.
            var items = new JsonArray(PmJson.NodeOptions);
            for (var i = 0; i < sessions.Count; i++)
            {
                var s = sessions[i];
                items.Add(new JsonObject(PmJson.NodeOptions)
                {
                    ["n"] = i + 1, ["name"] = PmJson.Str(s["name"]), ["cwd"] = PmJson.Str(s["cwd"]), ["status"] = PmJson.Str(s["status"]),
                    ["title"] = PmJson.Str(s["title"]), ["firstPrompt"] = PmJson.Str(s["firstPrompt"]),
                    ["lastPrompts"] = PmJson.Array(PmJson.Strings(s["lastPrompts"])), ["lastAssistant"] = PmJson.Str(s["lastAssistant"]),
                });
            }
            // The template is filled from the root's settings (whether, and how, tickets are mentioned).
            var prompt = PromptTemplates.Render(promptPath, RootRules.Load(root));
            var stdin = prompt.TrimEnd() + "\n\n" + PmJson.Serialize(items);
            var request = new HeadlessRequest(executable, HeadlessArgs.Summarize(Schema), Path.Combine(root, "records"), stdin, timeoutSeconds);
            var answer = await runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
            if (!PmJson.IsTrue(answer)) throw new HeadlessException("unparseable answer");

            var answers = PmJson.Items(answer!["sessions"]);
            if (answers.Count != sessions.Count) throw new HeadlessException($"expected {sessions.Count} sessions, got {answers.Count}");
            var byN = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in answers) byN[PmJson.Str(a["n"])] = a;
            var notes = new JsonArray(PmJson.NodeOptions);
            for (var i = 0; i < sessions.Count; i++)
            {
                if (!byN.TryGetValue((i + 1).ToString(CultureInfo.InvariantCulture), out var a)) throw new HeadlessException($"answer has no n={i + 1}");
                notes.Add(new JsonObject(PmJson.NodeOptions)
                {
                    ["sessionId"] = PmJson.Str(sessions[i]["sessionId"]), ["topic"] = PmJson.Str(a["topic"]),
                    ["progress"] = PmJson.Str(a["progress"]), ["next"] = PmJson.Str(a["next"]),
                });
            }
            PmJson.WriteFile(notesPath, new JsonObject(PmJson.NodeOptions) { ["sessions"] = notes });
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Every failure ends here, before the notes file is written.
            return PmJson.ShortReason(ex);
        }
    }
}

/// <summary>One TASK line of a task sync: id, created|updated|attached, title; KeptManual: a hand-written field kept its text over the summary.</summary>
public sealed record SyncLine(string TaskId, string Action, string Title, bool KeptManual = false);

/// <summary>Task sync: upserts the tasks from a record, optionally with the summary notes.</summary>
public static class TaskSync
{
    /// <summary>Tickets are found with <paramref name="tickets"/> (default: the root's ticketPattern; none when it is not set).</summary>
    public static List<SyncLine> Apply(TaskStore store, string recordPath, string? notesPath, TicketMatcher? tickets = null)
    {
        tickets ??= RootRules.Load(store.Root).Tickets;
        if (!File.Exists(recordPath)) throw new FileNotFoundException($"Record file not found: {recordPath}");
        var data = PmJson.ReadFile(recordPath);
        var noteOf = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(notesPath))
        {
            var noteData = PmJson.ReadFile(notesPath);
            foreach (var n in PmJson.Items(noteData?["sessions"]).Where(n => PmJson.IsTrue(n["sessionId"])))
                noteOf[PmJson.Str(n["sessionId"])] = n;
        }

        var tasks = store.LoadAll();
        var lines = new List<SyncLine>();
        foreach (var s in PmJson.Items(data?["sessions"]))
        {
            var sid = PmJson.Str(s["sessionId"]);
            noteOf.TryGetValue(sid, out var note);
            var prompts = PmJson.Strings(s["lastPrompts"]);
            var ticket = tickets.Find(new[] { PmJson.Str(s["title"]), PmJson.Str(s["firstPrompt"]) }
                .Concat(prompts).Concat([PmJson.Str(note?["topic"]), PmJson.Str(note?["progress"])]));
            var tool = PmJson.Str(s["tool"]) is { Length: > 0 } t ? t : ToolIds.Claude;

            // Same sessionId = same task. A new session that names the ticket of a task without a session, pending or active
            // (started on the board, or opened without its session being found), takes that task over.
            var action = "updated";
            var task = tasks.FirstOrDefault(x => x.Session is { } xs && string.Equals(xs.SessionId, sid, StringComparison.OrdinalIgnoreCase));
            if (task is null && ticket.Length > 0)
            {
                task = tasks.FirstOrDefault(x => (PmStatus.Is(x, PmStatus.Pending) || PmStatus.Is(x, PmStatus.Active)) && !x.HasSession
                    && string.Equals(x.Ticket, ticket, StringComparison.OrdinalIgnoreCase));
                if (task is not null) { action = "attached"; task.Status = PmStatus.Active; }
            }
            if (task is null)
            {
                action = "created";
                task = PmTask.Create(NewSessionTaskId(store, sid), "session", PmStatus.Active);
                tasks.Add(task);
            }

            task.Cwd = PmJson.Str(s["cwd"]);
            task.Session = TaskSession.Create(sid, PmJson.Str(s["name"]), PmJson.Str(s["lastActivity"]), PmJson.Str(s["status"]), PmJson.Str(s["transcript"]), tool);
            task.LastPrompt = prompts.Count > 0 ? prompts[^1] : "";
            task.RecordedAt = PmJson.Str(data?["recordedAt"]);
            if (task.Ticket.Length == 0 && ticket.Length > 0) task.Ticket = ticket;
            var kept = false;
            if (note is not null)
            {
                task.Title = PmJson.Str(note["topic"]);
                // A field the user wrote by hand keeps its text; the summary stays in the notes file (the records page shows it).
                if (task.ProgressManual) kept = true;
                else task.Progress = PmJson.Str(note["progress"]);
                if (task.NextManual) kept = true;
                else task.Next = PmJson.Str(note["next"]);
            }
            else if (task.Title.Length == 0)
            {
                var first = PmJson.OneLine(PmJson.Str(s["firstPrompt"]));
                var title = PmJson.Str(s["title"]);
                task.Title = title.Length > 0 ? title : first.Length > 0 ? first.Substring(0, Math.Min(60, first.Length)) : PmJson.Str(s["name"]);
            }
            store.Save(task);
            lines.Add(new SyncLine(task.Id, action, PmJson.OneLine(task.Title), kept));
        }
        return lines;
    }

    /// <summary>S- plus the first 8 characters of the sessionId; longer when that file already belongs to another session.</summary>
    public static string NewSessionTaskId(TaskStore store, string sessionId)
    {
        foreach (var len in new[] { 8, 12, sessionId.Length })
        {
            var candidate = "S-" + sessionId.Substring(0, Math.Min(len, sessionId.Length));
            if (!File.Exists(store.PathOf(candidate))) return candidate;
        }
        throw new InvalidOperationException($"No free task id for session {sessionId}");
    }
}

/// <summary>Where the prompt and template files live (Prompts\ next to the exe).</summary>
public sealed record PromptFiles(string Directory)
{
    public string Summarize => Path.Combine(Directory, "summarize-prompt.md");
    public string Mail => Path.Combine(Directory, "mail-prompt.md");
    public string Brief => Path.Combine(Directory, "brief-template.md");
    public string BriefManual => Path.Combine(Directory, "brief-template-manual.md");
    public string Mission => Path.Combine(Directory, "mission-prompt.md");
    public string MissionInfo => Path.Combine(Directory, "mission-info.json");
    public string MissionReplies => Path.Combine(Directory, "mission-replies-prompt.md");
    public string SpecTemplate => Path.Combine(Directory, "TASK_SPEC_TEMPLATE.md");

    /// <summary>The template of the guide the setup wizard writes into a new data folder.</summary>
    public string FolderGuide => Path.Combine(Directory, "folder-guide.txt");

    /// <summary>The task spec template: Root\TASK_SPEC_TEMPLATE.md when the user keeps one there, else the copy shipped in Prompts.</summary>
    public string SpecTemplateFor(string root) =>
        Path.Combine(root, "TASK_SPEC_TEMPLATE.md") is var own && File.Exists(own) ? own : SpecTemplate;

    /// <summary>The brief template for a task: the manual one for a task added by hand (when it is there), else the mail one.</summary>
    public string BriefFor(PmTask task) => task.IsManual && File.Exists(BriefManual) ? BriefManual : Brief;
}

/// <summary>Save: snapshot, then summary, then sync. A failed summary still syncs (without notes).</summary>
public sealed class SavePipeline(IHeadlessRunner runner)
{
    public sealed record Result(string RecordPath, string? SummaryFailure, IReadOnlyList<SyncLine> Tasks, IReadOnlyList<SkippedTool> Skipped,
        IReadOnlyList<SkippedTool> Warnings)
    {
        /// <summary>How many tasks kept a hand-written progress or next step over the summary.</summary>
        public int KeptManual => Tasks.Count(t => t.KeptManual);
    }

    public const string StepSnapshot = "snapshot";
    public const string StepSummarize = "summarize";
    public const string StepSync = "sync";

    public async Task<Result> RunAsync(string root, IEnumerable<IAgentProvider> providers, PromptFiles prompts, string claudeExecutable,
        IProgress<string>? steps, CancellationToken cancellationToken, int summaryTimeoutSeconds = 240)
    {
        steps?.Report(StepSnapshot);
        var snapshot = Snapshot.Take(root, providers, DateTime.Now);
        cancellationToken.ThrowIfCancellationRequested();

        steps?.Report(StepSummarize);
        var notes = Path.ChangeExtension(snapshot.RecordPath, ".notes.json");
        var failure = await new Summarizer(runner)
            .RunAsync(snapshot.RecordPath, notes, root, prompts.Summarize, claudeExecutable, summaryTimeoutSeconds, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        // The session list must not be lost because the summary failed: sync without notes then.
        steps?.Report(StepSync);
        var lines = TaskSync.Apply(new TaskStore(root), snapshot.RecordPath, failure is null ? notes : null);
        return new Result(snapshot.RecordPath, failure, lines, snapshot.Skipped, snapshot.Warnings);
    }
}
