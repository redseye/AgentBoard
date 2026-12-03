using System.Text.Json.Nodes;
using AgentBoard.Core;

namespace AgentBoard.Tests;

public class MailTests
{
    [Theory]
    [InlineData("RE: QA00000202-Batch job 異常", "Batch job 異常")]
    [InlineData("re:FW: QA00000202 Batch", "Batch")]
    [InlineData("回覆：【QA00000202】 測試", "測試")]
    [InlineData("轉寄: (QB00000401) 報表專案", "報表專案")]
    [InlineData("QA00000202", "QA00000202")]
    [InlineData("NIGHTLY Job Error", "NIGHTLY Job Error")]
    [InlineData("qa00000202 lower", "qa00000202 lower")]
    public void Mail_title_drops_prefixes_and_the_leading_ticket(string subject, string expected) =>
        Assert.Equal(expected, MailFetcher.MailTitle(subject, TestRules.Tickets));

    static RepoConfig Config() => new(Json.Obj("""
        {
          "brandAlias": { "Acme": "ACM", "Initech": "INI" },
          "WEB": {
            "repos": { "ROOT": "D:\\v", "ACM_PC": "D:\\v\\acm", "GONE": "D:\\gone" },
            "brandMapping": { "ACM": ["ROOT", "GONE", "ACM_PC"], "*": ["ROOT"] }
          },
          "BATCH": { "repos": { "default": "D:\\batch" } }
        }
        """));

    [Fact]
    public void Brand_alias_else_upper_case()
    {
        var c = Config();
        Assert.Equal("ACM", c.ResolveBrand(" Acme "));
        Assert.Equal("INI", c.ResolveBrand("initech"));
        Assert.Equal("WNK", c.ResolveBrand("wnk"));
        Assert.Equal("", c.ResolveBrand(" "));
        Assert.Equal("UMB", new RepoConfig(null).ResolveBrand("umb"));
    }

    [Fact]
    public void Candidates_follow_brand_mapping_and_keep_only_existing_folders()
    {
        var c = Config();
        bool Exists(string p) => p != @"D:\gone";
        Assert.Equal([@"D:\v", @"D:\v\acm"], c.CwdCandidates("WEB", "ACM", Exists));
        Assert.Equal([@"D:\v"], c.CwdCandidates("web", "GLX", Exists));
        Assert.Empty(c.CwdCandidates("BATCH", "", Exists));        // no brandMapping
        Assert.Empty(c.CwdCandidates("OTHER", "ACM", Exists));
        Assert.Empty(new RepoConfig(null).CwdCandidates("WEB", "ACM", Exists));
    }

    [Fact]
    public void Classification_sets_category_brand_summary_and_folders()
    {
        var t = PmTask.Create("DC1", "mail", "pending");
        t.Mail = MailInfo.Create("t1", "s", "f", "d");
        MailFetcher.ApplyClassification(t, Json.Obj("""{ "category": " web ", "brand": "Acme", "summary": " 摘要 " }"""), Config(), p => true);
        Assert.Equal("WEB", t.Category);
        Assert.Equal("ACM", t.Brand);
        Assert.Equal("摘要", t.Mail!.Summary);
        Assert.Equal([@"D:\v", @"D:\gone", @"D:\v\acm"], t.CwdCandidates);
        Assert.Equal(@"D:\v", t.Cwd);

        MailFetcher.ApplyClassification(t, Json.Obj("""{ "category": "SOMETHING", "brand": "", "summary": "" }"""), Config(), p => true);
        Assert.Equal("OTHER", t.Category);
        Assert.Equal("", t.Cwd);
        Assert.Empty(t.CwdCandidates);
    }

