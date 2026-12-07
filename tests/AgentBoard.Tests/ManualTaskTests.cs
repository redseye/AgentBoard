using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>Tasks added by hand: ids, ticket rules, duplicate refusal, the stored shape.</summary>
public class ManualTaskTests
{
    internal static readonly DateTime Now = new(2026, 11, 22, 10, 20, 9);

    internal static ManualTasks.Draft Draft(string title = "自己加的任務", string ticket = "", string category = "", string brand = "", string cwd = "",
        string description = "要做的事") => new(title, ticket, category, brand, cwd, [], description);

    [Theory]
    [InlineData("QA00000601", true)]
    [InlineData("ABC-123_x", true)]
    [InlineData("a", true)]
    [InlineData("CONSOLE", true)]
    [InlineData("1234567890123456789012345678901234567890", true)]      // 40 characters
    [InlineData("12345678901234567890123456789012345678901", false)]    // 41
    [InlineData("", false)]
    [InlineData("has space", false)]
    [InlineData("單號1", false)]
    [InlineData("a.b", false)]
    [InlineData("..\\x", false)]
    [InlineData("CON", false)]                                         // Windows device names cannot be file names
    [InlineData("nul", false)]
    [InlineData("COM1", false)]
    public void Ticket_rules(string ticket, bool valid) => Assert.Equal(valid, ManualTasks.IsValidTicket(ticket));

    [Fact]
    public void A_ticket_becomes_the_id_and_the_file_has_the_manual_shape()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        var work = root.Dir("work");
        var r = ManualTasks.Create(store, new ManualTasks.Draft(" 自己加的任務 ", " ABC-7 ", "WEB", "ACM", work, [work, "", work], "第一行\r\n第二行\n"), Now);

