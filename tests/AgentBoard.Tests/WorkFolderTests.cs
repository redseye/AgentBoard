using System.Text.RegularExpressions;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>The active rows' working-folder button (and the detail panel's), and the folder opener's directory check.</summary>
public class WorkFolderTests
{
    static readonly Strings S = Strings.Load();

    sealed record Board(MainViewModel Vm, string Work, string Missing, string File)
    {
        public ActiveRow Row(string id) => Vm.ActiveRows.Single(r => r.Id == id);
    }

    /// <summary>Four active tasks with closed sessions: an existing folder, none, a missing folder and a file instead of a folder.</summary>
    static Board Create(TempRoot root, IFolderOpener? opener)
    {
        var store = new TaskStore(root.Path);
        var work = root.Dir("work", "acme");
        var file = root.File(@"work\notes.txt", "not a folder");
        var missing = Path.Combine(root.Path, "gone");
        foreach (var (id, cwd) in new[] { ("T-ok", work), ("T-none", ""), ("T-gone", missing), ("T-file", file) })
        {
            var task = PmTask.Create(id);
            task.Title = "Task " + id;
            task.Cwd = cwd;
            task.Session = TaskSession.Create("s-" + id, "n", "2026-11-20 10:00", "idle", "", ToolIds.Claude);
            store.Save(task);
        }
        var vm = new MainViewModel(new MainViewModel.Services(root.Path, true, store, new ProviderRegistry([new FakeProvider(ToolIds.Claude, [])]),
            new DryRunTerminalLauncher(new WindowsTerminalDescriber()), new FakeRunner(), new PromptFiles(TestPrompts.Dir()), Folders: opener), Strings.Load());
        return new Board(vm, work, missing, file);
    }

    [Fact]
    public void The_button_is_enabled_only_for_an_existing_folder_and_its_tooltip_names_why_not()
    {
        using var root = new TempRoot();
        var b = Create(root, new RecordingOpener());
        Assert.Equal((true, "開啟資料夾"), (b.Row("T-ok").CanOpenFolder, b.Row("T-ok").OpenFolderTip));
        Assert.Equal((false, "這筆任務沒有工作資料夾"), (b.Row("T-none").CanOpenFolder, b.Row("T-none").OpenFolderTip));
        Assert.Equal((false, "工作資料夾已不存在：" + b.Missing), (b.Row("T-gone").CanOpenFolder, b.Row("T-gone").OpenFolderTip));
        Assert.Equal((false, "工作資料夾已不存在：" + b.File), (b.Row("T-file").CanOpenFolder, b.Row("T-file").OpenFolderTip));

        var en = Strings.Load(UiLanguage.English);
        static ActiveRow RowOf(MainViewModel vm, string id, Strings s) => new(vm.ActiveRows.Single(r => r.Id == id).Task, "Claude Code", s, () => { });
        Assert.Equal("Open folder", RowOf(b.Vm, "T-ok", en).OpenFolderTip);
        Assert.Equal("This task has no working folder", RowOf(b.Vm, "T-none", en).OpenFolderTip);
        Assert.Equal("The working folder no longer exists: " + b.Missing, RowOf(b.Vm, "T-gone", en).OpenFolderTip);
    }

    [Fact]
    public void The_opener_gets_exactly_the_tasks_folder_and_ticks_and_selection_stay_as_they_were()
    {
        using var root = new TempRoot();
        var opener = new RecordingOpener();
        var b = Create(root, opener);
        b.Row("T-gone").IsChecked = true;
        b.Vm.SelectById("active", "T-none");
        var selected = b.Vm.SelectedActive;
        var ticks = b.Vm.ActiveRows.Select(r => (r.Id, r.IsChecked)).ToList();

        b.Vm.OpenWorkFolderCommand.Execute(b.Row("T-ok"));

        Assert.Equal([b.Work], opener.Opened);
        Assert.False(b.Vm.StatusIsError);
        Assert.Same(selected, b.Vm.SelectedActive);
        Assert.Equal(ticks, b.Vm.ActiveRows.Select(r => (r.Id, r.IsChecked)).ToList());
        Assert.False(b.Row("T-ok").IsChecked);

        // The detail panel's button runs the same command on the selected row.
        b.Vm.SelectById("active", "T-ok");
        b.Vm.OpenWorkFolderCommand.Execute(b.Vm.SelectedActive);
        Assert.Equal([b.Work, b.Work], opener.Opened);
    }