    [Fact]
    public void Threads_are_validated_deduplicated_and_sorted_by_date()
    {
        var threads = MailFetcher.ReadThreads(Json.Obj("""
            { "threads": [
              { "threadId": " b2 ", "date": "2026-11-19", "from": " x@example.com ", "subject": "two\n  lines" },
              { "threadId": "a1", "date": "2026-11-10", "from": "y", "subject": "s" },
              { "threadId": "bad-id", "date": "2026-11-01", "from": "y", "subject": "s" },
              { "threadId": "B2", "date": "2026-11-01", "from": "dup", "subject": "s" },
              null
            ] }
            """));
        Assert.Equal(["a1", "b2"], threads.Select(t => t.ThreadId).ToArray());
        Assert.Equal("two lines", threads[1].Subject);
        Assert.Equal("x@example.com", threads[1].From);
    }

    [Fact]
    public void Decisions_known_attached_new()
    {
        var known = PmTask.Create("M-k1", "mail", "pending");
        known.Mail = MailInfo.Create("K1", "s", "f", "d");
        var byTicket = PmTask.Create("S-1");
        byTicket.Ticket = "XY00000001";
        var byId = PmTask.Create("XY00000002", "mail", "done");
        var tasks = new[] { known, byTicket, byId };
        MailFetcher.Thread T(string id, string subject) => new(id, "2026-11-20", "f", subject);

        var tickets = TestRules.Tickets;
        Assert.Equal(("known", known), MailFetcher.Decide(T("k1", "whatever"), tasks, tickets));
        Assert.Equal(("attached", byTicket), MailFetcher.Decide(T("n1", "RE: XY00000001 x"), tasks, tickets));
        Assert.Equal(("attached", byId), MailFetcher.Decide(T("n2", "XY00000002"), tasks, tickets));
        Assert.Equal(("new", (PmTask?)null), MailFetcher.Decide(T("n3", "XY00000003"), tasks, tickets));
        // Without a ticket pattern nothing attaches by ticket.
        Assert.Equal(("new", (PmTask?)null), MailFetcher.Decide(T("n1", "RE: XY00000001 x"), tasks, TicketMatcher.None));
    }

