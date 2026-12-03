using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>
/// The task store: one Root\tasks\&lt;id&gt;.json per task, UTF-8 without BOM, written atomically.
/// Other tools may read and write the same files, so keep the format stable.
/// </summary>
public sealed class TaskStore(string root)
{
    static readonly Regex IdPattern = new("^[A-Za-z0-9_-]+$");

    public string Root { get; } = root;

    public string TasksDir => Path.Combine(Root, "tasks");

    public static bool IsValidId(string id) => IdPattern.IsMatch(id);

    public string PathOf(string id) => Path.Combine(TasksDir, id + ".json");

    /// <summary>All tasks; files that do not parse or have no id are skipped.</summary>
    public List<PmTask> LoadAll()
    {
        var tasks = new List<PmTask>();
        if (!Directory.Exists(TasksDir)) return tasks;
        foreach (var file in Directory.EnumerateFiles(TasksDir, "*.json"))
        {
            var task = TryRead(file);
            if (task is not null) tasks.Add(task);
        }
        return tasks;
    }

    /// <summary>The task stored as &lt;id&gt;.json, or null.</summary>
    public PmTask? Load(string id)
    {
        if (!IsValidId(id)) return null;
        var file = PathOf(id);
        return File.Exists(file) ? TryRead(file) : null;
    }

    /// <summary>Sets updatedAt and writes the file atomically: a temp file next to it, then replace.</summary>
    public void Save(PmTask task) => Write(task, stamp: true);

    void Write(PmTask task, bool stamp)
    {
        if (!IsValidId(task.Id)) throw new InvalidOperationException($"Invalid task id: '{task.Id}'");
        if (stamp) task.UpdatedAt = PmTime.Now();
        Directory.CreateDirectory(TasksDir);
        PmJson.WriteFileAtomic(PathOf(task.Id), task.Json);
    }

    /// <summary>
    /// Like <see cref="Save"/>, but only for a task file that does not exist yet: the temp file is moved into place
    /// without overwriting, so an existing task (or one written meanwhile by another process) is never replaced.
    /// Throws <see cref="IOException"/> when the file already exists.
    /// </summary>
    public void SaveNew(PmTask task)
    {
        if (!IsValidId(task.Id)) throw new InvalidOperationException($"Invalid task id: '{task.Id}'");
        task.UpdatedAt = PmTime.Now();
        Directory.CreateDirectory(TasksDir);
        var path = PathOf(task.Id);
        if (File.Exists(path)) throw new IOException($"Task file already exists: {task.Id}.json");
        var temp = path + ".new.tmp";
        PmJson.WriteFile(temp, task.Json);
        try { File.Move(temp, path, overwrite: false); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>
    /// Like <see cref="Save"/>, but a done task keeps its updatedAt: the done list shows it as the completion time and sorts
    /// by it (for changes the user did not make to the task itself, such as a mail fetch noting a thread or a new reply).
    /// </summary>
    public void SaveKeepingDoneTime(PmTask task) => Write(task, stamp: !PmStatus.Is(task, PmStatus.Done));

    /// <summary>
    /// Loads the task, sets its status (pending, active or done) and saves it. A done task is no longer waiting and has no
    /// new reply flagged.
    /// </summary>
    public void SetStatus(string id, string status)
    {
        var task = Load(id) ?? throw new InvalidOperationException($"Task not found: {id}");
        task.Status = status;
        if (PmStatus.Is(task, PmStatus.Done))
        {
            task.WaitingSince = "";
            task.NewReplyAt = "";
        }
        Save(task);
    }

    /// <summary>
    /// Marks a task as waiting on someone else ("waitingSince", the time) or clears that; nothing else in the file changes.
    /// Nothing is written when the task is already in that state (a waiting task keeps the time it started waiting).
    /// </summary>
    public void SetWaiting(string id, bool waiting)
    {
        var task = Load(id) ?? throw new InvalidOperationException($"Task not found: {id}");
        if (task.IsWaiting == waiting) return;
        task.WaitingSince = waiting ? PmTime.Now() : "";
        Save(task);
    }

    /// <summary>
    /// "Got it" on a new reply: removes "newReplyAt"; nothing else in the file changes, and nothing is written when the task
    /// has none. A done task keeps its updatedAt (<see cref="SaveKeepingDoneTime"/>).
    /// </summary>
    public void ClearNewReply(string id)
    {
        var task = Load(id) ?? throw new InvalidOperationException($"Task not found: {id}");
        if (!task.HasNewReply) return;
        task.NewReplyAt = "";
        SaveKeepingDoneTime(task);
    }

    /// <summary>
    /// Deletes a task on the board: it becomes deleted, with the status it had ("deletedFrom") and the time ("deletedAt").
    /// The file stays, and its other fields, its Mission folder and its session are left as they are.
    /// </summary>
    public void Delete(string id)
    {
        var task = Load(id) ?? throw new InvalidOperationException($"Task not found: {id}");
        task.DeletedFrom = task.Status;
        task.DeletedAt = PmTime.Now();
        task.Status = PmStatus.Deleted;
        Save(task);
    }

    /// <summary>Puts a deleted task back (<see cref="BoardRules.RestoreDeletedStatus"/>) without the two delete fields; returns its new status.</summary>
    public string Undelete(string id)
    {
        var task = Load(id) ?? throw new InvalidOperationException($"Task not found: {id}");
        var status = BoardRules.RestoreDeletedStatus(task);
        task.Status = status;
        task.DeletedFrom = "";
        task.DeletedAt = "";
        Save(task);
        return status;
    }

    /// <summary>
    /// A note field written by hand on the board: the file is read again just before the write, so only that field (when
    /// <paramref name="text"/> is not null) and its manual flag change; whatever else changed on disk meanwhile is kept.
    /// Returns the saved task, or null when the task file is gone or cannot be read (nothing is written then).
    /// A done task keeps its updatedAt: the done list shows it as the completion time and sorts by it.
    /// </summary>
    public PmTask? EditNote(string id, NoteField field, string? text, bool manual)
    {
        var task = Load(id);
        if (task is null) return null;
        if (text is not null) task.SetNote(field, text);
        task.SetNoteManual(field, manual);
        Write(task, stamp: !PmStatus.Is(task, PmStatus.Done));
        return task;
    }

    static PmTask? TryRead(string file)
    {
        try
        {
            return PmJson.ReadFile(file) is JsonObject json && PmJson.IsTrue(json["id"]) ? new PmTask(json) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }
}
