using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>A brand of the rules file ("brands"): its code, a name and aliases the mail may use, and what it is.</summary>
public sealed record BrandDefinition(string Code, string Name, IReadOnlyList<string> Aliases, string Description);

/// <summary>
/// Which file of a data root holds the rules: categories.json, or repo-config.json in installations that predate the
/// rename. Every reader and writer of the rules goes through here; no file is ever renamed, merged or deleted.
/// </summary>
public static class RulesFile
{
    public const string FileName = "categories.json";
    public const string LegacyFileName = RepoConfig.FileName;
    public const string BackupSuffix = ".bak";

    /// <summary>categories.json when it exists, else repo-config.json when that exists, else categories.json (the name a new file gets).</summary>
    public static string PathIn(string root)
    {
        var current = Path.Combine(root, FileName);
        if (File.Exists(current)) return current;
        var legacy = Path.Combine(root, LegacyFileName);
        return File.Exists(legacy) ? legacy : current;
    }

    public static string NameIn(string root) => Path.GetFileName(PathIn(root));

    public static bool ExistsIn(string root) => File.Exists(Path.Combine(root, FileName)) || File.Exists(Path.Combine(root, LegacyFileName));

    /// <summary>Both files exist: categories.json is used, repo-config.json is ignored (and left as it is).</summary>
    public static bool LegacyIgnoredIn(string root) => File.Exists(Path.Combine(root, FileName)) && File.Exists(Path.Combine(root, LegacyFileName));

    /// <summary>The one rolling backup of a rules file: &lt;file&gt;.bak.</summary>
    public static string BackupOf(string path) => path + BackupSuffix;
}

/// <summary>
/// The user's rules file (<see cref="RulesFile"/>): brand aliases and, per category, the repo folders each brand maps to.
/// Optional additions: "description" per category (what kind of mail belongs there; it goes
/// to the classifier), "categoryOrder" (the order of the categories everywhere), "brands" (code, name, aliases, description)
/// and "brandHint" (the rule for brands that are not listed). OTHER is implicit and never a category of the file; the
/// top-level "_about" note is never one either. Lookups are case-insensitive, as PowerShell property access is.
/// </summary>
public sealed class RepoConfig(JsonObject? json)
{
    /// <summary>The rules file's name before the rename: still read, and the one the legacy walk-up looks for.</summary>
    public const string FileName = "repo-config.json";
    public const string Other = "OTHER";

    // Top-level keys that are never categories.
    static readonly string[] Reserved = ["brandAlias", "brands", "brandHint", "categoryOrder", PmJson.AboutKey];

    public JsonObject? Json { get; } = json;

    /// <summary>Why the rules file could not be read (the config is empty then), or null.</summary>
    public string? LoadError { get; private init; }

    /// <summary>The parsed rules file of the root, or an empty config when it is missing or does not parse (then <see cref="LoadError"/> says why).</summary>
    public static RepoConfig Load(string root)
    {
        var path = RulesFile.PathIn(root);
        if (!File.Exists(path)) return new RepoConfig(null);
        try { return PmJson.ReadFile(path) is JsonObject o ? new RepoConfig(o) : new RepoConfig(null) { LoadError = "not a JSON object" }; }
        catch (Exception ex) { return new RepoConfig(null) { LoadError = PmJson.ShortReason(ex) }; }
    }

    /// <summary>brandAlias first, otherwise the brand in capitals; '' stays ''.</summary>
    public string ResolveBrand(string? brand)
    {
        var b = (brand ?? "").Trim();
        if (b.Length == 0) return "";
        if (Json?["brandAlias"] is JsonObject aliases && aliases.TryGetPropertyValue(b, out var alias)) return PmJson.Str(alias);
        return b.ToUpper(CultureInfo.CurrentCulture);
    }

