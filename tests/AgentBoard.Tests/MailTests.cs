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

        Assert.Equal(2, runner.Requests.Count);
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