    [Fact]
    public async Task Fetch_creates_attaches_and_classifies()
    {
        using var root = new TempRoot();
        var repo = root.Dir("repos", "web");
        root.File("repo-config.json", $$"""{ "WEB": { "repos": { "ROOT": "{{repo.Replace("\\", "\\\\")}}" }, "brandMapping": { "*": ["ROOT"] } } }""");
        root.File(@"tasks\M-known1.json", """{ "id": "M-known1", "status": "pending", "mail": { "threadId": "known1" } }""");
        root.File(@"tasks\S-1.json", """{ "id": "S-1", "status": "active", "ticket": "XY00000001", "mail": null, "session": { "sessionId": "s" } }""");
        var prompts = new PromptFiles(root.Dir("Prompts"));
        root.File(@"Prompts\mail-prompt.md", "MAIL PROMPT\n");
        TestRules.Write(root);
        var runner = new FakeRunner()
            .Answer("""
                { "threads": [
                  { "threadId": "known1", "date": "2026-11-01", "from": "a@example.com", "subject": "old" },
                  { "threadId": "att1", "date": "2026-11-02", "from": "a@example.com", "subject": "RE: XY00000001 follow-up" },
                  { "threadId": "new1", "date": "2026-11-03", "from": "b@example.com", "subject": "XY00000009-新功能" },
                  { "threadId": "new2", "date": "2026-11-04", "from": "c@example.com", "subject": "No ticket here" },
                  { "threadId": "new3", "date": "2026-11-05", "from": "c@example.com", "subject": "FW: XY00000009 second mail" }
                ] }
                """)
            .Answer("""{ "threads": [ { "threadId": "new1", "category": "WEB", "brand": "acme", "summary": "做這個" } ] }""");

        var result = await new MailFetcher(runner).RunAsync(root.Path, prompts, "claude", null, CancellationToken.None);

        Assert.False(result.SearchFailed);
        Assert.Null(result.ClassifyFailure);
        Assert.Equal(5, result.Found);
        Assert.Equal(2, result.Created);
        Assert.Equal(
        [
            new MailLine("M-known1", "known", "old"),
            new MailLine("S-1", "attached", "RE: XY00000001 follow-up"),
            new MailLine("XY00000009", "created", "新功能"),
            new MailLine("M-new2", "created", "No ticket here"),
            new MailLine("XY00000009", "attached", "FW: XY00000009 second mail"),
        ], result.Lines);

        // Search, classify, then the replies step (no canned answer for it here: it fails and changes nothing).
        Assert.Equal(3, runner.Requests.Count);
        Assert.Equal("no canned answer", result.RepliesFailure);
        var tools = GmailTools.Default;
        Assert.Equal(HeadlessArgs.Mail(MailFetcher.SearchAllowedTools(tools), MailFetcher.SearchSchema, tools), runner.Requests[0].Arguments);
        Assert.Contains("matching the query: from:example.com newer_than:14d", runner.Requests[0].Stdin);
        Assert.Contains("earliest listed message sent from a example.com address", runner.Requests[0].Stdin);
        Assert.Contains("newer_than:14d", runner.Requests[0].Stdin);
        Assert.Equal(HeadlessArgs.Mail(MailFetcher.ClassifyAllowedTools(tools), MailFetcher.ClassifySchema(RepoConfig.Load(root.Path)), tools), runner.Requests[1].Arguments);
        Assert.Contains("\"enum\":[\"WEB\",\"OTHER\"]", runner.Requests[1].Arguments[^1]);
        Assert.StartsWith("MAIL PROMPT\n\n[", runner.Requests[1].Stdin);
        Assert.Contains("new2", runner.Requests[1].Stdin);
        Assert.DoesNotContain("att1", runner.Requests[1].Stdin);

        var store = new TaskStore(root.Path);
        var s1 = store.Load("S-1")!;
        Assert.Equal("att1", s1.Mail!.ThreadId);
        Assert.Equal("active", s1.Status);
        var created = store.Load("XY00000009")!;
        // No brandAlias in this config: the brand is just upper-cased, and the "*" mapping applies.
        Assert.Equal(("pending", "mail", "XY00000009", "WEB", "ACME", repo), (created.Status, created.Source, created.Ticket, created.Category, created.Brand, created.Cwd));
        Assert.Equal("做這個", created.Mail!.Summary);
        Assert.Equal("new1", created.Mail.ThreadId);
        var plain = store.Load("M-new2")!;
        Assert.Equal(("OTHER", "", ""), (plain.Category, plain.Ticket, plain.Cwd));
        Assert.NotNull(plain.Json["cwdCandidates"]);
    }

    [Fact]
    public async Task A_failed_classification_still_creates_the_tasks()
    {
        using var root = new TempRoot();
        var prompts = new PromptFiles(root.Dir("Prompts"));
        root.File(@"Prompts\mail-prompt.md", "P");
        TestRules.Write(root);
        var runner = new FakeRunner()
            .Answer("""{ "threads": [ { "threadId": "n1", "date": "2026-11-03", "from": "b", "subject": "XY00000009 x" } ] }""")
            .Answer("""{ "threads": [ { "threadId": "other", "category": "BATCH", "brand": "", "summary": "" } ] }""");
        var result = await new MailFetcher(runner).RunAsync(root.Path, prompts, "claude", null, CancellationToken.None);
        Assert.Equal("the answer matched none of the threads", result.ClassifyFailure);
        Assert.Equal("OTHER", new TaskStore(root.Path).Load("XY00000009")!.Category);
    }

    static TempRoot MailRoot(out PromptFiles prompts)
    {
        var root = new TempRoot();
        TestRules.Write(root);
        prompts = new PromptFiles(root.Dir("Prompts"));
        root.File(@"Prompts\mail-prompt.md", "P");
        return root;
    }

    static Task<MailFetcher.Result> Fetch(TempRoot root, PromptFiles prompts, FakeRunner runner) =>
        new MailFetcher(runner).RunAsync(root.Path, prompts, "claude", null, CancellationToken.None);