    /// <summary>
    /// The categories the file defines (top-level objects with "repos", "brandMapping" or "description"; never OTHER): those
    /// named in "categoryOrder" first, in that order, then the rest in file order.
    /// </summary>
    public List<string> Categories()
    {
        if (Json is null) return [];
        var all = Json.Where(p => p.Value is JsonObject o && (o.ContainsKey("repos") || o.ContainsKey("brandMapping") || o.ContainsKey("description")))
            .Select(p => p.Key)
            .Where(k => k.Trim().Length > 0 && PmJson.OneLine(k) == k && !string.Equals(k, Other, StringComparison.OrdinalIgnoreCase)
                && !Reserved.Contains(k, StringComparer.OrdinalIgnoreCase))
            .ToList();
        var ordered = PmJson.Strings(Json["categoryOrder"])
            .Select(name => all.FirstOrDefault(c => string.Equals(c, name.Trim(), StringComparison.OrdinalIgnoreCase)))
            .OfType<string>().Distinct().ToList();
        return ordered.Concat(all.Where(c => !ordered.Contains(c))).ToList();
    }

    /// <summary>What kind of mail belongs to a category (one line), or ''.</summary>
    public string Description(string? category) =>
        Json is not null && !string.IsNullOrEmpty(category) && Json[category] is JsonObject cat ? PmJson.OneLine(PmJson.Str(cat["description"])).Trim() : "";

    /// <summary>The brands of "brands", in file order: entries with a code (codes are unique, ignoring case).</summary>
    public List<BrandDefinition> BrandDefinitions()
    {
        var list = new List<BrandDefinition>();
        foreach (var b in PmJson.Items(Json?["brands"]))
        {
            var code = PmJson.OneLine(PmJson.Str(b["code"])).Trim();
            if (code.Length == 0 || list.Any(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase))) continue;
            list.Add(new BrandDefinition(code, PmJson.OneLine(PmJson.Str(b["name"])).Trim(),
                PmJson.Strings(b["aliases"]).Select(a => PmJson.OneLine(a).Trim()).Where(a => a.Length > 0).ToList(),
                PmJson.OneLine(PmJson.Str(b["description"])).Trim()));
        }
        return list;
    }

    /// <summary>The rule the classifier gets for brands that are not listed and for mail without a brand; '' for the default.</summary>
    public string BrandHint => PmJson.OneLine(PmJson.Str(Json?["brandHint"])).Trim();

    /// <summary>The brands a category maps to folders by name (its brandMapping keys except "*"), in file order.</summary>
    public List<string> Brands(string? category)
    {
        if (Json is null || string.IsNullOrEmpty(category) || Json[category] is not JsonObject cat || cat["brandMapping"] is not JsonObject map) return [];
        return map.Select(p => p.Key).Where(k => k != "*").ToList();
    }

    /// <summary>
    /// category -&gt; brandMapping (the brand's own entry, else "*") -&gt; repo keys -&gt; paths;
    /// only existing folders, in the configured order (the first one is the preferred folder).
    /// </summary>
    public List<string> CwdCandidates(string? category, string? brand, Func<string, bool>? folderExists = null)
    {
        folderExists ??= Directory.Exists;
        var result = new List<string>();
        if (Json is null || string.IsNullOrEmpty(category) || Json[category] is not JsonObject cat) return result;
        if (!PmJson.IsTrue(cat["brandMapping"]) || cat["brandMapping"] is not JsonObject map) return result;
        JsonNode? keys = null;
        if (!string.IsNullOrEmpty(brand) && map.TryGetPropertyValue(brand, out var own)) keys = own;
        else if (map.TryGetPropertyValue("*", out var any)) keys = any;
        foreach (var key in PmJson.Strings(keys))
        {
            var path = PmJson.Str((cat["repos"] as JsonObject)?[key]);
            if (path.Length > 0 && folderExists(path)) result.Add(path);
        }
        return result;
    }
}

/// <summary>One MAIL line of a mail fetch: task id, created|attached|known|replied (a known thread with a new reply), title or subject.</summary>
public sealed record MailLine(string TaskId, string Action, string Text);

/// <summary>
/// Mail fetch: turns the mails of the last days that match the configured query (settings.json "mail") into pending
/// tasks. Headless Claude calls (sonnet, Gmail search/read tools only, nothing persisted): "search" lists the threads;
/// "classify" reads only the new ones and may name, per thread, the open task or other new thread it is the same case as;
/// "replies" reads the message list (metadata only) of every thread whose task is not deleted, a few threads per call.
/// Which threads are known, which attach to an existing task by ticket, whether a same-case answer holds, which folders
/// fit, and whether a thread has a new reply from someone else (<see cref="Observe"/>) is decided here. Without a query
/// nothing is called at all.
/// </summary>
public sealed class MailFetcher(IHeadlessRunner runner, IHeadlessTranscriptRunner? missionRunner = null)
{
    public const string SearchSchema = "{\"type\":\"object\",\"properties\":{\"threads\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"threadId\":{\"type\":\"string\"},\"date\":{\"type\":\"string\"},\"from\":{\"type\":\"string\"},\"subject\":{\"type\":\"string\"}},\"required\":[\"threadId\",\"date\",\"from\",\"subject\"]}}},\"required\":[\"threads\"]}";
    /// <summary>The categories a classify answer may give: those of the rules file, then OTHER.</summary>
    public static List<string> CategoriesOf(RepoConfig config) => [.. config.Categories(), RepoConfig.Other];

