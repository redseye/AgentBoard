using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

public class LaunchValidationTests
{
    [Theory]
    [InlineData(";")]
    [InlineData("\"")]
    [InlineData("'")]
    [InlineData("`")]
    [InlineData("|")]
    [InlineData("&")]
    [InlineData("<")]
    [InlineData(">")]
    [InlineData("\r")]
    [InlineData("\n")]
    public void Executable_paths_refuse_each_forbidden_character(string bad)
    {
        var path = $@"C:\tools\a{bad}b\codex.exe";
        Assert.False(LaunchValidation.IsValidExecutablePath(path));
        Assert.Equal([ProviderReasons.BadExecutable], new ToolSettings { Executable = path }.Problems());
        Assert.Equal(ProviderReasons.BadExecutable, LaunchValidation.Compose(new ToolSettings { Executable = path }, "x", "y").Reason);
    }

    [Theory]
    [InlineData(";")]
    [InlineData("\"")]
    [InlineData("'")]
    [InlineData("`")]
    [InlineData("|")]
    [InlineData("&")]
    [InlineData("<")]
    [InlineData(">")]
    [InlineData("$")]
    [InlineData("(")]
    [InlineData(")")]
    [InlineData("%")]
    [InlineData("!")]
    [InlineData(",")]
    [InlineData("*")]
    [InlineData("\t")]
    [InlineData("\n")]
    [InlineData("中")]
    public void Extra_arguments_refuse_anything_outside_the_allowed_set(string bad)
    {
        var args = $"--flag{bad}x";
        Assert.False(LaunchValidation.IsValidExtraArguments(args));
        Assert.Equal([ProviderReasons.BadArguments], new ToolSettings { ExtraArguments = args }.Problems());
        Assert.Equal(ProviderReasons.BadArguments, LaunchValidation.Compose(new ToolSettings { ExtraArguments = args }, "x", "y").Reason);
    }

    [Fact]
    public void Allowed_values_compose_into_the_command()
    {
        Assert.True(LaunchValidation.IsValidExtraArguments("--dangerously-skip-permissions -m gpt-5.1 --cd=D:\\x/y:z_1"));
        Assert.True(LaunchValidation.IsValidExecutablePath(@"C:\Program Files (x86)\Tool\agy.exe"));
        Assert.Equal("agy --dangerously-skip-permissions --conversation 1",
            LaunchValidation.Compose(new ToolSettings { ExtraArguments = "  --dangerously-skip-permissions " }, "agy", "--conversation 1").Value);
        Assert.Equal(@"& 'C:\Program Files\agy.exe' x", LaunchValidation.Compose(new ToolSettings { Executable = @" C:\Program Files\agy.exe " }, "agy", "x").Value);
        Assert.Equal(ProviderReasons.NoExecutable, LaunchValidation.Compose(new ToolSettings(), null, "x").Reason);
        Assert.Equal("'it''s'", LaunchValidation.QuotePrompt("it's"));
    }

    [Fact]
    public void Settings_with_invalid_values_are_not_saved()
    {
        using var root = new TempRoot();
        var s = AppSettings.CreateDefault();
        s.For(ToolIds.Antigravity).ExtraArguments = "--x & calc";
        Assert.Throws<InvalidOperationException>(() => s.Save(root.Path));
        Assert.False(File.Exists(AppSettings.PathIn(root.Path)));
    }
}

public class CodexProviderTests
{
    const string IdCli = "019a0000-0000-7000-8000-000000000001";
    const string IdVscode = "019a0000-0000-7000-8000-000000000002";
    const string IdOld = "019a0000-0000-7000-8000-000000000003";

    static string Meta(string id, string cwd, string source, string ts = "2026-11-20T02:00:00.000Z") =>
        new System.Text.Json.Nodes.JsonObject
        {
            ["timestamp"] = ts, ["type"] = "session_meta",
            ["payload"] = new System.Text.Json.Nodes.JsonObject
            {
                ["session_id"] = id, ["id"] = id, ["timestamp"] = ts, ["cwd"] = cwd, ["originator"] = "codex_cli_rs", ["cli_version"] = "0.1",
                ["source"] = source, ["git"] = new System.Text.Json.Nodes.JsonObject(),
            },
        }.ToJsonString();

