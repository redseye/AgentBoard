using System.Text.RegularExpressions;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>The date the task's mail arrived (else the day it was added), shown on every page as To start shows it.</summary>
public class TaskDateTests
{
    static readonly Strings S = Strings.Load();

    /// <summary>A mail task, a task added by hand and a task with neither date, each in <paramref name="status"/>.</summary>
    static void Tasks(TaskStore store, string status)
    {
        var mail = PmTask.Create("M-" + status, "mail", status);
        mail.Mail = MailInfo.Create("th" + status, "subject", "a@example.com", "2026-11-18");
        mail.CreatedAt = "2026-11-19 09:00";
        var manual = PmTask.Create("H-" + status, ManualTasks.Source, status);
        manual.CreatedAt = "2026-11-10 08:15";
        var undated = PmTask.Create("U-" + status, "session", status);
        undated.CreatedAt = "";
        foreach (var t in new[] { mail, manual, undated })
        {
            t.Title = "Task " + t.Id;
            if (status == PmStatus.Deleted) t.DeletedFrom = PmStatus.Pending;
            store.Save(t);
        }
    }

    static MainViewModel Vm(TempRoot root) =>
        new(new MainViewModel.Services(root.Path, true, new TaskStore(root.Path), new ProviderRegistry([new FakeProvider(ToolIds.Claude, [])]),
            new DryRunTerminalLauncher(new WindowsTerminalDescriber()), new FakeRunner(), new PromptFiles(TestPrompts.Dir())), S);

    [Fact]
    public void Active_done_and_deleted_rows_show_the_date_to_start_shows_and_nothing_without_one()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        foreach (var status in new[] { PmStatus.Pending, PmStatus.Active, PmStatus.Done, PmStatus.Deleted }) Tasks(store, status);
        var vm = Vm(root);

        var shown = new Dictionary<string, (string Date, string Detail, bool Has)>();
        foreach (var r in vm.ActiveRows) shown[r.Id] = (r.Date, r.DateDetail, r.HasDateDetail);
        foreach (var r in vm.DoneRows.Concat(vm.DeletedRows)) shown[r.Id] = (r.Date, r.DateDetail, r.HasDateDetail);
        Assert.Equal(["H-active", "M-active", "U-active"], vm.ActiveRows.Select(r => r.Id).Order(StringComparer.Ordinal));
        Assert.Equal(["H-done", "M-done", "U-done"], vm.DoneRows.Select(r => r.Id).Order(StringComparer.Ordinal));
        Assert.Equal(["H-deleted", "M-deleted", "U-deleted"], vm.DeletedRows.Select(r => r.Id).Order(StringComparer.Ordinal));
        var created = S.Format("createdOn", "2026-11-10 08:15");
        Assert.Equal("來信於 2026-11-18", S.Format("mailReceivedOn", "2026-11-18"));
        foreach (var status in new[] { PmStatus.Active, PmStatus.Done, PmStatus.Deleted })
        {
            Assert.Equal(("2026-11-18", S.Format("mailReceivedOn", "2026-11-18"), true), shown["M-" + status]);   // the mail date, labelled in the detail
            Assert.Equal(("2026-11-10", created, true), shown["H-" + status]);           // added by hand: the day, and "created on"
            Assert.Equal(("", "", false), shown["U-" + status]);                         // neither: nothing
        }

        // To start is as it was: the bare mail date beside the sender, and the detail line of a task with neither date is not blanked there.
        var pending = vm.PendingRows.ToDictionary(r => r.Id);
        Assert.Equal(("2026-11-18", "2026-11-18"), (pending["M-pending"].Date, pending["M-pending"].DateDetail));
        Assert.Equal(("2026-11-10", created), (pending["H-pending"].Date, pending["H-pending"].DateDetail));
        Assert.Equal(("", S.Format("createdOn", "")), (pending["U-pending"].Date, pending["U-pending"].DateDetail));
    }

    [Fact]
    public void Every_list_has_the_date_column_last_and_every_detail_panel_its_line()
    {
        var main = File.ReadAllText(Path.Combine(Repo.App, "Views", "MainWindow.axaml"));
        // Active, To start, Done, Deleted, in the order of the file; on Active it is "wide" (it gives way in a narrow window).
        var heads = Regex.Matches(main, @"<TextBlock Grid\.Column=""(\d)"" Classes=""head( wide)?"" Width=""88""[^>]*Text=""\{l:Tr ui\.pending\.colDate\}"" ToolTip\.Tip=""\{l:Tr ui\.pending\.colDateTip\}""/>");
        Assert.Equal(["6 wide", "5", "3", "3"], heads.Select(m => m.Groups[1].Value + m.Groups[2].Value).ToArray());
        var cells = Regex.Matches(main, @"<TextBlock Grid\.Column=""(\d)"" Classes=""caption( wide)?"" Width=""88""[^>]*Text=""\{Binding Date\}"" VerticalAlignment=""Center""/>");
        Assert.Equal(["6 wide", "5", "3", "3"], cells.Select(m => m.Groups[1].Value + m.Groups[2].Value).ToArray());
        Assert.Equal(["SelectedActive", "SelectedPending", "SelectedDone", "SelectedDeleted"],
            Regex.Matches(main, @"Text=""\{Binding (\w+)\.DateDetail\}""").Select(m => m.Groups[1].Value).ToArray());
        Assert.Equal(3, Regex.Matches(main, @"IsVisible=""\{Binding Selected(Active|Done|Deleted)\.HasDateDetail, FallbackValue=False\}""").Count);
    }
}
