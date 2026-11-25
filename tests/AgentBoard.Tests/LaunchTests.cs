using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

public class WindowsTerminalCommandTests
{
    static PaneSpec P(int i) => new($"t{i}", $@"D:\w{i}", $"claude --resume s{i}");

    static string Pane(int i) => $"--title \"t{i}\" -d \"D:\\w{i}\" pwsh -NoLogo -NoExit -Command \"claude --resume s{i}\"";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Grid_splits_four_panes_per_tab(int count)
    {
        var expected = new[]
        {
            $"nt {Pane(0)}",
            $"nt {Pane(0)} ; sp -V {Pane(1)}",
            $"nt {Pane(0)} ; sp -V {Pane(1)} ; sp -H {Pane(2)}",
            $"nt {Pane(0)} ; sp -V {Pane(1)} ; sp -H {Pane(2)} ; mf left ; sp -H {Pane(3)}",
            $"nt {Pane(0)} ; sp -V {Pane(1)} ; sp -H {Pane(2)} ; mf left ; sp -H {Pane(3)} ; nt {Pane(4)}",
        }[count - 1];
        Assert.Equal(expected, WindowsTerminalCommand.Arguments(Enumerable.Range(0, count).Select(P).ToList(), PaneLayout.Grid));
    }

    [Fact]
    public void Tabs_open_one_tab_each()
    {
        Assert.Equal($"nt {Pane(0)} ; nt {Pane(1)} ; nt {Pane(2)}", WindowsTerminalCommand.Arguments([P(0), P(1), P(2)], PaneLayout.Tabs));
    }

    [Fact]
    public void Titles_are_sanitised_and_a_trailing_backslash_is_neutralised()
    {
        Assert.Equal("--title \"a_b_c\" -d \"D:\\.\" pwsh -NoLogo -NoExit -Command \"x\"", WindowsTerminalCommand.Pane(new PaneSpec("a\"b;c", "D:\\", "x")));
    }

    [Fact]
    public void Every_pane_stays_open()
    {
        Assert.Contains("pwsh -NoLogo -NoExit -Command", WindowsTerminalCommand.Pane(P(0)));
        var launcher = new DryRunTerminalLauncher(new WindowsTerminalDescriber());
        launcher.Launch([P(0)], PaneLayout.Grid);
        Assert.Equal(["wt nt " + Pane(0)], launcher.Described);
    }
}

public class RestorePlannerTests
{
    const string CodexId = "019a2b3c-4d5e-7f60-8a9b-0c1d2e3f4a5b";

    sealed class Fixture : IDisposable
    {
        public readonly TempRoot Root = new();
        public readonly TempRoot Home = new();
        public readonly TaskStore Store;
        public readonly ProviderRegistry Providers;

        public Fixture()
        {
            Store = new TaskStore(Root.Path);
            Providers = ProviderRegistry.CreateDefault(Home.Path, new FakeProcessIdentity());
        }

        public string Work(string name) => Root.Dir("work", name);

        public void Task(string id, string status, string createdAt, string? sid, string cwd, string tool = "", string name = "n")
        {
            var t = PmTask.Create(id, "session", status);
            t.CreatedAt = createdAt;
            t.Cwd = cwd;
            if (sid is not null)
            {
                t.Session = TaskSession.Create(sid, name, "", "", "", tool);
                if (tool.Length == 0) t.Session.Json.Remove("tool");
            }
            Store.Save(t);
        }

        public void Transcript(string sid) => Home.File($@".claude\projects\D--x\{sid}.jsonl", "");

        public RestorePlan Plan(IReadOnlyList<string>? ids, RunningSessions? running = null, ITerminalLauncher? terminal = null, PaneLayout layout = PaneLayout.Grid)
        {
            // An explicit Codex path keeps the test independent of whether codex is installed on this machine.
            var settings = AppSettings.CreateDefault();
            settings.For(ToolIds.Codex).Executable = @"C:\tools\codex.exe";
            return RestorePlanner.Plan(Store, ids, layout, Providers, settings, running ?? RunningSessions.Empty, terminal ?? new WindowsTerminalDescriber());
        }

        public void Dispose() { Root.Dispose(); Home.Dispose(); }
    }