    static string Rollout(TempRoot home, string id, string cwd, string source, DateTime lastWrite, params string[] more)
    {
        var path = home.File($@"sessions\2026\11\20\rollout-2026-11-20T10-00-00-{id}.jsonl", string.Join("\n", [Meta(id, cwd, source), .. more]));
        File.SetLastWriteTime(path, lastWrite);
        return path;
    }

    [Fact]
    public void Records_only_cli_sessions_active_in_the_past_24_hours()
    {
        using var home = new TempRoot();
        var now = DateTime.Now;
        Rollout(home, IdCli, @"D:\work", "cli", now.AddHours(-2));
        Rollout(home, IdVscode, @"D:\work", "vscode", now.AddHours(-1));
        Rollout(home, IdOld, @"D:\work", "cli", now.AddHours(-30));
        home.File(@"sessions\2026\11\20\rollout-broken.jsonl", "not json");
        var p = new CodexProvider(home.Path, null);

        var recorded = p.ListSessionsToRecord(now);
        Assert.True(recorded.IsOk);
        var s = Assert.Single(recorded.Value!);
        Assert.Equal((ToolIds.Codex, IdCli, @"D:\work", "codex-019a0000"), (s.Tool, s.SessionId, s.Cwd, s.Name));
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 2, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), s.StartedAtMs);
        Assert.Equal(2, p.ListSessionsSince(now.AddDays(-2)).Value!.Count);
        Assert.Equal(ProviderState.NotSupported, p.ListRunningSessions().State);
    }

    [Fact]
    public void Material_is_the_user_prompts_and_the_last_agent_message()
    {
        using var home = new TempRoot();
        Rollout(home, IdCli, @"D:\work", "cli", DateTime.Now,
            """{"timestamp":"t","type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"<environment_context>"}]}}""",
            """{"timestamp":"t","type":"event_msg","payload":{"type":"user_message","message":"first ask","images":[]}}""",
            """{"timestamp":"t","type":"event_msg","payload":{"type":"user_message","message":"first ask","images":[]}}""",
            """{"timestamp":"t","type":"event_msg","payload":{"type":"agent_message","message":"working on it"}}""",
            """{"timestamp":"t","type":"event_msg","payload":{"type":"user_message","message":"second ask"}}""",
            """{"timestamp":"t","type":"event_msg","payload":{"type":"agent_message","message":"done: changed a.cs"}}""",
            """{"timestamp":"t","type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"done (item)"}]}}""");
        var p = new CodexProvider(home.Path, null);
        var m = p.ReadSessionMaterial(IdCli).Value!;
        Assert.Equal("", m.Content!.Title);
        Assert.Equal(["first ask", "second ask"], m.Content.Prompts);
        Assert.Equal("done: changed a.cs", m.Content.LastAssistant);
        Assert.EndsWith($"{IdCli}.jsonl", p.FindSessionLog(IdCli).Value);
        Assert.Null(p.FindSessionLog("019a0000-0000-7000-8000-00000000ffff").Value);
        Assert.Null(p.FindSessionLog("*").Value);
    }

    [Fact]
    public void Falls_back_to_the_last_assistant_item_when_there_is_no_agent_message()
    {
        using var home = new TempRoot();
        var path = Rollout(home, IdCli, @"D:\work", "cli", DateTime.Now,
            """{"timestamp":"t","type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"A"},{"type":"output_text","text":"B"}]}}""");
        Assert.Equal("A\nB", CodexRollout.Read(path).LastAssistant);
    }

    [Fact]
    public void Commands_resume_and_start_with_the_found_executable()
    {
        using var home = new TempRoot();
        using var local = new TempRoot();
        var older = local.File(@"OpenAI\Codex\bin\aaa\codex.exe", "");
        var newer = local.File(@"OpenAI\Codex\bin\bbb\codex.exe", "");
        File.SetLastWriteTime(older, DateTime.Now.AddDays(-3));
        var p = new CodexProvider(home.Path, local.Path);
        var onPath = ExecutableLocator.FindOnPath("codex") is not null;
        var exe = onPath ? "codex" : $"& '{newer}'";

        Assert.Equal($"{exe} resume {IdCli}", p.BuildResumeCommand(IdCli, new ToolSettings()).Value);
        Assert.Equal($"{exe} 'Read the brief.'", p.BuildStartCommand(new NewSessionRequest("", @"D:\R\tasks", "Read the brief."), new ToolSettings()).Value);
        Assert.Equal(@$"& 'C:\t\codex.exe' -m o3 resume {IdCli}", p.BuildResumeCommand(IdCli, new ToolSettings { Executable = @"C:\t\codex.exe", ExtraArguments = "-m o3" }).Value);
        Assert.Equal(ProviderReasons.BadSessionId, p.BuildResumeCommand("not-a-uuid", new ToolSettings()).Reason);
        if (!onPath)
        {
            Assert.Equal(newer, p.Detect(null).FoundExecutable);
            Assert.Equal(ProviderReasons.NoExecutable, new CodexProvider(home.Path, null).BuildResumeCommand(IdCli, new ToolSettings()).Reason);
        }
    }
}