    [Fact]
    public async Task A_forward_of_the_same_case_as_an_open_task_makes_no_task_and_is_known_next_time()
    {
        using var root = MailRoot(out var prompts);
        root.File(@"tasks\QA00000301.json", """{ "id": "QA00000301", "status": "pending", "ticket": "QA00000301", "title": "Login fails-C100", "mail": { "threadId": "tk1", "subject": "QA00000301- Login fails-C100" }, "extra": 1 }""");
        root.File(@"tasks\QA00000302.json", """{ "id": "QA00000302", "status": "done", "ticket": "QA00000302", "title": "Old case" }""");
        const string search = """{ "threads": [ { "threadId": "fw1", "date": "2026-11-03", "from": "a@example.com", "subject": "FW: Portal_[query]_Login fails-C100" } ] }""";
        var runner = new FakeRunner().Answer(search)
            .Answer("""{ "threads": [ { "threadId": "fw1", "category": "OTHER", "brand": "", "summary": "s", "sameAs": " qa00000301 " } ] }""");

        var result = await Fetch(root, prompts, runner);

        Assert.Equal(0, result.Created);
        Assert.Equal([new MailLine("QA00000301", "attached", "FW: Portal_[query]_Login fails-C100")], result.Lines);
        // The classifier was shown the open task, not the done one.
        Assert.Contains("\"id\": \"QA00000301\"", runner.Requests[1].Stdin);
        Assert.DoesNotContain("QA00000302", runner.Requests[1].Stdin);
        var store = new TaskStore(root.Path);
        Assert.Null(store.Load("M-fw1"));
        var target = store.Load("QA00000301")!;
        Assert.Equal(["fw1"], target.SameThreads);
        Assert.Equal(("QA00000301", "tk1", 1), (target.Ticket, target.Mail!.ThreadId, (int)target.Json["extra"]!));

        var again = new FakeRunner().Answer(search);
        var next = await Fetch(root, prompts, again);
        Assert.Equal([new MailLine("QA00000301", "known", "FW: Portal_[query]_Login fails-C100")], next.Lines);
        Assert.Equal([MailFetcher.SearchSchema, MailFetcher.RepliesSchema], again.Requests.Select(r => r.Arguments[^1]));   // no classify call
    }

    [Theory]
    [InlineData("fw2", "tk2")]
    [InlineData("tk2", "fw2")]
    public async Task Two_new_threads_of_one_case_make_one_task_with_the_ticket(string from, string to)
    {
        using var root = MailRoot(out var prompts);
        var runner = new FakeRunner()
            .Answer("""
                { "threads": [
                  { "threadId": "fw2", "date": "2026-11-03", "from": "a@example.com", "subject": "FW: Report export broken-C200" },
                  { "threadId": "tk2", "date": "2026-11-04", "from": "a@example.com", "subject": "QA00000401- Report export broken-C200" }
                ] }
                """)
            .Answer($$"""
                { "threads": [
                  { "threadId": "{{from}}", "category": "OTHER", "brand": "", "summary": "s", "sameAs": "{{to}}" },
                  { "threadId": "{{to}}", "category": "OTHER", "brand": "", "summary": "s" }
                ] }
                """);

        var result = await Fetch(root, prompts, runner);

        Assert.Equal(1, result.Created);
        Assert.Equal(
        [
            new MailLine("QA00000401", "attached", "FW: Report export broken-C200"),
            new MailLine("QA00000401", "created", "Report export broken-C200"),
        ], result.Lines);
        var store = new TaskStore(root.Path);
        Assert.Equal(["QA00000401"], store.LoadAll().Select(t => t.Id));
        var task = store.Load("QA00000401")!;
        Assert.Equal(("QA00000401", "tk2"), (task.Ticket, task.Mail!.ThreadId));
        Assert.Equal(["fw2"], task.SameThreads);
    }

