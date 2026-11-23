using System.Text.Json.Nodes;
using AgentBoard.Core;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

public class TaskSyncTests
{
    static string Record(TempRoot root, params string[] sessions) =>
        root.File(@"records\r.json", $$"""{ "recordedAt": "2026-11-20 16:20", "sessions": [ {{string.Join(",", sessions)}} ] }""");

    static string Session(string sid, string title = "", string firstPrompt = "", string name = "name-1", string lastPrompts = "[]", string tool = "")
    {
        var toolField = tool.Length > 0 ? $", \"tool\": \"{tool}\"" : "";
        return $$"""{ "name": "{{name}}", "cwd": "D:\\w", "sessionId": "{{sid}}", "status": "idle", "lastActivity": "2026-11-20 15:00", "title": "{{title}}", "firstPrompt": "{{firstPrompt}}", "lastPrompts": {{lastPrompts}}, "lastAssistant": "", "transcript": "C:\\t\\{{sid}}.jsonl"{{toolField}} }""";
    }

    [Fact]
    public void A_new_session_creates_an_S_task()
    {
        using var root = new TempRoot();
        var record = Record(root, Session("5f1c2d3e-7a8b-4c9d-8e0f-1a2b3c4d5e6f", title: "標題", lastPrompts: """["p1", "", "p2"]"""));
        var store = new TaskStore(root.Path);
        var lines = TaskSync.Apply(store, record, null);

        Assert.Equal([new SyncLine("S-5f1c2d3e", "created", "標題")], lines);
        var t = store.Load("S-5f1c2d3e")!;
        Assert.Equal("active", t.Status);
        Assert.Equal("session", t.Source);
        Assert.Equal("D:\\w", t.Cwd);
        Assert.Equal("p2", t.LastPrompt);
        Assert.Equal("2026-11-20 16:20", t.RecordedAt);
        Assert.Equal(["sessionId", "name", "lastActivity", "statusAtRecord", "transcript", "tool"], t.Session!.Json.Select(p => p.Key).ToArray());
        Assert.Equal("idle", t.Session.StatusAtRecord);
        Assert.Equal(ToolIds.Claude, t.Session.Tool);
    }

    [Fact]
    public void The_id_grows_when_the_short_one_belongs_to_another_session()
    {
        using var root = new TempRoot();
        root.File(@"tasks\S-aaaaaaaa.json", """{ "id": "S-aaaaaaaa", "status": "active", "session": { "sessionId": "aaaaaaaa-0000" } }""");
        var store = new TaskStore(root.Path);
        TaskSync.Apply(store, Record(root, Session("aaaaaaaa-1111-2222")), null);
        Assert.NotNull(store.Load("S-aaaaaaaa-111"));
    }

    [Fact]
    public void A_session_naming_a_pending_ticket_takes_that_task_over()
    {
        using var root = new TempRoot();
        root.File(@"tasks\QA00000201.json", """{ "id": "QA00000201", "status": "pending", "ticket": "QA00000201", "title": "郵件主旨", "session": null }""");
        root.File(@"tasks\QA00000202.json", """{ "id": "QA00000202", "status": "done", "ticket": "QA00000202", "session": null }""");
        var store = new TaskStore(root.Path);
        var lines = TaskSync.Apply(store, Record(root,
            Session("s-1", firstPrompt: "please do QA00000201 now"),
            Session("s-2", firstPrompt: "QA00000202 again")), null, TestRules.Tickets);

        Assert.Equal("attached", lines[0].Action);
        Assert.Equal("QA00000201", lines[0].TaskId);
        var t = store.Load("QA00000201")!;
        Assert.Equal("active", t.Status);
        Assert.Equal("郵件主旨", t.Title);                // a title is kept when there are no notes
        Assert.Equal("s-1", t.Session!.SessionId);
        Assert.Equal("created", lines[1].Action);          // a done task is never taken over
        Assert.Equal("done", store.Load("QA00000202")!.Status);
    }

    [Fact]
    public void A_session_naming_the_ticket_of_an_active_task_without_a_session_takes_it_over()
    {
        using var root = new TempRoot();
        // Started on the board (status only), or opened without its session being found.
        root.File(@"tasks\QA00000211.json", """{ "id": "QA00000211", "status": "active", "ticket": "QA00000211", "title": "已開工", "cwd": "D:\\w", "session": null }""");
        root.File(@"tasks\QA00000212.json", """{ "id": "QA00000212", "status": "active", "ticket": "QA00000212", "title": "有工作階段", "session": { "sessionId": "old-1" } }""");
        var store = new TaskStore(root.Path);
        var lines = TaskSync.Apply(store, Record(root,
            Session("s-11", firstPrompt: "Read the task brief of QA00000211 and follow it."),
            Session("s-12", firstPrompt: "QA00000212 again")), null, TestRules.Tickets);

        Assert.Equal([new SyncLine("QA00000211", "attached", "已開工"), new SyncLine("S-s-12", "created", "QA00000212 again")], lines);
        var t = store.Load("QA00000211")!;
        Assert.Equal(("active", "s-11"), (t.Status, t.Session!.SessionId));
        Assert.Equal("old-1", store.Load("QA00000212")!.Session!.SessionId);   // one that has a session keeps it
    }

