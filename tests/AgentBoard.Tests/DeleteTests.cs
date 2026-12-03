using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>
/// "Delete" (a soft delete to status deleted) and the deleted page's "Restore": the task file, the mail fetch and the day-end record that
/// must not bring a deleted task back, and the board's pages. Temp folders only.
/// </summary>
public class DeleteTests
{
    static readonly Strings S = Strings.Load();

    [Theory]
    [InlineData("pending")]
    [InlineData("active")]
    public void Deleting_keeps_the_file_and_records_where_the_task_came_from_and_when(string from)
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        var info = root.File(@"Mission\WEB_ACM\PRO1\INFO.TXT", "info");
        var session = from == "active" ? """{ "sessionId": "s-901", "name": "n" }""" : "null";
        var file = root.File(@"tasks\QA00000901.json", $$"""
            { "id": "QA00000901", "status": "{{from}}", "source": "mail", "ticket": "QA00000901", "title": "Task", "mission": "Mission\\WEB_ACM\\PRO1",
              "mail": { "threadId": "th1" }, "session": {{session}}, "sameThreads": ["fw1"], "progress": "p", "futureField": { "keep": [1, 2] }, "updatedAt": "2026-11-20 10:00" }
            """);
        var before = Json.Obj(File.ReadAllText(file));

        store.Delete("QA00000901");