        Assert.Null(r.Error);
        var path = store.PathOf("ABC-7");
        var t = store.Load("ABC-7")!;
        Assert.Equal(("ABC-7", "pending", "manual", "ABC-7", "自己加的任務", "WEB", "ACM", work),
            (t.Id, t.Status, t.Source, t.Ticket, t.Title, t.Category, t.Brand, t.Cwd));
        Assert.Equal("第一行\n第二行", t.Description);
        Assert.Equal([work], t.CwdCandidates);
        Assert.True(t.Json.ContainsKey("mail") && t.Json["mail"] is null);
        Assert.True(t.Json.ContainsKey("session") && t.Json["session"] is null);
        Assert.Equal("2026-11-22 10:20", t.CreatedAt);
        Assert.True(t.IsManual);
        Assert.Equal(["id", "status", "source", "ticket", "title", "category", "brand", "cwd", "mail", "session", "progress", "next", "lastPrompt",
            "createdAt", "updatedAt", "recordedAt", "cwdCandidates", "description"], t.Json.Select(p => p.Key).ToArray());
        Assert.False(Json.HasBom(path));
        Assert.Equal([path], Directory.GetFiles(store.TasksDir));          // no temp file left behind
    }

    [Fact]
    public void Without_a_ticket_the_id_is_T_and_the_time_with_a_suffix_when_taken()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        var ids = Enumerable.Range(0, 3).Select(_ => ManualTasks.Create(store, Draft(), Now).Task!.Id).ToArray();
        Assert.Equal(["T-20261122102009", "T-20261122102009-2", "T-20261122102009-3"], ids);
        var t = store.Load(ids[0])!;
        Assert.Equal(("", "OTHER", "", ""), (t.Ticket, t.Category, t.Brand, t.Cwd));
        Assert.Empty(t.CwdCandidates);
    }

    [Fact]
    public void An_existing_id_or_ticket_is_refused_and_nothing_is_overwritten()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        var active = root.File(@"tasks\QA00000601.json", """{ "id": "QA00000601", "status": "active", "title": "既有任務", "session": { "sessionId": "s-1" } }""");
        var carrier = root.File(@"tasks\S-abc.json", """{ "id": "S-abc", "status": "done", "ticket": "XY-1", "title": "帶著單號" }""");
        var broken = root.File(@"tasks\BROKEN-1.json", "{ not json");
        var before = new[] { active, carrier, broken }.Select(File.ReadAllText).ToArray();

        var r = ManualTasks.Create(store, Draft(ticket: "QA00000601"), Now);
        Assert.Equal((ManualTasks.Exists, "QA00000601", "active"), (r.Error, r.Existing!.Id, r.Existing.Status));
        Assert.Equal(ManualTasks.Exists, ManualTasks.Create(store, Draft(ticket: "qa00000601"), Now).Error);     // case does not matter

        r = ManualTasks.Create(store, Draft(ticket: "XY-1"), Now);
        Assert.Equal((ManualTasks.Exists, "S-abc"), (r.Error, r.ExistingId));
        Assert.False(File.Exists(store.PathOf("XY-1")));

        r = ManualTasks.Create(store, Draft(ticket: "BROKEN-1"), Now);
        Assert.Equal((ManualTasks.Exists, "BROKEN-1"), (r.Error, r.ExistingId));
        Assert.Null(r.Existing);

        Assert.Equal(before, new[] { active, carrier, broken }.Select(File.ReadAllText).ToArray());
        Assert.Equal(3, Directory.GetFiles(store.TasksDir).Length);
    }

    [Fact]
    public void Title_ticket_and_folder_are_checked_before_anything_is_written()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        Assert.Equal(ManualTasks.TitleRequired, ManualTasks.Create(store, Draft(title: "  "), Now).Error);
        Assert.Equal(ManualTasks.BadTicket, ManualTasks.Create(store, Draft(ticket: "bad ticket"), Now).Error);
        Assert.Equal(ManualTasks.CwdMissing, ManualTasks.Create(store, Draft(cwd: Path.Combine(root.Path, "gone")), Now).Error);
        Assert.False(Directory.Exists(store.TasksDir));
    }

    [Fact]
    public void SaveNew_never_replaces_a_file()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        store.Save(PmTask.Create("X-1"));
        Assert.Throws<IOException>(() => store.SaveNew(PmTask.Create("X-1", "manual", "pending")));
        Assert.Equal("active", store.Load("X-1")!.Status);
    }

    internal static RepoConfig RealShapedConfig(string a = @"D:\a", string b = @"D:\b", string c = @"D:\c") => new(Json.Obj($$"""
        {
          "categoryOrder": ["PORTAL", "WEB", "ADMIN", "BATCH"],
          "brandAlias": { "Acme": "ACM" },
          "PORTAL": { "repos": { "default": "{{Esc(c)}}" }, "brandMapping": { "*": ["default"] } },
          "WEB": { "repos": { "A": "{{Esc(a)}}", "B": "{{Esc(b)}}" }, "brandMapping": { "ACM": ["A", "B"], "GLX": ["B"] } },
          "BATCH": { "repos": { "default": "{{Esc(c)}}" }, "brandMapping": { "*": ["default"] } },
          "ADMIN": { "repos": { "A": "{{Esc(a)}}" }, "brandMapping": { "ACM": ["A"] } }
        }
        """));

    static string Esc(string path) => path.Replace("\\", "\\\\");

    [Fact]
    public void Categories_come_from_repo_config_plus_OTHER_and_brands_only_where_mapped()
    {
        var config = RealShapedConfig();
        Assert.Equal(["PORTAL", "WEB", "ADMIN", "BATCH", "OTHER"], ManualTasks.CategoryChoices(config));
        Assert.Equal(["ACM", "GLX"], config.Brands("WEB"));
        Assert.Equal(["ACM"], config.Brands("admin"));
        Assert.Empty(config.Brands("PORTAL"));
        Assert.Empty(config.Brands("OTHER"));
        Assert.Equal(["OTHER"], ManualTasks.CategoryChoices(new RepoConfig(null)));
    }
}

