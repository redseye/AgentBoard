using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>Progress and next step written by hand: the two flags in the task file and the store write that re-reads the file.</summary>
public class ManualNoteStoreTests
{
    [Fact]
    public void The_two_flags_round_trip_through_the_store_and_unknown_fields_stay()
    {
        using var root = new TempRoot();
        var file = root.File(@"tasks\T-1.json", """
            { "id": "T-1", "status": "active", "progress": "p", "next": "n", "nextManual": false, "cwdCandidates": ["D:\\a"], "futureField": { "a": [1, 2] } }
            """);
        var store = new TaskStore(root.Path);
        var t = store.Load("T-1")!;
        Assert.Equal((false, false), (t.ProgressManual, t.NextManual));            // absent and false both mean "not by hand"

        Assert.NotNull(store.EditNote("T-1", NoteField.Progress, "by hand", manual: true));
        var json = Json.Obj(File.ReadAllText(file));
        Assert.Equal((true, "by hand", "n"), ((bool)json["progressManual"]!, (string)json["progress"]!, (string)json["next"]!));
        Assert.Equal(2, (int)json["futureField"]!["a"]![1]!);
        Assert.Equal(["D:\\a"], store.Load("T-1")!.CwdCandidates);
        Assert.False(Json.HasBom(file));
        Assert.True(store.Load("T-1")!.ProgressManual);

        store.EditNote("T-1", NoteField.Progress, null, manual: false);             // the lock goes, the text stays
        store.EditNote("T-1", NoteField.Next, "n2", manual: true);
        json = Json.Obj(File.ReadAllText(file));
        Assert.False(json.ContainsKey("progressManual"));
        Assert.Equal(("by hand", "n2", true), ((string)json["progress"]!, (string)json["next"]!, (bool)json["nextManual"]!));
        Assert.Equal(2, (int)json["futureField"]!["a"]![1]!);

        Assert.Null(store.EditNote("NOPE", NoteField.Next, "x", manual: true));     // a task that is gone is not created
        Assert.False(File.Exists(store.PathOf("NOPE")));
    }

    [Fact]
    public void A_done_task_keeps_its_completion_time_and_an_active_one_is_stamped()
    {
        using var root = new TempRoot();
        root.File(@"tasks\D-1.json", """{ "id": "D-1", "status": "done", "progress": "p", "next": "n", "updatedAt": "2020-01-02 03:04" }""");
        root.File(@"tasks\A-1.json", """{ "id": "A-1", "status": "active", "progress": "p", "next": "n", "updatedAt": "2020-01-02 03:04" }""");
        var store = new TaskStore(root.Path);

        store.EditNote("D-1", NoteField.Progress, "by hand", manual: true);
        store.EditNote("D-1", NoteField.Next, null, manual: false);
        store.EditNote("A-1", NoteField.Next, "by hand", manual: true);

        Assert.Equal(("2020-01-02 03:04", "by hand", true), (store.Load("D-1")!.UpdatedAt, store.Load("D-1")!.Progress, store.Load("D-1")!.ProgressManual));
        Assert.NotEqual("2020-01-02 03:04", store.Load("A-1")!.UpdatedAt);
    }
}

/// <summary>A day-end record leaves a hand-written field alone; the summary still lands in the notes file.</summary>
public class ManualNoteSyncTests
{
    const string Record = """{ "recordedAt": "2026-11-20 16:20", "sessions": [ { "name": "n", "cwd": "D:\\w", "sessionId": "s-1", "status": "idle", "title": "", "firstPrompt": "", "lastPrompts": [] } ] }""";
    const string Notes = """{ "sessions": [ { "sessionId": "s-1", "topic": "AI topic", "progress": "AI progress", "next": "AI next" } ] }""";