    [Fact]
    public void Skip_reasons_follow_restore_ps1()
    {
        using var f = new Fixture();
        var w = f.Work("ok");
        f.Task("OK", "active", "2026-11-20 10:00", "ok-1", w, name: "ok-name");
        f.Task("PEND", "pending", "2026-11-20 10:00", null, w);
        f.Task("BAD", "active", "2026-11-20 10:00", "bad id!", w);
        f.Task("RUN", "active", "2026-11-20 10:00", "run-1", w);
        f.Task("NOCWD", "active", "2026-11-20 10:00", "nocwd-1", Path.Combine(f.Root.Path, "gone"));
        f.Task("NOLOG", "active", "2026-11-20 10:00", "nolog-1", w);
        f.Task("CODEX", "active", "2026-11-20 10:00", CodexId, w, tool: "codex");
        f.Task("CXBAD", "active", "2026-11-20 10:00", "cx-1", w, tool: "codex");
        f.Task("OPENC", "active", "2026-11-20 10:00", CodexId, w, tool: "opencode");
        f.Home.File($@".codex\sessions\2026\11\20\rollout-2026-11-20T10-00-00-{CodexId}.jsonl", "{}");
        f.Task("ODD", "active", "2026-11-20 10:00", "odd-1", w, tool: "something");
        foreach (var sid in new[] { "ok-1", "run-1", "nocwd-1" }) f.Transcript(sid);
        // The codex session is listed as running too, but Codex cannot detect running sessions, so it is not skipped.
        var running = new RunningSessions([new AgentSession("claude", "run-1", "", "", "", null), new AgentSession("codex", CodexId, "", "", "", null)]);

        var plan = f.Plan(["OK,PEND", " BAD , RUN", "NOCWD", "NOLOG", "CODEX,CXBAD,OPENC", "ODD", "MISSING"], running);

        // UNKNOWN comes while the ids are looked up, before any OPEN/SKIP line.
        Assert.Equal(
        [
            "UNKNOWN MISSING",
            $"OPEN OK | ok-name | {w} | ok-1",
            "SKIP PEND | no-session",
            "SKIP BAD | bad-session-id",
            "SKIP RUN | already-running",
            "SKIP NOCWD | cwd-missing",
            "SKIP NOLOG | transcript-missing",
            $"OPEN CODEX | n | {w} | {CodexId}",
            "SKIP CXBAD | bad-session-id",
            "SKIP OPENC | tool-not-supported",
            "SKIP ODD | unknown-tool",
            $"COMMAND wt nt --title \"ok-name\" -d \"{w}\" pwsh -NoLogo -NoExit -Command \"claude --resume ok-1\" ; " +
                $"sp -V --title \"n\" -d \"{w}\" pwsh -NoLogo -NoExit -Command \"& 'C:\\tools\\codex.exe' resume {CodexId}\"",
        ], plan.ScriptLines());
    }

    [Fact]
    public void Default_selection_is_every_active_task_with_a_session_oldest_first()
    {
        using var f = new Fixture();
        var w = f.Work("a");
        f.Task("B", "active", "2026-11-20 12:00", "b-1", w, name: "b");
        f.Task("A", "active", "2026-11-19 09:00", "a-1", w, name: "a");
        f.Task("D", "done", "2026-11-18 09:00", "d-1", w);
        f.Task("P", "pending", "2026-11-18 09:00", null, w);
        f.Task("N", "active", "2026-11-18 09:00", null, w);        // active, not opened yet: only opened when ticked
        foreach (var sid in new[] { "a-1", "b-1", "d-1" }) f.Transcript(sid);

        var plan = f.Plan(null, layout: PaneLayout.Tabs);

        Assert.Equal(["A", "B"], plan.Open.Select(t => t.Id).ToArray());
        Assert.Equal($"wt nt --title \"a\" -d \"{w}\" pwsh -NoLogo -NoExit -Command \"claude --resume a-1\" ; nt --title \"b\" -d \"{w}\" pwsh -NoLogo -NoExit -Command \"claude --resume b-1\"", plan.Command);
    }

    [Fact]
    public void Nothing_to_open_and_unsupported_terminals_are_reported()
    {
        using var f = new Fixture();
        Assert.Equal(["NOTHING-TO-OPEN"], f.Plan(null).ScriptLines());

        var w = f.Work("a");
        f.Task("A", "active", "2026-11-19 09:00", "a-1", w);
        f.Transcript("a-1");
        var plan = f.Plan(null, terminal: new UnsupportedTerminalLauncher());
        Assert.Equal(LaunchReasons.TerminalUnsupported, plan.Error);
        Assert.Null(plan.Command);
    }
}

public class StartTaskTests
{
    const string Template = "# {{subject}}\n- {{ticket}} {{FROM}} {{date}} {{category}}/{{brand}} {{threadId}} {{unknown}}\n\n{{summary}}\n";

