using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>"Waiting": one optional field on an active task, its toggle on the Active page and the chip of its row. Temp folders only.</summary>
public class WaitingTests
{
    static readonly Strings S = Strings.Load();

    const string ActiveJson = """
        { "id": "QA00000991", "status": "active", "source": "mail", "ticket": "QA00000991", "title": "Task", "mail": { "threadId": "th1" },
          "session": { "sessionId": "s-991" }, "progress": "p", "futureField": { "keep": [1, 2] }, "updatedAt": "2026-11-20 10:00" }
        """;

    static JsonObject WithoutStamp(string path, params string[] drop)
    {
        var json = Json.Obj(File.ReadAllText(path));
        foreach (var name in drop.Append("updatedAt")) json.Remove(name);
        return json;
    }

    [Fact]
    public void Waiting_is_one_field_that_comes_and_goes_and_the_task_stays_active()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        var file = root.File(@"tasks\QA00000991.json", ActiveJson);
        var before = WithoutStamp(file);

        store.SetWaiting("QA00000991", true);

        var on = Json.Obj(File.ReadAllText(file));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$", (string)on["waitingSince"]!);   // as deletedAt is written
        Assert.Equal("active", (string)on["status"]!);
        var rest = WithoutStamp(file, "waitingSince");
        Assert.Equal(before.Select(p => p.Key), rest.Select(p => p.Key));                  // the others in their order
        Assert.True(JsonNode.DeepEquals(before, rest));

        var bytes = File.ReadAllBytes(file);
        store.SetWaiting("QA00000991", true);                                              // already waiting: nothing written
        Assert.Equal(bytes, File.ReadAllBytes(file));

