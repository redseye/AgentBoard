using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>
/// "New reply": the replies step (each thread's message list), what a mail fetch remembers of a task's threads
/// ("seenThreads"), when it flags a reply ("newReplyAt"), the own-senders setting, and the chip and "Got it" on the board.
/// Temp folders and canned answers only; addresses, ids and times are made up.
/// </summary>
public class NewReplyTests
{
    static readonly Strings S = Strings.Load();

    const string Client = "client@example.com";          // someone else
    const string Me = "me@example.net";                  // an own address
    const string Coworker = "lee@mail.example.org";      // under an own domain
    const string Stamp = @"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$";

    // Gmail-like message ids: 16 hex digits, a later message has a larger id.
    const string Id0 = "19a0000000000a00", Id1 = "19a0000000000a01", Id2 = "19a0000000000a02", Id3 = "19a0000000000a03";

    /// <summary>A data root whose settings.json has the test ticket pattern and the own senders me@example.net and example.org.</summary>
    static TempRoot Root(out PromptFiles prompts)
    {
        var root = new TempRoot();
        root.File(AppSettings.FileName, new JsonObject
        {
            ["mail"] = new JsonObject { ["query"] = "from:example.com", ["ownSenders"] = new JsonArray("me@example.net", "example.org") },
            ["ticketPattern"] = TestRules.TicketPattern,
        }.ToJsonString());
        prompts = new PromptFiles(root.Dir("Prompts"));
        root.File(@"Prompts\mail-prompt.md", "P");
        return root;
    }

    /// <summary>A search answer (the step as it always was): each thread with its subject, all on one day.</summary>
    static string Search(params (string Id, string Subject)[] threads) => new JsonObject
    {
        ["threads"] = new JsonArray(threads.Select(t => (JsonNode)new JsonObject
            { ["threadId"] = t.Id, ["date"] = "2026-11-20", ["from"] = Client, ["subject"] = t.Subject }).ToArray()),
    }.ToJsonString();

    static JsonObject Msg(string id, string from, bool sent = false) => new() { ["id"] = id, ["from"] = from, ["sent"] = sent };

    static JsonObject Read(string threadId, params JsonObject[] messages) => new() { ["threadId"] = threadId, ["messages"] = new JsonArray(messages) };

    /// <summary>A replies answer: each thread with every message it has.</summary>
    static string Replies(params JsonObject[] threads) => new JsonObject { ["threads"] = new JsonArray(threads) }.ToJsonString();

    static Task<MailFetcher.Result> Fetch(TempRoot root, PromptFiles prompts, FakeRunner runner, IProgress<MailFetcher.Progress>? progress = null) =>
        new MailFetcher(runner).RunAsync(root.Path, prompts, "claude", progress, CancellationToken.None);

    /// <summary>A task holding <paramref name="thread"/>, with what the last fetch saw of it (2 messages, newest Id2) unless <paramref name="seen"/> is false.</summary>
    static string TaskFile(TempRoot root, string id, string status, bool seen = true, string extra = "", string thread = "th1")
    {
        var seenJson = seen ? $$""", "seenThreads": { "{{thread}}": { "messageCount": 2, "newestId": "{{Id2}}" } }""" : "";
        return root.File($@"tasks\{id}.json", $$"""
            { "id": "{{id}}", "status": "{{status}}", "ticket": "{{id}}", "title": "Task {{id}}", "mail": { "threadId": "{{thread}}", "subject": "{{id}} case" },
              "updatedAt": "2026-11-20 10:00"{{seenJson}}{{extra}} }
            """);
    }

    static PmTask Load(TempRoot root, string id) => new TaskStore(root.Path).Load(id)!;

    sealed class Steps : IProgress<MailFetcher.Progress>
    {
        public List<string> Seen { get; } = [];
        public void Report(MailFetcher.Progress value) => Seen.Add(value.Step);
    }

    [Fact]
    public async Task A_thread_seen_for_the_first_time_is_only_remembered_and_a_new_task_gets_its_baseline_in_the_same_fetch()
    {
        using var root = Root(out var prompts);
        TaskFile(root, "QA00000801", "active", seen: false);                       // a task from before this feature
        var search = Search(("th1", "RE: QA00000801 case"), ("n1", "Something new"));
        var runner = new FakeRunner()
            .Answer(search)
            .Answer("""{ "threads": [ { "threadId": "n1", "category": "OTHER", "brand": "", "summary": "" } ] }""")
            .Answer(Replies(Read("th1", Msg(Id1, Client), Msg(Id2, Me, sent: true), Msg(Id3, Client)), Read("n1", Msg("19a0000000000b01", Client))));
        var steps = new Steps();

        var result = await Fetch(root, prompts, runner, steps);

        Assert.Equal([new MailLine("QA00000801", "known", "RE: QA00000801 case"), new MailLine("M-n1", "created", "Something new")], result.Lines);
        Assert.Null(result.RepliesFailure);
        Assert.Equal(["search", "found", "classify", "replies"], steps.Seen);
        var tools = GmailTools.Default;
        Assert.Equal(HeadlessArgs.Mail(MailFetcher.RepliesAllowedTools(tools), MailFetcher.RepliesSchema, tools), runner.Requests[2].Arguments);
        Assert.Equal(tools.Read, MailFetcher.RepliesAllowedTools(tools));                // get_thread only
        Assert.Contains("with messageFormat METADATA_ONLY", runner.Requests[2].Stdin);
        Assert.EndsWith("Threads:\nth1\nn1", runner.Requests[2].Stdin);
        var known = Load(root, "QA00000801");
        Assert.Equal((new ThreadSeen(3, Id3), false, "active"), (known.SeenOf("th1"), known.HasNewReply, known.Status));
        var created = Load(root, "M-n1");                                           // a new task: remembered, never flagged
        Assert.Equal((new ThreadSeen(1, "19a0000000000b01"), false), (created.SeenOf("n1"), created.HasNewReply));

        // The client writes in the new task's thread before the next fetch: that fetch flags it.
        var next = await Fetch(root, prompts, new FakeRunner().Answer(search)
            .Answer(Replies(Read("th1", Msg(Id1, Client), Msg(Id2, Me, sent: true), Msg(Id3, Client)),
                Read("n1", Msg("19a0000000000b01", Client), Msg("19a0000000000b02", Client)))));
        Assert.Equal([new MailLine("QA00000801", "known", "RE: QA00000801 case"), new MailLine("M-n1", "replied", "Something new")], next.Lines);
        Assert.Equal((true, "pending"), (Load(root, "M-n1").HasNewReply, Load(root, "M-n1").Status));
        Assert.False(Load(root, "QA00000801").HasNewReply);
    }

