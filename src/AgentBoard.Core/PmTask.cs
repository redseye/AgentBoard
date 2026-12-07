using System.Globalization;
using System.Text.Json.Nodes;
using AgentBoard.Core.Providers;

namespace AgentBoard.Core;

/// <summary>Timestamps as the task files and records store them.</summary>
public static class PmTime
{
    public const string Pattern = "yyyy-MM-dd HH:mm";

    public static string Format(DateTime time) => time.ToString(Pattern, CultureInfo.InvariantCulture);

    public static string Now() => Format(DateTime.Now);
}

/// <summary>Task status values.</summary>
public static class PmStatus
{
    public const string Pending = "pending";
    public const string Active = "active";
    public const string Done = "done";

    /// <summary>Deleted on the board: the file stays (a mail fetch still knows its threads) and the deleted page can restore it.</summary>
    public const string Deleted = "deleted";

    public static bool Is(PmTask task, string status) => string.Equals(task.Status, status, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The two task fields the day-end summary writes and the user may also write by hand.</summary>
public enum NoteField { Progress, Next }

/// <summary>
/// One task file (Root\tasks\&lt;id&gt;.json). It wraps the parsed JSON object, so fields this code does not know about
/// (cwdCandidates, anything added to the format later) and the property order survive a load/save round trip.
/// Getters read like PowerShell's [string]$task.field: a missing or null field is ''.
/// </summary>
public sealed class PmTask(JsonObject json)
{
    public JsonObject Json { get; } = json;

    /// <summary>A blank task in the store's exact shape: every standard field, in the stored order.</summary>
    public static PmTask Create(string id, string source = "session", string status = PmStatus.Active)
    {
        var now = PmTime.Now();
        return new PmTask(new JsonObject(PmJson.NodeOptions)
        {
            ["id"] = id, ["status"] = status, ["source"] = source, ["ticket"] = "", ["title"] = "", ["category"] = "", ["brand"] = "", ["cwd"] = "",
            ["mail"] = null, ["session"] = null, ["progress"] = "", ["next"] = "", ["lastPrompt"] = "",
            ["createdAt"] = now, ["updatedAt"] = now, ["recordedAt"] = "",
        });
    }

    public string Id { get => Get("id"); set => Json["id"] = value; }
    public string Status { get => Get("status"); set => Json["status"] = value; }
    public string Source { get => Get("source"); set => Json["source"] = value; }
    public string Ticket { get => Get("ticket"); set => Json["ticket"] = value; }
    public string Title { get => Get("title"); set => Json["title"] = value; }
    public string Category { get => Get("category"); set => Json["category"] = value; }
    public string Brand { get => Get("brand"); set => Json["brand"] = value; }
    public string Cwd { get => Get("cwd"); set => Json["cwd"] = value; }
    public string Progress { get => Get("progress"); set => Json["progress"] = value; }
    public string Next { get => Get("next"); set => Json["next"] = value; }
    public string LastPrompt { get => Get("lastPrompt"); set => Json["lastPrompt"] = value; }
    public string CreatedAt { get => Get("createdAt"); set => Json["createdAt"] = value; }
    public string UpdatedAt { get => Get("updatedAt"); set => Json["updatedAt"] = value; }
    public string RecordedAt { get => Get("recordedAt"); set => Json["recordedAt"] = value; }

    /// <summary>What needs doing, as the user wrote it for a task added by hand (top-level "description"; '' when absent).</summary>
    public string Description { get => Get("description"); set => Json["description"] = value; }

    /// <summary>The site folder name under Root\Mission (e.g. WEB_ACM); '' until a Mission folder was made.</summary>
    public string Site { get => Get("site"); set => Json["site"] = value; }

    /// <summary>The task's Mission folder relative to the root (e.g. Mission\WEB_ACM\PRO3); '' when it has none.</summary>
    public string Mission { get => Get("mission"); set => Json["mission"] = value; }

    /// <summary>
    /// The ids of the mail messages INFO.TXT of the Mission folder holds (top-level "missionMessages"): written when the folder
    /// is made and each time "Got it" on a new reply adds messages to it; null when absent (a folder made before the field).
    /// </summary>
    public List<string>? MissionMessages
    {
        get => Json["missionMessages"] is JsonArray ids ? PmJson.Strings(ids) : null;
        set
        {
            if (value is null) Json.Remove("missionMessages");
            else Json["missionMessages"] = PmJson.Array(value);
        }
    }

    /// <summary>
    /// The tool a new session of this task starts with, as picked on the board (top-level "startTool"); '' when absent: the
    /// default tool of the settings. Setting '' removes the field.
    /// </summary>
    public string StartTool
    {
        get => Get("startTool");
        set
        {
            if (value.Length > 0) Json["startTool"] = value;
            else Json.Remove("startTool");
        }
    }

    /// <summary>
    /// The status a deleted task had (top-level "deletedFrom": pending or active) and when it was deleted ("deletedAt", in
    /// <see cref="PmTime.Pattern"/>); '' when absent. Setting '' removes the field.
    /// </summary>
    public string DeletedFrom { get => Get("deletedFrom"); set => SetText("deletedFrom", value); }
    public string DeletedAt { get => Get("deletedAt"); set => SetText("deletedAt", value); }

    /// <summary>
    /// When an active task started waiting on someone else (top-level "waitingSince", in <see cref="PmTime.Pattern"/>); ''
    /// when it is not waiting. Setting '' removes the field.
    /// </summary>
    public string WaitingSince { get => Get("waitingSince"); set => SetText("waitingSince", value); }
    public bool IsWaiting => WaitingSince.Length > 0;

    /// <summary>
    /// When a mail fetch found a new reply from someone else in one of the task's threads (top-level "newReplyAt", in
    /// <see cref="PmTime.Pattern"/>); '' when there is none to look at. Setting '' removes the field.
    /// </summary>
    public string NewReplyAt { get => Get("newReplyAt"); set => SetText("newReplyAt", value); }
    public bool HasNewReply => NewReplyAt.Length > 0;

    /// <summary>A task the user added by hand (source "manual") rather than one from a mail or a session.</summary>
    public bool IsManual => string.Equals(Source, ManualTasks.Source, StringComparison.OrdinalIgnoreCase);

    /// <summary>"progressManual" / "nextManual": the user wrote that field by hand, so a day-end record leaves it alone (absent = false).</summary>
    public bool ProgressManual { get => PmJson.IsTrue(Json["progressManual"]); set => SetFlag("progressManual", value); }
    public bool NextManual { get => PmJson.IsTrue(Json["nextManual"]); set => SetFlag("nextManual", value); }

    public string NoteOf(NoteField field) => field == NoteField.Progress ? Progress : Next;

    public bool IsNoteManual(NoteField field) => field == NoteField.Progress ? ProgressManual : NextManual;

    public void SetNote(NoteField field, string text)
    {
        if (field == NoteField.Progress) Progress = text;
        else Next = text;
    }

    public void SetNoteManual(NoteField field, bool manual)
    {
        if (field == NoteField.Progress) ProgressManual = manual;
        else NextManual = manual;
    }

    // A cleared flag is removed, so a task never edited by hand keeps its usual shape.
    void SetFlag(string name, bool value)
    {
        if (value) Json[name] = true;
        else Json.Remove(name);
    }

    void SetText(string name, string value)
    {
        if (value.Length > 0) Json[name] = value;
        else Json.Remove(name);
    }

    /// <summary>The mail the task came from, or null.</summary>
    public MailInfo? Mail
    {
        get => Json["mail"] is JsonObject o ? new MailInfo(o) : null;
        set => Json["mail"] = value?.Json;
    }

    /// <summary>The agent session of the task, or null (a pending task has none).</summary>
    public TaskSession? Session
    {
        get => Json["session"] is JsonObject o ? new TaskSession(o) : null;
        set => Json["session"] = value?.Json;
    }

    /// <summary>"if ($task.session)": PowerShell truthiness of the session field.</summary>
    public bool HasSession => PmJson.IsTrue(Json["session"]);

    /// <summary>Folders the rules file suggests for a mail task, in order of preference.</summary>
    public List<string> CwdCandidates
    {
        get => PmJson.Strings(Json["cwdCandidates"]);
        set => Json["cwdCandidates"] = PmJson.Array(value);
    }

    /// <summary>
    /// The thread ids of other mail that a mail fetch judged to be the same case as this task (top-level "sameThreads";
    /// absent: none). A later fetch counts them as known instead of making a task of each.
    /// </summary>
    public List<string> SameThreads
    {
        get => PmJson.Strings(Json["sameThreads"]);
        set => Json["sameThreads"] = PmJson.Array(value);
    }

    /// <summary>
    /// What a mail fetch last saw of one of the task's threads (its mail's thread or one of <see cref="SameThreads"/>): top-level
    /// "seenThreads", thread id -&gt; { "messageCount", "newestId" }; null when that thread was not seen yet (absent: none).
    /// A later fetch compares with it to notice a new reply.
    /// </summary>
    public ThreadSeen? SeenOf(string threadId)
    {
        if (Json["seenThreads"] is not JsonObject all || all[threadId] is not JsonObject seen) return null;
        return new ThreadSeen(int.TryParse(PmJson.Str(seen["messageCount"]), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : 0,
            PmJson.Str(seen["newestId"]));
    }

    public void SetSeen(string threadId, ThreadSeen seen)
    {
        if (Json["seenThreads"] is not JsonObject all) Json["seenThreads"] = all = new JsonObject(PmJson.NodeOptions);
        all[threadId] = new JsonObject(PmJson.NodeOptions) { ["messageCount"] = seen.MessageCount, ["newestId"] = seen.NewestId };
    }

    string Get(string name) => PmJson.Str(Json[name]);
}

/// <summary>A thread as a mail fetch last saw it: its message count and the id of the newest message it listed ('' when none).</summary>
public sealed record ThreadSeen(int MessageCount, string NewestId);

/// <summary>The "mail" object of a task.</summary>
public sealed class MailInfo(JsonObject json)
{
    public JsonObject Json { get; } = json;

    public static MailInfo Create(string threadId, string subject, string from, string date, string summary = "") =>
        new(new JsonObject(PmJson.NodeOptions)
        {
            ["threadId"] = threadId, ["subject"] = subject, ["from"] = from, ["date"] = date, ["summary"] = summary,
        });

    public string ThreadId => PmJson.Str(Json["threadId"]);
    public string Subject => PmJson.Str(Json["subject"]);
    public string From => PmJson.Str(Json["from"]);
    public string Date => PmJson.Str(Json["date"]);
    public string Summary { get => PmJson.Str(Json["summary"]); set => Json["summary"] = value; }
}

/// <summary>
/// The "session" object of a task. The "tool" field names the agent tool the session belongs to; a session without
/// one means Claude Code.
/// </summary>
public sealed class TaskSession(JsonObject json)
{
    public JsonObject Json { get; } = json;

    public static TaskSession Create(string sessionId, string name, string lastActivity, string statusAtRecord, string transcript, string tool) =>
        new(new JsonObject(PmJson.NodeOptions)
        {
            ["sessionId"] = sessionId, ["name"] = name, ["lastActivity"] = lastActivity, ["statusAtRecord"] = statusAtRecord, ["transcript"] = transcript,
            ["tool"] = tool,
        });

    public string SessionId => PmJson.Str(Json["sessionId"]);
    public string Name => PmJson.Str(Json["name"]);
    public string LastActivity => PmJson.Str(Json["lastActivity"]);
    public string StatusAtRecord => PmJson.Str(Json["statusAtRecord"]);
    public string Transcript => PmJson.Str(Json["transcript"]);

    /// <summary>The tool id; '' or missing means claude.</summary>
    public string Tool
    {
        get => PmJson.Str(Json["tool"]) is { Length: > 0 } tool ? tool : ToolIds.Claude;
        set => Json["tool"] = value;
    }
}