    /// <summary>The classify answer schema; its category enum lists <see cref="CategoriesOf"/>, and "sameAs" is optional.</summary>
    public static string ClassifySchema(RepoConfig config) =>
        "{\"type\":\"object\",\"properties\":{\"threads\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"threadId\":{\"type\":\"string\"},\"category\":{\"type\":\"string\",\"enum\":"
        + PmJson.Array(CategoriesOf(config)).ToJsonString()
        + "},\"brand\":{\"type\":\"string\"},\"summary\":{\"type\":\"string\"},\"sameAs\":{\"type\":\"string\"}},\"required\":[\"threadId\",\"category\",\"brand\",\"summary\"]}}},\"required\":[\"threads\"]}";

    /// <summary>The replies answer schema: per thread, every message with its id, its sender, whether the user sent it and its date ('' when none).</summary>
    public const string RepliesSchema = "{\"type\":\"object\",\"properties\":{\"threads\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"threadId\":{\"type\":\"string\"},\"messages\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\"},\"from\":{\"type\":\"string\"},\"sent\":{\"type\":\"boolean\"},\"date\":{\"type\":\"string\"}},\"required\":[\"id\",\"from\",\"sent\",\"date\"]}}},\"required\":[\"threadId\",\"messages\"]}}},\"required\":[\"threads\"]}";

    public const string StepSearch = "search";
    public const string StepClassify = "classify";
    public const string StepReplies = "replies";

    /// <summary>At most this many threads are read by one replies call.</summary>
    public const int RepliesChunk = 10;

    public static string SearchAllowedTools(GmailTools tools) => tools.Search;
    public static string ClassifyAllowedTools(GmailTools tools) => tools.Read + "," + tools.Search;
    public static string RepliesAllowedTools(GmailTools tools) => tools.Read;

    /// <summary>The search step: the configured query plus the date part; "sent from" names the configured sender when there is one.</summary>
    public static string SearchPrompt(MailSettings mail, GmailTools tools) =>
        $$"""
        Use the tool {{tools.Search}} to list every Gmail thread matching the query: {{mail.Query}} newer_than:{{mail.Days}}d
        Use view THREAD_VIEW_MINIMAL and pageSize 50, and keep requesting the next page with pageToken until there is no next page.
        Do not read full threads and do not use any other tool. Do not skip, merge or interpret any thread.
        For every thread return:
        - threadId: the thread id exactly as the tool returned it
        - date: the date field of the earliest message listed for the thread, written as yyyy-MM-dd; never leave it empty
        - from: the email address (address only, no display name) of the earliest listed message{{(mail.Sender.Length > 0 ? " sent from a " + mail.Sender + " address" : "")}}
        - subject: the subject of the earliest listed message, exactly as written (keep Chinese as-is)
        Return an empty list when nothing matches. Output JSON only: {"threads":[{"threadId":"...","date":"...","from":"...","subject":"..."}]}
        """.ReplaceLineEndings("\n");

    /// <summary>
    /// The replies step for some threads: each read with metadata only (no bodies), every message listed with its sender,
    /// whether it carries the SENT label (the user's own mail) and its date.
    /// </summary>
    public static string RepliesPrompt(IEnumerable<string> threadIds, GmailTools tools) =>
        $$"""
        Use the tool {{tools.Read}} to read each Gmail thread listed below, one call per thread, with messageFormat METADATA_ONLY.
        Do not read message bodies and do not use any other tool. Do not skip any listed thread.
        For every listed thread return:
        - threadId: the thread id exactly as listed
        - messages: every message of the thread, none skipped or merged, each with id (the message id exactly as the tool returned it), from (the sender's email address only, no display name), sent (true when the message's labelIds contain SENT, otherwise false) and date (the message's date exactly as the tool returned it, such as 2026-01-02T03:04:05Z; empty when the tool gave none)
        Output JSON only: {"threads":[{"threadId":"...","messages":[{"id":"...","from":"...","sent":false,"date":"..."}]}]}
        Threads:
        {{string.Join("\n", threadIds)}}
        """.ReplaceLineEndings("\n");