    [Fact]
    public async Task A_new_message_from_someone_else_flags_the_task_and_ends_its_wait()
    {
        using var root = Root(out var prompts);
        TaskFile(root, "QA00000802", "active", extra: """, "waitingSince": "2026-11-19 09:00", "futureField": [1, 2]""");
        var search = Search(("th1", "RE: QA00000802 case"));
        var replies = Replies(Read("th1", Msg(Id1, Client), Msg(Id2, Me, sent: true), Msg(Id3, Client)));

        var result = await Fetch(root, prompts, new FakeRunner().Answer(search).Answer(replies));

        Assert.Equal([new MailLine("QA00000802", "replied", "RE: QA00000802 case")], result.Lines);
        var task = Load(root, "QA00000802");
        Assert.Matches(Stamp, task.NewReplyAt);                                     // as waitingSince is written
        Assert.Equal(("active", false, new ThreadSeen(3, Id3)), (task.Status, task.Json.ContainsKey("waitingSince"), task.SeenOf("th1")));
        Assert.Equal(2, task.Json["futureField"]!.AsArray().Count);

        // The same messages again are nothing new: no line of its own, and the flag keeps its time.
        var flaggedAt = task.NewReplyAt;
        var again = await Fetch(root, prompts, new FakeRunner().Answer(search).Answer(replies));
        Assert.Equal("known", again.Lines.Single().Action);
        Assert.Equal(flaggedAt, Load(root, "QA00000802").NewReplyAt);
    }

    [Theory]
    [InlineData(Me, false)]
    [InlineData("ME@Example.NET", false)]
    [InlineData(Coworker, false)]
    [InlineData("alias@example.com", true)]                                         // SENT: the user's own mail, whatever the address
    public async Task A_new_message_from_an_own_sender_or_sent_by_the_user_is_not_a_reply_but_is_remembered(string from, bool sent)
    {
        using var root = Root(out var prompts);
        TaskFile(root, "QA00000803", "active");

        var result = await Fetch(root, prompts, new FakeRunner().Answer(Search(("th1", "RE: QA00000803 case")))
            .Answer(Replies(Read("th1", Msg(Id1, Client), Msg(Id2, Client), Msg(Id3, from, sent)))));

        Assert.Equal("known", result.Lines.Single().Action);
        var task = Load(root, "QA00000803");
        Assert.Equal((false, new ThreadSeen(3, Id3)), (task.HasNewReply, task.SeenOf("th1")));
    }

    [Fact]
    public async Task More_messages_without_a_newer_one_are_no_reply_and_a_smaller_count_is_remembered()
    {
        using var root = Root(out var prompts);
        TaskFile(root, "QA00000804", "pending");
        var search = Search(("th1", "RE: QA00000804 case"));

        // Three messages now, but none newer than the newest one seen (Id2): no reply.
        var result = await Fetch(root, prompts, new FakeRunner().Answer(search).Answer(Replies(Read("th1", Msg(Id0, Client), Msg(Id1, Client), Msg(Id2, Me)))));
        Assert.Equal("known", result.Lines.Single().Action);
        Assert.Equal((false, new ThreadSeen(3, Id2)), (Load(root, "QA00000804").HasNewReply, Load(root, "QA00000804").SeenOf("th1")));

        // A message was deleted: the count goes down and the newest id seen stays.
        var shrunk = await Fetch(root, prompts, new FakeRunner().Answer(search).Answer(Replies(Read("th1", Msg(Id1, Client)))));
        Assert.Equal("known", shrunk.Lines.Single().Action);
        Assert.Equal((false, new ThreadSeen(1, Id2)), (Load(root, "QA00000804").HasNewReply, Load(root, "QA00000804").SeenOf("th1")));
    }