    static string TaskJson(bool progressLocked, bool nextLocked) =>
        $$"""{ "id": "S-1", "status": "done", "title": "old title", "session": { "sessionId": "s-1" }, "progress": "my progress", "next": "my next", "futureField": 7{{(progressLocked ? ", \"progressManual\": true" : "")}}{{(nextLocked ? ", \"nextManual\": true" : "")}} }""";

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Each_lock_keeps_its_own_field_and_the_rest_follows_the_summary(bool progressLocked, bool nextLocked)
    {
        using var root = new TempRoot();
        root.File(@"tasks\S-1.json", TaskJson(progressLocked, nextLocked));
        var record = root.File(@"records\r.json", Record);
        var notes = root.File(@"records\r.notes.json", Notes);
        var store = new TaskStore(root.Path);

        var line = TaskSync.Apply(store, record, notes).Single();

        var t = store.Load("S-1")!;
        Assert.Equal(progressLocked ? "my progress" : "AI progress", t.Progress);
        Assert.Equal(nextLocked ? "my next" : "AI next", t.Next);
        Assert.Equal((progressLocked, nextLocked), (t.ProgressManual, t.NextManual));   // the locks stay
        Assert.Equal(("AI topic", "done", 7), (t.Title, t.Status, (int)t.Json["futureField"]!)); // title and "done is sticky" as before
        Assert.Equal(new SyncLine("S-1", "updated", "AI topic", progressLocked || nextLocked), line);
        Assert.Equal(Notes, File.ReadAllText(notes));
    }

    [Fact]
    public void Without_a_summary_nothing_is_kept_or_counted()
    {
        using var root = new TempRoot();
        root.File(@"tasks\S-1.json", TaskJson(true, true));
        var store = new TaskStore(root.Path);
        var line = TaskSync.Apply(store, root.File(@"records\r.json", Record), null).Single();
        Assert.False(line.KeptManual);
        Assert.Equal(("my progress", "my next", "old title"), (store.Load("S-1")!.Progress, store.Load("S-1")!.Next, store.Load("S-1")!.Title));
    }

    [Fact]
    public async Task A_day_end_record_writes_the_summary_to_the_notes_and_counts_the_tasks_that_kept_their_text()
    {
        using var root = new TempRoot();
        root.File(@"Prompts\summarize-prompt.md", "P");
        root.File(@"tasks\A-1.json", """{ "id": "A-1", "status": "active", "session": { "sessionId": "s-1" }, "progress": "my progress", "next": "my next", "progressManual": true }""");
        root.File(@"tasks\A-2.json", """{ "id": "A-2", "status": "active", "session": { "sessionId": "s-2" }, "progress": "old", "next": "old" }""");
        var provider = new FakeProvider(ToolIds.Claude, [new AgentSession(ToolIds.Claude, "s-1", @"D:\a", "one", "idle", 1), new AgentSession(ToolIds.Claude, "s-2", @"D:\b", "two", "idle", 2)]);
        var runner = new FakeRunner().Answer("""
            { "sessions": [ { "n": 1, "topic": "t1", "progress": "AI progress 1", "next": "AI next 1" }, { "n": 2, "topic": "t2", "progress": "AI progress 2", "next": "AI next 2" } ] }
            """);

        var result = await new SavePipeline(runner).RunAsync(root.Path, [provider], new PromptFiles(Path.Combine(root.Path, "Prompts")), "claude", null, CancellationToken.None);

        Assert.Equal(1, result.KeptManual);
        var store = new TaskStore(root.Path);
        Assert.Equal(("my progress", true, "AI next 1"), (store.Load("A-1")!.Progress, store.Load("A-1")!.ProgressManual, store.Load("A-1")!.Next));
        Assert.Equal(("AI progress 2", "AI next 2"), (store.Load("A-2")!.Progress, store.Load("A-2")!.Next));
        // The records page still shows what the summary said for the locked task.
        var session = ShutdownRecords.LoadAll(root.Path).Single().Sessions.Single(s => s.SessionId == "s-1");
        Assert.Equal(new RecordNote("t1", "AI progress 1", "AI next 1"), session.Note);
    }
}

/// <summary>Editing progress and next step on the active and done detail panels, at view-model level (no window; fakes only).</summary>
public class NoteEditViewModelTests
{
    static readonly Strings S = Strings.Load();