    [Fact]
    public async Task Unknown_self_unlisted_and_conflicting_answers_create_the_tasks_as_before()
    {
        using var root = MailRoot(out var prompts);
        root.File(@"tasks\QA00000501.json", """{ "id": "QA00000501", "status": "active", "ticket": "QA00000501", "title": "Open case" }""");
        root.File(@"tasks\QA00000502.json", """{ "id": "QA00000502", "status": "done", "ticket": "", "title": "Done case" }""");
        var runner = new FakeRunner()
            .Answer("""
                { "threads": [
                  { "threadId": "n1", "date": "2026-11-01", "from": "a@example.com", "subject": "Mail one" },
                  { "threadId": "n2", "date": "2026-11-02", "from": "a@example.com", "subject": "Mail two" },
                  { "threadId": "n3", "date": "2026-11-03", "from": "a@example.com", "subject": "QA00000503 three" },
                  { "threadId": "n4", "date": "2026-11-04", "from": "a@example.com", "subject": "Mail four" },
                  { "threadId": "n5", "date": "2026-11-05", "from": "a@example.com", "subject": "QA00000504 five" }
                ] }
                """)
            .Answer("""
                { "threads": [
                  { "threadId": "n1", "category": "OTHER", "brand": "", "summary": "", "sameAs": "NOPE" },
                  { "threadId": "n2", "category": "OTHER", "brand": "", "summary": "", "sameAs": "n2" },
                  { "threadId": "n3", "category": "OTHER", "brand": "", "summary": "", "sameAs": "QA00000501" },
                  { "threadId": "n4", "category": "OTHER", "brand": "", "summary": "", "sameAs": "QA00000502" },
                  { "threadId": "n5", "category": "OTHER", "brand": "", "summary": "", "sameAs": "n3" }
                ] }
                """);

        var result = await Fetch(root, prompts, runner);

        Assert.Equal(5, result.Created);
        Assert.Equal(["M-n1", "M-n2", "QA00000503", "M-n4", "QA00000504"], result.Lines.Select(l => l.TaskId));
        Assert.All(result.Lines, l => Assert.Equal("created", l.Action));
        var store = new TaskStore(root.Path);
        Assert.All(new[] { "QA00000501", "QA00000502" }, id => Assert.Null(store.Load(id)!.Json["sameThreads"]));
        Assert.Equal("", store.Load("QA00000502")!.Ticket);
    }

    [Fact]
    public async Task A_target_without_a_ticket_takes_the_ticket_of_its_duplicate()
    {
        using var root = MailRoot(out var prompts);
        root.File(@"tasks\M-old1.json", """{ "id": "M-old1", "status": "pending", "ticket": "", "title": "Invoice page slow", "mail": { "threadId": "old1", "subject": "FW: Invoice page slow" } }""");
        var runner = new FakeRunner()
            .Answer("""{ "threads": [ { "threadId": "tk6", "date": "2026-11-05", "from": "a@example.com", "subject": "QA00000601- Invoice page slow" } ] }""")
            .Answer("""{ "threads": [ { "threadId": "tk6", "category": "OTHER", "brand": "", "summary": "", "sameAs": "M-old1" } ] }""");

        var result = await Fetch(root, prompts, runner);

        Assert.Equal([new MailLine("M-old1", "attached", "QA00000601- Invoice page slow")], result.Lines);
        var store = new TaskStore(root.Path);
        Assert.Null(store.Load("QA00000601"));
        var target = store.Load("M-old1")!;
        Assert.Equal(("M-old1", "QA00000601", "old1"), (target.Id, target.Ticket, target.Mail!.ThreadId));
        Assert.Equal(["tk6"], target.SameThreads);

        // Later mail with that ticket attaches to the task by its ticket, without a classify call.
        var later = new FakeRunner().Answer("""{ "threads": [ { "threadId": "re6", "date": "2026-11-06", "from": "a@example.com", "subject": "RE: QA00000601 more" } ] }""");
        Assert.Equal([new MailLine("M-old1", "attached", "RE: QA00000601 more")], (await Fetch(root, prompts, later)).Lines);
        Assert.Equal([MailFetcher.SearchSchema, MailFetcher.RepliesSchema], later.Requests.Select(r => r.Arguments[^1]));
    }

