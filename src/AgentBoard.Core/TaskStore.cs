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
    public void Save(PmTask task)
    {
        if (!IsValidId(task.Id)) throw new InvalidOperationException($"Invalid task id: '{task.Id}'");
        task.UpdatedAt = PmTime.Now();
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

    /// <summary>Loads the task, sets its status (pending, active or done) and saves it.</summary>
    public void SetStatus(string id, string status)
    {
        var task = Load(id) ?? throw new InvalidOperationException($"Task not found: {id}");
        task.Status = status;
        Save(task);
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