    [Fact]
    public async Task The_threads_of_deleted_tasks_are_not_read()
    {
        using var root = Root(out var prompts);
        var deleted = TaskFile(root, "QA00000805", "deleted", extra: """, "deletedFrom": "active", "deletedAt": "2026-11-21 09:00" """);
        TaskFile(root, "QA00000815", "active", thread: "th5");
        var bytes = File.ReadAllBytes(deleted);
        var runner = new FakeRunner().Answer(Search(("th1", "RE: QA00000805 case"), ("th5", "RE: QA00000815 case")))
            .Answer(Replies(Read("th5", Msg(Id3, Client))));

        var result = await Fetch(root, prompts, runner);

        Assert.Equal(["known", "replied"], result.Lines.Select(l => l.Action));
        Assert.EndsWith("Threads:\nth5", runner.Requests[1].Stdin);
        Assert.Equal(bytes, File.ReadAllBytes(deleted));

        // Only a deleted task's thread: no replies call at all.
        var alone = new FakeRunner().Answer(Search(("th1", "RE: QA00000805 case")));
        Assert.Equal("known", (await Fetch(root, prompts, alone)).Lines.Single().Action);
        Assert.Single(alone.Requests);
    }

    [Fact]
    public async Task A_done_task_is_flagged_and_stays_done_with_its_done_time()
    {
        using var root = Root(out var prompts);
        TaskFile(root, "QA00000806", "done");

        var result = await Fetch(root, prompts, new FakeRunner().Answer(Search(("th1", "RE: QA00000806 case"))).Answer(Replies(Read("th1", Msg(Id3, Client)))));

        Assert.Equal(new MailLine("QA00000806", "replied", "RE: QA00000806 case"), result.Lines.Single());
        var task = Load(root, "QA00000806");
        Assert.Matches(Stamp, task.NewReplyAt);
        Assert.Equal(("done", "2026-11-20 10:00"), (task.Status, task.UpdatedAt));       // the done list's time and order stay
    }

    [Fact]
    public async Task A_thread_attached_by_ticket_joins_the_task_s_threads_and_flags_it_when_someone_else_wrote()
    {
        using var root = Root(out var prompts);
        TaskFile(root, "QA00000807", "active");
        root.File(@"tasks\QA00000808.json", """{ "id": "QA00000808", "status": "pending", "source": "manual", "ticket": "QA00000808", "title": "By hand", "mail": null }""");
        var search = Search(("re7", "RE: QA00000807 more"), ("tk8", "QA00000808 first mail"));
        var runner = new FakeRunner().Answer(search)
            .Answer(Replies(Read("re7", Msg(Id1, Me, sent: true), Msg(Id2, Client)), Read("tk8", Msg("19a0000000000c01", Coworker))));

        var result = await Fetch(root, prompts, runner);

        Assert.Equal([new MailLine("QA00000807", "attached", "RE: QA00000807 more"), new MailLine("QA00000808", "attached", "QA00000808 first mail")], result.Lines);
        var withMail = Load(root, "QA00000807");
        Assert.Equal(["re7"], withMail.SameThreads);
        Assert.Equal(("th1", "active", true), (withMail.Mail!.ThreadId, withMail.Status, withMail.HasNewReply));
        Assert.Equal((new ThreadSeen(2, Id2), new ThreadSeen(2, Id2)), (withMail.SeenOf("re7"), withMail.SeenOf("th1")));
        var byHand = Load(root, "QA00000808");                                       // the mail is filled in; only a coworker wrote
        Assert.Equal(("tk8", "pending", false), (byHand.Mail!.ThreadId, byHand.Status, byHand.HasNewReply));
        Assert.Equal(new ThreadSeen(1, "19a0000000000c01"), byHand.SeenOf("tk8"));
        Assert.Empty(byHand.SameThreads);

        // Next time both threads are known, and nothing asks the classifier.
        var again = new FakeRunner().Answer(search).Answer(Replies(Read("re7", Msg(Id1, Me, sent: true), Msg(Id2, Client)), Read("tk8", Msg("19a0000000000c01", Coworker))));
        Assert.Equal(["known", "known"], (await Fetch(root, prompts, again)).Lines.Select(l => l.Action));
        Assert.Equal(2, again.Requests.Count);                                     // search and replies
    }

    [Fact]
    public async Task A_same_case_thread_flags_an_open_task_but_not_a_task_made_in_the_same_fetch()
    {
        using var root = Root(out var prompts);
        root.File(@"tasks\M-o1.json", """{ "id": "M-o1", "status": "pending", "ticket": "", "title": "Invoice page slow", "mail": { "threadId": "o1", "subject": "Invoice page slow" } }""");
        var runner = new FakeRunner()
            .Answer(Search(("fw1", "FW: Invoice page slow"), ("n5", "Report export broken"), ("n6", "FW: Report export broken")))
            .Answer("""
                { "threads": [
                  { "threadId": "fw1", "category": "OTHER", "brand": "", "summary": "", "sameAs": "M-o1" },
                  { "threadId": "n5", "category": "OTHER", "brand": "", "summary": "" },
                  { "threadId": "n6", "category": "OTHER", "brand": "", "summary": "", "sameAs": "n5" }
                ] }
                """)
            .Answer(Replies(
                Read("fw1", Msg(Id1, Coworker), Msg(Id2, Client)),
                Read("n5", Msg("19a0000000000d01", Client)),
                Read("n6", Msg("19a0000000000d02", Client), Msg("19a0000000000d03", Client))));

        var result = await Fetch(root, prompts, runner);

        Assert.Equal(
        [
            new MailLine("M-o1", "attached", "FW: Invoice page slow"),
            new MailLine("M-n5", "created", "Report export broken"),
            new MailLine("M-n5", "attached", "FW: Report export broken"),
        ], result.Lines);
        var open = Load(root, "M-o1");
        Assert.Equal(["fw1"], open.SameThreads);
        Assert.Equal((true, new ThreadSeen(2, Id2)), (open.HasNewReply, open.SeenOf("fw1")));
        var made = Load(root, "M-n5");
        Assert.Equal(["n6"], made.SameThreads);
        Assert.False(made.HasNewReply);
        Assert.Equal((new ThreadSeen(1, "19a0000000000d01"), new ThreadSeen(2, "19a0000000000d03")), (made.SeenOf("n5"), made.SeenOf("n6")));
    }