/// <summary>A manual task meets the mail fetch, the save and the PowerShell store.</summary>
public class ManualTaskInterplayTests
{
    [Fact]
    public async Task A_later_mail_with_the_ticket_attaches_to_the_manual_task()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        ManualTasks.Create(store, ManualTaskTests.Draft(ticket: "QA00000601", description: "我寫的說明"), ManualTaskTests.Now);
        root.File(@"Prompts\mail-prompt.md", "P");
        TestRules.Write(root);
        var runner = new FakeRunner().Answer("""
            { "threads": [ { "threadId": "m1", "date": "2026-11-23", "from": "a@example.com", "subject": "RE: QA00000601 需求補充" } ] }
            """);

        var result = await new MailFetcher(runner).RunAsync(root.Path, new PromptFiles(Path.Combine(root.Path, "Prompts")), "claude", null, CancellationToken.None);

        Assert.Equal([new MailLine("QA00000601", "attached", "RE: QA00000601 需求補充")], result.Lines);
        Assert.Equal(0, result.Created);
        Assert.Equal([MailFetcher.SearchSchema, MailFetcher.RepliesSchema], runner.Requests.Select(r => r.Arguments[^1]));   // nothing new, so nothing to classify
        var t = Assert.Single(store.LoadAll());
        Assert.Equal(("m1", "a@example.com", "2026-11-23"), (t.Mail!.ThreadId, t.Mail.From, t.Mail.Date));
        Assert.Equal(("我寫的說明", "manual", "pending", "自己加的任務"), (t.Description, t.Source, t.Status, t.Title));

        // The list now shows the sender and the mail date, and the detail both the description and the mail summary.
        var row = new PendingRow(t, Strings.Load());
        Assert.Equal(("a@example.com", "2026-11-23"), (row.From, row.Date));
        Assert.True(row.ShowDescription && row.ShowMailSummary);
    }

    [Fact]
    public void A_saved_session_naming_the_ticket_takes_the_manual_task_over()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        ManualTasks.Create(store, ManualTaskTests.Draft(ticket: "QA00000602", description: "說明"), ManualTaskTests.Now);
        var record = root.File(@"records\r.json", """
            { "recordedAt": "2026-11-22 18:00", "sessions": [ { "name": "n", "cwd": "D:\\w", "sessionId": "s-9", "status": "idle",
              "lastActivity": "2026-11-22 17:50", "title": "", "firstPrompt": "Read the task brief at D:\\r\\tasks\\QA00000602.brief.md and follow it.",
              "lastPrompts": ["ok"], "lastAssistant": "", "transcript": "", "tool": "claude" } ] }
            """);

        var lines = TaskSync.Apply(store, record, null, TestRules.Tickets);

        Assert.Equal([new SyncLine("QA00000602", "attached", "自己加的任務")], lines);
        var t = Assert.Single(store.LoadAll());
        Assert.Equal(("active", "s-9", "說明", "manual", "自己加的任務"), (t.Status, t.Session!.SessionId, t.Description, t.Source, t.Title));
    }
}

/// <summary>The PowerShell store reads and writes a manual task without losing its fields (AGENTBOARD_SCRIPTS_DIR = the scripts folder; needs pwsh).</summary>
public class ManualTaskScriptTests
{
    static string Scripts => ScriptsFactAttribute.Dir;