    public sealed record Thread(string ThreadId, string Date, string From, string Subject);

    /// <summary>
    /// A message of a thread as the replies step read it: its id, the sender's address, whether the user sent it (the SENT
    /// label), and its date (null when the answer gave none that parses).
    /// </summary>
    public sealed record MessageMeta(string Id, string From, bool Sent, DateTimeOffset? Date = null);

    /// <summary>A message date of the replies answer (invariant culture; no offset given means UTC), or null when it is missing or does not parse.</summary>
    public static DateTimeOffset? MessageDate(string? text) =>
        DateTimeOffset.TryParse((text ?? "").Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    /// <summary>A Gmail message id as a number (16 hex digits whose high bits are the time, so a later message has a larger id), or null.</summary>
    public static ulong? MessageIdValue(string? id) =>
        ulong.TryParse(id, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) ? value : null;

    public const string StepMission = "mission";

    /// <summary>A task that got no Mission folder this time (it is retried by the next fetch), and why.</summary>
    public sealed record MissionFailure(string TaskId, string Reason);

    public sealed record Result(
        bool SearchFailed, string? FailReason, int Found, string? ClassifyFailure, IReadOnlyList<MailLine> Lines, int Created,
        int MissionsCreated = 0, IReadOnlyList<MissionFailure>? MissionFailures = null, string? NotRun = null, bool TicketTimeout = false,
        string? RepliesFailure = null);

    // Why a fetch did not run at all (Result.NotRun).
    public const string NotSetUp = "mail-not-set-up";
    public const string BadServer = "mail-bad-server";

    /// <summary>A step; for the Mission step also which task (n of total, its title).</summary>
    public sealed record Progress(string Step, int? Found, int? Index = null, int? Total = null, string? Label = null);

    /// <summary>One fetch with the rules of the root (read now unless given): nothing is called when no query is set or the server name is refused.</summary>
    public async Task<Result> RunAsync(string root, PromptFiles prompts, string executable, IProgress<Progress>? progress,
        CancellationToken cancellationToken, RootRules? rules = null, int timeoutSeconds = 300)
    {
        rules ??= RootRules.Load(root);
        if (!rules.Mail.IsConfigured) return new Result(false, null, 0, null, [], 0, NotRun: NotSetUp);
        if (rules.Tools is not { } tools) return new Result(false, null, 0, null, [], 0, NotRun: BadServer);
        var tickets = rules.Tickets;
        var workDir = Path.Combine(root, "records");
        progress?.Report(new Progress(StepSearch, null));
        List<Thread> threads;
        try
        {
            var answer = await Ask(new HeadlessRequest(executable, HeadlessArgs.Mail(SearchAllowedTools(tools), SearchSchema, tools), workDir,
                SearchPrompt(rules.Mail, tools), timeoutSeconds),
                cancellationToken).ConfigureAwait(false);
            threads = ReadThreads(answer);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new Result(true, PmJson.ShortReason(ex), 0, null, [], 0); }
        progress?.Report(new Progress("found", threads.Count));

        var store = new TaskStore(root);
        var tasks = store.LoadAll();
        // The tasks the classifier may name as the same case as a new thread: the open ones from before this run.
        var open = tasks.Where(t => PmStatus.Is(t, PmStatus.Pending) || PmStatus.Is(t, PmStatus.Active)).ToList();
        var results = new List<(Thread Thread, string Action, PmTask Task)>();
        var created = new List<PmTask>();
        // The tasks from before this run that this fetch changes: each is written once, after the replies step.
        var touched = new HashSet<PmTask>();
        foreach (var thread in threads)
        {
            var (action, task) = Decide(thread, tasks, tickets);
            if (action == "attached")
            {
                // Only the mail is filled in, or the thread is listed with the task's other threads (a later fetch knows
                // it); status, title and session stay as they are.
                if (task!.Mail is null) task.Mail = NewMailInfo(thread);
                else task.SameThreads = [.. task.SameThreads, thread.ThreadId];
                if (!created.Contains(task)) touched.Add(task);
            }
            else if (action == "new")
            {
                action = "created";
                var ticket = tickets.Find(thread.Subject);
                task = PmTask.Create(ticket.Length > 0 ? ticket : "M-" + thread.ThreadId, "mail", PmStatus.Pending);
                task.Ticket = ticket;
                task.Title = MailTitle(thread.Subject, tickets);
                task.Category = RepoConfig.Other;
                task.Mail = NewMailInfo(thread);
                task.CwdCandidates = [];
                // Listed at once, so that a later thread with the same ticket attaches to this task instead of making another.
                tasks.Add(task);
                created.Add(task);
            }
            results.Add((thread, action, task!));
        }

        string? classifyFailure = null;
        if (created.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new Progress(StepClassify, null));
            var classified = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var items = new JsonArray(PmJson.NodeOptions);
                foreach (var t in created)
                    items.Add(new JsonObject(PmJson.NodeOptions) { ["threadId"] = t.Mail!.ThreadId, ["subject"] = t.Mail.Subject, ["from"] = t.Mail.From, ["date"] = t.Mail.Date });
                var openItems = new JsonArray(PmJson.NodeOptions);
                foreach (var t in open)
                    openItems.Add(new JsonObject(PmJson.NodeOptions) { ["id"] = t.Id, ["ticket"] = t.Ticket, ["title"] = t.Title, ["subject"] = t.Mail?.Subject ?? "" });
                var prompt = PromptTemplates.Render(prompts.Mail, rules).TrimEnd() + "\n\n" + PmJson.Serialize(items) + "\n\n" + PmJson.Serialize(openItems);
                var answer = await Ask(new HeadlessRequest(executable, HeadlessArgs.Mail(ClassifyAllowedTools(tools), ClassifySchema(rules.Config), tools), workDir,
                    prompt, timeoutSeconds),
                    cancellationToken).ConfigureAwait(false);
                foreach (var c in PmJson.Items(answer["threads"])) classified[PmJson.Str(c["threadId"]).Trim()] = c;
                if (!created.Any(t => classified.ContainsKey(t.Mail!.ThreadId))) throw new HeadlessException("the answer matched none of the threads");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // A mail must never be lost because classification failed: the tasks are still created, as OTHER.
                classified.Clear();
                classifyFailure = PmJson.ShortReason(ex);
            }

            // A thread of the same case as another task gets no task of its own: that task remembers the thread (and any
            // attached to it by ticket in this run; a later fetch counts them as known), takes its ticket when it has none,
            // and the threads are reported as attached to it.
            foreach (var (duplicate, target) in SameCases(created, open, classified))
            {
                created.Remove(duplicate);
                target.SameThreads = [.. target.SameThreads, duplicate.Mail!.ThreadId, .. duplicate.SameThreads];
                if (target.Ticket.Length == 0 && duplicate.Ticket.Length > 0) target.Ticket = duplicate.Ticket;
                for (var i = 0; i < results.Count; i++)
                    if (results[i].Task == duplicate) results[i] = (results[i].Thread, "attached", target);
                if (open.Contains(target)) touched.Add(target);
            }

            var config = rules.Config;
            foreach (var task in created)
                if (classified.TryGetValue(task.Mail!.ThreadId, out var c)) ApplyClassification(task, c, config);
        }

