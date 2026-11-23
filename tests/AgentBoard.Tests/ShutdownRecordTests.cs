using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;

namespace AgentBoard.Tests;

/// <summary>The records page reads Root\records, newest first, and never writes.</summary>
public class ShutdownRecordTests
{
    static string Session(string sid, string tool = "", string title = "", string lastPrompts = "[]") =>
        $$"""{ "name": "n-{{sid}}", "cwd": "D:\\w\\{{sid}}", "sessionId": "{{sid}}", "status": "idle", "startedAt": "", "lastActivity": "2026-11-22 14:00", "title": "{{title}}", "firstPrompt": "first", "lastPrompts": {{lastPrompts}}, "lastAssistant": "", "transcript": ""{{(tool.Length > 0 ? $", \"tool\": \"{tool}\"" : "")}} }""";

    [Fact]
    public void Records_are_newest_first_with_notes_matched_by_session_and_bad_files_skipped()
    {
        using var root = new TempRoot();
        root.File(@"records\claude-sessions_20261120_0815.json", $$"""{ "recordedAt": "2026-11-20 08:15", "sessions": [ {{Session("old-1", title: "舊標題", lastPrompts: """["p1", "最後一個"]""")}} ] }""");
        root.File(@"records\claude-sessions_20261120_0815.md", "# hand-written");
        root.File(@"records\claude-sessions_20261122_1730.json", $$"""{ "recordedAt": "2026-11-22 17:30", "sessions": [ {{Session("a-1", "claude")}}, {{Session("b-2", "codex")}} ] }""");
        root.File(@"records\claude-sessions_20261122_1730.notes.json", """{ "sessions": [ { "sessionId": "A-1", "topic": "主題", "progress": "做到", "next": "下一步" } ] }""");
        root.File(@"records\claude-sessions_20261121_0900.json", "{ broken");
        root.File(@"records\claude-sessions_20261121_1000.json", """{ "recordedAt": "2026-11-21 10:00" }""");
        root.File(@"records\claude-sessions_20261121_1100.json", $$"""{ "recordedAt": "2026-11-21 11:00", "sessions": [ {{Session("c-3")}} ] }""");
        root.File(@"records\claude-sessions_20261121_1100.notes.json", "{ broken");
        root.File(@"records\claude-sessions_2026112_1100.json", $$"""{ "sessions": [ {{Session("x")}} ] }""");
        root.File(@"records\other.json", $$"""{ "sessions": [ {{Session("y")}} ] }""");
        var dir = Path.Combine(root.Path, "records");
        string[] Listing() => Directory.GetFiles(dir).Order().Select(f => $"{f}|{new FileInfo(f).Length}|{File.GetLastWriteTimeUtc(f):O}").ToArray();
        var before = Listing();

        var records = ShutdownRecords.LoadAll(root.Path);

        Assert.Equal(["claude-sessions_20261122_1730.json", "claude-sessions_20261121_1100.json", "claude-sessions_20261120_0815.json"],
            records.Select(r => Path.GetFileName(r.Path)).ToArray());
        var newest = records[0];
        Assert.Equal((new DateTime(2026, 11, 22, 17, 30, 0), "2026-11-22 17:30", true), (newest.Time, newest.RecordedAt, newest.HasNotes));
        Assert.Equal(new RecordNote("主題", "做到", "下一步"), newest.Sessions[0].Note);
        Assert.Null(newest.Sessions[1].Note);
        Assert.Equal(("claude", "codex"), (newest.Sessions[0].Tool, newest.Sessions[1].Tool));
        Assert.False(records[1].HasNotes);                                 // its notes file does not parse
        var old = records[2];
        Assert.False(old.HasNotes);
        Assert.Equal(("claude", "n-old-1", @"D:\w\old-1", "idle", "舊標題", "最後一個"),
            (old.Sessions[0].Tool, old.Sessions[0].Name, old.Sessions[0].Cwd, old.Sessions[0].Status, old.Sessions[0].Title, old.Sessions[0].LastPrompt));
        Assert.Equal(before, Listing());                                   // read-only
    }

    [Fact]
    public void No_records_folder_means_no_records()
    {
        using var root = new TempRoot();
        Assert.Empty(ShutdownRecords.LoadAll(root.Path));
    }

    [Fact]
    public void Record_rows_say_what_is_missing()
    {
        var s = Strings.Load();
        var withNote = new RecordedSession("codex", "a", "n", @"D:\w", "busy", "2026-11-22 14:00", "t", "f", "lp", new RecordNote("主題", "", "下一步"));
        var noNote = withNote with { Status = "", Note = null, Title = "" };
        var row = new RecordRow(new ShutdownRecord(@"C:\r\claude-sessions_20261122_1730.json", new DateTime(2026, 11, 22, 17, 30, 0), "", true, [withNote, noNote]),
            t => t == "codex" ? "Codex" : t, s);
        Assert.Equal(("2026-11-22", "17:30", "2 個工作階段"), (row.DateText, row.TimeText, row.CountText));
        Assert.Equal(("Codex", "工作中", true, true), (row.Sessions[0].ToolName, row.Sessions[0].StateText, row.Sessions[0].IsBusyState, row.Sessions[0].IsCodex));
        Assert.False(row.Sessions[0].HasProgress);
        Assert.True(row.Sessions[1].MissingNote);
        Assert.False(row.Sessions[1].HasState);
        Assert.Equal("f", row.Sessions[1].Title);                         // no title: the first prompt
    }
}