    [Fact]
    public async Task A_failed_or_incomplete_replies_call_changes_nothing_and_the_fetch_still_succeeds()
    {
        using var root = Root(out var prompts);
        var one = TaskFile(root, "QA00000821", "active");
        var two = TaskFile(root, "QA00000822", "active", thread: "th2");
        var (oneBytes, twoBytes) = (File.ReadAllBytes(one), File.ReadAllBytes(two));
        var search = Search(("th1", "RE: QA00000821 case"), ("th2", "RE: QA00000822 case"), ("n9", "Something new"));
        const string Classify = """{ "threads": [ { "threadId": "n9", "category": "OTHER", "brand": "", "summary": "" } ] }""";
        var replyInTh1 = Read("th1", Msg(Id1, Client), Msg(Id2, Client), Msg(Id3, Client));

        // The call fails; the answer misses a thread it was asked for; the answer does not parse.
        foreach (var (runner, reason) in new[]
        {
            (new FakeRunner().Answer(search).Answer(Classify).Fail("claude exit 1: timed out"), "claude exit 1: timed out"),
            (new FakeRunner().Answer(search).Answer(Classify).Answer(Replies(replyInTh1, Read("n9", Msg(Id1, Client)))), "the answer missed thread th2"),
            (new FakeRunner().Answer(search).Answer(Classify).Answer("""{ "nothreads": [] }"""), "unparseable answer"),
        })
        {
            File.Delete(Path.Combine(root.Path, @"tasks\M-n9.json"));
            var result = await Fetch(root, prompts, runner);

            Assert.Equal((false, reason, 1), (result.SearchFailed, result.RepliesFailure, result.Created));
            Assert.Equal(["known", "known", "created"], result.Lines.Select(l => l.Action));
            Assert.Equal(oneBytes, File.ReadAllBytes(one));                              // no flag, no baseline change
            Assert.Equal(twoBytes, File.ReadAllBytes(two));
            Assert.Null(Load(root, "M-n9").SeenOf("n9"));                                // the new task is saved, without a baseline
        }
    }

    [Fact]
    public async Task Twelve_threads_are_read_in_two_calls()
    {
        using var root = Root(out var prompts);
        var ids = Enumerable.Range(1, 12).Select(i => $"t{i:00}").ToArray();
        foreach (var (thread, i) in ids.Select((t, i) => (t, i)))
            TaskFile(root, $"QA{830 + i:00000000}", "active", seen: false, thread: thread);
        var runner = new FakeRunner().Answer(Search(ids.Select(t => (t, "RE: " + t)).ToArray()))
            .Answer(Replies(ids.Take(10).Select(t => Read(t, Msg(Id1, Client))).ToArray()))
            .Answer(Replies(ids.Skip(10).Select(t => Read(t, Msg(Id1, Client))).ToArray()));

        var result = await Fetch(root, prompts, runner);

        Assert.Null(result.RepliesFailure);
        Assert.Equal(3, runner.Requests.Count);
        Assert.EndsWith("Threads:\n" + string.Join("\n", ids.Take(10)), runner.Requests[1].Stdin);
        Assert.EndsWith("Threads:\nt11\nt12", runner.Requests[2].Stdin);
        Assert.All(new TaskStore(root.Path).LoadAll(), t => Assert.Equal(new ThreadSeen(1, Id1), t.SeenOf(t.Mail!.ThreadId)));
    }

    [Fact]
    public void The_replies_answer_is_read_leniently()
    {
        var read = MailFetcher.ReadReplies(Json.Obj("""
            { "threads": [
              { "threadId": " th1 ", "messages": [ { "id": " 19A0000000000A01 ", "from": " a@example.com ", "sent": "true" }, { "id": "m-2", "from": "b" },
                                                  { "id": "19a0000000000a0100", "from": "c" }, { "id": "19a0000000000a02", "from": "d", "sent": false }, "x", null ] },
              { "threadId": "TH1", "messages": [] },
              { "threadId": "th2" },
              "y"
            ] }
            """));
        Assert.Equal(["th1", "th2"], read.Keys);
        Assert.Equal([new MailFetcher.MessageMeta("19A0000000000A01", "a@example.com", true), new MailFetcher.MessageMeta("19a0000000000a02", "d", false)], read["TH1"]);
        Assert.Empty(read["th2"]);

        // A thread read without any message is left alone.
        var task = PmTask.Create("M-x", "mail", PmStatus.Pending);
        Assert.Equal((false, false), MailFetcher.Observe(task, "th2", read["th2"], new MailSettings(), newToTask: true));
        Assert.Null(task.Json["seenThreads"]);
    }