    [ScriptsFact]
    public void A_manual_task_round_trips_through_Get_PmTask_and_Save_PmTask()
    {
        using var temp = new TempRoot();
        var root = temp.Dir("root");
        var work = temp.Dir("work");
        var store = new TaskStore(root);
        var description = "第一行：要做的事\n第二行 \"引號\" 與 'single'";
        var created = ManualTasks.Create(store, new ManualTasks.Draft("自己加的任務", "MAN-1", "WEB", "ACM", work, [work], description),
            ManualTaskTests.Now).Task!;

        // Only the scratch root is touched: common.ps1 and tasks.ps1 are dot-sourced, no other script runs.
        var psi = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-Command",
            "$ErrorActionPreference='Stop'; . (Join-Path $env:AGENTBOARD_SCRIPTS 'common.ps1'); . (Join-Path $env:AGENTBOARD_SCRIPTS 'tasks.ps1'); " +
            "$t = Get-PmTask -Root $env:AGENTBOARD_ROOT -Id MAN-1; $t.status = 'active'; Save-PmTask -Root $env:AGENTBOARD_ROOT -Task $t; 'saved'" })
            psi.ArgumentList.Add(a);
        psi.Environment["AGENTBOARD_SCRIPTS"] = Scripts;
        psi.Environment["AGENTBOARD_ROOT"] = root;
        using var p = Process.Start(psi)!;
        var stderr = p.StandardError.ReadToEndAsync();
        var stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal("", stderr.Result.Trim());
        Assert.Equal("saved", stdout.Trim());

        Assert.False(Json.HasBom(store.PathOf("MAN-1")));
        var t = store.Load("MAN-1")!;
        Assert.Equal(("active", "manual", "MAN-1", "自己加的任務", "WEB", "ACM", work),
            (t.Status, t.Source, t.Ticket, t.Title, t.Category, t.Brand, t.Cwd));
        Assert.Equal(description, t.Description);
        Assert.Equal([work], t.CwdCandidates);                     // a one-element array stays an array
        Assert.True(t.Json.ContainsKey("mail") && t.Json["mail"] is null);
        Assert.True(t.Json.ContainsKey("session") && t.Json["session"] is null);
        Assert.Equal(created.CreatedAt, t.CreatedAt);
    }
}