        var after = Json.Obj(File.ReadAllText(file));
        Assert.Equal(("deleted", from), ((string)after["status"]!, (string)after["deletedFrom"]!));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$", (string)after["deletedAt"]!);    // as updatedAt is written
        // Everything else as it was, in its order (updatedAt is stamped, as every save does); the Mission folder is untouched.
        foreach (var name in new[] { "deletedFrom", "deletedAt", "updatedAt" }) { before.Remove(name); after.Remove(name); }
        after["status"] = from;
        Assert.Equal(before.Select(p => p.Key), after.Select(p => p.Key));
        Assert.True(JsonNode.DeepEquals(before, after));
        Assert.Equal("info", File.ReadAllText(info));
        Assert.False(Json.HasBom(file));
    }

    [Theory]
    [InlineData("pending", true, "pending")]     // the status it was deleted from wins over the session
    [InlineData("active", false, "active")]      // an active task without a session (started on the board) goes back to active
    [InlineData("ACTIVE", false, "active")]
    [InlineData("", true, "active")]             // missing: active with a session ...
    [InlineData("", false, "pending")]           // ... else pending
    [InlineData("done", true, "active")]         // not pending or active: as missing
    [InlineData("done", false, "pending")]
    public void Restoring_puts_the_task_back_where_it_was_without_the_delete_fields(string from, bool session, string expected)
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        var fromField = from.Length > 0 ? $", \"deletedFrom\": \"{from}\"" : "";
        var sessionField = session ? """{ "sessionId": "s-902" }""" : "null";
        var file = root.File(@"tasks\QA00000902.json", $$"""
            { "id": "QA00000902", "status": "deleted", "session": {{sessionField}}, "deletedAt": "2026-11-21 09:00", "extra": 1{{fromField}} }
            """);

        Assert.Equal(expected, store.Undelete("QA00000902"));

        var json = Json.Obj(File.ReadAllText(file));
        Assert.Equal(expected, (string)json["status"]!);
        Assert.False(json.ContainsKey("deletedFrom"));
        Assert.False(json.ContainsKey("deletedAt"));
        Assert.Equal(1, (int)json["extra"]!);
        Assert.Equal(session ? "s-902" : null, store.Load("QA00000902")!.Session?.SessionId);
    }

    [Fact]
    public void A_deleted_task_still_holds_its_threads_for_the_mail_decision()
    {
        var deleted = PmTask.Create("QA00000903", "mail", PmStatus.Deleted);
        deleted.Ticket = "QA00000903";
        deleted.Mail = MailInfo.Create("del1", "s", "f", "d");
        deleted.SameThreads = ["fw1"];
        var tasks = new[] { deleted };
        MailFetcher.Thread T(string id, string subject) => new(id, "2026-11-20", "f", subject);

        Assert.Equal(("known", deleted), MailFetcher.Decide(T("del1", "whatever"), tasks, TestRules.Tickets));
        Assert.Equal(("known", deleted), MailFetcher.Decide(T("fw1", "FW: whatever"), tasks, TestRules.Tickets));
        Assert.Equal(("attached", deleted), MailFetcher.Decide(T("re1", "RE: QA00000903 more"), tasks, TestRules.Tickets));   // as a done task
    }

    [Fact]
    public async Task A_fetch_never_recreates_a_deleted_task_nor_offers_it_as_a_same_case_target()
    {
        using var root = new TempRoot();
        TestRules.Write(root);
        var prompts = new PromptFiles(root.Dir("Prompts"));
        root.File(@"Prompts\mail-prompt.md", "P");
        root.File(@"tasks\QA00000951.json", """
            { "id": "QA00000951", "status": "deleted", "deletedFrom": "pending", "deletedAt": "2026-11-21 09:00", "ticket": "QA00000951", "title": "Not mine",
              "mail": { "threadId": "del1", "subject": "QA00000951 not mine" }, "sameThreads": ["fw9"] }
            """);
        root.File(@"tasks\QA00000952.json", """{ "id": "QA00000952", "status": "pending", "ticket": "QA00000952", "title": "Mine", "mail": { "threadId": "own1" } }""");
        var runner = new FakeRunner()
            .Answer("""
                { "threads": [
                  { "threadId": "del1", "date": "2026-11-21", "from": "a@example.com", "subject": "QA00000951 not mine" },
                  { "threadId": "fw9", "date": "2026-11-22", "from": "a@example.com", "subject": "FW: not mine" },
                  { "threadId": "re9", "date": "2026-11-23", "from": "a@example.com", "subject": "RE: QA00000951 more" },
                  { "threadId": "new9", "date": "2026-11-24", "from": "a@example.com", "subject": "Something else" }
                ] }
                """)
            .Answer("""{ "threads": [ { "threadId": "new9", "category": "OTHER", "brand": "", "summary": "", "sameAs": "QA00000951" } ] }""");

        var result = await new MailFetcher(runner).RunAsync(root.Path, prompts, "claude", null, CancellationToken.None);

        Assert.Equal(
        [
            new MailLine("QA00000951", "known", "QA00000951 not mine"),
            new MailLine("QA00000951", "known", "FW: not mine"),
            new MailLine("QA00000951", "attached", "RE: QA00000951 more"),
            new MailLine("M-new9", "created", "Something else"),       // naming the deleted task as its case does not count
        ], result.Lines);
        Assert.Equal(1, result.Created);
        // The classifier was shown the open task, not the deleted one.
        Assert.Contains("\"id\": \"QA00000952\"", runner.Requests[1].Stdin);
        Assert.DoesNotContain("QA00000951", runner.Requests[1].Stdin);
        // The thread attached by ticket is listed with the deleted task (a later fetch knows it); nothing else changes and it is never flagged.
        var deleted = new TaskStore(root.Path).Load("QA00000951")!;
        Assert.Equal(("deleted", "pending", "2026-11-21 09:00", "del1", false), (deleted.Status, deleted.DeletedFrom, deleted.DeletedAt, deleted.Mail!.ThreadId, deleted.HasNewReply));
        Assert.Equal(["fw9", "re9"], deleted.SameThreads);
        Assert.Equal(["M-new9", "QA00000951", "QA00000952"], new TaskStore(root.Path).LoadAll().Select(t => t.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_day_end_record_of_a_deleted_task_s_session_neither_revives_it_nor_makes_a_second_task()
    {
        using var root = new TempRoot();
        root.File(@"tasks\S-del1.json", """
            { "id": "S-del1", "status": "deleted", "deletedFrom": "active", "deletedAt": "2026-11-21 09:00", "ticket": "", "title": "old", "session": { "sessionId": "s-del-1" } }
            """);
        // A deleted task without a session is not taken over by a session naming its ticket either (as a done task).
        root.File(@"tasks\QA00000962.json", """{ "id": "QA00000962", "status": "deleted", "deletedFrom": "pending", "ticket": "QA00000962", "session": null }""");
        static string Session(string sid, string firstPrompt) =>
            $$"""{ "name": "n", "cwd": "D:\\w", "sessionId": "{{sid}}", "status": "idle", "lastActivity": "2026-11-21 15:00", "title": "", "firstPrompt": "{{firstPrompt}}", "lastPrompts": [], "transcript": "" }""";
        var record = root.File(@"records\r.json", $$"""{ "recordedAt": "2026-11-21 16:20", "sessions": [ {{Session("s-del-1", "")}}, {{Session("s-62", "QA00000962 again")}} ] }""");
        var store = new TaskStore(root.Path);

        var lines = TaskSync.Apply(store, record, null, TestRules.Tickets);

        Assert.Equal([new SyncLine("S-del1", "updated", "old"), new SyncLine("S-s-62", "created", "QA00000962 again")], lines);
        var t = store.Load("S-del1")!;
        Assert.Equal(("deleted", "active", "2026-11-21 09:00", "s-del-1"), (t.Status, t.DeletedFrom, t.DeletedAt, t.Session!.SessionId));
        Assert.Equal(("deleted", false), (store.Load("QA00000962")!.Status, store.Load("QA00000962")!.HasSession));
        Assert.Equal(3, store.LoadAll().Count);
    }

    static void Task(TaskStore store, string id, string status, string? session = null)
    {
        var t = PmTask.Create(id, "mail", status);
        t.Ticket = id;
        t.Title = "Task " + id;
        if (session is not null) t.Session = TaskSession.Create(session, "n", "2026-11-20 10:00", "idle", "", ToolIds.Claude);
        store.Save(t);
    }

    static MainViewModel Vm(TempRoot root, IUiHost? host = null) =>
        new(new MainViewModel.Services(root.Path, true, new TaskStore(root.Path), new ProviderRegistry([new FakeProvider(ToolIds.Claude, [])]),
            new DryRunTerminalLauncher(new WindowsTerminalDescriber()), new FakeRunner(), new PromptFiles(TestPrompts.Dir())), S) { Host = host };

    [Fact]
    public async Task Delete_moves_the_selected_task_to_the_deleted_page_without_asking_and_restore_brings_it_back()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        Task(store, "QA00000971", "active", session: "s-971");
        Task(store, "QA00000972", "pending");
        Task(store, "QA00000973", "pending");
        var host = new AnsweringHost(false);                                      // would refuse any question
        var vm = Vm(root, host);
        Assert.Equal((1, 2, 0, false), (vm.ActiveCount, vm.PendingCount, vm.DeletedCount, vm.HasDeleted));
        Assert.Equal((false, false, false), (vm.CanDoneActive, vm.CanDonePending, vm.CanRestoreDeleted));   // nothing selected

        // From Active (a dry run writes it too, as Mark done does).
        vm.SelectById("active", "QA00000971");
        Assert.True(vm.CanDoneActive);
        await vm.DeleteActiveCommand.ExecuteAsync(null);
        Assert.Equal(0, host.Asked);
        Assert.Equal(("deleted", "active"), (store.Load("QA00000971")!.Status, store.Load("QA00000971")!.DeletedFrom));
        Assert.Empty(vm.ActiveRows);
        Assert.Equal(["QA00000971"], vm.DeletedRows.Select(r => r.Id));
        Assert.Equal((0, 1, true), (vm.ActiveCount, vm.DeletedCount, vm.HasDeleted));
        Assert.Equal(S.Count("deletedSubtitle", 1), vm.DeletedSubtitle);
        Assert.Equal(S.Format("deleteOk", "Task QA00000971"), vm.StatusText);
        Assert.Null(vm.SelectedActive);
        Assert.False(vm.CanDoneActive);

        // From To start.
        vm.SelectedTab = 1;
        vm.SelectById("pending", "QA00000972");
        Assert.True(vm.CanDonePending);
        await vm.DeletePendingCommand.ExecuteAsync(null);
        Assert.Equal(["QA00000973"], vm.PendingRows.Select(r => r.Id));
        Assert.Equal((1, 2), (vm.PendingCount, vm.DeletedCount));
        Assert.Equal(("deleted", "pending"), (store.Load("QA00000972")!.Status, store.Load("QA00000972")!.DeletedFrom));

        // Restore: back where each came from, selected on that list; the deleted page stays open.
        vm.SelectedTab = MainViewModel.DeletedTab;
        Assert.True(vm.IsDeletedPage);
        Assert.False(vm.CanRestoreDeleted);
        Assert.True(vm.SelectById("deleted", "QA00000971"));
        Assert.True(vm.CanRestoreDeleted);
        Assert.Equal(store.Load("QA00000971")!.DeletedAt, vm.SelectedDeleted!.DeletedAt);
        await vm.RestoreDeletedCommand.ExecuteAsync(null);
        Assert.Equal(0, host.Asked);
        var restored = store.Load("QA00000971")!;
        Assert.Equal(("active", "", "s-971"), (restored.Status, restored.DeletedFrom, restored.Session!.SessionId));
        Assert.Equal(("QA00000971", 1, 1), (vm.SelectedActive?.Id, vm.ActiveCount, vm.DeletedCount));
        Assert.Equal(S.Format("restoreOk", "Task QA00000971", S.Get("statusName.active")), vm.StatusText);
        Assert.Null(vm.SelectedDeleted);
        Assert.False(vm.CanRestoreDeleted);

        Assert.True(vm.SelectById("deleted", "QA00000972"));
        await vm.RestoreDeletedCommand.ExecuteAsync(null);
        Assert.Equal(("pending", "QA00000972", 2, 0), (store.Load("QA00000972")!.Status, vm.SelectedPending?.Id, vm.PendingCount, vm.DeletedCount));
        Assert.Equal(S.Format("restoreOk", "Task QA00000972", S.Get("statusName.pending")), vm.StatusText);
        Assert.True(vm.IsDeletedPage);
    }

    [Fact]
    public async Task A_note_written_on_the_deleted_page_keeps_the_task_deleted()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        Task(store, "QA00000974", "pending");
        store.Delete("QA00000974");
        var vm = Vm(root);
        vm.SelectedTab = MainViewModel.DeletedTab;
        Assert.True(vm.SelectById("deleted", "QA00000974"));

        await vm.EditNoteCommand.ExecuteAsync(vm.SelectedDeleted!.NextNote);
        Assert.True(vm.SelectedDeleted.NextNote.IsEditing);
        vm.NoteDraft = "ask who owns it";
        vm.SaveNoteCommand.Execute(null);

        var t = store.Load("QA00000974")!;
        Assert.Equal(("ask who owns it", true, "deleted", "pending"), (t.Next, t.NextManual, t.Status, t.DeletedFrom));
        Assert.Equal("ask who owns it", vm.SelectedDeleted!.NextNote.Text);
    }

    [Fact]
    public void The_deleted_tab_is_an_option_and_select_finds_its_task()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        Task(store, "QA00000981", "pending");
        store.Delete("QA00000981");
        var o = AppOptions.Parse(["--tab", "Deleted", "--select", "QA00000981"]);
        Assert.Null(o.Error);
        Assert.Equal(("deleted", "QA00000981"), (o.Tab, o.Select));
        Assert.Equal(MainViewModel.DeletedTab, Array.IndexOf(AppOptions.Tabs, o.Tab));

        var vm = Vm(root);
        vm.SelectedTab = Array.IndexOf(AppOptions.Tabs, o.Tab);                 // as the window applies them
        Assert.True(vm.IsDeletedPage);
        Assert.True(vm.SelectById(o.Tab, o.Select!));
        Assert.Equal("QA00000981", vm.SelectedDeleted!.Id);
        Assert.False(vm.SelectById("deleted", "QA00000999"));
        Assert.False(vm.SelectById("pending", "QA00000981"));
    }

    [Fact]
    public void Delete_sits_next_to_mark_done_and_the_rail_lists_the_deleted_page_after_done()
    {
        var main = File.ReadAllText(Path.Combine(Repo.App, "Views", "MainWindow.axaml"));
        foreach (var page in new[] { ("Active", "CanDoneActive"), ("Pending", "CanDonePending") })
            Assert.Matches($@"<Button Content=""\{{l:Tr ui\.common\.delete\}}"" Command=""\{{Binding Delete{page.Item1}Command\}}"" IsEnabled=""\{{Binding {page.Item2}\}}""/>\s*"
                + $@"<Button Content=""\{{l:Tr ui\.common\.markDone\}}"" Command=""\{{Binding MarkDone{page.Item1}Command\}}"" IsEnabled=""\{{Binding {page.Item2}\}}""/>", main);
        Assert.Equal(["Active", "Pending", "Done", "Deleted", "Records", "Settings"],
            Regex.Matches(main, @"<RadioButton Classes=""nav"" GroupName=""Nav"" IsChecked=""\{Binding Is(\w+)Page\}""").Select(m => m.Groups[1].Value).ToArray());
        Assert.Contains("<TextBlock Text=\"{Binding DeletedCount}\"/>", main);
        Assert.Contains("Command=\"{Binding RestoreDeletedCommand}\" IsEnabled=\"{Binding CanRestoreDeleted}\"", main);
        Assert.Contains("ItemsSource=\"{Binding DeletedRows}\" SelectedItem=\"{Binding SelectedDeleted}\"", main);

        var zh = Strings.Load(UiLanguage.Chinese);
        var en = Strings.Load(UiLanguage.English);
        // The deleted page's restore is worded as the done page's.
        Assert.Equal(("刪除", "已刪除", "恢復"), (zh.Get("ui.common.delete"), zh.Get("ui.nav.deleted"), zh.Get("ui.deleted.restore")));
        Assert.Equal(("Delete", "Deleted", "Restore"), (en.Get("ui.common.delete"), en.Get("ui.nav.deleted"), en.Get("ui.deleted.restore")));
        Assert.Equal((zh.Get("ui.done.restore"), en.Get("ui.done.restore")), (zh.Get("ui.deleted.restore"), en.Get("ui.deleted.restore")));
    }
}
