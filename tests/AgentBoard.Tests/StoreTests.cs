using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentBoard.Core;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

public class TicketTests
{
    [Theory]
    [InlineData("QA00000202 Batch job", "QA00000202")]
    [InlineData("RE: QB00000401-RPT", "QB00000401")]
    [InlineData("單號QA00000202處理", "QA00000202")]
    [InlineData("xQA00000202", "")]            // a letter or digit right before it
    [InlineData("QA000002021", "")]            // nine digits
    [InlineData("qa00000202", "")]             // lower case
    [InlineData("Qa00000202", "")]
    [InlineData("D100000202", "")]
    [InlineData("", "")]
    public void Finds_the_ticket_pattern(string text, string expected) => Assert.Equal(expected, TestRules.Tickets.Find(text));

    [Fact]
    public void First_text_with_a_ticket_wins()
    {
        Assert.Equal("XZ00000002", TestRules.Tickets.Find(null, "nothing", "XZ00000002 and XY00000001", "XY00000003"));
    }
}

public class TaskStoreTests
{
    [Fact]
    public void Round_trip_keeps_unknown_fields_and_order_and_writes_utf8_without_bom()
    {
        using var root = new TempRoot();
        var file = root.File(@"tasks\QA00000101.json", """
            {
              "id": "QA00000101",
              "status": "pending",
              "title": "中文主旨",
              "mail": { "threadId": "abc", "subject": "s", "extra": 1 },
              "session": null,
              "cwdCandidates": [ "D:\\a", "D:\\b" ],
              "futureField": { "x": [1, 2] }
            }
            """);
        var store = new TaskStore(root.Path);
        var task = store.Load("QA00000101")!;
        Assert.Equal(["D:\\a", "D:\\b"], task.CwdCandidates);
        task.Title = "改過";
        store.Save(task);

        Assert.False(Json.HasBom(file));
        Assert.False(File.Exists(file + ".tmp"));
        var text = File.ReadAllText(file);
        Assert.EndsWith(Environment.NewLine, text);
        Assert.Contains("改過", text);                     // not \u escaped
        var json = Json.Obj(text);
        Assert.Equal(["id", "status", "title", "mail", "session", "cwdCandidates", "futureField", "updatedAt"], json.Select(p => p.Key).ToArray());
        Assert.Equal(1, (int)json["mail"]!["extra"]!);
        Assert.Equal(2, (int)json["futureField"]!["x"]![1]!);
        Assert.Matches(new Regex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$"), (string)json["updatedAt"]!);
    }

    [Fact]
    public void New_task_has_the_script_shape()
    {
        var t = PmTask.Create("S-12345678");
        Assert.Equal(["id", "status", "source", "ticket", "title", "category", "brand", "cwd", "mail", "session", "progress", "next", "lastPrompt",
            "createdAt", "updatedAt", "recordedAt"], t.Json.Select(p => p.Key).ToArray());
        Assert.Equal("active", t.Status);
        Assert.Null(t.Json["session"]);
    }

    [Fact]
    public void Session_without_tool_means_claude()
    {
        using var root = new TempRoot();
        root.File(@"tasks\S-1.json", """{ "id": "S-1", "status": "active", "session": { "sessionId": "a-b", "name": "n" } }""");
        root.File(@"tasks\S-2.json", """{ "id": "S-2", "status": "active", "session": { "sessionId": "c-d", "tool": "codex" } }""");
        var store = new TaskStore(root.Path);
        Assert.Equal(ToolIds.Claude, store.Load("S-1")!.Session!.Tool);
        Assert.Equal(ToolIds.Codex, store.Load("S-2")!.Session!.Tool);
    }

    [Fact]
    public void LoadAll_skips_broken_files_and_files_without_id()
    {
        using var root = new TempRoot();
        root.File(@"tasks\A.json", """{ "id": "A" }""");
        root.File(@"tasks\B.json", "{ not json");
        root.File(@"tasks\C.json", """{ "id": "" }""");
        root.File(@"tasks\A.brief.md", "brief");
        Assert.Equal(["A"], new TaskStore(root.Path).LoadAll().Select(t => t.Id).ToArray());
    }

    [Fact]
    public void Invalid_ids_are_rejected()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        Assert.Null(store.Load("..\\x"));
        Assert.Throws<InvalidOperationException>(() => store.Save(PmTask.Create("bad id")));
    }