public class AntigravityProviderTests
{
    const string Top = "aaaaaaaa-0000-4000-8000-000000000001";
    const string Child = "aaaaaaaa-0000-4000-8000-000000000002";
    const string Old = "aaaaaaaa-0000-4000-8000-000000000003";
    const string Stale = "aaaaaaaa-0000-4000-8000-000000000004";

    sealed class AgyHome : IDisposable
    {
        public readonly TempRoot Home = new();
        public readonly TempRoot Temp = new();
        public readonly FakeProcessIdentity Processes = new();
        public SqliteConnection? Writer;

        public string Db => Path.Combine(Home.Path, "conversation_summaries.db");

        public AntigravityProvider Provider() => new(Home.Path, Processes, Temp.Path);

        /// <summary>A database with agy's columns; with keepOpen the WAL is not checkpointed (rows live only in -wal).</summary>
        public void Create(bool keepOpen, params (string Id, string Title, string Preview, string Modified, string Uris, int Depth)[] rows)
        {
            Writer = new SqliteConnection($"Data Source={Db};Pooling=False");
            Writer.Open();
            Exec("PRAGMA journal_mode=WAL;");
            Exec("CREATE TABLE `conversation_summaries` (`conversation_id` text,`title` text NOT NULL DEFAULT \"\",`preview` text NOT NULL DEFAULT \"\"," +
                 "`step_count` integer NOT NULL DEFAULT 0,`last_modified_time` datetime NOT NULL,`workspace_uris` text NOT NULL,`status` text NOT NULL DEFAULT \"\"," +
                 "`parent_conversation_id` text NOT NULL DEFAULT \"\",`nesting_depth` integer NOT NULL DEFAULT 0,`last_user_input_time` datetime NOT NULL," +
                 "PRIMARY KEY (`conversation_id`))");
            foreach (var r in rows)
            {
                using var cmd = Writer.CreateCommand();
                cmd.CommandText = "INSERT INTO conversation_summaries (conversation_id,title,preview,last_modified_time,workspace_uris,nesting_depth,last_user_input_time) VALUES ($i,$t,$p,$m,$w,$d,$m)";
                cmd.Parameters.AddWithValue("$i", r.Id);
                cmd.Parameters.AddWithValue("$t", r.Title);
                cmd.Parameters.AddWithValue("$p", r.Preview);
                cmd.Parameters.AddWithValue("$m", r.Modified);
                cmd.Parameters.AddWithValue("$w", r.Uris);
                cmd.Parameters.AddWithValue("$d", r.Depth);
                cmd.ExecuteNonQuery();
            }
            if (!keepOpen) { Writer.Dispose(); Writer = null; }
        }

        void Exec(string sql)
        {
            using var cmd = Writer!.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        public void Lock(string id, bool held)
        {
            Home.File($@"presence\{id}.lock", "");
            if (held) Processes.HeldLocks.Add(id + ".lock");
        }

        public void Dispose()
        {
            Writer?.Dispose();
            Home.Dispose();
            Temp.Dispose();
        }
    }

