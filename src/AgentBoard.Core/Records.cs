using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentBoard.Core.Providers;

namespace AgentBoard.Core;

/// <summary>The summary a save wrote for one session (the .notes.json next to the record).</summary>
public sealed record RecordNote(string Topic, string Progress, string Next);

/// <summary>One session as a record holds it, with its note when the notes file has one for its sessionId.</summary>
public sealed record RecordedSession(string Tool, string SessionId, string Name, string Cwd, string Status, string LastActivity, string Title,
    string FirstPrompt, string LastPrompt, RecordNote? Note);

/// <summary>One Root\records\claude-sessions_&lt;yyyyMMdd_HHmm&gt;.json; <see cref="HasNotes"/> when its .notes.json parsed.</summary>
public sealed record ShutdownRecord(string Path, DateTime Time, string RecordedAt, bool HasNotes, IReadOnlyList<RecordedSession> Sessions);

/// <summary>
/// Reads the records that a save (snapshot and summary) leaves in Root\records, for display only:
/// nothing here writes. Files that do not parse are skipped; a notes file that does not parse counts as no notes;
/// other files in the folder (.md, .notes.json, anything else) are ignored.
/// </summary>
public static class ShutdownRecords
{
    static readonly Regex FileName = new(@"^claude-sessions_(\d{8}_\d{4})\.json$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string NotesPathOf(string recordPath) => System.IO.Path.ChangeExtension(recordPath, ".notes.json");

    /// <summary>Every readable record, newest first (by the time in the file name).</summary>
    public static List<ShutdownRecord> LoadAll(string root)
    {
        var records = new List<ShutdownRecord>();
        var dir = System.IO.Path.Combine(root, "records");
        List<string> files;
        try { files = Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "claude-sessions_*.json").ToList() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return records; }
        foreach (var file in files)
        {
            var m = FileName.Match(System.IO.Path.GetFileName(file));
            if (!m.Success || !DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd_HHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) continue;
            if (TryLoad(file, time) is { } record) records.Add(record);
        }
        return records.OrderByDescending(r => r.Time).ThenByDescending(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static ShutdownRecord? TryLoad(string path, DateTime time)
    {
        JsonObject data;
        try
        {
            if (PmJson.ReadFile(path) is not JsonObject o || o["sessions"] is not JsonArray) return null;
            data = o;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }

        var notes = ReadNotes(NotesPathOf(path));
        var sessions = new List<RecordedSession>();
        foreach (var node in PmJson.Items(data["sessions"]))
        {
            if (node is not JsonObject s) continue;
            var sid = PmJson.Str(s["sessionId"]);
            RecordNote? note = null;
            if (notes is not null && sid.Length > 0) notes.TryGetValue(sid, out note);
            var prompts = PmJson.Strings(s["lastPrompts"]);
            sessions.Add(new RecordedSession(
                PmJson.Str(s["tool"]) is { Length: > 0 } tool ? tool : ToolIds.Claude, sid, PmJson.Str(s["name"]), PmJson.Str(s["cwd"]),
                PmJson.Str(s["status"]), PmJson.Str(s["lastActivity"]), PmJson.Str(s["title"]), PmJson.Str(s["firstPrompt"]),
                prompts.Count > 0 ? prompts[^1] : "", note));
        }
        return new ShutdownRecord(path, time, PmJson.Str(data["recordedAt"]), notes is not null, sessions);
    }

    /// <summary>sessionId -&gt; note (the last one wins), or null when there is no readable notes file.</summary>
    static Dictionary<string, RecordNote>? ReadNotes(string notesPath)
    {
        if (!File.Exists(notesPath)) return null;
        try
        {
            if (PmJson.ReadFile(notesPath) is not JsonObject o || o["sessions"] is not JsonArray) return null;
            var notes = new Dictionary<string, RecordNote>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in PmJson.Items(o["sessions"]))
            {
                if (n is not JsonObject note || PmJson.Str(note["sessionId"]) is not { Length: > 0 } sid) continue;
                notes[sid] = new RecordNote(PmJson.Str(note["topic"]), PmJson.Str(note["progress"]), PmJson.Str(note["next"]));
            }
            return notes;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }
}
