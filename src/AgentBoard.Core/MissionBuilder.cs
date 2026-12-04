using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentBoard.Core;

/// <summary>
/// The Mission folder of one mail task: one headless call reads the thread (and each message with attachments in RAW
/// form) and returns a site name and a task spec; this code checks both, takes the original text from the thread and
/// the attachments from the RAW messages, and only then creates Mission\&lt;site&gt;\PRO&lt;n&gt; with INFO.TXT and the files.
/// The model never writes files and never names a path.
/// </summary>
public sealed class MissionBuilder(IHeadlessTranscriptRunner runner)
{
    public const string Schema = "{\"type\":\"object\",\"properties\":{\"site\":{\"type\":\"string\"},\"spec\":{\"type\":\"string\"}},\"required\":[\"site\",\"spec\"]}";

    // Failure codes (the UI turns them into text); a headless failure is reported with its own one-line reason.
    public const string NoThread = "mission-no-thread";
    public const string NoSpec = "mission-no-spec";
    public const string AlreadyHas = "mission-exists";

    const int MaxSpecChars = 100_000;

    /// <summary>A Mission folder was made (<see cref="Mission"/>), or not (<see cref="Failure"/>), with the attachment counts.</summary>
    public sealed record Outcome(string? Mission, string? Site, string? Failure, int Saved = 0, int NotSaved = 0);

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

        // The thread is taken from the tool result, never from the answer: that text is the mail itself, verbatim.
        var threadCall = run.Calls.LastOrDefault(c => c.Name == tools.Read && !c.IsError && c.Refused is null
            && string.Equals(PmJson.Str(c.Input?["threadId"]), mail.ThreadId, StringComparison.OrdinalIgnoreCase));
        var messages = threadCall is null ? null : MissionInfo.ReadThread(threadCall.Result);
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
        var duplicates = 0;
        try
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { MissionFolders.InfoFileName };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in files)
            {
                // The same bytes again (a signature picture in every reply) are kept once.
                if (!seen.Add(Convert.ToHexString(SHA256.HashData(f.Content)))) { duplicates++; continue; }
                var name = MissionFolders.SafeFileName(f.FileName, f.MediaType, taken);
                try
                {
                    var path = Path.Combine(dir, name);
                    using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) stream.Write(f.Content);
                    saved.Add(new SavedFile(name, f.Content.Length));
                    MissionFolders.MarkFromInternet(path);   // best effort: an unmarked file is still saved
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { notSaved.Add(new NotSavedFile(name, "write-failed")); }
            }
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
            store.Save(fresh);
            task.Site = fresh.Site;
            task.Mission = fresh.Mission;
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