    static (TempRoot Root, TaskStore Store, ProviderRegistry Providers) Setup()
    {
        var root = new TempRoot();
        var store = new TaskStore(root.Path);
        var t = PmTask.Create("QA00000101", "mail", "pending");
        t.Ticket = "QA00000101";
        t.Title = "主題";
        t.Category = "WEB";
        t.Brand = "ACM";
        t.Mail = MailInfo.Create("1a1e", "QA00000101 - 主旨", "a@example.com", "2026-11-16", "摘要");
        store.Save(t);
        var active = PmTask.Create("S-1", "session", "active");
        active.Session = TaskSession.Create("x-1", "n", "", "", "", "claude");
        store.Save(active);
        return (root, store, ProviderRegistry.CreateDefault(root.Path, new FakeProcessIdentity()));
    }

    [Fact]
    public void Plan_builds_the_start_task_command()
    {
        var (root, store, providers) = Setup();
        using var _ = root;
        var cwd = root.Dir("work", "repo") + "\\";
        // autoStartBrief: the session is told to follow the brief at once.
        var plan = StartTaskPlanner.Plan(store, "QA00000101", cwd, providers.Get("claude"), new AppSettings { AutoStartBrief = true }, Template, new WindowsTerminalDescriber(), "g-1");

        Assert.Null(plan.Error);
        Assert.True(plan.AutoStart);
        var dir = cwd.TrimEnd('\\') + "\\";
        var tasks = Path.Combine(root.Path, "tasks");
        Assert.Equal(
        [
            $"OPEN QA00000101 | {dir} | g-1",
            $"COMMAND wt nt --title \"QA00000101\" -d \"{dir}.\" pwsh -NoLogo -NoExit -Command \"claude --add-dir {tasks} --session-id g-1 'Read the task brief at {tasks}\\QA00000101.brief.md and follow it.'\"",
        ], plan.ScriptLines());
        Assert.Equal("# QA00000101 - 主旨\n- QA00000101 a@example.com 2026-11-16 WEB/ACM 1a1e {{unknown}}\n\n摘要\n", plan.Brief);

        // The default: the session only opens (no prompt) and waits; the brief is the same.
        var waiting = StartTaskPlanner.Plan(store, "QA00000101", cwd, providers.Get("claude"), AppSettings.CreateDefault(), Template, new WindowsTerminalDescriber(), "g-1");
        Assert.False(waiting.AutoStart);
        Assert.Equal(
        [
            $"OPEN QA00000101 | {dir} | g-1",
            $"COMMAND wt nt --title \"QA00000101\" -d \"{dir}.\" pwsh -NoLogo -NoExit -Command \"claude --add-dir {tasks} --session-id g-1\"",
        ], waiting.ScriptLines());
        Assert.Equal(plan.Brief, waiting.Brief);
    }

    [Fact]
    public async Task Execute_writes_the_brief_and_activates_the_task()
    {
        var (root, store, providers) = Setup();
        using var _ = root;
        var cwd = root.Dir("work");
        var terminal = new DryRunTerminalLauncher(new WindowsTerminalDescriber());
        var plan = StartTaskPlanner.Plan(store, "QA00000101", cwd, providers.Get("claude"), AppSettings.CreateDefault(), Template, terminal, "g-2");
        var outcome = Assert.Single(await StartTaskPlanner.ExecuteAsync([plan], [], PaneLayout.Tabs, PaneTarget.NewWindow, store, terminal, providers,
            TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), CancellationToken.None));

        Assert.Equal("g-2", outcome.SessionId);

