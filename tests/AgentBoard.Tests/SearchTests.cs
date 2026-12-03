using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>
/// The search box of the active, to-start, done and deleted pages: the rule a task matches by, and what each list shows,
/// ticks and selects while a search hides some of its rows. Temp folders only.
/// </summary>
public class SearchTests
{
    static readonly Strings S = Strings.Load();

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("report", true)]               // the title
    [InlineData("REPORT", true)]               // in any case
    [InlineData("invoice", true)]              // the mail subject
    [InlineData("qa000010", true)]             // the ticket
    [InlineData("portal", true)]               // the category
    [InlineData("acm", true)]                  // the brand
    [InlineData("report portal acm", true)]    // every word, each in some field
    [InlineData("  monthly   ACM ", true)]
    [InlineData("report\u3000acm", true)]      // a full-width space separates words too
    [InlineData("report missing", false)]      // every word must match
    [InlineData("report-portal", false)]       // one word, in no field
    [InlineData("followup", false)]            // not the next step,
    [InlineData("example.com", false)]         // the sender,
    [InlineData("details", false)]             // the description or the mail summary
    public void A_task_matches_when_every_word_is_in_its_title_subject_ticket_category_or_brand(string? search, bool expected)
    {
        var t = PmTask.Create("QA00001001", "mail", PmStatus.Pending);
        (t.Title, t.Ticket, t.Category, t.Brand) = ("Monthly report", "QA00001001", "PORTAL", "ACM");
        t.Mail = MailInfo.Create("th1", "RE: invoice question", "someone@example.com", "2026-11-20", "more details");
        t.Next = "followup with the team";
        t.Description = "details";

        Assert.Equal(expected, BoardRules.Matches(t, search));
    }

    [Fact]
    public void A_task_without_a_title_is_found_by_the_subject_it_is_listed_under()
    {
        var t = PmTask.Create("QA00001002", "mail", PmStatus.Pending);
        t.Mail = MailInfo.Create("th2", "Quarterly numbers", "someone@example.com", "2026-11-20");

        Assert.True(BoardRules.Matches(t, "quarterly"));
        Assert.False(BoardRules.Matches(t, "monthly"));
    }

    [Fact]
    public void Each_page_shows_what_its_own_search_matches_and_the_counts_stay_those_of_all_tasks()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        Save(store, "QA00001011", "active", "Fix the login page", session: "s-1011", at: "2026-11-20 12:00");
        Save(store, "QA00001012", "active", "Nightly import", session: "s-1012", at: "2026-11-20 11:00");
        Save(store, "QA00001013", "active", "Login timeout", session: "s-1013", at: "2026-11-20 10:00");
        Save(store, "QA00001014", "pending", "Login banner", category: "PORTAL", brand: "ACM", mailDate: "2026-11-22");
        Save(store, "QA00001015", "pending", "Price list", category: "BATCH", brand: "XYZ", mailDate: "2026-11-21");
        Save(store, "QA00001016", "done", "Old login fix");
        Save(store, "QA00001017", "pending", "Login help");
        store.Delete("QA00001017");
        var vm = Vm(root);

        vm.ActiveSearch = "login";
        Assert.Equal(["QA00001011", "QA00001013"], vm.ActiveRows.Select(r => r.Id));
        Assert.Equal(["QA00001014", "QA00001015"], vm.PendingRows.Select(r => r.Id));   // To start has its own (empty) search
        vm.PendingSearch = "xyz batch";
        Assert.Equal(["QA00001015"], vm.PendingRows.Select(r => r.Id));
        vm.DoneSearch = "LOGIN";
        Assert.Equal(["QA00001016"], vm.DoneRows.Select(r => r.Id));
        vm.DeletedSearch = "nothing like it";
        Assert.Empty(vm.DeletedRows);
        Assert.Equal((false, false, false, true), (vm.ActiveNoMatch, vm.PendingNoMatch, vm.DoneNoMatch, vm.DeletedNoMatch));

        // The rail's counts and the subtitles count every task, whatever the searches hide.
        Assert.Equal((3, 2, 1, 1), (vm.ActiveCount, vm.PendingCount, vm.DoneCount, vm.DeletedCount));
        Assert.Equal((true, true, true, true), (vm.HasActive, vm.HasPending, vm.HasDone, vm.HasDeleted));
        Assert.Equal(S.Count("pendingSubtitle", 2), vm.PendingSubtitle);

        // Each page keeps its words while another one is open.
        vm.SelectedTab = 2;
        vm.SelectedTab = 0;
        Assert.Equal(("login", "xyz batch", "LOGIN"), (vm.ActiveSearch, vm.PendingSearch, vm.DoneSearch));
        Assert.Equal(["QA00001011", "QA00001013"], vm.ActiveRows.Select(r => r.Id));

        // Cleared: every row again, in the list's order.
        vm.ActiveSearch = "";
        vm.DeletedSearch = " ";
        Assert.Equal(["QA00001011", "QA00001012", "QA00001013"], vm.ActiveRows.Select(r => r.Id));
        Assert.Equal(["QA00001017"], vm.DeletedRows.Select(r => r.Id));
        Assert.False(vm.DeletedNoMatch);
    }

    [Fact]
    public void A_page_without_tasks_keeps_its_empty_state_under_a_search()
    {
        using var root = new TempRoot();
        Save(new TaskStore(root.Path), "QA00001021", "pending", "Login banner");
        var vm = Vm(root);

        vm.DoneSearch = "login";

        Assert.Equal((false, false), (vm.HasDone, vm.DoneNoMatch));
    }

    [Fact]
    public void A_reload_applies_each_page_s_search_again()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        Save(store, "QA00001031", "pending", "Banner for the sale", mailDate: "2026-11-22");
        Save(store, "QA00001032", "pending", "Price list", mailDate: "2026-11-21");
        var vm = Vm(root);
        vm.PendingSearch = "banner";
        vm.ActiveSearch = "price";
        var banner = vm.PendingRows.Single();
        banner.IsChecked = true;
        vm.SelectedPending = banner;

        // New task files (as a mail fetch writes them), then the rail's Refresh.
        Save(store, "QA00001033", "pending", "Banner for the fair", mailDate: "2026-11-23");
        Save(store, "QA00001034", "pending", "Something else", mailDate: "2026-11-24");
        vm.RefreshCommand.Execute(null);

        Assert.Equal(["QA00001033", "QA00001031"], vm.PendingRows.Select(r => r.Id));
        Assert.Equal((4, true), (vm.PendingCount, vm.PendingRows.Single(r => r.Id == "QA00001031").IsChecked));
        Assert.Equal("QA00001031", vm.SelectedPending?.Id);                     // still shown: still selected

        // A status change reloads too: the started task arrives on Active, where "price" hides it.
        vm.StartCommand.Execute(null);
        Assert.Equal("active", store.Load("QA00001031")!.Status);
        Assert.Empty(vm.ActiveRows);
        Assert.Equal((1, true), (vm.ActiveCount, vm.ActiveNoMatch));
        Assert.Equal(["QA00001033"], vm.PendingRows.Select(r => r.Id));
    }

    [Fact]
    public void A_row_the_search_hides_is_unticked_and_select_all_ticks_only_the_rows_shown()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        Save(store, "QA00001041", "active", "Report export", session: "s-1041", at: "2026-11-20 12:00");
        Save(store, "QA00001042", "active", "Mail import", session: "s-1042", at: "2026-11-20 11:00");
        Save(store, "QA00001043", "active", "Report layout", session: "s-1043", at: "2026-11-20 10:00");
        var vm = Vm(root);
        var import = vm.ActiveRows.Single(r => r.Id == "QA00001042");
        Assert.All(vm.ActiveRows, r => Assert.Equal(RunState.Closed, r.State));
        import.IsChecked = true;

        vm.ActiveSearch = "report";
        Assert.DoesNotContain(import, vm.ActiveRows);
        Assert.False(import.IsChecked);

        vm.SelectAllClosedCommand.Execute(null);
        Assert.Equal(["QA00001041", "QA00001043"], vm.ActiveRows.Where(r => r.IsChecked).Select(r => r.Id));
        Assert.False(import.IsChecked);

        // Shown again unticked; the rows shown all along keep their ticks.
        vm.ActiveSearch = "";
        Assert.Equal(["QA00001041", "QA00001043"], vm.ActiveRows.Where(r => r.IsChecked).Select(r => r.Id));

        // No closed row shown: select all is off, and every hidden row is unticked.
        vm.ActiveSearch = "nothing like it";
        Assert.False(vm.CanSelectAll);
        vm.ActiveSearch = "";
        Assert.All(vm.ActiveRows, r => Assert.False(r.IsChecked));
        Assert.True(vm.CanSelectAll);
    }

    [Fact]
    public void Start_acts_only_on_the_ticked_rows_the_search_shows()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        Save(store, "QA00001051", "pending", "Banner A", mailDate: "2026-11-22");
        Save(store, "QA00001052", "pending", "Price list", mailDate: "2026-11-21");
        Save(store, "QA00001053", "pending", "Banner B", mailDate: "2026-11-20");
        var vm = Vm(root);
        vm.SelectedTab = 1;
        foreach (var row in vm.PendingRows) row.IsChecked = true;

        vm.PendingSearch = "banner";
        vm.StartCommand.Execute(null);

        Assert.Equal(("active", "pending", "active"), (store.Load("QA00001051")!.Status, store.Load("QA00001052")!.Status, store.Load("QA00001053")!.Status));
        var names = S.Format("taskName", "Banner A") + S.Get("listSeparator") + S.Format("taskName", "Banner B");
        Assert.Equal(S.Count("startDone", 2, names), vm.StatusText);
        vm.PendingSearch = "";
        Assert.Equal(("QA00001052", false), (vm.PendingRows.Single().Id, vm.PendingRows.Single().IsChecked));
    }

    [Fact]
    public void A_selected_row_the_search_hides_is_unselected_on_every_page()
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        Save(store, "QA00001061", "pending", "Banner", mailDate: "2026-11-22");
        Save(store, "QA00001062", "pending", "Price list", mailDate: "2026-11-21");
        Save(store, "QA00001063", "active", "Report", session: "s-1063");
        Save(store, "QA00001064", "done", "Old banner");
        Save(store, "QA00001065", "pending", "Gone");
        store.Delete("QA00001065");
        var host = new AnsweringHost(false);
        var vm = Vm(root, host);
        vm.SelectedTab = 1;

        Assert.True(vm.SelectById("pending", "QA00001062"));
        Assert.True(vm.CanDonePending);
        vm.PendingSearch = "banner";
        Assert.Null(vm.SelectedPending);
        Assert.Equal((false, false, false), (vm.HasPendingSelection, vm.CanDonePending, vm.CanStart));
        vm.StartCommand.Execute(null);                                          // nothing ticked, nothing selected: nothing starts
        Assert.Equal(S.Get("startNeedTask"), vm.StatusText);
        Assert.Equal("pending", store.Load("QA00001062")!.Status);
        Assert.False(vm.SelectById("pending", "QA00001062"));                  // a hidden row is not selected by id either

        // A row shown before and after keeps its selection while the words change.
        Assert.True(vm.SelectById("pending", "QA00001061"));
        var banner = vm.SelectedPending;
        vm.PendingSearch = "ban";
        Assert.Same(banner, vm.SelectedPending);

        Assert.True(vm.SelectById("active", "QA00001063"));
        vm.ActiveSearch = "banner";
        Assert.Equal((null, false), (vm.SelectedActive, vm.CanDoneActive));
        Assert.True(vm.SelectById("done", "QA00001064"));
        vm.DoneSearch = "report";
        Assert.Equal((null, false), (vm.SelectedDone, vm.CanRestore));
        Assert.True(vm.SelectById("deleted", "QA00001065"));
        vm.DeletedSearch = "report";
        Assert.Equal((null, false), (vm.SelectedDeleted, vm.CanRestoreDeleted));
        Assert.Equal(0, host.Asked);
    }

    [Fact]
    public void Each_page_has_its_search_box_and_no_match_text_in_both_languages()
    {
        var main = File.ReadAllText(Path.Combine(Repo.App, "Views", "MainWindow.axaml"));
        foreach (var page in new[] { "Active", "Pending", "Done", "Deleted" })
        {
            Assert.Contains($"Classes=\"clearButton\" Text=\"{{Binding {page}Search}}\" PlaceholderText=\"{{l:Tr ui.common.searchPlaceholder}}\"", main);
            Assert.Contains($"IsVisible=\"{{Binding {page}NoMatch}}\" Text=\"{{l:Tr ui.common.noMatch}}\"", main);
            Assert.Contains($"ItemsSource=\"{{Binding {page}Rows}}\"", main);
        }
        var zh = Strings.Load(UiLanguage.Chinese);
        var en = Strings.Load(UiLanguage.English);
        Assert.Equal(("搜尋主題、單號、類別、品牌", "沒有符合的任務"), (zh.Get("ui.common.searchPlaceholder"), zh.Get("ui.common.noMatch")));
        Assert.Equal(("Search subject, ticket, category, brand", "No matching tasks"), (en.Get("ui.common.searchPlaceholder"), en.Get("ui.common.noMatch")));
    }

    static void Save(TaskStore store, string id, string status, string title, string? session = null, string at = "2026-11-20 10:00",
        string category = "", string brand = "", string? mailDate = null)
    {
        var t = PmTask.Create(id, "mail", status);
        (t.Ticket, t.Title, t.Category, t.Brand) = (id, title, category, brand);
        if (session is not null) t.Session = TaskSession.Create(session, "n", at, "idle", "", ToolIds.Claude);
        if (mailDate is not null) t.Mail = MailInfo.Create("th-" + id, title, "someone@example.com", mailDate);
        store.Save(t);
    }

    static MainViewModel Vm(TempRoot root, IUiHost? host = null) =>
        new(new MainViewModel.Services(root.Path, true, new TaskStore(root.Path), new ProviderRegistry([new FakeProvider(ToolIds.Claude, [])]),
            new DryRunTerminalLauncher(new WindowsTerminalDescriber()), new FakeRunner(), new PromptFiles(TestPrompts.Dir())), S) { Host = host };
}
