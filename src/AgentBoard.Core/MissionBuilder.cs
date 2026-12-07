using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentBoard.Core;

/// <summary>
/// The Mission folder of one mail task: one headless call reads the thread (and each message with attachments in RAW
/// form) and returns a site name and a task spec; this code checks both, takes the original text from the thread and
/// the attachments from the RAW messages, and only then creates Mission\&lt;site&gt;\PRO&lt;n&gt; with INFO.TXT and the files.
/// Later, "Got it" on a new reply adds the messages INFO.TXT does not hold yet the same way (<see cref="AddRepliesAsync"/>).
/// The model never writes files and never names a path.
/// </summary>
public sealed class MissionBuilder(IHeadlessTranscriptRunner runner)
{
    public const string Schema = "{\"type\":\"object\",\"properties\":{\"site\":{\"type\":\"string\"},\"spec\":{\"type\":\"string\"}},\"required\":[\"site\",\"spec\"]}";

    /// <summary>The answer of the replies call: the threads it read. Only the tool results are used.</summary>
    public const string RepliesSchema = "{\"type\":\"object\",\"properties\":{\"threads\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}}},\"required\":[\"threads\"]}";

    // Failure codes (the UI turns them into text); a headless failure is reported with its own one-line reason.
    public const string NoThread = "mission-no-thread";
    public const string NoSpec = "mission-no-spec";
    public const string AlreadyHas = "mission-exists";
    public const string NoInfo = "mission-no-info";

    /// <summary>The replies failed and what was already written could not all be taken back; "code reason".</summary>
    public const string Partial = "mission-replies-partial";