/// <summary>Where a pending task is shown or started, a manual one reads naturally.</summary>
public class ManualTaskBoardTests
{
    static string Template(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Prompts", "zh-TW", name), Encoding.UTF8);

    static PmTask Manual()
    {
        var t = PmTask.Create("QA00000601", "manual", "pending");
        t.Ticket = "QA00000601";
        t.Title = "自己加的任務";
        t.Category = "WEB";
        t.Brand = "ACM";
        t.Description = "第一行\n第二行";
        t.CreatedAt = "2026-11-22 10:20";
        return t;
    }

    [Fact]
    public void A_manual_pending_row_shows_added_by_hand_its_creation_date_and_its_description()
    {
        var s = Strings.Load();
        var row = new PendingRow(Manual(), s);
        Assert.Equal(("自行新增", "2026-11-22", "建立於 2026-11-22 10:20", "自己加的任務"), (row.From, row.Date, row.DateDetail, row.Subject));
        Assert.True(row.ShowDescription);
        Assert.False(row.ShowMailSummary);

        var mail = PmTask.Create("DC1", "mail", "pending");
        mail.Mail = MailInfo.Create("t", "主旨", "a@example.com", "2026-11-20", "摘要");
        var mailRow = new PendingRow(mail, s);
        Assert.Equal(("a@example.com", "2026-11-20", "2026-11-20"), (mailRow.From, mailRow.Date, mailRow.DateDetail));
        Assert.False(mailRow.ShowDescription);
        Assert.True(mailRow.ShowMailSummary);
    }

    [Fact]
    public void Pending_sorts_by_the_mail_date_or_the_creation_day()
    {
        PmTask Mail(string id, string date)
        {
            var t = PmTask.Create(id, "mail", "pending");
            t.Mail = MailInfo.Create(id, id, "", date);
            return t;
        }
        var manual = Manual();
        Assert.Equal(["m23", "QA00000601", "m20"], BoardRules.Pending([Mail("m20", "2026-11-20"), manual, Mail("m23", "2026-11-23")]).Select(t => t.Id).ToArray());
    }

    [Fact]
    public void The_manual_brief_has_the_task_and_the_confirm_and_ticket_steps_but_no_mail_lines()
    {
        var brief = BriefTemplate.Render(Manual(), Template("brief-template-manual.md"));
        Assert.DoesNotContain("{{", brief);
        Assert.Contains("# 任務：自己加的任務", brief);
        Assert.Contains("單號：QA00000601", brief);
        Assert.Contains("WEB／ACM", brief);
        Assert.Contains("第一行\n第二行", brief);
        Assert.Contains("2026-11-22 10:20", brief);
        foreach (var mailOnly in new[] { "Gmail", "寄件人", "信件串", "信件日期" }) Assert.DoesNotContain(mailOnly, brief);
        Assert.Contains("等使用者確認之後再動手改任何東西", brief);
        Assert.Contains("這個任務的單號是 QA00000601。之後 commit 時使用這個單號；如果上面的單號是空的，commit 前照常詢問使用者。", brief);
        Assert.Contains("Gmail", Template("brief-template.md"));       // the mail template keeps its Gmail step
    }

    [Fact]
    public void Manual_tasks_use_the_manual_template_when_it_is_there()
    {
        var prompts = new PromptFiles(Path.Combine(AppContext.BaseDirectory, "Prompts", "zh-TW"));
        var mail = PmTask.Create("DC1", "mail", "pending");
        Assert.Equal(prompts.BriefManual, prompts.BriefFor(Manual()));
        Assert.Equal(prompts.Brief, prompts.BriefFor(mail));
        using var empty = new TempRoot();
        var none = new PromptFiles(empty.Path);
        Assert.Equal(none.Brief, none.BriefFor(Manual()));
    }

    [Fact]
    public void The_start_command_is_the_same_whichever_template()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        var work = root.Dir("work");
        var task = Manual();
        task.Cwd = work;
        store.Save(task);
        var claude = ProviderRegistry.CreateDefault(root.Path, new FakeProcessIdentity()).Get(ToolIds.Claude);
        StartPlan Plan(string template) =>
            StartTaskPlanner.Plan(store, task.Id, null, claude, new AppSettings { AutoStartBrief = true }, Template(template), new WindowsTerminalDescriber(), "g-1");

        var mailPlan = Plan("brief-template.md");
        var manualPlan = Plan("brief-template-manual.md");
        Assert.Null(manualPlan.Error);
        var tasks = Path.Combine(root.Path, "tasks");
        Assert.Equal(
        [
            $"OPEN QA00000601 | {work} | g-1",
            $"COMMAND wt nt --title \"QA00000601\" -d \"{work}\" pwsh -NoLogo -NoExit -Command \"claude --add-dir {tasks} --session-id g-1 'Read the task brief at {tasks}\\QA00000601.brief.md and follow it.'\"",
        ], manualPlan.ScriptLines());
        Assert.Equal(mailPlan.ScriptLines(), manualPlan.ScriptLines());
        Assert.NotEqual(mailPlan.Brief, manualPlan.Brief);
    }
}

/// <summary>Adding a task, saving, the records page and mail at view-model level (no window is created; dry run, scratch roots only).</summary>
public class BoardActionViewModelTests
{
    // Only the new session id: the scratch folder's own path may contain a guid too.
    static readonly Regex Guid = new("(?<=--session-id )[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}");

    sealed class FakeHost(Func<AddTaskViewModel, string?> onDialog) : IUiHost
    {
        public Task<bool> ConfirmAsync(string message, string caption) => Task.FromResult(true);
        public Task<string?> PickFolderAsync(string title, string? startFolder) => Task.FromResult<string?>(null);
        public Task<string?> ShowAddTaskAsync(AddTaskViewModel dialog) => Task.FromResult(onDialog(dialog));
    }

    static void CopyPrompts(TempRoot root)
    {
        foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Prompts", "zh-TW"), "*.md"))
            root.File(Path.Combine("Prompts", Path.GetFileName(f)), File.ReadAllText(f, Encoding.UTF8));
    }

