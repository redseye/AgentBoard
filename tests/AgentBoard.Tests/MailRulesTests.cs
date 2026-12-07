using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>The prompt templates are filled from settings.json and the rules file, in both languages.</summary>
public class PromptTemplateTests
{
    static RootRules Neutral => RootRules.Neutral;

    static RootRules FromRules() => RootRules.From(TestRules.Settings(), new RepoConfig(Json.Obj(TestRules.RulesFile)));

    static string Render(string language, string file, RootRules rules) => PromptTemplates.Render(Path.Combine(TestPrompts.Dir(language), file), rules);

    [Theory]
    [InlineData("zh-TW")]
    [InlineData("en")]
    public void Every_template_renders_without_leftover_tags_with_and_without_rules(string language)
    {
        foreach (var file in new[] { "mail-prompt.md", "mission-prompt.md", "mission-replies-prompt.md", "summarize-prompt.md" })
            foreach (var rules in new[] { Neutral, FromRules() })
            {
                var text = Render(language, file, rules);
                Assert.DoesNotContain("{{", text);
                Assert.DoesNotContain("}}", text);
                Assert.DoesNotContain("\n\n\n", text);
                if (file != "summarize-prompt.md") Assert.Contains("`mcp__claude_ai_Gmail__get_thread`", text);
            }
    }

    [Fact]
    public void The_zh_TW_mail_prompt_lists_the_categories_and_brands_of_the_rules_file()
    {
        var text = Render("zh-TW", "mail-prompt.md", FromRules());
        Assert.Contains("這些信都來自 example.com，每一封都是使用者要處理的工作任務。", text);
        Assert.Contains("只能是以下五個之一：\n  - `PORTAL`\n  - `WEB`：the public website\n  - `ADMIN`\n  - `BATCH`：scheduled jobs and reports\n  - `OTHER`：以上都不符合。\n", text);
        Assert.Contains("- `brand`：信件涉及的品牌，用以下代碼：`ACM`（Acme、Acme Corp）、`GLX`（Globex；the second shop）、`INI`。其他品牌寫英文品牌名。沒有特定品牌時寫空字串。\n", text);
        Assert.Contains("找同一個單號的其他信", text);

        var neutral = Render("zh-TW", "mail-prompt.md", Neutral);
        Assert.Contains("這些信都符合搜尋條件「」", neutral);                       // no query: the fetch never runs with this text
        Assert.Contains("- `category`：一律填 `OTHER`。\n- `brand`：信件涉及的品牌名稱。沒有特定品牌時寫空字串。\n", neutral);
        Assert.Contains("找相關的其他信", neutral);
    }

    [Fact]
    public void The_english_prompts_use_english_lists_and_the_configured_server()
    {
        var settings = TestRules.Settings();
        settings.Mail.Server = "Work Mail 2";
        settings.Mail.Sender = "";
        var rules = RootRules.From(settings, new RepoConfig(Json.Obj(TestRules.RulesFile)));
        var mail = Render("en", "mail-prompt.md", rules);
        Assert.Contains("All of them match the search “from:example.com”, and each one", mail);
        Assert.Contains("exactly one of these five:\n  - `PORTAL`\n  - `WEB`: the public website\n", mail);
        Assert.Contains("as a code: `ACM` (Acme, Acme Corp), `GLX` (Globex; the second shop), `INI`. For other brands", mail);
        Assert.Contains("`mcp__Work_Mail_2__get_thread`", mail);
        Assert.DoesNotContain("claude_ai_Gmail", mail);

        var mission = Render("en", "mission-prompt.md", rules);
        Assert.Contains("for the categories PORTAL, WEB, ADMIN and BATCH use the category name", mission);
        Assert.Contains("(for example `WEB_ACM`, `PORTAL`, `ADMIN`, `BATCH`)", mission);
        Assert.Contains("`mcp__Work_Mail_2__get_message`", mission);
        Assert.Contains("Otherwise propose a new name: use the short system name the mail uses.", Render("en", "mission-prompt.md", Neutral));
        Assert.Contains("沒有的話提出新名稱：用信中提到的簡短系統名稱。", Render("zh-TW", "mission-prompt.md", Neutral));
    }