    static byte[] Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return SHA256.HashData(stream);
    }

    static (string, string, string, string, string, int) Row(string id, string title, string preview, DateTimeOffset modified, string uris, int depth = 0) =>
        (id, title, preview, modified.ToString("yyyy-MM-dd HH:mm:ss.fffffffzzz", System.Globalization.CultureInfo.InvariantCulture), uris, depth);

    [Fact]
    public void Running_conversations_are_the_held_locks_of_top_level_rows()
    {
        using var h = new AgyHome();
        var now = DateTimeOffset.Now;
        h.Create(keepOpen: false,
            Row(Top, "標題", "預覽", now, """["file:///D:/%E4%B8%AD%E6%96%87/repo/"]"""),
            Row(Child, "sub", "sub", now, """["file:///D:/x"]""", depth: 1),
            Row(Old, "old", "old", now.AddDays(-10), """["file:///C:/old"]"""));
        h.Lock(Top, held: true);
        h.Lock(Child, held: true);
        h.Lock(Stale, held: false);
        h.Home.File(@"presence\not-a-uuid.lock", "");
        h.Processes.HeldLocks.Add("not-a-uuid.lock");
        var p = h.Provider();

        var running = p.ListRunningSessions();
        Assert.True(running.IsOk);
        Assert.Null(running.Warning);
        var s = Assert.Single(running.Value!);
        Assert.Equal((ToolIds.Antigravity, Top, @"D:\中文\repo", "agy-aaaaaaaa"), (s.Tool, s.SessionId, s.Cwd, s.Name));
        Assert.Equal(running.Value!.Select(x => x.SessionId), p.ListSessionsToRecord(DateTime.Now).Value!.Select(x => x.SessionId));

        Assert.Equal([Top], p.ListSessionsSince(DateTime.Now.AddDays(-1)).Value!.Select(x => x.SessionId).ToArray());
        Assert.Equal(2, p.ListSessionsSince(DateTime.MinValue).Value!.Count);
        Assert.Equal(p.DatabasePath, p.FindSessionLog(Top).Value);
        Assert.Null(p.FindSessionLog(Child).Value);
        var m = p.ReadSessionMaterial(Top).Value!;
        Assert.Equal(("標題", "預覽"), (m.Content!.Title, m.Content.LastAssistant));
        Assert.Empty(m.Content.Prompts);
        Assert.Equal("", p.ReadSessionMaterial(Old).Value!.Content!.LastAssistant);    // a preview equal to the title adds nothing
    }