    [Fact]
    public void The_replies_answer_reads_each_message_s_date_and_an_answer_without_dates_still_reads()
    {
        var read = MailFetcher.ReadReplies(Json.Obj("""
            { "threads": [
              { "threadId": "th1", "messages": [
                  { "id": "19a0000000000a01", "from": "a@example.com", "sent": false, "date": "2026-11-21T03:04:05Z" },
                  { "id": "19a0000000000a02", "from": "b@example.com", "sent": false, "date": " 2026-11-21T11:04:05+08:00 " },
                  { "id": "19a0000000000a03", "from": "c@example.com", "sent": false, "date": "2026-11-21 03:04" },
                  { "id": "19a0000000000a04", "from": "d@example.com", "sent": false, "date": "" },
                  { "id": "19a0000000000a05", "from": "e@example.com", "sent": false, "date": "not a date" },
                  { "id": "19a0000000000a06", "from": "f@example.com", "sent": false, "date": { "x": 1 } },
                  { "id": "19a0000000000a07", "from": "g@example.com", "sent": true } ] },
              { "threadId": "th2", "messages": [ { "id": "19a0000000000b01", "from": "h@example.com", "sent": false } ] }
            ] }
            """));

        var at = new DateTimeOffset(2026, 11, 21, 3, 4, 5, TimeSpan.Zero);
        Assert.Equal([at, at, at.AddSeconds(-5), null, null, null, null], read["th1"].Select(m => m.Date));
        Assert.Equal(TimeSpan.FromHours(8), read["th1"][1].Date!.Value.Offset);       // the same instant, as written
        Assert.Equal(TimeSpan.Zero, read["th1"][2].Date!.Value.Offset);               // no offset: UTC, as the tool's dates are
        Assert.Equal(new MailFetcher.MessageMeta("19a0000000000a07", "g@example.com", true), read["th1"][6]);
        // The shape from before dates: every message reads, without a date.
        Assert.Equal([new MailFetcher.MessageMeta("19a0000000000b01", "h@example.com", false)], read["th2"]);
    }

    [Fact]
    public void The_replies_step_asks_for_each_message_s_date_and_still_reads_metadata_only()
    {
        var schema = Json.Obj(MailFetcher.RepliesSchema);
        var message = schema["properties"]!["threads"]!["items"]!["properties"]!["messages"]!["items"]!;
        Assert.Equal("string", (string)message["properties"]!["date"]!["type"]!);
        Assert.Equal(["id", "from", "sent", "date"], message["required"]!.AsArray().Select(n => (string)n!));
        var prompt = MailFetcher.RepliesPrompt(["th1"], GmailTools.Default);
        Assert.Contains("and date (the message's date exactly as the tool returned it, such as 2026-01-02T03:04:05Z; empty when the tool gave none)", prompt);
        Assert.Contains("\"sent\":false,\"date\":\"...\"", prompt);
        Assert.Contains("with messageFormat METADATA_ONLY", prompt);
        Assert.Equal(GmailTools.Default.Read, MailFetcher.RepliesAllowedTools(GmailTools.Default));
    }

    const string CreatedAt = "2026-11-20 10:00";                                    // local time, as task files store it