        store.SetWaiting("QA00000991", false);
        Assert.False(Json.Obj(File.ReadAllText(file)).ContainsKey("waitingSince"));
        var off = WithoutStamp(file);
        Assert.Equal(before.Select(p => p.Key), off.Select(p => p.Key));
        Assert.True(JsonNode.DeepEquals(before, off));
        Assert.False(Json.HasBom(file));
    }

    [Fact]
    public void Mark_done_clears_the_flag_and_delete_restore_and_a_day_end_record_keep_it()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        root.File(@"tasks\QA00000992.json", """{ "id": "QA00000992", "status": "active", "waitingSince": "2026-11-26 09:00" }""");
        root.File(@"tasks\S-w1.json", """{ "id": "S-w1", "status": "active", "title": "t", "waitingSince": "2026-11-26 09:00", "session": { "sessionId": "s-w-1" } }""");

        store.SetStatus("QA00000992", PmStatus.Done);
        Assert.False(store.Load("QA00000992")!.Json.ContainsKey("waitingSince"));
        store.SetStatus("QA00000992", PmStatus.Active);                                    // restored: no stale flag comes back
        Assert.False(store.Load("QA00000992")!.IsWaiting);

        store.Delete("S-w1");
        Assert.Equal("2026-11-26 09:00", store.Load("S-w1")!.WaitingSince);
        Assert.Equal(PmStatus.Active, store.Undelete("S-w1"));
        Assert.Equal("2026-11-26 09:00", store.Load("S-w1")!.WaitingSince);

        var record = root.File(@"records\r.json", """
            { "recordedAt": "2026-11-27 16:20", "sessions": [ { "name": "n", "cwd": "D:\\w", "sessionId": "s-w-1", "status": "idle", "lastActivity": "2026-11-27 15:00", "title": "", "firstPrompt": "", "lastPrompts": [], "transcript": "" } ] }
            """);
        TaskSync.Apply(store, record, null, TestRules.Tickets);
        Assert.Equal(("active", "2026-11-26 09:00", "2026-11-27 15:00"), (store.Load("S-w1")!.Status, store.Load("S-w1")!.WaitingSince, store.Load("S-w1")!.Session!.LastActivity));
    }

    static void Task(TaskStore store, string id, string lastActivity, string waitingSince = "")
    {
        var t = PmTask.Create(id, "mail", PmStatus.Active);
        t.Ticket = id;
        t.Title = "Task " + id;
        t.Session = TaskSession.Create("s-" + id, "n", lastActivity, "idle", "", ToolIds.Claude);
        t.WaitingSince = waitingSince;
        store.Save(t);
    }

    [Fact]
    public async Task The_button_toggles_the_selected_task_and_its_label_and_the_row_follow()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        Task(store, "QA00000993", "2026-11-20 10:00");
        Task(store, "QA00000994", "2026-11-20 09:00", waitingSince: "2026-11-26 09:00");
        var host = new AnsweringHost(false);                                                // would refuse any question
        var vm = new MainViewModel(new MainViewModel.Services(root.Path, true, store, new ProviderRegistry([new FakeProvider(ToolIds.Claude, [])]),
            new DryRunTerminalLauncher(new WindowsTerminalDescriber()), new FakeRunner(), new PromptFiles(TestPrompts.Dir())), S) { Host = host };
        var order = vm.ActiveRows.Select(r => r.Id).ToArray();
        Assert.Equal((false, S.Get("ui.active.waiting")), (vm.CanDoneActive, vm.WaitingButtonText));   // nothing selected: off, as Mark done
        var waiting = vm.ActiveRows.Single(r => r.Id == "QA00000994");
        Assert.Equal((true, "等待中，自 2026-11-26 09:00"), (waiting.IsWaiting, waiting.WaitingTip));
        Assert.Equal((false, ""), (vm.ActiveRows.Single(r => r.Id == "QA00000993").IsWaiting, vm.ActiveRows.Single(r => r.Id == "QA00000993").WaitingTip));

        vm.SelectById("active", "QA00000993");
        Assert.Equal((true, "等待中"), (vm.CanDoneActive, vm.WaitingButtonText));
        vm.ToggleWaitingCommand.Execute(null);

        var t = store.Load("QA00000993")!;
        Assert.Equal((0, "active", true), (host.Asked, t.Status, t.IsWaiting));
        Assert.Equal("QA00000993", vm.SelectedActive?.Id);                                  // still selected, on a new row
        Assert.Equal((true, S.Format("ui.active.waitingSince", t.WaitingSince)), (vm.SelectedActive!.IsWaiting, vm.SelectedActive.WaitingTip));
        Assert.Equal(("取消等待", S.Format("waitingOn", "Task QA00000993")), (vm.WaitingButtonText, vm.StatusText));
        Assert.Equal(order, vm.ActiveRows.Select(r => r.Id).ToArray());                     // same rows, same order
        Assert.Equal(2, vm.ActiveCount);

        vm.ToggleWaitingCommand.Execute(null);
        Assert.False(store.Load("QA00000993")!.Json.ContainsKey("waitingSince"));
        Assert.Equal((false, "等待中", S.Format("waitingOff", "Task QA00000993")), (vm.SelectedActive!.IsWaiting, vm.WaitingButtonText, vm.StatusText));

        vm.SelectById("active", "QA00000994");
        Assert.Equal("取消等待", vm.WaitingButtonText);
        vm.Host = new AnsweringHost(true);
        await vm.MarkDoneActiveCommand.ExecuteAsync(null);
        Assert.Equal(("done", false), (store.Load("QA00000994")!.Status, store.Load("QA00000994")!.Json.ContainsKey("waitingSince")));
    }

    [Fact]
    public void The_button_sits_before_delete_and_the_chip_under_the_state()
    {
        var main = File.ReadAllText(Path.Combine(Repo.App, "Views", "MainWindow.axaml"));
        Assert.Matches(@"<Button Content=""\{Binding WaitingButtonText\}"" Command=""\{Binding ToggleWaitingCommand\}"" IsEnabled=""\{Binding CanDoneActive\}""/>\s*"
            + @"<Button Content=""\{l:Tr ui\.common\.delete\}"" Command=""\{Binding DeleteActiveCommand\}"" IsEnabled=""\{Binding CanDoneActive\}""/>", main);
        // Both chips in the theme's warning amber (the dry-run banner's brushes), not the neutral tag grey.
        const string Amber = @"\s+Background=""\{DynamicResource WarnBgBrush\}"" BorderBrush=""\{DynamicResource WarnBorderBrush\}"" BorderThickness=""1"">";
        const string AmberText = @" Foreground=""\{DynamicResource WarnFgBrush\}""/>";
        Assert.Matches(new Regex(@"<StackPanel Grid\.Column=""1"" Width=""120""[^>]*>\s*<Border Classes=""pill"".*?</Border>\s*(<!--[^>]*-->\s*)?"
            + @"<Border Classes=""tag"" IsVisible=""\{Binding IsWaiting\}"" ToolTip\.Tip=""\{Binding WaitingTip\}""" + Amber + @"\s*<TextBlock Text=""\{l:Tr ui\.active\.waiting\}""" + AmberText,
            RegexOptions.Singleline), main);
        Assert.Matches(@"<Border Classes=""tag"" IsVisible=""\{Binding SelectedActive\.IsWaiting, FallbackValue=False\}"" Margin=""0,0,10,4""" + Amber
            + @"\s*<TextBlock Text=""\{Binding SelectedActive\.WaitingTip\}""" + AmberText, main);

        var zh = Strings.Load(UiLanguage.Chinese);
        var en = Strings.Load(UiLanguage.English);
        Assert.Equal(("等待中", "取消等待", "等待中，自 {0}"), (zh.Get("ui.active.waiting"), zh.Get("ui.active.notWaiting"), zh.Get("ui.active.waitingSince")));
        Assert.Equal(("Waiting", "Not waiting", "Waiting since {0}"), (en.Get("ui.active.waiting"), en.Get("ui.active.notWaiting"), en.Get("ui.active.waitingSince")));
    }
}