    // pwsh is the shell found, whatever this machine's PATH holds. A dry run unless asked (it refuses the day-end record and Fetch mail).
    static MainViewModel Create(TempRoot root, ProviderRegistry providers, IHeadlessRunner runner, ITerminalLauncher terminal, bool dryRun = true) =>
        new(new MainViewModel.Services(root.Path, dryRun, new TaskStore(root.Path), providers, terminal, runner, new PromptFiles(Path.Combine(root.Path, "Prompts")),
            ShellExists: name => name == "pwsh"), Strings.Load());

    [Fact]
    public async Task Add_a_task_by_hand_then_start_it_in_a_dry_run()
    {
        using var root = new TempRoot();
        var home = root.Dir("home", ".claude");
        var work = root.Dir("repos", "acm");
        root.File("repo-config.json", $$"""{ "WEB": { "repos": { "ACM_PC": "{{work.Replace("\\", "\\\\")}}" }, "brandMapping": { "ACM": ["ACM_PC"] } } }""");
        CopyPrompts(root);
        var terminal = new DryRunTerminalLauncher(new WindowsTerminalDescriber());
        var vm = Create(root, ProviderRegistry.CreateDefault(Path.GetDirectoryName(home)!, new FakeProcessIdentity()), new FakeRunner(), terminal);
        vm.Host = new FakeHost(d =>
        {
            d.Title = "自己加的任務";
            d.Category = "WEB";
            Assert.True(d.HasBrands);
            d.Brand = d.Brands.Single(b => b.Value == "ACM");
            Assert.Equal(work, d.FolderText);                       // the first candidate is preselected
            d.Description = "說明";
            return d.TrySave() ? d.CreatedId : null;
        });

        await vm.AddTaskCommand.ExecuteAsync(null);

        Assert.True(vm.IsPendingPage);
        var row = Assert.Single(vm.PendingRows);
        Assert.Same(row, vm.SelectedPending);
        Assert.Equal("T-" + DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture), row.Id[..10]);
        Assert.Equal(("自行新增", "說明", work), (row.From, row.Description, vm.FolderText));
        Assert.Contains(row.Id, vm.StatusText);

        await vm.StartAndOpenCommand.ExecuteAsync(null);