        // Replies: the message list of every thread whose task can be flagged (not of a deleted task's), new tasks included,
        // so that each thread has its baseline now. A chunk that fails changes nothing for its threads this time.
        var read = new Dictionary<string, List<MessageMeta>>(StringComparer.OrdinalIgnoreCase);
        string? repliesFailure = null;
        var wanted = results.Where(r => CanFlag(r.Task)).Select(r => r.Thread.ThreadId).ToList();
        if (wanted.Count > 0) progress?.Report(new Progress(StepReplies, null));
        foreach (var chunk in wanted.Chunk(RepliesChunk))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var answer = await Ask(new HeadlessRequest(executable, HeadlessArgs.Mail(RepliesAllowedTools(tools), RepliesSchema, tools), workDir,
                    RepliesPrompt(chunk, tools), timeoutSeconds),
                    cancellationToken).ConfigureAwait(false);
                var messages = ReadReplies(answer);
                if (chunk.FirstOrDefault(id => !messages.ContainsKey(id)) is { } missing) throw new HeadlessException("the answer missed thread " + missing);
                foreach (var id in chunk) read[id] = messages[id];
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) { repliesFailure ??= PmJson.ShortReason(ex); }
        }
        // A thread that joins a task from before this run (by ticket or as the same case) is new to it; any other thread
        // without a baseline is remembered, with a reply only when someone else wrote in it after the task was created. A
        // task made in this run is never flagged.
        for (var i = 0; i < results.Count; i++)
        {
            var (thread, action, task) = results[i];
            if (!read.TryGetValue(thread.ThreadId, out var messages)) continue;
            var isNew = created.Contains(task);
            var (changed, replied) = Observe(task, thread.ThreadId, messages, rules.Mail, newToTask: action == "attached" && !isNew);
            replied = replied && !isNew && FlagNewReply(task);
            if ((changed || replied) && !isNew) touched.Add(task);
            if (replied && action == "known") results[i] = (thread, "replied", task);
        }

        foreach (var task in created) store.Save(task);
        foreach (var task in touched) store.SaveKeepingDoneTime(task);

        var lines = results.Select(r => new MailLine(r.Task.Id, r.Action, Regex.Replace(r.Action == "created" ? r.Task.Title : r.Thread.Subject, @"\s+", " "))).ToList();

        // Mission folders: every pending mail task without one (the new ones and any left from earlier fetches), one
        // call each, so that one failure costs only that task's folder (it is tried again next time).
        var missions = 0;
        var failures = new List<MissionFailure>();
        if (missionRunner is not null)
        {
            var builder = new MissionBuilder(missionRunner);
            var due = MissionBuilder.Due(root, store.LoadAll());
            for (var i = 0; i < due.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var task = due[i];
                progress?.Report(new Progress(StepMission, null, i + 1, due.Count, BoardRules.OneLine(BoardRules.TitleOf(task) ?? task.Id)));
                var outcome = await builder.BuildAsync(store, task, prompts, executable, DateTime.Now, cancellationToken, rules).ConfigureAwait(false);
                if (outcome.Mission is not null) missions++;
                else if (outcome.Failure is not null and not MissionBuilder.AlreadyHas) failures.Add(new MissionFailure(task.Id, outcome.Failure));
            }
        }
        return new Result(false, null, threads.Count, classifyFailure, lines, created.Count, missions, failures, TicketTimeout: tickets.TimedOut,
            RepliesFailure: repliesFailure);
    }

    async Task<JsonObject> Ask(HeadlessRequest request, CancellationToken cancellationToken)
    {
        var answer = await runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
        if (answer is not JsonObject o || !o.ContainsKey("threads")) throw new HeadlessException("unparseable answer");
        return o;
    }

    /// <summary>The search answer as threads: valid unique ids, trimmed fields, sorted (stably) by date.</summary>
    public static List<Thread> ReadThreads(JsonObject answer)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var threads = new List<Thread>();
        foreach (var t in PmJson.Items(answer["threads"]))
        {
            var tid = PmJson.Str(t["threadId"]).Trim();
            if (!Regex.IsMatch(tid, "^[A-Za-z0-9]+$") || !seen.Add(tid)) continue;
            threads.Add(new Thread(tid, PmJson.Str(t["date"]).Trim(), PmJson.Str(t["from"]).Trim(), PmJson.OneLine(PmJson.Str(t["subject"]))));
        }
        return threads.OrderBy(t => t.Date, StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true)).ToList();
    }

    /// <summary>
    /// known: a task already holds this thread (as its mail or among its same-case threads). attached: a task already has the
    /// subject's ticket (as ticket or id). Else new.
    /// </summary>
    public static (string Action, PmTask? Task) Decide(Thread thread, IEnumerable<PmTask> tasks, TicketMatcher tickets)
    {
        var list = tasks as IReadOnlyList<PmTask> ?? tasks.ToList();
        var known = list.FirstOrDefault(t => (t.Mail is { } m && string.Equals(m.ThreadId, thread.ThreadId, StringComparison.OrdinalIgnoreCase))
            || t.SameThreads.Contains(thread.ThreadId, StringComparer.OrdinalIgnoreCase));
        if (known is not null) return ("known", known);
        var ticket = tickets.Find(thread.Subject);
        if (ticket.Length > 0)
        {
            var attached = list.FirstOrDefault(t => string.Equals(t.Ticket, ticket, StringComparison.Ordinal) || string.Equals(t.Id, ticket, StringComparison.Ordinal));
            if (attached is not null) return ("attached", attached);
        }
        return ("new", null);
    }

    /// <summary>
    /// The replies answer by thread id: each thread's messages with a Gmail hex id, trimmed ("sent" only when true; "date"
    /// as <see cref="MessageDate"/> reads it); a thread listed twice keeps its first entry.
    /// </summary>
    public static Dictionary<string, List<MessageMeta>> ReadReplies(JsonObject answer)
    {
        var threads = new Dictionary<string, List<MessageMeta>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in PmJson.Items(answer["threads"]).OfType<JsonObject>())
        {
            var tid = PmJson.Str(t["threadId"]).Trim();
            if (tid.Length == 0 || threads.ContainsKey(tid)) continue;
            threads[tid] = PmJson.Items(t["messages"]).OfType<JsonObject>()
                .Select(m => new MessageMeta(PmJson.Str(m["id"]).Trim(), PmJson.Str(m["from"]).Trim(),
                    string.Equals(PmJson.Str(m["sent"]), "true", StringComparison.OrdinalIgnoreCase), MessageDate(PmJson.Str(m["date"]))))
                .Where(m => MessageIdValue(m.Id) is not null).ToList();
        }
        return threads;
    }

    /// <summary>
    /// Compares the messages the replies step read of a thread with what the task last saw of it (<see cref="PmTask.SeenOf"/>),
    /// remembers the new state (the number of messages read; the newest id seen so far) and says whether the task changed and
    /// whether there is a reply. A message is a reply when the user did not send it and its sender is not one of the user's
    /// own. A thread that joins the task now (<paramref name="newToTask"/>) has a reply when any of its messages is one. A
    /// thread the task had but has not seen yet has a reply when a message dated after the task was created
    /// (<see cref="CreatedBefore"/>) is one; a message without a date, or a task without a readable createdAt, never counts
    /// there. A seen thread has a reply when a message newer than the newest one seen is a reply. Every thread with messages
    /// is remembered; a thread without messages is left alone.
    /// </summary>
    public static (bool Changed, bool Replied) Observe(PmTask task, string threadId, IReadOnlyList<MessageMeta> messages, MailSettings mail, bool newToTask)
    {
        if (messages.Count == 0) return (false, false);
        bool IsReply(MessageMeta m) => !m.Sent && !mail.IsOwnSender(m.From);
        var seen = task.SeenOf(threadId);
        var replied = seen is null
            ? newToTask ? messages.Any(IsReply) : messages.Any(m => CreatedBefore(task, m.Date) && IsReply(m))
            : MessageIdValue(seen.NewestId) is ulong last && messages.Any(m => MessageIdValue(m.Id) > last && IsReply(m));
        var newest = messages.Select(m => m.Id).Prepend(seen?.NewestId ?? "").MaxBy(MessageIdValue) ?? "";
        var now = new ThreadSeen(messages.Count, newest);
        if (now == seen) return (false, replied);
        task.SetSeen(threadId, now);
        return (true, replied);
    }

    /// <summary>
    /// Whether the task was created before a message date: createdAt (<see cref="PmTime.Pattern"/>, local time) names a minute,
    /// so the date must fall in a later minute. False when there is no date or createdAt does not parse.
    /// </summary>
    public static bool CreatedBefore(PmTask task, DateTimeOffset? date)
    {
        if (date is not { } d || !DateTime.TryParseExact(task.CreatedAt, PmTime.Pattern, CultureInfo.InvariantCulture, DateTimeStyles.None, out var created)) return false;
        // The local minute as UTC ticks, with the offset local time had then (never throws, not even for a skipped hour).
        var createdUtcTicks = created.Ticks - TimeZoneInfo.Local.GetUtcOffset(created).Ticks;
        return d.UtcTicks >= createdUtcTicks + TimeSpan.TicksPerMinute;
    }

    /// <summary>A task a new reply can be flagged on: to start, active or done (never a deleted one).</summary>
    public static bool CanFlag(PmTask task) =>
        PmStatus.Is(task, PmStatus.Pending) || PmStatus.Is(task, PmStatus.Active) || PmStatus.Is(task, PmStatus.Done);

    /// <summary>Flags a new reply ("newReplyAt", now; the task no longer waits, and its status stays). True when the task <see cref="CanFlag"/>.</summary>
    public static bool FlagNewReply(PmTask task)
    {
        if (!CanFlag(task)) return false;
        task.NewReplyAt = PmTime.Now();
        task.WaitingSince = "";
        return true;
    }

    public static MailInfo NewMailInfo(Thread thread) => MailInfo.Create(thread.ThreadId, thread.Subject, thread.From, thread.Date);

    /// <summary>The subject without RE:/FW: prefixes and without a leading ticket and its separator ("AB00000001-Batch job" -&gt; "Batch job").</summary>
    public static string MailTitle(string subject, TicketMatcher tickets)
    {
        var s = Regex.Replace(subject, @"^\s*(?:(?:RE|FW|FWD|\u56DE\u8986|\u8F49\u5BC4)\s*[:\uFF1A]\s*)+", "", RegexOptions.IgnoreCase).Trim();
        var t = tickets.StripLeading(s).Trim();
        return t.Length > 0 ? t : s;
    }

    /// <summary>Category (one of the rules file, else OTHER), brand, summary and folders from one classify answer.</summary>
    public static void ApplyClassification(PmTask task, JsonNode answer, RepoConfig config, Func<string, bool>? folderExists = null)
    {
        var category = config.Categories().FirstOrDefault(c => string.Equals(c, PmJson.Str(answer["category"]).Trim(), StringComparison.OrdinalIgnoreCase));
        task.Category = category ?? RepoConfig.Other;
        task.Brand = config.ResolveBrand(PmJson.Str(answer["brand"]));
        task.Mail!.Summary = PmJson.Str(answer["summary"]).Trim();
        var candidates = config.CwdCandidates(task.Category, task.Brand, folderExists);
        task.CwdCandidates = candidates;
        // The first candidate is the preferred folder (the rules file lists them in order of preference).
        task.Cwd = candidates.Count >= 1 ? candidates[0] : "";
    }

    /// <summary>
    /// The new tasks that the classify answers' "sameAs" make the same case as another task, each with the task it goes
    /// into. An answer counts only when it names a listed open task (by id) or another new thread (by thread id) and the
    /// two do not carry different tickets. The links are merged in the order of the new tasks, and a merge that would join
    /// two different tickets is skipped. A group is kept as its open task, else its new task with a ticket, else its
    /// earliest new task. (Each new task has one answer, so a group never reaches a second open task.)
    /// </summary>
    public static List<(PmTask Duplicate, PmTask Target)> SameCases(List<PmTask> created, IReadOnlyList<PmTask> open,
        IReadOnlyDictionary<string, JsonNode> answers)
    {
        var head = created.Concat(open).ToDictionary(t => t, t => t);
        var ticket = head.Keys.ToDictionary(t => t, t => t.Ticket);
        PmTask Head(PmTask t)
        {
            while (head[t] != t) t = head[t];
            return t;
        }
        foreach (var task in created)
        {
            if (!answers.TryGetValue(task.Mail!.ThreadId, out var answer)) continue;
            var id = PmJson.Str(answer["sameAs"]).Trim();
            if (id.Length == 0) continue;
            var other = created.FirstOrDefault(t => string.Equals(t.Mail!.ThreadId, id, StringComparison.OrdinalIgnoreCase))
                ?? open.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
            if (other is null) continue;
            var (a, b) = (Head(task), Head(other));
            if (a == b) continue;
            if (ticket[a].Length > 0 && ticket[b].Length > 0 && !string.Equals(ticket[a], ticket[b], StringComparison.Ordinal)) continue;
            var keep = new[] { a, b }.OrderBy(t => open.Contains(t) ? 0 : 1).ThenBy(t => ticket[t].Length > 0 ? 0 : 1).ThenBy(t => created.IndexOf(t)).First();
            ticket[keep] = ticket[a].Length > 0 ? ticket[a] : ticket[b];
            head[keep == a ? b : a] = keep;
        }
        return created.Where(t => Head(t) != t).Select(t => (t, Head(t))).ToList();
    }
}