    /// <summary>
    /// The get_thread formats whose messages carry their text: none given or unspecified (both mean PLAIN_TEXT, the one the
    /// prompts ask for), PLAIN_TEXT and FULL_CONTENT. MINIMAL and METADATA_ONLY have no text.
    /// </summary>
    static readonly HashSet<string> ThreadFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "MESSAGE_FORMAT_UNSPECIFIED", "PLAIN_TEXT", "FULL_CONTENT",
    };

    const int MaxSpecChars = 100_000;

    /// <summary>
    /// A Mission folder was made or got the new replies (<see cref="Mission"/>), or not (<see cref="Failure"/>), with the
    /// attachment counts and, for the replies, how many messages were added.
    /// </summary>
    public sealed record Outcome(string? Mission, string? Site, string? Failure, int Saved = 0, int NotSaved = 0, int Added = 0);

    /// <summary>Pending mail tasks that need a Mission folder: not added by hand, with a thread, without a valid existing folder.</summary>
    public static List<PmTask> Due(string root, IEnumerable<PmTask> tasks) =>
        BoardRules.Pending(tasks).Where(t => !t.IsManual && t.Mail is { ThreadId.Length: > 0 } && MissionFolders.FolderOf(root, t) is null).ToList();

    public async Task<Outcome> BuildAsync(TaskStore store, PmTask task, PromptFiles prompts, string executable, DateTime now,
        CancellationToken cancellationToken, RootRules? rules = null, int timeoutSeconds = 600)
    {
        var root = store.Root;
        rules ??= RootRules.Load(root);
        var tools = rules.Tools ?? GmailTools.Default;
        if (MissionFolders.FolderOf(root, task) is not null) return new Outcome(null, null, AlreadyHas);
        var mail = task.Mail!;
        var existing = MissionFolders.ExistingSites(root);
        var input = new JsonObject(PmJson.NodeOptions)
        {
            ["threadId"] = mail.ThreadId, ["ticket"] = task.Ticket, ["subject"] = mail.Subject, ["from"] = mail.From, ["date"] = mail.Date,
            ["category"] = task.Category, ["brand"] = task.Brand, ["existingSites"] = PmJson.Array(existing),
            ["template"] = File.ReadAllText(prompts.SpecTemplateFor(root), System.Text.Encoding.UTF8),
        };
        var prompt = PromptTemplates.Render(prompts.Mission, rules).TrimEnd() + "\n\n" + PmJson.Serialize(input);

        HeadlessTranscript run;
        try
        {
            run = await runner.RunAsync(new HeadlessRequest(executable, HeadlessArgs.Mission(Schema, tools), Path.Combine(root, "records"), prompt, timeoutSeconds),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new Outcome(null, null, PmJson.ShortReason(ex)); }

        var messages = ThreadOf(run, tools, mail.ThreadId);
        if (messages is null || messages.Count == 0) return new Outcome(null, null, NoThread);
        var spec = PmJson.Str(run.Answer?["spec"]).Trim();
        if (spec.Length == 0) return new Outcome(null, null, NoSpec);
        if (spec.Length > MaxSpecChars) spec = spec[..MaxSpecChars];
        var site = MissionFolders.ResolveSite(PmJson.Str(run.Answer?["site"]), existing, task.Category, task.Brand, rules.Categories, rules.Tickets);

        var (files, notSaved) = Attachments(run, messages, tools);
        var layout = MissionInfoLayout.Load(prompts.MissionInfo);

        // Only now, with the content in hand, is a numbered folder made; on any failure it is removed again.
        var siteDir = Path.Combine(MissionFolders.MissionRoot(root), site);
        var siteIsNew = !Directory.Exists(siteDir);
        var number = MissionFolders.NextProNumber(siteDir);
        string dir;
        while (Directory.Exists(dir = Path.Combine(siteDir, "PRO" + number))) number++;
        Directory.CreateDirectory(dir);
        var saved = new List<SavedFile>();
        try
        {
            var duplicates = SaveFiles(dir, files, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { MissionFolders.InfoFileName },
                new HashSet<string>(StringComparer.Ordinal), saved, notSaved);
            var header = new Dictionary<string, string>
            {
                ["ticket"] = task.Ticket, ["subject"] = mail.Subject, ["from"] = mail.From, ["date"] = mail.Date, ["threadId"] = mail.ThreadId,
                ["site"] = site, ["createdAt"] = PmTime.Format(now),
            };
            MissionInfo.Write(Path.Combine(dir, MissionFolders.InfoFileName), MissionInfo.Build(layout, header, spec, messages, saved, duplicates, notSaved));

            var fresh = store.Load(task.Id) ?? task;
            if (MissionFolders.FolderOf(root, fresh) is not null) throw new InvalidOperationException(AlreadyHas);
            fresh.Site = site;
            fresh.Mission = MissionFolders.Relative(site, number);
            fresh.MissionMessages = messages.Select(m => m.Id).Where(id => id.Length > 0).ToList();
            store.Save(fresh);
            task.Site = fresh.Site;
            task.Mission = fresh.Mission;
            task.MissionMessages = fresh.MissionMessages;
        }
        catch (Exception ex)
        {
            try { Directory.Delete(dir, recursive: true); } catch (Exception) { }
            if (siteIsNew) try { Directory.Delete(siteDir); } catch (Exception) { }
            return new Outcome(null, null, ex.Message == AlreadyHas ? AlreadyHas : PmJson.ShortReason(ex));
        }
        return new Outcome(task.Mission, site, null, saved.Count, notSaved.Count);
    }

    /// <summary>
    /// "Got it" on a new reply of a task with a Mission folder: one headless call reads every thread of the task (its mail's
    /// and <see cref="PmTask.SameThreads"/>) and, in RAW form, each message with attachments that is not among the ids
    /// INFO.TXT is known to hold. The messages INFO.TXT does not hold yet (neither in <see cref="PmTask.MissionMessages"/>
    /// nor shown in it as <see cref="MissionInfo.Holds"/> looks for them, which covers a folder made before that record), from
    /// every sender, are appended to it as one section, their attachments saved next to it as a build saves them; then the
    /// task records them and loses its flag (nothing new: only the flag goes). Everything is read and checked before anything
    /// is written, and a failure leaves INFO.TXT, the folder and the task as they were (<see cref="Partial"/> when what was
    /// written could not all be taken back).
    /// </summary>
    public async Task<Outcome> AddRepliesAsync(TaskStore store, PmTask task, PromptFiles prompts, string executable, DateTime now,
        CancellationToken cancellationToken, RootRules? rules = null, int timeoutSeconds = 600)
    {
        var root = store.Root;
        rules ??= RootRules.Load(root);
        var tools = rules.Tools ?? GmailTools.Default;
        if (MissionFolders.FolderOf(root, task) is not { } dir || task.Mail is not { ThreadId.Length: > 0 } mail) return new Outcome(null, null, MissionMover.NoFolder);
        var infoPath = Path.Combine(dir, MissionFolders.InfoFileName);
        // Read before the call: a folder whose INFO.TXT cannot take the mail costs none.
        if (MissionInfo.ReadExisting(infoPath) is not { } info) return new Outcome(null, null, NoInfo);
        var threadIds = task.SameThreads.Prepend(mail.ThreadId).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var recorded = task.MissionMessages;
        var input = new JsonObject(PmJson.NodeOptions) { ["threadIds"] = PmJson.Array(threadIds), ["known"] = PmJson.Array(recorded ?? []) };
        var prompt = PromptTemplates.Render(prompts.MissionReplies, rules).TrimEnd() + "\n\n" + PmJson.Serialize(input);

        HeadlessTranscript run;
        try
        {
            run = await runner.RunAsync(new HeadlessRequest(executable, HeadlessArgs.Mission(RepliesSchema, tools), Path.Combine(root, "records"), prompt, timeoutSeconds),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new Outcome(null, null, PmJson.ShortReason(ex)); }

        // Every thread from its tool result, or nothing at all; a message without an id could not be recorded.
        var messages = new List<(ThreadMessage Message, bool Opens)>();
        foreach (var id in threadIds)
        {
            var thread = ThreadOf(run, tools, id);
            if (thread is not { Count: > 0 } || thread.Any(m => m.Id.Length == 0)) return new Outcome(null, null, NoThread);
            messages.AddRange(thread.Select((m, i) => (m, i == 0)));
        }
        // Held: the recorded ids, and any message INFO.TXT shows as written (all of them for a folder made before the record;
        // with one, those appended by a run that stopped before the task was saved).
        var layouts = MissionMover.LayoutFiles(prompts).Select(MissionInfoLayout.Load).ToList();
        var held = new List<string>(recorded ?? []);
        var known = new HashSet<string>(held, StringComparer.OrdinalIgnoreCase);
        held.AddRange(messages.Where(x => !known.Contains(x.Message.Id) && MissionInfo.Holds(info, x.Message, x.Opens, layouts)).Select(x => x.Message.Id));
        known.UnionWith(held);
        var added = messages.Where(x => known.Add(x.Message.Id)).ToList();

        var saved = new List<SavedFile>();
        var notSavedCount = 0;
        long appendedAt = -1;
        try
        {
            if (added.Count > 0)
            {
                var (files, notSaved) = Attachments(run, added.Select(x => x.Message).ToList(), tools);
                // Never a name that is there already, nor the same bytes as a file there (a signature picture in every reply).
                var taken = new HashSet<string>(Directory.EnumerateFileSystemEntries(dir).Select(p => Path.GetFileName(p)!), StringComparer.OrdinalIgnoreCase)
                    { MissionFolders.InfoFileName };
                var sizes = files.Select(f => (long)f.Content.Length).ToHashSet();
                var hashes = new HashSet<string>(StringComparer.Ordinal);
                foreach (var path in Directory.EnumerateFiles(dir).Where(p => sizes.Contains(new FileInfo(p).Length)))
                    try { hashes.Add(Hash(File.ReadAllBytes(path))); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                var duplicates = SaveFiles(dir, files, taken, hashes, saved, notSaved);
                var text = MissionInfo.BuildAdded(MissionInfoLayout.Load(prompts.MissionInfo), PmTime.Format(now), added, held.Count + 1, saved, duplicates, notSaved);
                MissionInfo.Append(infoPath, text, out appendedAt);
                notSavedCount = notSaved.Count;
            }
            var fresh = store.Load(task.Id) ?? throw new InvalidOperationException(LaunchReasons.UnknownTask);
            fresh.MissionMessages = [.. held, .. added.Select(x => x.Message.Id)];
            fresh.NewReplyAt = "";
            store.SaveKeepingDoneTime(fresh);
            task.MissionMessages = fresh.MissionMessages;
            task.NewReplyAt = "";
        }
        catch (Exception ex)
        {
            // Everything written goes again; what cannot (a file a scanner holds) is said, never hidden behind "nothing changed".
            var clean = appendedAt < 0 || MissionInfo.CutBack(infoPath, appendedAt);
            foreach (var f in saved)
                try { File.Delete(Path.Combine(dir, f.Name)); }
                catch (Exception) { clean = false; }
            var why = ex.Message == LaunchReasons.UnknownTask ? LaunchReasons.UnknownTask : PmJson.ShortReason(ex);
            return new Outcome(null, null, clean ? why : Partial + " " + why);
        }
        return new Outcome(task.Mission, task.Site, null, saved.Count, notSavedCount, added.Count);
    }

    /// <summary>
    /// A thread's messages from its tool result, never from the answer (that text is the mail itself, verbatim): the last read
    /// in one of <see cref="ThreadFormats"/> (a read in MINIMAL, METADATA_ONLY or any other format has no text); null when
    /// there is none.
    /// </summary>
    static List<ThreadMessage>? ThreadOf(HeadlessTranscript run, GmailTools tools, string threadId)
    {
        var call = run.Calls.LastOrDefault(c => c.Name == tools.Read && !c.IsError && c.Refused is null
            && string.Equals(PmJson.Str(c.Input?["threadId"]), threadId, StringComparison.OrdinalIgnoreCase)
            && ThreadFormats.Contains(PmJson.Str(c.Input?["messageFormat"])));
        return call is null ? null : MissionInfo.ReadThread(call.Result);
    }

    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>
    /// Saves attachments into a Mission folder, each under a safe name not in <paramref name="taken"/> and never over a file
    /// (one that cannot be written goes to <paramref name="notSaved"/>); the same bytes again (a signature picture in every
    /// reply; <paramref name="hashes"/> holds those kept already) are kept once. Returns how many were such repeats.
    /// </summary>
    static int SaveFiles(string dir, IEnumerable<MimeAttachment> files, ISet<string> taken, ISet<string> hashes, List<SavedFile> saved, List<NotSavedFile> notSaved)
    {
        var duplicates = 0;
        foreach (var f in files)
        {
            if (!hashes.Add(Hash(f.Content))) { duplicates++; continue; }
            var name = MissionFolders.SafeFileName(f.FileName, f.MediaType, taken);
            var path = Path.Combine(dir, name);
            var created = false;
            try
            {
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                {
                    created = true;
                    stream.Write(f.Content);
                }
                saved.Add(new SavedFile(name, f.Content.Length));
                MissionFolders.MarkFromInternet(path);   // best effort: an unmarked file is still saved
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file begun but not written in full does not stay behind under a name INFO.TXT lists as not saved.
                if (created) try { File.Delete(path); } catch (Exception) { }
                notSaved.Add(new NotSavedFile(name, "write-failed"));
            }
        }
        return duplicates;
    }

    /// <summary>
    /// The attachments of every message that lists some, from its RAW form (base64url of the whole message); a message
    /// whose RAW form did not arrive or does not parse has its listed names reported as not saved.
    /// </summary>
    static (List<MimeAttachment> Files, List<NotSavedFile> NotSaved) Attachments(HeadlessTranscript run, IReadOnlyList<ThreadMessage> messages, GmailTools tools)
    {
        var files = new List<MimeAttachment>();
        var notSaved = new List<NotSavedFile>();
        foreach (var m in messages.Where(m => m.AttachmentNames.Count > 0))
        {
            var raw = run.Calls.LastOrDefault(c => c.Name == tools.Message
                && string.Equals(PmJson.Str(c.Input?["messageId"]), m.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(PmJson.Str(c.Input?["messageFormat"]), "RAW", StringComparison.OrdinalIgnoreCase));
            string? reason = raw is null || raw.IsError ? "raw-missing" : raw.Refused;
            if (reason is null)
            {
                try
                {
                    var json = PmJson.Parse(raw!.Result) as JsonObject;
                    var data = PmJson.Str(json?["raw"]);
                    if (data.Length == 0) reason = "raw-unreadable";
                    else files.AddRange(Mime.Attachments(Mime.DecodeBase64Url(data)));
                }
                catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException) { reason = "raw-unreadable"; }
            }
            if (reason is not null) notSaved.AddRange(m.AttachmentNames.Select(n => new NotSavedFile(n, reason)));
        }
        return (files, notSaved);
    }
}