    /// <summary>Two active tasks (A-2's progress written by hand) and a done one, all with a field the app does not know.</summary>
    static TaskStore Board(TempRoot root)
    {
        static string TaskJson(string id, string status, string activity, string extra = "") =>
            $$"""{ "id": "{{id}}", "status": "{{status}}", "source": "session", "title": "Task {{id}}", "cwd": "", "session": { "sessionId": "sid-{{id}}", "name": "n-{{id}}", "lastActivity": "{{activity}}" }, "progress": "p {{id}}", "next": "n {{id}}", "lastPrompt": "", "updatedAt": "2026-11-20 10:00", "futureField": { "keep": [1, 2] }{{extra}} }""";
        root.File(@"tasks\A-1.json", TaskJson("A-1", "active", "2026-11-20 10:00"));
        root.File(@"tasks\A-2.json", TaskJson("A-2", "active", "2026-11-20 09:00", ", \"progressManual\": true"));
        root.File(@"tasks\D-1.json", TaskJson("D-1", "done", "2026-11-19 10:00"));
        root.File(@"Prompts\summarize-prompt.md", "P");
        return new TaskStore(root.Path);
    }

    static MainViewModel Create(TempRoot root, IHeadlessRunner? runner = null, IUiHost? host = null, Strings? strings = null, params AgentSession[] running)
    {
        var claude = new FakeProvider(ToolIds.Claude, running.ToList());
        // Not a dry run (that refuses the day-end record); the runner and launcher are fakes.
        var services = new MainViewModel.Services(root.Path, false, new TaskStore(root.Path), new ProviderRegistry([claude]),
            new DryRunTerminalLauncher(new WindowsTerminalDescriber()), runner ?? new FakeRunner(), new PromptFiles(Path.Combine(root.Path, "Prompts")));
        return new MainViewModel(services, strings ?? S) { Host = host };
    }