    [Fact]
    public void Same_case_links_merge_in_order_and_never_join_two_tickets()
    {
        PmTask New(string thread, string ticket = "")
        {
            var t = PmTask.Create(ticket.Length > 0 ? ticket : "M-" + thread, "mail", PmStatus.Pending);
            t.Ticket = ticket;
            t.Mail = MailInfo.Create(thread, "s", "f", "d");
            return t;
        }
        var open1 = PmTask.Create("M-o1", "mail", PmStatus.Pending);
        var open2 = PmTask.Create("QA00000702");
        open2.Ticket = "QA00000702";
        Dictionary<string, JsonNode> Answers(params (string Thread, string SameAs)[] links) =>
            links.ToDictionary(l => l.Thread, l => (JsonNode)Json.Obj($$"""{ "sameAs": "{{l.SameAs}}" }"""), StringComparer.OrdinalIgnoreCase);

        // A cycle among new threads ends in one group, kept as the thread with the ticket.
        var (a, b, c) = (New("a"), New("b"), New("c", "QA00000701"));
        Assert.Equal([(a, c), (b, c)], MailFetcher.SameCases([a, b, c], [open1, open2], Answers(("a", "b"), ("b", "c"), ("c", "a"))));

        // A chain that would join two tickets stops before the second one.
        var (x, y, z) = (New("x", "QA00000711"), New("y"), New("z", "QA00000712"));
        Assert.Equal([(y, x)], MailFetcher.SameCases([x, y, z], [open1, open2], Answers(("x", "y"), ("y", "z"))));

        // A group with an open task is kept as that task, also when a thread with a ticket joins it; unknown ids and other tickets do not count.
        var (d, e) = (New("d"), New("e", "QA00000721"));
        Assert.Equal([(d, open1), (e, open1)], MailFetcher.SameCases([d, e], [open1, open2], Answers(("d", "M-o1"), ("e", "d"))));
        Assert.Empty(MailFetcher.SameCases([d, e], [open1, open2], Answers(("d", "QA00000799"), ("e", "QA00000702"))));
    }

    [Fact]
    public void Same_case_threads_are_optional_and_survive_a_round_trip()
    {
        using var root = new TempRoot();
        root.File(@"tasks\M-r1.json", """{ "id": "M-r1", "status": "pending", "mail": { "threadId": "r1" }, "future": [1, 2] }""");
        var store = new TaskStore(root.Path);
        var task = store.Load("M-r1")!;
        Assert.Empty(task.SameThreads);
        task.SameThreads = ["s1", "s2"];
        store.Save(task);
        var again = store.Load("M-r1")!;
        Assert.Equal(["s1", "s2"], again.SameThreads);
        Assert.Equal(("r1", 2), (again.Mail!.ThreadId, (int)again.Json["future"]![1]!));
    }

    [Fact]
    public async Task A_failed_search_writes_nothing()
    {
        using var root = new TempRoot();
        TestRules.Write(root);
        var runner = new FakeRunner().Fail("claude exit 1: no auth");
        var result = await new MailFetcher(runner).RunAsync(root.Path, new PromptFiles(root.Path), "claude", null, CancellationToken.None);
        Assert.True(result.SearchFailed);
        Assert.Equal("claude exit 1: no auth", result.FailReason);
        Assert.False(Directory.Exists(Path.Combine(root.Path, "tasks")));

        var bad = await new MailFetcher(new FakeRunner().Answer("""{ "nothreads": [] }""")).RunAsync(root.Path, new PromptFiles(root.Path), "claude", null, CancellationToken.None);
        Assert.Equal("unparseable answer", bad.FailReason);
    }
}