        var tasks = Path.Combine(root.Path, "tasks");
        // No settings.json: by default the session opens without the brief as its first prompt.
        Assert.Equal($"wt nt --title \"{row.Id}\" -d \"{work}\" pwsh -NoLogo -NoExit -Command \"claude --add-dir {tasks} --session-id <guid>\"",
            Guid.Replace(vm.PendingCommand!, "<guid>"));
        Assert.Empty(terminal.Described);                            // a dry run starts nothing
        Assert.False(File.Exists(Path.Combine(tasks, row.Id + ".brief.md")));
        Assert.Equal("pending", new TaskStore(root.Path).Load(row.Id)!.Status);
    }

    [Fact]
    public async Task A_duplicate_ticket_is_refused_in_the_dialog_and_nothing_is_written()
    {
        using var root = new TempRoot();
        var file = root.File(@"tasks\QA00000603.json", """{ "id": "QA00000603", "status": "active", "title": "既有任務", "session": { "sessionId": "s-1" } }""");
        var before = File.ReadAllText(file);
        var claude = new FakeProvider(ToolIds.Claude, []);
        var vm = Create(root, new ProviderRegistry([claude]), new FakeRunner(), new DryRunTerminalLauncher(new WindowsTerminalDescriber()));
        vm.Host = new FakeHost(d =>
        {
            d.Title = "新的";
            d.Ticket = "QA00000603";
            Assert.Contains("QA00000603「既有任務」（進行中）", d.TicketError);   // shown while typing
            Assert.False(d.TrySave());
            d.Ticket = "bad ticket";
            Assert.Equal("單號只能有英文字母、數字、_ 和 -，最多 40 個字", d.TicketError);
            return null;
        });

        await vm.AddTaskCommand.ExecuteAsync(null);

        Assert.True(vm.IsActivePage);
        Assert.Equal([file], Directory.GetFiles(Path.Combine(root.Path, "tasks")));
        Assert.Equal(before, File.ReadAllText(file));
    }

    [Fact]
    public void The_dialog_offers_brands_only_where_mapped_and_keeps_a_typed_folder()
    {
        using var root = new TempRoot();
        var (a, b, c) = (root.Dir("a"), root.Dir("b"), root.Dir("c"));
        var d = new AddTaskViewModel(new TaskStore(root.Path), ManualTaskTests.RealShapedConfig(a, b, c), Strings.Load(), () => ManualTaskTests.Now);

        Assert.Equal(["PORTAL", "WEB", "ADMIN", "BATCH", "OTHER"], d.Categories);
        Assert.Equal(("OTHER", false, ""), (d.Category, d.HasBrands, d.FolderText));
        d.Category = "BATCH";
        Assert.Equal((false, c), (d.HasBrands, d.FolderText));              // the "*" mapping
        d.Category = "WEB";
        Assert.True(d.HasBrands);
        Assert.Equal(("", ""), (d.Brand!.Value, d.FolderText));             // no "*" here: no folder until a brand is picked
        d.Brand = d.Brands.Single(x => x.Value == "ACM");
        Assert.Equal([a, b], d.FolderChoices);
        Assert.Equal(a, d.FolderText);
        var typed = root.Dir("typed");
        d.FolderText = typed;
        d.Brand = d.Brands.Single(x => x.Value == "GLX");
        Assert.Equal([b], d.FolderChoices);
        Assert.Equal(typed, d.FolderText);                                  // a typed folder is kept

        Assert.False(d.TrySave());                                          // no title
        Assert.Equal("請填寫主題", d.TitleError);
        d.FolderText = Path.Combine(root.Path, "gone");
        Assert.Equal("這個資料夾不存在", d.FolderError);                     // live after the first attempt
        Assert.False(Directory.Exists(Path.Combine(root.Path, "tasks")));
    }

    [Fact]
    public async Task A_save_points_to_the_records_page_and_its_record_is_selected_on_top()
    {
        using var root = new TempRoot();
        root.File(@"Prompts\summarize-prompt.md", "P");
        root.File(@"records\claude-sessions_20261120_0815.json", """{ "recordedAt": "2026-11-20 08:15", "sessions": [] }""");
        var claude = new FakeProvider(ToolIds.Claude, [new AgentSession(ToolIds.Claude, "s-1", @"D:\work", "n", "busy", 1)]);
        var runner = new FakeRunner().Answer("""{ "sessions": [ { "n": 1, "topic": "主題A", "progress": "做到這", "next": "接著做" } ] }""");
        var vm = Create(root, new ProviderRegistry([claude]), runner, new DryRunTerminalLauncher(new WindowsTerminalDescriber()), dryRun: false);
        vm.SelectedTab = MainViewModel.RecordsTab;
        Assert.Single(vm.Records);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("收工記錄完成：記錄了 1 個工作階段，可到左側「收工紀錄」查看", vm.StatusText);
        Assert.Equal(2, vm.Records.Count);
        Assert.Same(vm.Records[0], vm.SelectedRecord);
        var session = Assert.Single(vm.SelectedRecord!.Sessions);
        Assert.Equal(("主題A", "做到這", "接著做", "工作中"), (session.Topic, session.Progress, session.Next, session.StateText));

        vm.SelectedRecord = vm.Records[1];                                   // the selection survives a refresh
        vm.RefreshCommand.Execute(null);
        Assert.Same(vm.Records[1], vm.SelectedRecord);
    }

    [Fact]
    public async Task Mail_says_how_many_tasks_arrived_and_they_are_in_pending()
    {
        using var root = new TempRoot();
        root.File(@"Prompts\mail-prompt.md", "P");
        TestRules.Write(root);
        const string Search = """
            { "threads": [ { "threadId": "n1", "date": "2026-11-22", "from": "a@example.com", "subject": "QA00000604 one" },
                           { "threadId": "n2", "date": "2026-11-22", "from": "b@example.com", "subject": "two" } ] }
            """;
        const string Replies = """{ "threads": [ { "threadId": "n1", "messages": [] }, { "threadId": "n2", "messages": [] } ] }""";
        var runner = new FakeRunner().Answer(Search)
            .Answer("""{ "threads": [ { "threadId": "n1", "category": "OTHER", "brand": "", "summary": "s" } ] }""")
            .Answer(Replies)
            .Answer(Search)
            .Answer(Replies);
        var vm = Create(root, new ProviderRegistry([new FakeProvider(ToolIds.Claude, [])]), runner, new DryRunTerminalLauncher(new WindowsTerminalDescriber()), dryRun: false);

        await vm.FetchMailCommand.ExecuteAsync(null);
        Assert.Equal("收信完成：新增 2 筆任務，已放進「待開工」", vm.StatusText);
        Assert.Equal(2, vm.PendingRows.Count);

        await vm.FetchMailCommand.ExecuteAsync(null);
        Assert.Equal("收信完成：沒有新任務", vm.StatusText);
    }

    [Fact]
    public async Task A_dry_run_neither_records_the_sessions_nor_fetches_mail_and_writes_nothing()
    {
        using var root = new TempRoot();
        root.File(@"Prompts\summarize-prompt.md", "P");
        root.File(@"Prompts\mail-prompt.md", "P");
        TestRules.Write(root);
        var claude = new FakeProvider(ToolIds.Claude, [new AgentSession(ToolIds.Claude, "s-1", @"D:\work", "n", "busy", 1)]);
        var runner = new FakeRunner();                                       // no canned answer: a call would fail the job
        var vm = Create(root, new ProviderRegistry([claude]), runner, new DryRunTerminalLauncher(new WindowsTerminalDescriber()));
        string Snapshot() => string.Join("\n", Directory.EnumerateFileSystemEntries(root.Path, "*", SearchOption.AllDirectories).Order()
            .Select(p => File.Exists(p) ? p + "|" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))) : p));
        var before = Snapshot();
        Assert.Equal((true, true), (vm.CanSave, vm.CanMail));               // pressing them says why nothing happens, as "Open selected" shows its command

        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal((Strings.Load().Get("saveDryRun"), false, false), (vm.StatusText, vm.StatusIsError, vm.IsBusy));
        await vm.FetchMailCommand.ExecuteAsync(null);
        Assert.Equal((Strings.Load().Get("mailDryRun"), false, false), (vm.StatusText, vm.StatusIsError, vm.IsBusy));

        Assert.Empty(runner.Requests);
        Assert.Equal(before, Snapshot());                                    // no record, no task, no Mission folder
        Assert.False(Directory.Exists(Path.Combine(root.Path, "records")));
        Assert.Contains("“Fetch mail”, “Create Mission folder”, “Got it” on a task with a Mission folder and “Save day-end record” do not run", Strings.Load(UiLanguage.English).Get("ui.banner.dryRun"));
    }

    [Fact]
    public void Options_know_the_records_tab_and_the_dialog_screenshot()
    {
        var o = AppOptions.Parse(["--tab", "records", "--dialog", "add-task-sample", "--screenshot", "x.png"]);
        Assert.Null(o.Error);
        Assert.Equal(MainViewModel.RecordsTab, Array.IndexOf(AppOptions.Tabs, o.Tab));
        Assert.Equal("add-task-sample", o.Dialog);
        Assert.NotNull(AppOptions.Parse(["--dialog", "add-task"]).Error);                    // screenshot only
        Assert.NotNull(AppOptions.Parse(["--dialog", "nope", "--screenshot", "x.png"]).Error);
    }
}