    [Fact]
    public void The_ticket_hint_appears_only_with_a_pattern_and_names_the_example()
    {
        Assert.Contains("有單號（例如 AB00000001）不要寫進來，程式會另外抓。", Render("zh-TW", "summarize-prompt.md", FromRules()));
        Assert.Contains("Leave out ticket numbers (such as AB00000001); the program", Render("en", "summarize-prompt.md", FromRules()));
        var noExample = TestRules.Settings();
        noExample.TicketExample = "";
        Assert.Contains("有單號不要寫進來", Render("zh-TW", "summarize-prompt.md", RootRules.From(noExample, new RepoConfig(null))));
        Assert.DoesNotContain("單號", Render("zh-TW", "summarize-prompt.md", Neutral).Split('\n').Single(l => l.StartsWith("- `topic`", StringComparison.Ordinal)));
        Assert.DoesNotContain("ticket", Render("en", "summarize-prompt.md", Neutral).Split('\n').Single(l => l.StartsWith("- `topic`", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_brand_hint_replaces_the_default_rule_and_values_are_never_expanded_again()
    {
        var config = new RepoConfig(Json.Obj("""
            { "brands": [ { "code": "ACM", "name": "{{mailQuery}}" } ], "brandHint": "Use `NONE` for internal mail.", "WEB": { "description": "{{#x}}kept{{/x}}" } }
            """));
        var text = Render("en", "mail-prompt.md", RootRules.From(TestRules.Settings(), config));
        Assert.Contains("as a code: `ACM` ({{mailQuery}}). Use `NONE` for internal mail.\n", text);
        Assert.Contains("  - `WEB`: {{#x}}kept{{/x}}\n", text);
    }

    [Fact]
    public void Template_sections_nest_and_stand_alone_lines_vanish()
    {
        var values = new Dictionary<string, string> { ["a"] = "1", ["b"] = "", ["v"] = "V" };
        Assert.Equal("x\nin V\ny\n", TemplateText.Fill("x\n{{#a}}\nin {{v}}{{#b}} never{{/b}}\n{{/a}}\n{{^a}}\nnot\n{{/a}}\ny\n", values));
        Assert.Equal("[1][-]", TemplateText.Fill("{{#a}}[{{a}}]{{/a}}{{#a}}[{{^b}}-{{/b}}]{{/a}}", values));
    }
}

/// <summary>Categories come from the rules file only; OTHER is always there; a task keeps a category that is gone.</summary>
public class CategoryRuleTests
{
    [Fact]
    public void No_file_gives_only_OTHER_and_a_file_gives_its_order()
    {
        Assert.Equal(["OTHER"], ManualTasks.CategoryChoices(new RepoConfig(null)));
        Assert.Equal(["OTHER"], MailFetcher.CategoriesOf(new RepoConfig(null)));
        Assert.Contains("\"enum\":[\"OTHER\"]", MailFetcher.ClassifySchema(new RepoConfig(null)));

        var fileOrder = new RepoConfig(Json.Obj("""
            { "brandAlias": { "x": "Y" }, "brands": [], "_comment": "c", "BATCH": { "repos": {} }, "OTHER": { "repos": {} },
              "WEB": { "description": "site" }, "notes": { "text": "not a category" }, "ADMIN": { "brandMapping": {} } }
            """));
        Assert.Equal(["BATCH", "WEB", "ADMIN", "OTHER"], ManualTasks.CategoryChoices(fileOrder));
        Assert.Equal(("site", ""), (fileOrder.Description("WEB"), fileOrder.Description("BATCH")));

        var ordered = new RepoConfig(Json.Obj(TestRules.RulesFile));
        Assert.Equal(["PORTAL", "WEB", "ADMIN", "BATCH", "OTHER"], ManualTasks.CategoryChoices(ordered));
        Assert.Contains("\"enum\":[\"PORTAL\",\"WEB\",\"ADMIN\",\"BATCH\",\"OTHER\"]", MailFetcher.ClassifySchema(ordered));
        Assert.Equal(["ACM", "GLX", "INI"], ordered.BrandDefinitions().Select(b => b.Code));
        Assert.Equal(["WEB_ACM", "PORTAL", "ADMIN", "BATCH"], PromptTemplates.SiteExamples(ordered));
    }

    [Fact]
    public void An_answer_with_an_unknown_category_becomes_OTHER()
    {
        var t = PmTask.Create("M-1", "mail", "pending");
        t.Mail = MailInfo.Create("t1", "s", "f", "d");
        MailFetcher.ApplyClassification(t, Json.Obj("""{ "category": "web", "brand": "", "summary": "" }"""), new RepoConfig(null), _ => true);
        Assert.Equal("OTHER", t.Category);
        MailFetcher.ApplyClassification(t, Json.Obj("""{ "category": "web", "brand": "", "summary": "" }"""), new RepoConfig(Json.Obj(TestRules.RulesFile)), _ => true);
        Assert.Equal("WEB", t.Category);
    }

    [Fact]
    public void A_task_whose_category_no_longer_exists_still_shows_and_starts()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        var t = PmTask.Create("AB00000009", "mail", "pending");
        t.Ticket = "AB00000009";
        t.Title = "舊分類的任務";
        t.Category = "RETIRED";
        t.Brand = "ACM";
        t.Mail = MailInfo.Create("th9", "AB00000009 主旨", "a@example.com", "2026-11-20", "摘要");
        store.Save(t);
        var work = root.Dir("work");

        var row = new PendingRow(store.Load("AB00000009")!, Strings.Load());
        Assert.Equal(("RETIRED", true), (row.Category, row.HasCategory));
        var providers = ProviderRegistry.CreateDefault(root.Path, new FakeProcessIdentity());
        var plan = StartTaskPlanner.Plan(store, "AB00000009", work, providers.Get("claude"), AppSettings.CreateDefault(), "{{category}}/{{brand}}", new WindowsTerminalDescriber(), "g-1");
        Assert.Null(plan.Error);
        Assert.Equal("RETIRED/ACM", plan.Brief);
    }

    [Fact]
    public void The_add_task_dialog_works_with_only_OTHER_and_shows_the_example_ticket()
    {
        using var root = new TempRoot();
        var plain = new AddTaskViewModel(new TaskStore(root.Path), new RepoConfig(null), Strings.Load());
        Assert.Equal(["OTHER"], plain.Categories);
        Assert.Equal(("OTHER", false, "選填"), (plain.Category, plain.HasBrands, plain.TicketPlaceholder));
        plain.Title = "自己加的";
        Assert.True(plain.TrySave());
        Assert.Equal("OTHER", Assert.Single(new TaskStore(root.Path).LoadAll()).Category);

        var example = new AddTaskViewModel(new TaskStore(root.Path), new RepoConfig(null), Strings.Load(UiLanguage.English), ticketExample: "TK-12345");
        Assert.Equal("Optional, e.g. TK-12345", example.TicketPlaceholder);
    }
}

/// <summary>ticketPattern: empty, custom, invalid, too slow, and matches that cannot be a task id.</summary>
public class TicketPatternTests
{
    [Fact]
    public void Empty_means_no_tickets_at_all()
    {
        foreach (var p in new[] { null, "", "   " })
        {
            var m = TicketMatcher.Create(p);
            Assert.False(m.IsActive);
            Assert.Null(m.Error);
            Assert.Equal("", m.Find("AB00000001 TK-12345"));
            Assert.Equal("AB00000001 x", MailFetcher.MailTitle("RE: AB00000001 x", m));
        }
    }

    [Fact]
    public void A_custom_pattern_finds_and_strips_its_tickets()
    {
        var m = TicketMatcher.Create(@"(?<![A-Za-z0-9])TK-[0-9]{5}(?![0-9])");
        Assert.True(m.IsActive);
        Assert.Equal("TK-12345", m.Find(null, "nothing", "see TK-12345 and TK-99999"));
        Assert.Equal("", m.Find("xTK-12345", "TK-123456", "AB00000001"));
        Assert.Equal("Fix the login", MailFetcher.MailTitle("FW: [TK-12345] - Fix the login", m));
        Assert.Equal("TK-12345", MailFetcher.MailTitle("TK-12345", m));                    // nothing left: the subject stays
    }

    [Fact]
    public void An_invalid_pattern_is_reported_and_detects_nothing()
    {
        var m = TicketMatcher.Create("([A-Z");
        Assert.False(m.IsActive);
        Assert.NotNull(m.Error);
        Assert.Equal("", m.Find("AB00000001"));
        var rules = RootRules.From(new AppSettings { TicketPattern = "([A-Z" }, new RepoConfig(null));
        Assert.NotNull(rules.Tickets.Error);
    }

    [Fact]
    public void Catastrophic_backtracking_times_out_as_no_ticket()
    {
        var m = TicketMatcher.Create("^(a+)+$");
        var text = new string('a', 40) + "!";
        var clock = Stopwatch.StartNew();
        Assert.Equal("", m.Find(text));
        Assert.True(m.TimedOut);
        // Unbounded, this pattern would run for hours on this text; any bound far below that proves the time limit worked.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"took {clock.Elapsed}");
        Assert.Equal(text, MailFetcher.MailTitle(text, m));
    }

    [Fact]
    public void A_match_that_cannot_be_a_task_id_is_not_a_ticket()
    {
        var m = TicketMatcher.Create(@"\S+");
        Assert.Equal("ok-1", m.Find("..\\evil/x CON ok-1"));                                  // path-like and device names skipped
        Assert.Equal("", TicketMatcher.Create("x*").Find("yyy"));                              // empty matches never count
        Assert.Equal("", TicketMatcher.Create(@"[A-Z]{41}").Find(new string('A', 41)));        // longer than a task id
    }

    [Fact]
    public void Sessions_take_over_tasks_only_with_a_pattern()
    {
        using var root = new TempRoot();
        root.File(@"tasks\AB00000001.json", """{ "id": "AB00000001", "status": "pending", "ticket": "AB00000001", "title": "t", "session": null }""");
        var record = root.File(@"records\r.json", """
            { "recordedAt": "2026-11-22 18:00", "sessions": [ { "name": "n", "cwd": "D:\\w", "sessionId": "s-1", "status": "idle",
              "lastActivity": "", "title": "", "firstPrompt": "do AB00000001", "lastPrompts": [], "lastAssistant": "", "transcript": "", "tool": "claude" } ] }
            """);
        var store = new TaskStore(root.Path);
        Assert.Equal("created", TaskSync.Apply(store, record, null).Single().Action);   // no settings.json: no pattern
        File.Delete(store.PathOf("S-s-1"));
        TestRules.Write(root);
        Assert.Equal("attached", TaskSync.Apply(store, record, null).Single().Action);  // the root's pattern
    }
}

/// <summary>mail.server -&gt; the tool names, and the fetch without mail rules.</summary>
public class MailServerTests
{
    [Theory]
    [InlineData("claude.ai Gmail", "mcp__claude_ai_Gmail__")]
    [InlineData("Gmail", "mcp__Gmail__")]
    [InlineData(" my-mail.v2 ", "mcp__my_mail_v2__")]
    [InlineData("Work Mail 2", "mcp__Work_Mail_2__")]
    public void The_prefix_replaces_every_other_character(string server, string prefix)
    {
        var tools = GmailTools.For(server)!;
        Assert.Equal(prefix, tools.Prefix);
        Assert.Equal(prefix + "search_threads", tools.Search);
        Assert.Equal(25, tools.Denied.Count);
        Assert.All(tools.Denied, t => Assert.StartsWith(prefix, t));
        Assert.Equal(GmailTools.DeniedNames.Select(n => prefix + n), tools.Denied);
        var args = HeadlessArgs.Mail(MailFetcher.ClassifyAllowedTools(tools), "S", tools);
        Assert.Equal(prefix + "get_thread," + prefix + "search_threads", args[args.ToList().IndexOf("--allowedTools") + 1]);
        Assert.Equal(string.Join(",", tools.Denied), args[args.ToList().IndexOf("--disallowedTools") + 1]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("*")]
    [InlineData("郵件")]
    [InlineData("a__b")]
    [InlineData("Mail ✉")]
    [InlineData("a  b")]
    [InlineData("_x_")]
    [InlineData("Gmail.")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345")]
    public void Names_without_a_safe_prefix_are_refused(string? server) => Assert.Null(GmailTools.For(server));

    [Fact]
    public async Task Without_a_query_or_with_a_refused_server_nothing_is_called()
    {
        using var root = new TempRoot();
        var runner = new FakeRunner();
        var prompts = new PromptFiles(TestPrompts.Dir());
        var r = await new MailFetcher(runner).RunAsync(root.Path, prompts, "claude", null, CancellationToken.None);
        Assert.Equal(MailFetcher.NotSetUp, r.NotRun);

        root.File(AppSettings.FileName, """{ "mail": { "query": "  ", "days": 3 } }""");
        Assert.Equal(MailFetcher.NotSetUp, (await new MailFetcher(runner).RunAsync(root.Path, prompts, "claude", null, CancellationToken.None)).NotRun);

        root.File(AppSettings.FileName, """{ "mail": { "query": "from:example.com", "server": "郵件" } }""");
        Assert.Equal(MailFetcher.BadServer, (await new MailFetcher(runner).RunAsync(root.Path, prompts, "claude", null, CancellationToken.None)).NotRun);

        Assert.Empty(runner.Requests);
        Assert.False(Directory.Exists(Path.Combine(root.Path, "tasks")));
        Assert.False(Directory.Exists(Path.Combine(root.Path, "Mission")));
    }

    [Fact]
    public async Task The_button_says_the_rules_are_not_set_up_and_the_hints_follow_the_query()
    {
        using var root = new TempRoot();
        var runner = new FakeRunner();
        MainViewModel Create() => new(new MainViewModel.Services(root.Path, false, new TaskStore(root.Path), new ProviderRegistry([new FakeProvider(ToolIds.Claude, [])]),
            new DryRunTerminalLauncher(new WindowsTerminalDescriber()), runner, new PromptFiles(TestPrompts.Dir())), Strings.Load());
        var vm = Create();
        await vm.FetchMailCommand.ExecuteAsync(null);
        // Without settings mail is off (no "enabled" key and no query), so the button says so and nothing runs.
        var off = Strings.Load().Format("ui.mailBlock." + MailReadiness.Off, MailSettings.DefaultServer);
        Assert.Equal(off, vm.StatusText);
        Assert.Empty(runner.Requests);
        Assert.Equal((false, off), (vm.CanMail, vm.MailTip));
        Assert.DoesNotContain("{0}", vm.PendingEmptyText);

        root.File(AppSettings.FileName, """{ "mail": { "query": "from:example.com", "days": 7 }, "ticketPattern": "([" }""");
        vm = Create();
        Assert.Equal("在背景唯讀搜尋近 7 天符合「from:example.com」的信，新的信件會成為待開工任務", vm.MailTip);
        Assert.Contains("符合「from:example.com」的任務信", vm.PendingEmptyText);
        Assert.StartsWith("settings.json 的 ticketPattern 不是有效的規則運算式", vm.StatusText);
    }
}

/// <summary>settings.json: the mail and ticket fields are read, defaulted, and kept when the settings page saves.</summary>
public class MailSettingsFileTests
{
    [Fact]
    public void Fields_are_read_with_defaults_and_kept_on_save()
    {
        using var root = new TempRoot();
        Assert.Equal(("", 14, "claude.ai Gmail", "", "", ""), Fields(AppSettings.Load(root.Path).Settings));
        root.File(AppSettings.FileName, """
            { "mail": { "query": " from:example.com\nlabel:x ", "days": 400, "server": " Work Mail ", "sender": "example.com", "enabled": true },
              "ticketPattern": "TK-[0-9]+", "ticketExample": " TK-1 ", "future": 1 }
            """);
        var (s, error) = AppSettings.Load(root.Path);
        Assert.Null(error);
        Assert.Equal(("from:example.com label:x", 14, "Work Mail", "example.com", "TK-[0-9]+", "TK-1"), Fields(s));   // 400 days is out of range

        s.AutoStartBrief = true;
        s.Save(root.Path);
        var json = Json.Obj(File.ReadAllText(AppSettings.PathIn(root.Path)));
        Assert.Equal(" Work Mail ", (string)json["mail"]!["server"]!);                // untouched, as written
        Assert.True((bool)json["mail"]!["enabled"]!);
        Assert.Equal(("TK-[0-9]+", 1), ((string)json["ticketPattern"]!, (int)json["future"]!));

        static (string, int, string, string, string, string) Fields(AppSettings a) =>
            (a.Mail.Query, a.Mail.Days, a.Mail.Server, a.Mail.Sender, a.TicketPattern, a.TicketExample);
    }

    [Fact]
    public void The_search_step_is_built_from_the_settings()
    {
        var mail = new MailSettings { Query = "from:example.com", Days = 5, Sender = "example.com" };
        var text = MailFetcher.SearchPrompt(mail, GmailTools.For("Gmail")!);
        Assert.Contains("Use the tool mcp__Gmail__search_threads to list every Gmail thread matching the query: from:example.com newer_than:5d\n", text);
        Assert.Contains("of the earliest listed message sent from a example.com address\n", text);
        mail.Sender = "";
        Assert.Contains("(address only, no display name) of the earliest listed message\n", MailFetcher.SearchPrompt(mail, GmailTools.Default));
    }

    [Fact]
    public void The_shipped_samples_are_valid_and_neutral()
    {
        var dir = Path.Combine(Repo.App, "Samples");
        var rules = new RepoConfig(Json.Obj(File.ReadAllText(Path.Combine(dir, "categories.sample.json"))));
        Assert.Equal(["WEB", "ADMIN", "BATCH", "OTHER"], ManualTasks.CategoryChoices(rules));
        Assert.Equal(["ACM", "GLX", "INI"], rules.BrandDefinitions().Select(b => b.Code));
        var settingsFile = Path.Combine(dir, "settings.sample.json");
        using var root = new TempRoot();
        File.Copy(settingsFile, AppSettings.PathIn(root.Path));
        var r = RootRules.Load(root.Path);
        Assert.Null(r.SettingsError);
        Assert.True(r.Mail.IsConfigured);
        Assert.NotNull(r.Tools);
        Assert.Equal("TK-12345", r.Tickets.Find("RE: TK-12345 broken page"));
        Assert.Equal(r.TicketExample, r.Tickets.Find(r.TicketExample));
    }
}