    [Fact]
    public void Done_is_sticky_and_notes_win()
    {
        using var root = new TempRoot();
        root.File(@"tasks\S-1.json", """{ "id": "S-1", "status": "done", "ticket": "", "title": "old", "session": { "sessionId": "S-ID-1" } }""");
        var notes = root.File(@"records\r.notes.json", """{ "sessions": [ { "sessionId": "s-id-1", "topic": "新主題 XZ12345678", "progress": "p", "next": "n" } ] }""");
        var store = new TaskStore(root.Path);
        var lines = TaskSync.Apply(store, Record(root, Session("s-id-1")), notes, TestRules.Tickets);

        Assert.Equal([new SyncLine("S-1", "updated", "新主題 XZ12345678")], lines);
        var t = store.Load("S-1")!;
        Assert.Equal("done", t.Status);
        Assert.Equal("p", t.Progress);
        Assert.Equal("n", t.Next);
        Assert.Equal("XZ12345678", t.Ticket);
    }

    [Fact]
    public void Title_falls_back_to_the_first_prompt_then_the_name()
    {
        using var root = new TempRoot();
        var longPrompt = string.Concat(Enumerable.Repeat("字 ", 50));
        var store = new TaskStore(root.Path);
        TaskSync.Apply(store, Record(root, Session("a-1", firstPrompt: longPrompt), Session("b-2", name: "the-name")), null);
        Assert.Equal(PmJson.OneLine(longPrompt)[..60], store.Load("S-a-1")!.Title);
        Assert.Equal("the-name", store.Load("S-b-2")!.Title);
    }

    [Fact]
    public void The_record_tool_is_kept()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        TaskSync.Apply(store, Record(root, Session("c-3", tool: "codex")), null);
        Assert.Equal("codex", store.Load("S-c-3")!.Session!.Tool);
    }
}

public class SnapshotAndSummaryTests
{
    static FakeProvider Provider(TempRoot root, string transcriptBody)
    {
        var log = root.File(@"logs\s-2.jsonl", transcriptBody);
        var material = new Dictionary<string, SessionMaterial>
        {
            ["s-2"] = new(log, new DateTime(2026, 11, 20, 15, 30, 0), Transcript.Read(log)),
        };
        return new FakeProvider("claude",
        [
            new AgentSession("claude", "s-2", @"D:\work", "w-2", "busy", 2000),
            new AgentSession("claude", "s-1", @"D:\other", "o-1", "idle", 1000),
            new AgentSession("claude", "s-root", root.Path + "\\", "root-1", "idle", 500),
        ], material);
    }

    [Fact]
    public void Snapshot_records_sessions_oldest_first_without_the_root_one()
    {
        using var root = new TempRoot();
        var provider = Provider(root, """
            {"type":"ai-title","aiTitle":"T2"}
            {"type":"last-prompt","lastPrompt":"one"}
            {"type":"last-prompt","lastPrompt":"two"}
            {"type":"last-prompt","lastPrompt":"three"}
            {"type":"last-prompt","lastPrompt":"four"}
            """);
        var result = Snapshot.Take(root.Path, [provider, new OpenCodeProvider([])], new DateTime(2026, 11, 20, 16, 5, 0));

        Assert.EndsWith(@"records\claude-sessions_20261120_1605.json", result.RecordPath);
        Assert.Equal([new SkippedTool("opencode", ProviderReasons.NotSupported)], result.Skipped);
        Assert.Empty(result.Warnings);
        var json = Json.Obj(File.ReadAllText(result.RecordPath));
        Assert.Equal("2026-11-20 16:05", (string)json["recordedAt"]!);
        var sessions = json["sessions"]!.AsArray();
        Assert.Equal(["s-1", "s-2"], sessions.Select(s => (string)s!["sessionId"]!).ToArray());
        var s2 = sessions[1]!;
        Assert.Equal(["name", "cwd", "sessionId", "status", "startedAt", "lastActivity", "title", "firstPrompt", "lastPrompts", "lastAssistant", "transcript", "tool"],
            s2.AsObject().Select(p => p.Key).ToArray());
        Assert.Equal("T2", (string)s2["title"]!);
        Assert.Equal("one", (string)s2["firstPrompt"]!);
        Assert.Equal(["two", "three", "four"], s2["lastPrompts"]!.AsArray().Select(p => (string)p!).ToArray());
        Assert.Equal("2026-11-20 15:30", (string)s2["lastActivity"]!);
        Assert.Equal("", (string)sessions[0]!["transcript"]!);       // s-1 has no transcript
        Assert.Empty(sessions[0]!["lastPrompts"]!.AsArray());
    }