    [Fact]
    public void A_file_a_missing_or_an_empty_folder_is_refused_on_the_status_line_and_nothing_is_started()
    {
        using var root = new TempRoot();
        var opener = new RecordingOpener();
        var b = Create(root, opener);
        foreach (var (id, text) in new[]
        {
            ("T-file", "工作資料夾已不存在：" + b.File), ("T-gone", "工作資料夾已不存在：" + b.Missing), ("T-none", "這筆任務沒有工作資料夾"),
        })
        {
            b.Vm.OpenWorkFolderCommand.Execute(b.Row(id));
            Assert.Equal((text, true), (b.Vm.StatusText, b.Vm.StatusIsError));
        }
        b.Vm.OpenWorkFolderCommand.Execute(null);

        // Checked again on the click: a folder removed after the list was loaded is refused too.
        Directory.Delete(b.Work);
        Assert.True(b.Row("T-ok").CanOpenFolder);
        b.Vm.OpenWorkFolderCommand.Execute(b.Row("T-ok"));
        Assert.Equal("工作資料夾已不存在：" + b.Work, b.Vm.StatusText);
        Assert.Empty(opener.Opened);
    }

    [Fact]
    public void The_directory_check_the_real_opener_uses_passes_only_an_existing_directory()
    {
        using var root = new TempRoot();
        var dir = root.Dir("work");
        var file = root.File(@"work\run.cmd", "echo never");
        Assert.Equal(dir, IFolderOpener.ExistingDirectory(dir));
        Assert.Equal(dir, IFolderOpener.ExistingDirectory(Path.Combine(root.Path, "work", "..", "work")));
        foreach (var bad in new[] { file, Path.Combine(root.Path, "gone"), "", "   ", null, "a\0b", Path.Combine(file, "x") })
            Assert.Null(IFolderOpener.ExistingDirectory(bad));
    }

    [Fact]
    public void Off_Windows_or_when_opening_fails_the_status_line_says_so_and_nothing_throws()
    {
        foreach (var (opener, text) in new (IFolderOpener?, string)[]
        {
            (new RecordingOpener(supported: false), S.Get("missionOpenUnsupported")),
            (new UnsupportedFolderOpener(), S.Get("missionOpenUnsupported")),
            (null, S.Get("missionOpenUnsupported")),
            (new RecordingOpener(fail: new IOException("no shell")), S.Format("missionOpenFailed", "no shell")),
        })
        {
            using var root = new TempRoot();
            var b = Create(root, opener);
            b.Vm.OpenWorkFolderCommand.Execute(b.Row("T-ok"));
            Assert.Equal((text, true), (b.Vm.StatusText, b.Vm.StatusIsError));
            if (opener is RecordingOpener r) Assert.Empty(r.Opened);
        }
        Assert.False(new UnsupportedFolderOpener().IsSupported);
    }

    [Fact]
    public void Both_buttons_on_the_active_page_show_their_reason_when_disabled()
    {
        var xaml = File.ReadAllText(Path.Combine(Repo.App, "Views", "MainWindow.axaml"));
        var buttons = Regex.Matches(xaml, @"<Button\b[^>]*OpenWorkFolderCommand[^>]*>").Select(m => m.Value).ToList();
        Assert.Equal(2, buttons.Count);
        Assert.All(buttons, button =>
        {
            Assert.Contains("ToolTip.ShowOnDisabled=\"True\"", button);
            Assert.Matches(@"IsEnabled=""\{Binding (SelectedActive\.)?CanOpenFolder\}""", button);
            Assert.Matches(@"ToolTip\.Tip=""\{Binding (SelectedActive\.)?OpenFolderTip\}""", button);
        });
        Assert.Contains("Classes=\"ghost\"", buttons[0]);
        Assert.Contains("Icon.Folder", xaml[xaml.IndexOf(buttons[0], StringComparison.Ordinal)..][..(buttons[0].Length + 200)]);
    }
}