    [Fact]
    public void Rows_still_in_the_wal_are_read_and_the_original_is_left_alone()
    {
        using var h = new AgyHome();
        h.Create(keepOpen: true, Row(Top, "t", "p", DateTimeOffset.Now, """["file:///D:/w"]"""));
        Assert.True(File.Exists(h.Db + "-wal"));
        var before = Hash(h.Db);
        var p = h.Provider();
        Assert.Equal([Top], p.ListSessionsSince(DateTime.MinValue).Value!.Select(s => s.SessionId).ToArray());
        Assert.Equal(before, Hash(h.Db));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(h.Temp.Path, "AgentBoard")));   // the private copy is gone
    }

    [Fact]
    public void An_unreadable_database_means_no_sessions_and_a_warning()
    {
        using var h = new AgyHome();
        h.Home.File("conversation_summaries.db", "this is not a database");
        h.Lock(Top, held: true);
        var p = h.Provider();
        var since = p.ListSessionsSince(DateTime.MinValue);
        Assert.True(since.IsOk);
        Assert.Empty(since.Value!);
        Assert.StartsWith(ProviderReasons.ReadFailed + ":", since.Warning);
        var running = p.ListRunningSessions();      // the lock still says running; the folder is just unknown
        Assert.Equal("", Assert.Single(running.Value!).Cwd);
        Assert.NotNull(running.Warning);
    }

    [Fact]
    public void Commands_resume_and_start()
    {
        using var h = new AgyHome();
        var p = h.Provider();
        var exe = ExecutableLocator.FindOnPath("agy") is not null;
        var settings = new ToolSettings { Executable = @"C:\agy\agy.exe", ExtraArguments = "--dangerously-skip-permissions" };
        Assert.Equal($@"& 'C:\agy\agy.exe' --dangerously-skip-permissions --conversation {Top}", p.BuildResumeCommand(Top, settings).Value);
        Assert.Equal(@"& 'C:\agy\agy.exe' -i 'Read the brief at D:\R\tasks\X.brief.md and follow it.'",
            p.BuildStartCommand(new NewSessionRequest("", "", @"Read the brief at D:\R\tasks\X.brief.md and follow it."), new ToolSettings { Executable = @"C:\agy\agy.exe" }).Value);
        Assert.Equal(ProviderReasons.BadSessionId, p.BuildResumeCommand("abc", settings).Reason);
        if (exe) Assert.Equal($"agy --conversation {Top}", p.BuildResumeCommand(Top, new ToolSettings()).Value);
        else Assert.Equal(ProviderReasons.NoExecutable, p.BuildResumeCommand(Top, new ToolSettings()).Reason);
    }

    [Fact]
    public void Lock_probe_sees_a_file_held_open_by_someone_else()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempRoot();
        var path = root.File("x.lock", "content");
        var identity = new WindowsProcessIdentity();
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            Assert.True(identity.IsLockHeld(path));
        Assert.False(identity.IsLockHeld(path));
        Assert.False(identity.IsLockHeld(Path.Combine(root.Path, "missing.lock")));
        Assert.Equal("content", File.ReadAllText(path));
    }
}

public class CapabilityStateTests
{
    const string CodexId = "019a0000-0000-7000-8000-000000000001";

    static PmTask Task(string? sid, string tool)
    {
        var t = PmTask.Create("T");
        if (sid is not null) t.Session = TaskSession.Create(sid, "n", "", "", "", tool);
        return t;
    }

    [Fact]
    public void Run_state_follows_the_tool_capabilities()
    {
        using var home = new TempRoot();
        var providers = ProviderRegistry.CreateDefault(home.Path, new FakeProcessIdentity());
        var running = new RunningSessions([new AgentSession("claude", "c-1", "", "", "", null), new AgentSession("antigravity", "a-1", "", "", "", null),
            new AgentSession("codex", CodexId, "", "", "", null)]);

        Assert.Equal(RunState.Running, BoardRules.StateOf(Task("c-1", "claude"), running, providers));
        Assert.Equal(RunState.Closed, BoardRules.StateOf(Task("c-2", "claude"), running, providers));
        Assert.Equal(RunState.Running, BoardRules.StateOf(Task("a-1", "antigravity"), running, providers));
        Assert.Equal(RunState.Unknown, BoardRules.StateOf(Task(CodexId, "codex"), running, providers));     // even if listed
        Assert.Equal(RunState.Unknown, BoardRules.StateOf(Task("x", "opencode"), running, providers));
        Assert.Equal(RunState.Unknown, BoardRules.StateOf(Task("x", "whatever"), running, providers));
        Assert.Equal(RunState.NotOpened, BoardRules.StateOf(Task(null, "claude"), running, providers));
        Assert.Equal(RunState.NotOpened, BoardRules.StateOf(Task("", "claude"), running, providers));

        Assert.True(BoardRules.CanTick(RunState.Unknown));
        Assert.True(BoardRules.CanTick(RunState.Closed));
        Assert.False(BoardRules.CanTick(RunState.Running));
        Assert.True(BoardRules.CanTick(RunState.NotOpened));                // ticked, it gets a new session
    }

    [Fact]
    public void Running_collection_skips_tools_that_cannot_detect_and_keeps_warnings()
    {
        var fake = new FakeProvider("claude", [new AgentSession("claude", "c-1", "", "", "", null)]);
        var blind = new FakeProvider("codex", [new AgentSession("codex", "x-1", "", "", "", null)]) { Capabilities = new(true, false, true, true, false) };
        var running = RunningSessions.Collect([fake, blind]);
        Assert.True(running.Contains("claude", "c-1"));
        Assert.False(running.Contains("codex", "x-1"));
        Assert.Empty(running.Warnings);
    }
}