    static string TwoSessionRecord(TempRoot root) => root.File(@"records\r.json", """
        { "recordedAt": "2026-11-20 16:20", "sessions": [
          { "name": "a", "cwd": "D:\\a", "sessionId": "id-a", "status": "idle", "title": "A", "firstPrompt": "fa", "lastPrompts": ["x", ""], "lastAssistant": "la" },
          { "name": "b", "cwd": "D:\\b", "sessionId": "id-b", "status": "busy", "title": "B", "firstPrompt": "fb", "lastPrompts": [], "lastAssistant": "lb" } ] }
        """);

    [Fact]
    public async Task Summary_maps_answers_back_by_n()
    {
        using var root = new TempRoot();
        var record = TwoSessionRecord(root);
        var prompt = root.File("prompt.md", "PROMPT\n\n");
        var notes = Path.ChangeExtension(record, ".notes.json");
        var runner = new FakeRunner().Answer("""{ "sessions": [ { "n": 2, "topic": "tb", "progress": "pb", "next": "nb" }, { "n": 1, "topic": "ta", "progress": "pa", "next": "na" } ] }""");

        var failure = await new Summarizer(runner).RunAsync(record, notes, root.Path, prompt, "claude", 240, CancellationToken.None);

        Assert.Null(failure);
        var request = runner.Requests.Single();
        Assert.Equal(Path.Combine(root.Path, "records"), request.WorkingDirectory);
        Assert.Equal(HeadlessArgs.Summarize(Summarizer.Schema), request.Arguments);
        Assert.StartsWith("PROMPT\n\n[", request.Stdin);
        Assert.DoesNotContain("id-a", request.Stdin);                       // the model never sees session ids
        var json = Json.Obj(File.ReadAllText(notes));
        Assert.Equal("id-a", (string)json["sessions"]![0]!["sessionId"]!);
        Assert.Equal("ta", (string)json["sessions"]![0]!["topic"]!);
        Assert.Equal("nb", (string)json["sessions"]![1]!["next"]!);
    }

    [Fact]
    public async Task A_wrong_count_fails_and_writes_nothing()
    {
        using var root = new TempRoot();
        var record = TwoSessionRecord(root);
        var prompt = root.File("prompt.md", "P");
        var notes = Path.ChangeExtension(record, ".notes.json");
        var runner = new FakeRunner().Answer("""{ "sessions": [ { "n": 1, "topic": "t", "progress": "p", "next": "n" } ] }""");
        Assert.Equal("expected 2 sessions, got 1", await new Summarizer(runner).RunAsync(record, notes, root.Path, prompt, "claude", 240, CancellationToken.None));
        Assert.False(File.Exists(notes));
    }

    [Fact]
    public async Task An_empty_record_writes_empty_notes_without_calling_claude()
    {
        using var root = new TempRoot();
        var record = root.File(@"records\r.json", """{ "recordedAt": "x", "sessions": [] }""");
        var notes = Path.ChangeExtension(record, ".notes.json");
        var runner = new FakeRunner();
        Assert.Null(await new Summarizer(runner).RunAsync(record, notes, root.Path, "unused", "claude", 240, CancellationToken.None));
        Assert.Empty(runner.Requests);
        Assert.Empty(Json.Obj(File.ReadAllText(notes))["sessions"]!.AsArray());
    }

    [Fact]
    public async Task Save_still_syncs_when_the_summary_fails()
    {
        using var root = new TempRoot();
        var provider = Provider(root, """{"type":"ai-title","aiTitle":"T2"}""");
        var prompts = new PromptFiles(root.Dir("Prompts"));
        root.File(@"Prompts\summarize-prompt.md", "P");
        var steps = new List<string>();
        var runner = new FakeRunner().Fail("timeout after 240 s");

        var result = await new SavePipeline(runner).RunAsync(root.Path, [provider], prompts, "claude", new SyncProgress(steps), CancellationToken.None);

        Assert.Equal("timeout after 240 s", result.SummaryFailure);
        Assert.Equal(["snapshot", "summarize", "sync"], steps);
        Assert.Equal(["created", "created"], result.Tasks.Select(t => t.Action).ToArray());
        Assert.False(File.Exists(Path.ChangeExtension(result.RecordPath, ".notes.json")));
        Assert.Equal("T2", new TaskStore(root.Path).Load("S-s-2")!.Title);
    }

    sealed class SyncProgress(List<string> steps) : IProgress<string>
    {
        public void Report(string value) => steps.Add(value);
    }
}