        Assert.Equal([plan.Command], terminal.Described);
        Assert.False(Json.HasBom(plan.BriefPath));
        Assert.Equal(plan.Brief, File.ReadAllText(plan.BriefPath));
        var t = store.Load("QA00000101")!;
        Assert.Equal("active", t.Status);
        Assert.Equal(cwd, t.Cwd);
        Assert.Equal("g-2", t.Session!.SessionId);
        Assert.Equal("QA00000101", t.Session.Name);
        Assert.Equal("claude", t.Session.Tool);
    }

    [Fact]
    public void Errors_follow_start_task_ps1()
    {
        var (root, store, providers) = Setup();
        using var _ = root;
        var claude = providers.Get("claude");
        var work = root.Dir("work");
        string? Err(string id, string? cwd, IAgentProvider? p = null) =>
            StartTaskPlanner.Plan(store, id, cwd, p ?? claude, AppSettings.CreateDefault(), Template, new WindowsTerminalDescriber()).Error;

        Assert.Equal("unknown-task", Err("NOPE", work));
        Assert.Equal("not-pending", Err("S-1", work));                     // active with a session
        var started = PmTask.Create("QA00000102", "mail", "active");      // active without one: started on the board
        store.Save(started);
        Assert.Null(Err("QA00000102", work));
        store.Save(PmTask.Create("QA00000103", "mail", "done"));
        Assert.Equal("not-pending", Err("QA00000103", work));
        Assert.Equal("no-cwd", Err("QA00000101", null));
        Assert.Equal("cwd-missing", Err("QA00000101", Path.Combine(work, "gone")));
        Assert.Equal("tool-not-supported", Err("QA00000101", work, providers.Get("opencode")));

        using var spaced = new TempRoot();
        var spacedRoot = Path.Combine(spaced.Path, "with space");
        Assert.Equal("bad-root", StartTaskPlanner.Plan(new TaskStore(spacedRoot), "QA00000101", work, claude, AppSettings.CreateDefault(), Template, new WindowsTerminalDescriber()).Error);
    }

    [Fact]
    public async Task Only_the_session_named_to_replace_lets_a_task_that_has_one_start_again()
    {
        var (root, store, providers) = Setup();
        using var _ = root;
        var work = root.Dir("work");
        StartPlan Plan(string? replace) =>
            StartTaskPlanner.Plan(store, "S-1", work, providers.Get("claude"), AppSettings.CreateDefault(), Template, new WindowsTerminalDescriber(), "g-4", replaceSessionId: replace);

        Assert.Equal("not-pending", Plan(null).Error);                       // the default, as start-task.ps1
        Assert.Equal("not-pending", Plan("x-2").Error);                      // it holds another session
        var plan = Plan("x-1");
        Assert.Null(plan.Error);
        var terminal = new DryRunTerminalLauncher(new WindowsTerminalDescriber());
        var outcome = Assert.Single(await StartTaskPlanner.ExecuteAsync([plan], [], PaneLayout.Tabs, PaneTarget.NewWindow, store, terminal, providers,
            TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), CancellationToken.None));

        Assert.Equal("g-4", outcome.SessionId);
        var t = store.Load("S-1")!;
        Assert.Equal(("active", work, "g-4", "claude"), (t.Status, t.Cwd, t.Session!.SessionId, t.Session.Tool));   // the new session replaces x-1
    }

    [Fact]
    public void Brief_subject_falls_back_to_the_title()
    {
        var t = PmTask.Create("X", "mail", "pending");
        t.Title = "只有主題";
        Assert.Equal("只有主題||", BriefTemplate.Render(t, "{{subject}}|{{from}}|{{summary}}"));
    }
}

public class BoardRulesTests
{
    [Fact]
    public void Titles_folders_and_restore_status()
    {
        var t = PmTask.Create("X");
        Assert.Null(BoardRules.TitleOf(t));
        t.Session = TaskSession.Create("s", "session-name", "", "", "", "claude");
        Assert.Equal("session-name", BoardRules.TitleOf(t));
        Assert.Equal("active", BoardRules.RestoreStatus(t));
        t.Session = null;
        Assert.Equal("pending", BoardRules.RestoreStatus(t));
        Assert.Equal(@"Work\demo-app", BoardRules.ShortFolder(@"D:\Work\demo-app\"));
        Assert.Equal("a b", BoardRules.OneLine(" a \n b "));
        Assert.Equal(300, BoardRules.OneLine(new string('x', 400)).Length);
    }

    [Fact]
    public void Lists_sort_like_manager_ps1()
    {
        PmTask Make(string id, string status, string updated, string? last = null, string? mailDate = null)
        {
            var t = PmTask.Create(id, "session", status);
            t.UpdatedAt = updated;
            if (last is not null) t.Session = TaskSession.Create(id, id, last, "", "", "claude");
            if (mailDate is not null) t.Mail = MailInfo.Create(id, id, "", mailDate);
            return t;
        }
        var all = new[]
        {
            Make("a1", "active", "2026-01-01 00:00", "2026-11-20 10:00"),
            Make("a2", "ACTIVE", "2026-01-02 00:00", "2026-11-20 12:00"),
            Make("p1", "pending", "x", mailDate: "2026-11-10"),
            Make("p2", "pending", "x", mailDate: "2026-11-19"),
            Make("d1", "done", "2026-11-01 00:00"),
            Make("d2", "done", "2026-11-05 00:00"),
        };
        Assert.Equal(["a2", "a1"], BoardRules.Active(all).Select(t => t.Id).ToArray());
        Assert.Equal(["p2", "p1"], BoardRules.Pending(all).Select(t => t.Id).ToArray());
        Assert.Equal(["d2", "d1"], BoardRules.Done(all).Select(t => t.Id).ToArray());
    }

    [Fact]
    public void Folder_choices_are_the_cwd_then_the_candidates()
    {
        var t = PmTask.Create("X", "mail", "pending");
        t.Cwd = @"D:\a";
        t.CwdCandidates = [@"D:\a", @"D:\b", ""];
        Assert.Equal([@"D:\a", @"D:\b"], BoardRules.FolderChoices(t));
    }
}