    [Fact]
    public void SetStatus_changes_only_the_status()
    {
        using var root = new TempRoot();
        root.File(@"tasks\A.json", """{ "id": "A", "status": "active", "title": "t" }""");
        var store = new TaskStore(root.Path);
        store.SetStatus("A", PmStatus.Done);
        var a = store.Load("A")!;
        Assert.Equal("done", a.Status);
        Assert.Equal("t", a.Title);
        Assert.Throws<InvalidOperationException>(() => store.SetStatus("missing", PmStatus.Done));
    }
}

public class SettingsTests
{
    static ToolDetection Found(string tool) => new(tool, true, "", null, null, false);
    static ToolDetection Missing(string tool) => new(tool, false, "", null, null, false);

    [Fact]
    public void Missing_file_means_claude_enabled_and_default()
    {
        using var root = new TempRoot();
        var (s, error) = AppSettings.Load(root.Path);
        Assert.Null(error);
        Assert.Equal(ToolIds.Claude, s.DefaultTool);
        Assert.True(s.For(ToolIds.Claude).Enabled);
        Assert.False(s.For(ToolIds.Codex).Enabled);
        Assert.Equal(ToolIds.Claude, s.EffectiveDefault([Found(ToolIds.Claude), Found(ToolIds.Codex)]));
    }

    [Fact]
    public void Save_and_load_round_trip_without_bom()
    {
        using var root = new TempRoot();
        var s = AppSettings.CreateDefault();
        s.For(ToolIds.Codex).Enabled = true;
        s.For(ToolIds.Claude).Executable = @"C:\tools\claude.exe";
        s.For(ToolIds.Antigravity).ExtraArguments = "--dangerously-skip-permissions";
        s.DefaultTool = ToolIds.Codex;
        s.Save(root.Path);

        var path = AppSettings.PathIn(root.Path);
        Assert.False(Json.HasBom(path));
        Assert.False(File.Exists(path + ".tmp"));
        var (loaded, error) = AppSettings.Load(root.Path);
        Assert.Null(error);
        Assert.Equal(ToolIds.Codex, loaded.DefaultTool);
        Assert.True(loaded.For(ToolIds.Codex).Enabled);
        Assert.True(loaded.For(ToolIds.Claude).Enabled);
        Assert.Equal(@"C:\tools\claude.exe", loaded.For(ToolIds.Claude).ExecutableOverride);
        Assert.Null(loaded.For(ToolIds.Codex).ExecutableOverride);
        Assert.Equal("--dangerously-skip-permissions", loaded.For(ToolIds.Antigravity).ExtraArguments);
        Assert.Equal("", loaded.For(ToolIds.Codex).ExtraArguments);
        var json = Json.Obj(File.ReadAllText(path));
        Assert.Equal(ToolIds.All, json["tools"]!.AsObject().Select(p => p.Key).ToArray());
    }

    [Fact]
    public void Undetected_tools_are_not_usable_and_the_default_falls_back()
    {
        var s = AppSettings.CreateDefault();
        s.For(ToolIds.Codex).Enabled = true;
        s.DefaultTool = ToolIds.Codex;
        Assert.False(s.IsUsable(Missing(ToolIds.Codex)));
        Assert.Equal(ToolIds.Claude, s.EffectiveDefault([Found(ToolIds.Claude), Missing(ToolIds.Codex)]));
        Assert.Equal(ToolIds.Codex, s.EffectiveDefault([Found(ToolIds.Claude), Found(ToolIds.Codex)]));
        s.For(ToolIds.Claude).Enabled = false;
        Assert.Null(s.EffectiveDefault([Found(ToolIds.Claude), Missing(ToolIds.Codex)]));
    }

    [Fact]
    public void Broken_file_gives_defaults_and_an_error()
    {
        using var root = new TempRoot();
        root.File(AppSettings.FileName, "{ broken");
        var (s, error) = AppSettings.Load(root.Path);
        Assert.NotNull(error);
        Assert.True(s.For(ToolIds.Claude).Enabled);
    }
}

public class RootLocatorTests
{
    [Fact]
    public void Walks_up_to_the_folder_with_repo_config()
    {
        using var root = new TempRoot();
        root.File("repo-config.json", "{}");
        var exeDir = root.Dir("publish", "sub");
        Assert.Equal(root.Path, RootLocator.Resolve(null, exeDir));
        Assert.Equal(root.Path, RootLocator.Resolve(exeDir + "\\..\\..\\", exeDir));
        Assert.Null(RootLocator.Resolve(Path.Combine(root.Path, "nope"), exeDir));
    }

    [Fact]
    public void Nothing_found_gives_null()
    {
        using var root = new TempRoot();
        var found = RootLocator.FindFrom(root.Dir("a"));
        Assert.True(found is null || !found.StartsWith(root.Path, StringComparison.OrdinalIgnoreCase));
    }
}