    /// <summary>A headless call that only ends when it is cancelled: a day-end record still running.</summary>
    sealed class HoldingRunner : IHeadlessRunner
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<JsonNode?> RunAsync(HeadlessRequest request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }
    }

    [Theory]
    [InlineData("active", NoteField.Progress)]
    [InlineData("active", NoteField.Next)]
    [InlineData("done", NoteField.Progress)]
    [InlineData("done", NoteField.Next)]
    public async Task A_note_is_edited_saved_cancelled_and_cleared(string page, NoteField field)
    {
        using var root = new TempRoot();
        var store = Board(root);
        var vm = Create(root);
        var id = page == "active" ? "A-1" : "D-1";
        vm.SelectedTab = page == "active" ? 0 : 2;
        Assert.True(vm.SelectById(page, id));
        NoteView Note() => page == "active" ? vm.SelectedActive!.Note(field) : vm.SelectedDone!.Note(field);
        var other = field == NoteField.Progress ? NoteField.Next : NoteField.Progress;
        var label = S.Get(field == NoteField.Progress ? "ui.common.progress" : "ui.common.next");

        Assert.False(Note().IsManual);
        await vm.EditNoteCommand.ExecuteAsync(Note());
        Assert.Equal((true, false, Note().Text), (Note().IsEditing, Note().ShowText, vm.NoteDraft));
        vm.NoteDraft = "  Wait for the review, then merge.\nThen tell the desk.  ";
        vm.SaveNoteCommand.Execute(null);

        var t = store.Load(id)!;
        Assert.Equal(("Wait for the review, then merge.\nThen tell the desk.", true), (t.NoteOf(field), t.IsNoteManual(field)));
        Assert.Equal(page == "done", t.UpdatedAt == "2026-11-20 10:00");          // a done task keeps its completion time
        Assert.Equal(($"{(other == NoteField.Progress ? "p" : "n")} {id}", false), (t.NoteOf(other), t.IsNoteManual(other)));
        Assert.Equal(2, (int)t.Json["futureField"]!["keep"]![1]!);
        Assert.Equal((false, true, t.NoteOf(field)), (Note().IsEditing, Note().IsManual, Note().Text));
        Assert.Equal(S.Format("noteSaved", "Task " + id, label), vm.StatusText);
        if (page == "active" && field == NoteField.Next)
            Assert.Equal("Wait for the review, then merge. Then tell the desk.", vm.ActiveRows.Single(r => r.Id == id).Next);   // the list column at once

        // Cancel leaves the file as it is.
        var saved = File.ReadAllText(store.PathOf(id));
        await vm.EditNoteCommand.ExecuteAsync(Note());
        vm.NoteDraft = "never saved";
        vm.CancelNoteCommand.Execute(null);
        Assert.Equal((false, "", false), (Note().IsEditing, vm.NoteDraft, vm.HasUnsavedNote));
        Assert.Equal(saved, File.ReadAllText(store.PathOf(id)));

        // Empty text clears the field; it stays written by hand.
        await vm.EditNoteCommand.ExecuteAsync(Note());
        vm.NoteDraft = "  \n ";
        vm.SaveNoteCommand.Execute(null);
        t = store.Load(id)!;
        Assert.Equal(("", true), (t.NoteOf(field), t.IsNoteManual(field)));
        Assert.True(Note().ShowEmpty);
        Assert.Equal(S.Format("noteCleared", "Task " + id, label), vm.StatusText);
    }

    [Fact]
    public void Use_the_summary_again_clears_the_lock_and_keeps_the_text()
    {
        using var root = new TempRoot();
        var store = Board(root);
        var vm = Create(root);
        vm.SelectById("active", "A-2");
        var note = vm.SelectedActive!.ProgressNote;
        Assert.Equal((true, true, false), (note.IsManual, note.ShowUseSummary, vm.SelectedActive.NextNote.IsManual));

        vm.UseSummaryCommand.Execute(note);

        var t = store.Load("A-2")!;
        Assert.Equal((false, "p A-2"), (t.ProgressManual, t.Progress));
        Assert.False(t.Json.ContainsKey("progressManual"));
        Assert.Equal((false, "p A-2"), (vm.SelectedActive!.ProgressNote.IsManual, vm.SelectedActive.ProgressNote.Text));
        Assert.Equal(S.Format("noteReleased", "Task A-2", S.Get("ui.common.progress")), vm.StatusText);
    }

    [Fact]
    public async Task Saving_rereads_the_file_so_what_changed_on_disk_meanwhile_survives()
    {
        using var root = new TempRoot();
        var store = Board(root);
        var vm = Create(root);
        vm.SelectById("active", "A-1");
        await vm.EditNoteCommand.ExecuteAsync(vm.SelectedActive!.ProgressNote);

        // Meanwhile another tool rewrites the task: the other note, the title, the last prompt and a field of its own.
        var disk = store.Load("A-1")!;
        (disk.Next, disk.Title, disk.LastPrompt) = ("next from disk", "renamed on disk", "a later prompt");
        disk.Json["addedLater"] = "kept";
        store.Save(disk);
        vm.NoteDraft = "mine";
        vm.SaveNoteCommand.Execute(null);

        var t = store.Load("A-1")!;
        Assert.Equal(("mine", true, "next from disk", false), (t.Progress, t.ProgressManual, t.Next, t.NextManual));
        Assert.Equal(("renamed on disk", "a later prompt", "kept"), (t.Title, t.LastPrompt, PmJson.Str(t.Json["addedLater"])));
        Assert.Equal("next from disk", vm.SelectedActive!.NextNote.Text);
    }

    [Fact]
    public async Task Nothing_is_edited_while_a_job_runs()
    {
        using var root = new TempRoot();
        var store = Board(root);
        var runner = new HoldingRunner();
        var vm = Create(root, runner, running: [new AgentSession(ToolIds.Claude, "sid-A-1", @"D:\work", "n-A-1", "idle", 1)]);
        vm.SelectById("active", "A-1");
        var row = vm.SelectedActive!;
        await vm.EditNoteCommand.ExecuteAsync(row.ProgressNote);
        vm.NoteDraft = "typed during the job";
        var files = Directory.GetFiles(store.TasksDir).ToDictionary(f => f, File.ReadAllText);

        var save = vm.SaveCommand.ExecuteAsync(null);
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(vm.IsBusy);
        Assert.False(vm.CanEditNotes);
        vm.SaveNoteCommand.Execute(null);                                         // no write that could race the sync
        await vm.EditNoteCommand.ExecuteAsync(row.NextNote);                      // no other field opens
        vm.UseSummaryCommand.Execute(vm.ActiveRows.Single(r => r.Id == "A-2").ProgressNote);
        Assert.All(files, f => Assert.Equal(f.Value, File.ReadAllText(f.Key)));
        Assert.Equal((true, false), (row.ProgressNote.IsEditing, row.NextNote.IsEditing));

        vm.CancelJob();
        await save;
        Assert.True(vm.CanEditNotes);
        Assert.Equal("typed during the job", vm.NoteDraft);                      // the draft waited for the job
        vm.SaveNoteCommand.Execute(null);
        Assert.Equal("typed during the job", store.Load("A-1")!.Progress);
    }

    [Theory]
    [InlineData("zh-TW", "收工記錄完成：記錄了 2 個工作階段，可到左側「收工紀錄」查看；1 筆任務保留了您手動寫的內容")]
    [InlineData("en", "Day-end record saved: 2 sessions recorded; see “Day-end records” on the left; 1 task kept the text you wrote")]
    public async Task The_day_end_status_says_how_many_tasks_kept_hand_written_text(string language, string expected)
    {
        using var root = new TempRoot();
        var store = Board(root);
        var runner = new FakeRunner().Answer("""
            { "sessions": [ { "n": 1, "topic": "t1", "progress": "AI 1", "next": "AI n1" }, { "n": 2, "topic": "t2", "progress": "AI 2", "next": "AI n2" } ] }
            """);
        var vm = Create(root, runner, strings: Strings.Load(language), running:
            [new AgentSession(ToolIds.Claude, "sid-A-1", @"D:\a", "n-A-1", "idle", 1), new AgentSession(ToolIds.Claude, "sid-A-2", @"D:\b", "n-A-2", "idle", 2)]);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(expected, vm.StatusText);
        Assert.Equal(("AI 1", "p A-2", "AI n2"), (store.Load("A-1")!.Progress, store.Load("A-2")!.Progress, store.Load("A-2")!.Next));
    }

    [Fact]
    public async Task Another_task_or_page_with_unsaved_text_asks_first_and_either_stays_or_discards()
    {
        using var root = new TempRoot();
        var store = Board(root);
        var before = File.ReadAllText(store.PathOf("A-1"));
        var stay = new AnsweringHost(false);
        var vm = Create(root, host: stay);
        vm.SelectById("active", "A-1");
        await vm.EditNoteCommand.ExecuteAsync(vm.SelectedActive!.NextNote);
        vm.NoteDraft = "typed";
        Assert.Equal(S.Format("noteUnsaved", "Task A-1", S.Get("ui.common.next")), vm.UnsavedNoteQuestion);

        vm.SelectedActive = vm.ActiveRows.Single(r => r.Id == "A-2");
        await vm.PendingLeave!;
        Assert.Equal((1, "A-1", true, "typed"), (stay.Asked, vm.SelectedActive!.Id, vm.SelectedActive.NextNote.IsEditing, vm.NoteDraft));
        vm.SelectedTab = 1;                                                       // leaving the page asks too
        await vm.PendingLeave!;
        Assert.Equal((2, 0), (stay.Asked, vm.SelectedTab));
        await vm.MarkDoneActiveCommand.ExecuteAsync(null);                         // and so does marking the task done
        Assert.Equal((3, "active"), (stay.Asked, store.Load("A-1")!.Status));

        var discard = new AnsweringHost(true);
        vm.Host = discard;
        vm.SelectedActive = vm.ActiveRows.Single(r => r.Id == "A-2");
        await vm.PendingLeave!;
        Assert.Equal((1, "A-2", false, ""), (discard.Asked, vm.SelectedActive!.Id, vm.HasUnsavedNote, vm.NoteDraft));
        Assert.False(vm.ActiveRows.Single(r => r.Id == "A-1").NextNote.IsEditing);
        Assert.Equal(before, File.ReadAllText(store.PathOf("A-1")));

        // Without unsaved text nothing is asked: the editor just closes.
        await vm.EditNoteCommand.ExecuteAsync(vm.SelectedActive.ProgressNote);
        vm.SelectedTab = 2;
        Assert.Equal((1, 2, false), (discard.Asked, vm.SelectedTab, vm.ActiveRows.Single(r => r.Id == "A-2").ProgressNote.IsEditing));
    }

    [Fact]
    public async Task On_the_done_page_another_task_restoring_or_leaving_with_unsaved_text_asks_first()
    {
        using var root = new TempRoot();
        var store = Board(root);
        root.File(@"tasks\D-2.json", """{ "id": "D-2", "status": "done", "source": "session", "title": "Task D-2", "progress": "p D-2", "next": "n D-2", "updatedAt": "2026-11-18 10:00" }""");
        var before = File.ReadAllText(store.PathOf("D-1"));
        var stay = new AnsweringHost(false);
        var vm = Create(root, host: stay);
        vm.SelectedTab = 2;
        Assert.True(vm.SelectById("done", "D-1"));
        await vm.EditNoteCommand.ExecuteAsync(vm.SelectedDone!.ProgressNote);
        vm.NoteDraft = "typed on done";
        Assert.Equal(S.Format("noteUnsaved", "Task D-1", S.Get("ui.common.progress")), vm.UnsavedNoteQuestion);

        vm.SelectedDone = vm.DoneRows.Single(r => r.Id == "D-2");
        await vm.PendingLeave!;
        Assert.Equal((1, "D-1", true, "typed on done"), (stay.Asked, vm.SelectedDone!.Id, vm.SelectedDone.ProgressNote.IsEditing, vm.NoteDraft));
        vm.SelectedTab = MainViewModel.RecordsTab;                                 // leaving the page asks
        await vm.PendingLeave!;
        Assert.Equal((2, 2), (stay.Asked, vm.SelectedTab));
        await vm.RestoreCommand.ExecuteAsync(null);                                // and so does restoring the task
        Assert.Equal((3, "done"), (stay.Asked, store.Load("D-1")!.Status));

        var discard = new AnsweringHost(true);
        vm.Host = discard;
        vm.SelectedTab = 0;
        await vm.PendingLeave!;
        Assert.Equal((1, 0, false, ""), (discard.Asked, vm.SelectedTab, vm.HasUnsavedNote, vm.NoteDraft));
        Assert.False(vm.DoneRows.Single(r => r.Id == "D-1").ProgressNote.IsEditing);
        Assert.Equal(before, File.ReadAllText(store.PathOf("D-1")));
    }

    [Fact]
    public void The_edit_option_is_for_screenshots_and_both_panels_use_the_one_note_control()
    {
        Assert.Equal("next", AppOptions.Parse(["--edit", "Next", "--screenshot", "x.png"]).Edit);
        Assert.Equal("editNeedsScreenshot", AppOptions.Parse(["--edit", "progress"]).Error);
        Assert.Equal("badEdit", AppOptions.Parse(["--edit", "title", "--screenshot", "x.png"]).Error);

        var main = File.ReadAllText(Path.Combine(Repo.App, "Views", "MainWindow.axaml"));
        Assert.Equal(["SelectedActive.ProgressNote", "SelectedActive.NextNote", "SelectedDone.ProgressNote", "SelectedDone.NextNote",
            "SelectedDeleted.ProgressNote", "SelectedDeleted.NextNote"],
            Regex.Matches(main, @"<views:NoteFieldView Grid\.Column=""\d"" DataContext=""\{Binding (\w+\.\w+)\}""/>").Select(m => m.Groups[1].Value).ToArray());
        var note = File.ReadAllText(Path.Combine(Repo.App, "Views", "NoteFieldView.axaml"));
        foreach (var command in new[] { "EditNoteCommand", "UseSummaryCommand", "SaveNoteCommand" })
            Assert.Contains("CanEditNotes}\"", Regex.Match(note, $@"<Button\b[^>]*{command}[^>]*>").Value);
    }
}