public class StartWithoutPresetIdTests
{
    static (TempRoot Root, TaskStore Store, string Work) Setup()
    {
        var root = new TempRoot();
        var store = new TaskStore(root.Path);
        var t = PmTask.Create("QA00000101", "mail", "pending");
        t.Ticket = "QA00000101";
        store.Save(t);
        return (root, store, root.Dir("work"));
    }

    static FakeProvider Blind() => new("codex", []) { Capabilities = new(true, false, true, true, false) };

    [Fact]
    public async Task The_new_session_in_that_folder_is_found_and_attached()
    {
        var (root, store, work) = Setup();
        using var _ = root;
        var provider = Blind();
        provider.Known.Add(new AgentSession("codex", "old-1", work, "codex-old", "", null));          // existed before: ignored
        var launcher = new CallbackLauncher(() =>
        {
            lock (provider.Known)
            {
                provider.Known.Add(new AgentSession("codex", "other-1", @"D:\elsewhere", "codex-other", "", null));   // other folder: ignored
                provider.Known.Add(new AgentSession("codex", "new-1", work + "\\", "codex-new", "", DateTimeOffset.Now.ToUnixTimeMilliseconds()));
            }
        });
        var plan = StartTaskPlanner.Plan(store, "QA00000101", work, provider, AppSettings.CreateDefault(), "brief {{ticket}}", launcher);
        Assert.Equal("", plan.SessionId);
        Assert.Equal($"OPEN QA00000101 | {work} | ", plan.ScriptLines().First());

        var outcome = Assert.Single(await StartTaskPlanner.ExecuteAsync([plan], [], PaneLayout.Tabs, PaneTarget.NewWindow, store, launcher, new ProviderRegistry([provider]),
            TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(50), CancellationToken.None));

        Assert.Equal("new-1", outcome.SessionId);
        var t = store.Load("QA00000101")!;
        Assert.Equal(("active", "new-1", "codex-new", "codex", work), (t.Status, t.Session!.SessionId, t.Session.Name, t.Session.Tool, t.Cwd));
        Assert.Equal("brief QA00000101", File.ReadAllText(plan.BriefPath));
    }

    [Fact]
    public async Task Nothing_found_leaves_the_task_active_without_a_session()
    {
        var (root, store, work) = Setup();
        using var _ = root;
        var provider = Blind();
        var launched = 0;
        var launcher = new CallbackLauncher(() => launched++);
        var plan = StartTaskPlanner.Plan(store, "QA00000101", work, provider, AppSettings.CreateDefault(), "brief", launcher);

        var outcome = Assert.Single(await StartTaskPlanner.ExecuteAsync([plan], [], PaneLayout.Tabs, PaneTarget.NewWindow, store, launcher, new ProviderRegistry([provider]),
            TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(50), CancellationToken.None));

        Assert.Null(outcome.SessionId);
        Assert.Equal(1, launched);
        var t = store.Load("QA00000101")!;
        Assert.Equal(("active", work), (t.Status, t.Cwd));
        Assert.Null(t.Session);
        Assert.True(File.Exists(plan.BriefPath));     // the next save attaches the session by the ticket in the brief
    }

    /// <summary>Tasks QA00000101..n, pending, each with its ticket.</summary>
    static void More(TaskStore store, int count)
    {
        for (var i = 2; i <= count; i++)
        {
            var t = PmTask.Create($"QA0000010{i}", "mail", "pending");
            t.Ticket = t.Id;
            store.Save(t);
        }
    }