    /// <summary>A local time of this machine's zone written as the UTC date the tool gives (2026-11-20T02:01:00Z where local time is UTC+8).</summary>
    static string Utc(string local) =>
        new DateTimeOffset(DateTime.ParseExact(local, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).UtcDateTime
            .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The same instant as a local time of this machine, written with an offset <paramref name="shiftHours"/> away from the local one.</summary>
    static string Shifted(string local, int shiftHours)
    {
        var instant = new DateTimeOffset(DateTime.ParseExact(local, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        return instant.ToOffset(instant.Offset + TimeSpan.FromHours(shiftHours)).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
    }

    static MailFetcher.MessageMeta Dated(string id, string from, string? date, bool sent = false) => new(id, from, sent, MailFetcher.MessageDate(date));

    static PmTask TaskCreated(string createdAt)
    {
        var task = PmTask.Create("QA00000841", "mail", PmStatus.Active);
        task.CreatedAt = createdAt;
        return task;
    }

    [Theory]
    [InlineData(CreatedAt, "2026-11-23 09:00:00", Client, false, true)]           // someone else wrote days after the task was made
    [InlineData(CreatedAt, "2026-11-20 10:01:00", Client, false, true)]           // the next minute
    [InlineData(CreatedAt, "2026-11-19 16:00:00", Client, false, false)]          // before the task
    [InlineData(CreatedAt, "2026-11-20 10:00:00", Client, false, false)]          // equal
    [InlineData(CreatedAt, "2026-11-20 10:00:59", Client, false, false)]          // in the minute createdAt names
    [InlineData(CreatedAt, "2026-11-23 09:00:00", "alias@example.com", true, false)]  // sent by the user
    [InlineData(CreatedAt, "2026-11-23 09:00:00", Me, false, false)]              // an own address
    [InlineData(CreatedAt, "2026-11-23 09:00:00", Coworker, false, false)]        // under an own domain
    [InlineData(CreatedAt, null, Client, false, false)]                           // no date
    [InlineData("", "2026-11-23 09:00:00", Client, false, false)]                 // a task without createdAt
    [InlineData("2026-11-20 10:00:00", "2026-11-23 09:00:00", Client, false, false)]  // a createdAt that is not in the stored pattern
    public void A_thread_seen_for_the_first_time_has_a_reply_when_someone_else_wrote_after_the_task_was_created(
        string createdAt, string? local, string from, bool sent, bool expected)
    {
        var task = TaskCreated(createdAt);
        var mail = new MailSettings { OwnSenders = ["me@example.net", "example.org"] };
        // The mail the task came from (before it was made), then the message under test.
        var messages = new[] { Dated(Id1, Client, Utc("2026-11-19 15:00:00")), Dated(Id2, from, local is null ? null : Utc(local), sent) };

        Assert.Equal((true, expected), MailFetcher.Observe(task, "th1", messages, mail, newToTask: false));
        Assert.Equal(new ThreadSeen(2, Id2), task.SeenOf("th1"));                     // remembered in every case
    }

    [Fact]
    public void The_creation_time_is_local_and_the_message_dates_are_compared_as_instants()
    {
        // Each date is written so that reading its digits as local time would put it on the wrong side of createdAt.
        foreach (var (date, expected) in new[]
        {
            (Shifted("2026-11-20 10:01:00", -2), true),                              // local 10:01, its digits say 08:01
            (Shifted("2026-11-20 09:59:59", +2), false),                             // local 09:59, its digits say 11:59
            (Utc("2026-11-20 10:01:00"), true),
            (Utc("2026-11-20 09:59:59"), false),
        })
        {
            var task = TaskCreated(CreatedAt);
            Assert.Equal((true, expected), MailFetcher.Observe(task, "th1", [Dated(Id1, Client, date)], new MailSettings(), newToTask: false));
        }
    }

    [Fact]
    public void The_dates_count_only_on_first_sight_a_joining_thread_and_a_seen_thread_keep_their_rules()
    {
        var mail = new MailSettings();
        // A thread that joins the task now: any reply counts, whatever its date (none, or before the task).
        var joining = TaskCreated(CreatedAt);
        Assert.Equal((true, true), MailFetcher.Observe(joining, "re1", [Dated(Id1, Client, Utc("2026-11-19 15:00:00"))], mail, newToTask: true));
        Assert.Equal((true, true), MailFetcher.Observe(joining, "re2", [Dated(Id1, Client, null)], mail, newToTask: true));

        // A seen thread: only a message newer than the newest one seen counts, whatever the dates say.
        var seen = TaskCreated(CreatedAt);
        seen.SetSeen("th1", new ThreadSeen(2, Id2));
        var late = Utc("2026-11-23 09:00:00");
        Assert.Equal((true, false), MailFetcher.Observe(seen, "th1", [Dated(Id1, Client, late), Dated(Id2, Client, late), Dated("19a00000000009ff", Client, late)], mail, newToTask: false));
        Assert.Equal((true, true), MailFetcher.Observe(seen, "th1", [Dated(Id2, Client, late), Dated(Id3, Client, null)], mail, newToTask: false));
    }

    [Fact]
    public async Task The_first_fetch_flags_a_known_thread_answered_after_the_task_was_made_once_but_never_a_task_made_in_that_fetch()
    {
        using var root = Root(out var prompts);
        TaskFile(root, "QA00000842", "active", seen: false, extra: $$""", "createdAt": "{{CreatedAt}}", "waitingSince": "2026-11-21 09:00" """);
        TaskFile(root, "QA00000843", "pending", seen: false, thread: "th3", extra: $$""", "createdAt": "{{CreatedAt}}" """);
        var search = Search(("th1", "RE: QA00000842 case"), ("th3", "RE: QA00000843 case"), ("n1", "Something new"));
        var later = DateTimeOffset.UtcNow.AddDays(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);  // after the new task is made
        static JsonObject DatedMsg(string id, string from, string date, bool sent = false) => new() { ["id"] = id, ["from"] = from, ["sent"] = sent, ["date"] = date };
        var replies = Replies(
            Read("th1", DatedMsg(Id1, Client, Utc("2026-11-19 15:00:00")), DatedMsg(Id2, Me, Utc("2026-11-20 11:00:00"), sent: true), DatedMsg(Id3, Client, Utc("2026-11-24 08:30:00"))),
            Read("th3", DatedMsg(Id1, Client, Utc("2026-11-19 15:00:00")), DatedMsg(Id2, Me, Utc("2026-11-24 08:30:00"), sent: true)),
            Read("n1", DatedMsg("19a0000000000b01", Client, later)));

        var result = await Fetch(root, prompts, new FakeRunner().Answer(search)
            .Answer("""{ "threads": [ { "threadId": "n1", "category": "OTHER", "brand": "", "summary": "" } ] }""").Answer(replies));

        Assert.Equal(
        [
            new MailLine("QA00000842", "replied", "RE: QA00000842 case"),
            new MailLine("QA00000843", "known", "RE: QA00000843 case"),                // only the user wrote after it was made
            new MailLine("M-n1", "created", "Something new"),
        ], result.Lines);
        var flagged = Load(root, "QA00000842");
        Assert.Matches(Stamp, flagged.NewReplyAt);
        Assert.Equal(("active", false, new ThreadSeen(3, Id3)), (flagged.Status, flagged.IsWaiting, flagged.SeenOf("th1")));
        Assert.Equal((false, new ThreadSeen(2, Id2)), (Load(root, "QA00000843").HasNewReply, Load(root, "QA00000843").SeenOf("th3")));
        var made = Load(root, "M-n1");
        Assert.Equal((false, new ThreadSeen(1, "19a0000000000b01")), (made.HasNewReply, made.SeenOf("n1")));

        // The next fetch has seen the thread: the same messages flag nothing, and the flag keeps its time.
        var flaggedAt = flagged.NewReplyAt;
        var again = await Fetch(root, prompts, new FakeRunner().Answer(search).Answer(replies));
        Assert.Equal(["known", "known", "known"], again.Lines.Select(l => l.Action));
        Assert.Equal(flaggedAt, Load(root, "QA00000842").NewReplyAt);
        Assert.False(Load(root, "M-n1").HasNewReply);
    }

    [Fact]
    public void Own_senders_match_addresses_exactly_and_domains_with_their_subdomains()
    {
        var mail = new MailSettings { OwnSenders = MailSettings.SplitSenders(" me@example.net; @example.org,\nEXAMPLE.org  other@example.com ") };
        Assert.Equal(["me@example.net", "example.org", "other@example.com"], mail.OwnSenders);
        Assert.True(mail.IsOwnSender("me@example.net"));
        Assert.True(mail.IsOwnSender(" ME@Example.NET "));
        Assert.False(mail.IsOwnSender("you@example.net"));                         // an address entry is that address only
        Assert.True(mail.IsOwnSender("a@example.org"));
        Assert.True(mail.IsOwnSender("a@mail.EXAMPLE.org"));
        Assert.False(mail.IsOwnSender("a@notexample.org"));
        Assert.False(mail.IsOwnSender("example.org"));
        Assert.False(mail.IsOwnSender(""));
        Assert.False(new MailSettings().IsOwnSender(Me));                           // no entries: every sender counts
    }

    [Fact]
    public void The_own_senders_setting_round_trips_through_the_file_and_the_settings_page()
    {
        using var root = new TempRoot();
        root.File(AppSettings.FileName, """{ "mail": { "query": "from:example.com", "ownSenders": ["me@example.net", " example.org ", "me@example.net"] }, "future": 1 }""");
        var (settings, error) = AppSettings.Load(root.Path);
        Assert.Null(error);
        Assert.Equal(["me@example.net", "example.org"], settings.Mail.OwnSenders);
        settings.Save(root.Path);                                                   // unchanged: kept as written
        Assert.Equal(3, Json.Obj(File.ReadAllText(AppSettings.PathIn(root.Path)))["mail"]!["ownSenders"]!.AsArray().Count);

        var vm = SettingsVm.Create(root);
        Assert.Equal(("me@example.net, example.org", false), (vm.Mail.OwnSenders, vm.IsSettingsDirty));
        vm.Mail.OwnSenders = "example.org;  @example.com";
        Assert.True(vm.IsSettingsDirty);
        vm.SaveSettingsCommand.Execute(null);

        Assert.False(vm.IsSettingsDirty);
        var json = Json.Obj(File.ReadAllText(AppSettings.PathIn(root.Path)));
        Assert.Equal(["example.org", "example.com"], json["mail"]!["ownSenders"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(("from:example.com", 1), ((string)json["mail"]!["query"]!, (int)json["future"]!));
        Assert.Equal(["example.org", "example.com"], AppSettings.Load(root.Path).Settings.Mail.OwnSenders);
    }

    // Not a dry run (that refuses Fetch mail); the runner and launcher are fakes.
    static MainViewModel Board(TempRoot root, FakeRunner? runner = null) =>
        new(new MainViewModel.Services(root.Path, false, new TaskStore(root.Path), new ProviderRegistry([new FakeProvider(ToolIds.Claude, [])]),
            new DryRunTerminalLauncher(new WindowsTerminalDescriber()), runner ?? new FakeRunner(), new PromptFiles(TestPrompts.Dir())), S) { Host = new AnsweringHost(true) };

    [Fact]
    public async Task Got_it_clears_the_flag_on_every_page_and_mark_done_clears_it_too()
    {
        using var root = new TempRoot();
        const string Flag = """, "newReplyAt": "2026-11-28 09:00" """;
        root.File(@"tasks\QA00000811.json", $$"""{ "id": "QA00000811", "status": "pending", "ticket": "QA00000811", "title": "Task QA00000811"{{Flag}} }""");
        root.File(@"tasks\QA00000812.json", $$"""{ "id": "QA00000812", "status": "pending", "ticket": "QA00000812", "title": "Task QA00000812"{{Flag}} }""");
        root.File(@"tasks\QA00000813.json", $$"""{ "id": "QA00000813", "status": "active", "ticket": "QA00000813", "title": "Task QA00000813", "session": { "sessionId": "s-813" }{{Flag}} }""");
        var done = root.File(@"tasks\QA00000814.json", $$"""{ "id": "QA00000814", "status": "done", "ticket": "QA00000814", "title": "Task QA00000814", "updatedAt": "2026-11-20 10:00"{{Flag}} }""");
        var plain = root.File(@"tasks\QA00000815.json", """{ "id": "QA00000815", "status": "active", "ticket": "QA00000815", "title": "Task QA00000815", "session": { "sessionId": "s-815" } }""");
        var vm = Board(root);

        var tip = S.Format("ui.common.newReplyAt", "2026-11-28 09:00");
        Assert.All(new object[] { vm.PendingRows.Single(r => r.Id == "QA00000811"), vm.ActiveRows.Single(r => r.Id == "QA00000813"), vm.DoneRows.Single() },
            row => Assert.Equal((true, tip), row switch
            {
                PendingRow p => (p.HasNewReply, p.NewReplyTip),
                ActiveRow a => (a.HasNewReply, a.NewReplyTip),
                DoneRow d => (d.HasNewReply, d.NewReplyTip),
                _ => (false, ""),
            }));
        Assert.Equal((false, ""), (vm.ActiveRows.Single(r => r.Id == "QA00000815").HasNewReply, vm.ActiveRows.Single(r => r.Id == "QA00000815").NewReplyTip));

        vm.SelectById("done", "QA00000814");
        vm.ClearNewReplyCommand.Execute(vm.SelectedDone!.Task);
        var d = Json.Obj(File.ReadAllText(done));
        Assert.Equal((false, "done", "2026-11-20 10:00"), (d.ContainsKey("newReplyAt"), (string)d["status"]!, (string)d["updatedAt"]!));
        Assert.Equal((false, S.Format("newReplyCleared", "Task QA00000814")), (vm.SelectedDone!.HasNewReply, vm.StatusText));

        vm.SelectById("active", "QA00000813");
        vm.ClearNewReplyCommand.Execute(vm.SelectedActive!.Task);
        Assert.Equal(("active", false), (Load(root, "QA00000813").Status, Load(root, "QA00000813").HasNewReply));

        vm.SelectById("pending", "QA00000811");
        vm.ClearNewReplyCommand.Execute(vm.SelectedPending!.Task);
        Assert.Equal(("pending", false), (Load(root, "QA00000811").Status, Load(root, "QA00000811").HasNewReply));

        vm.SelectById("pending", "QA00000812");
        await vm.MarkDonePendingCommand.ExecuteAsync(null);
        Assert.Equal(("done", false), (Load(root, "QA00000812").Status, Load(root, "QA00000812").Json.ContainsKey("newReplyAt")));

        var bytes = File.ReadAllBytes(plain);
        new TaskStore(root.Path).ClearNewReply("QA00000815");                        // nothing to clear: nothing written
        Assert.Equal(bytes, File.ReadAllBytes(plain));
    }

    [Fact]
    public async Task Fetching_on_the_board_says_how_many_tasks_got_a_reply_and_when_checking_failed()
    {
        using var root = Root(out _);
        TaskFile(root, "QA00000816", "active", extra: """, "session": { "sessionId": "s-816" }""");
        var search = Search(("th1", "RE: QA00000816 case"));
        var vm = Board(root, new FakeRunner()
            .Answer(search).Answer(Replies(Read("th1", Msg(Id3, Client))))
            .Answer(search).Fail("claude exit 1: timed out"));

        await vm.FetchMailCommand.ExecuteAsync(null);
        Assert.Equal(S.Get("mailNone") + S.Format("mailReplied", 1), vm.StatusText);
        Assert.True(vm.ActiveRows.Single().HasNewReply);

        await vm.FetchMailCommand.ExecuteAsync(null);
        Assert.Equal(S.Get("mailNone") + S.Format("mailRepliesFailed", S.Reason("claude exit 1: timed out")), vm.StatusText);
        Assert.NotNull(S.Find("step." + MailFetcher.StepReplies));
    }

    [Fact]
    public void The_chip_shows_on_to_start_active_and_done_and_got_it_in_their_detail_panels()
    {
        var main = File.ReadAllText(Path.Combine(Repo.App, "Views", "MainWindow.axaml"));
        // In the theme's accent (not the waiting amber), with its time as the tooltip.
        const string Chip = @"<Border Classes=""tag"" IsVisible=""\{Binding HasNewReply\}"" ToolTip\.Tip=""\{Binding NewReplyTip\}""\s+"
            + @"Background=""\{DynamicResource AccentSubtleBrush\}"" BorderBrush=""\{DynamicResource AccentBrush\}"" BorderThickness=""1"">\s*"
            + @"<TextBlock Text=""\{l:Tr ui\.common\.newReply\}"" Foreground=""\{DynamicResource AccentTextBrush\}""/>";
        Assert.Equal(3, Regex.Matches(main, Chip).Count);
        foreach (var (row, enabled) in new[] { ("SelectedPending", "CanDonePending"), ("SelectedActive", "CanDoneActive"), ("SelectedDone", "CanRestore") })
        {
            Assert.Matches(@"<TextBlock Text=""\{Binding " + row + @"\.NewReplyTip\}"" Foreground=""\{DynamicResource AccentTextBrush\}""/>", main);
            Assert.Matches(@"<Button Content=""\{l:Tr ui\.common\.gotIt\}"" Command=""\{Binding ClearNewReplyCommand\}"" CommandParameter=""\{Binding " + row + @"\.Task\}""\s+"
                + @"IsEnabled=""\{Binding " + enabled + @"\}"" IsVisible=""\{Binding " + row + @"\.HasNewReply, FallbackValue=False\}""", main);
        }

        var zh = Strings.Load(UiLanguage.Chinese);
        var en = Strings.Load(UiLanguage.English);
        Assert.Equal(("新回信", "知道了", "新回信，{0} 收信時發現"), (zh.Get("ui.common.newReply"), zh.Get("ui.common.gotIt"), zh.Get("ui.common.newReplyAt")));
        Assert.Equal(("New reply", "Got it", "New reply, found {0}"), (en.Get("ui.common.newReply"), en.Get("ui.common.gotIt"), en.Get("ui.common.newReplyAt")));
    }
}