    [Fact]
    public async Task Several_new_sessions_in_one_launch_are_told_apart_by_folder_and_never_shared()
    {
        var (root, store, work) = Setup();
        using var _ = root;
        More(store, 4);
        var other = root.Dir("other");
        var codex = Blind();
        var claude = new FakeProvider(ToolIds.Claude, []);                 // a preset id: attached at once
        var providers = new ProviderRegistry([codex, claude]);
        var launcher = new CallbackLauncher(() =>
        {
            lock (codex.Known)
            {
                var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
                codex.Known.Add(new AgentSession("codex", "in-work", work, "codex-a", "", now));        // two codex tasks share work: not told apart
                codex.Known.Add(new AgentSession("codex", "in-other", other, "codex-b", "", now));
            }
        });
        StartPlan Plan(string id, string cwd, IAgentProvider p) => StartTaskPlanner.Plan(store, id, cwd, p, AppSettings.CreateDefault(), "brief {{ticket}}", launcher, "g-" + id);
        var plans = new[] { Plan("QA00000101", work, codex), Plan("QA00000102", work, codex), Plan("QA00000103", other, codex), Plan("QA00000104", work, claude) };
        var resumed = new PaneSpec("old", work, "fake --resume old");

        var outcomes = await StartTaskPlanner.ExecuteAsync(plans, [resumed], PaneLayout.Grid, PaneTarget.NewWindow, store, launcher, providers,
            TimeSpan.FromMilliseconds(600), TimeSpan.FromMilliseconds(50), CancellationToken.None);

        // One launch: the resumed pane first, then the new ones in the order of the plans.
        var panes = Assert.Single(launcher.Launched);
        Assert.Equal(["old", "QA00000101", "QA00000102", "QA00000103", "QA00000104"], panes.Select(p => p.Title).ToArray());
        Assert.Equal(new[] { "", "", "in-other", "g-QA00000104" }, outcomes.Select(o => o.SessionId ?? "").ToArray());
        foreach (var id in new[] { "QA00000101", "QA00000102" })
        {
            var t = store.Load(id)!;
            Assert.Equal(("active", work), (t.Status, t.Cwd));
            Assert.Null(t.Session);                                         // "in-work" went to neither of them
        }
        Assert.Equal(("active", "in-other", "codex"), (store.Load("QA00000103")!.Status, store.Load("QA00000103")!.Session!.SessionId, store.Load("QA00000103")!.Session!.Tool));
        Assert.Equal(("active", "g-QA00000104", "claude"), (store.Load("QA00000104")!.Status, store.Load("QA00000104")!.Session!.SessionId, store.Load("QA00000104")!.Session!.Tool));
        Assert.All(plans, p => Assert.True(File.Exists(p.BriefPath)));
    }
}

public class ProviderPaneCommandTests
{
    const string A = "019a0000-0000-7000-8000-00000000000a";
    const string B = "aaaaaaaa-0000-4000-8000-00000000000b";

    [Fact]
    public void Codex_and_agy_panes_in_grid_and_tabs()
    {
        using var home = new TempRoot();
        var registry = ProviderRegistry.CreateDefault(home.Path, new FakeProcessIdentity());
        var codex = registry.Get(ToolIds.Codex)!.BuildResumeCommand(A, new ToolSettings { Executable = @"C:\c\codex.exe" }).Value!;
        var agy = registry.Get(ToolIds.Antigravity)!.BuildResumeCommand(B, new ToolSettings { Executable = @"C:\a\agy.exe", ExtraArguments = "--dangerously-skip-permissions" }).Value!;
        var panes = new[] { new PaneSpec("codex-019a0000", @"D:\w1", codex), new PaneSpec("agy-aaaaaaaa", @"D:\w2\", agy) };
        var p1 = $"--title \"codex-019a0000\" -d \"D:\\w1\" pwsh -NoLogo -NoExit -Command \"& 'C:\\c\\codex.exe' resume {A}\"";
        var p2 = $"--title \"agy-aaaaaaaa\" -d \"D:\\w2\\.\" pwsh -NoLogo -NoExit -Command \"& 'C:\\a\\agy.exe' --dangerously-skip-permissions --conversation {B}\"";
        Assert.Equal($"nt {p1} ; sp -V {p2}", WindowsTerminalCommand.Arguments(panes, PaneLayout.Grid));
        Assert.Equal($"nt {p1} ; nt {p2}", WindowsTerminalCommand.Arguments(panes, PaneLayout.Tabs));
    }
}
