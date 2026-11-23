using System.Text.RegularExpressions;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>
/// Where a launch opens ("openIn"): a new window, the last used window (-w last), or its focused pane. The process check
/// is always injected; nothing is ever started.
/// </summary>
public class OpenInCommandTests
{
    static PaneSpec P(int i) => new($"t{i}", $@"D:\w{i}", $"claude --resume s{i}");

    static string Pane(int i) => $"--title \"t{i}\" -d \"D:\\w{i}\" pwsh -NoLogo -NoExit -Command \"claude --resume s{i}\"";

    static List<PaneSpec> Panes(int count) => Enumerable.Range(0, count).Select(P).ToList();

    static string Describe(int count, PaneLayout layout, PaneTarget target, bool running) =>
        new WindowsTerminalDescriber(() => running).Describe(Panes(count), layout, target);

    [Theory]
    [InlineData(1, PaneLayout.Grid)]
    [InlineData(3, PaneLayout.Grid)]
    [InlineData(5, PaneLayout.Grid)]
    [InlineData(1, PaneLayout.Tabs)]
    [InlineData(3, PaneLayout.Tabs)]
    [InlineData(5, PaneLayout.Tabs)]
    public void A_new_window_is_the_command_of_before_whether_or_not_a_terminal_runs(int count, PaneLayout layout)
    {
        var before = "wt " + WindowsTerminalCommand.Arguments(Panes(count), layout);
        Assert.Equal(before, Describe(count, layout, PaneTarget.NewWindow, running: true));
        Assert.Equal(before, Describe(count, layout, PaneTarget.NewWindow, running: false));
        Assert.Equal(before, new WindowsTerminalDescriber(() => true).Describe(Panes(count), layout));   // the default target
        Assert.DoesNotContain("-w", before);
    }

    [Fact]
    public void The_existing_window_gets_the_same_segments_after_w_last()
    {
        string W(int count, PaneLayout layout) => Describe(count, layout, PaneTarget.LastWindow, running: true);
        Assert.Equal($"wt -w last nt {Pane(0)}", W(1, PaneLayout.Grid));
        Assert.Equal($"wt -w last nt {Pane(0)} ; sp -V {Pane(1)} ; sp -H {Pane(2)}", W(3, PaneLayout.Grid));
        Assert.Equal($"wt -w last nt {Pane(0)} ; sp -V {Pane(1)} ; sp -H {Pane(2)} ; mf left ; sp -H {Pane(3)} ; nt {Pane(4)}", W(5, PaneLayout.Grid));
        Assert.Equal($"wt -w last nt {Pane(0)}", W(1, PaneLayout.Tabs));
        Assert.Equal($"wt -w last nt {Pane(0)} ; nt {Pane(1)} ; nt {Pane(2)}", W(3, PaneLayout.Tabs));
        Assert.Equal($"wt -w last nt {Pane(0)} ; nt {Pane(1)} ; nt {Pane(2)} ; nt {Pane(3)} ; nt {Pane(4)}", W(5, PaneLayout.Tabs));
    }

    [Theory]
    [InlineData(PaneLayout.Grid)]
    [InlineData(PaneLayout.Tabs)]
    public void The_current_pane_is_split_once_per_pane_in_the_direction_wt_picks_and_the_layout_does_not_apply(PaneLayout layout)
    {
        string S(int count) => Describe(count, layout, PaneTarget.FocusedPane, running: true);
        Assert.Equal($"wt -w last sp {Pane(0)}", S(1));
        Assert.Equal($"wt -w last sp {Pane(0)} ; sp {Pane(1)} ; sp {Pane(2)}", S(3));
        Assert.Equal($"wt -w last sp {Pane(0)} ; sp {Pane(1)} ; sp {Pane(2)} ; sp {Pane(3)} ; sp {Pane(4)}", S(5));
        Assert.DoesNotContain(" -V ", S(5));                                    // no direction: Windows Terminal's automatic split
        Assert.DoesNotContain(" -H ", S(5));
        Assert.DoesNotContain(" nt ", S(5));
        Assert.DoesNotContain("mf left", S(5));
        Assert.Equal(5, Regex.Matches(S(5), "pwsh -NoLogo -NoExit -Command ").Count);   // every pane stays open, as before
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void Without_a_running_terminal_both_fall_back_to_a_new_window(int count)
    {
        foreach (var layout in new[] { PaneLayout.Grid, PaneLayout.Tabs })
        foreach (var target in new[] { PaneTarget.LastWindow, PaneTarget.FocusedPane })
            Assert.Equal(Describe(count, layout, PaneTarget.NewWindow, running: true), Describe(count, layout, target, running: false));
        Assert.Equal(PaneTarget.NewWindow, WindowsTerminalCommand.Effective(PaneTarget.FocusedPane, () => false));
        Assert.Equal(PaneTarget.FocusedPane, WindowsTerminalCommand.Effective(PaneTarget.FocusedPane, () => true));
        // The dry-run launcher records what the describer builds, fallback included.
        var dry = new DryRunTerminalLauncher(new WindowsTerminalDescriber(() => false));
        dry.Launch(Panes(count), PaneLayout.Grid, PaneTarget.LastWindow);
        Assert.Equal(["wt " + WindowsTerminalCommand.Arguments(Panes(count), PaneLayout.Grid)], dry.Described);
    }
}

public class OpenInSettingTests
{
    [Theory]
    [InlineData("new", "new", PaneTarget.NewWindow)]
    [InlineData("window", "window", PaneTarget.LastWindow)]
    [InlineData(" Pane ", "pane", PaneTarget.FocusedPane)]
    [InlineData("sideways", "new", PaneTarget.NewWindow)]
    [InlineData("", "new", PaneTarget.NewWindow)]
    [InlineData(null, "new", PaneTarget.NewWindow)]
    public void Unknown_or_missing_values_read_as_new(string? value, string normalized, PaneTarget target)
    {
        Assert.Equal((normalized, target), (TerminalOpenIn.Normalize(value), TerminalOpenIn.TargetOf(value)));
        using var root = new TempRoot();
        root.File(AppSettings.FileName, value is null ? "{ }" : $$"""{ "openIn": "{{value}}" }""");
        Assert.Equal(normalized, AppSettings.Load(root.Path).Settings.OpenIn);
    }

    [Fact]
    public void The_choice_round_trips_and_an_untouched_value_keeps_its_spelling()
    {
        using var root = new TempRoot();
        var path = root.File(AppSettings.FileName, """{ "openIn": "sideways", "futureField": 1 }""");
        var settings = AppSettings.Load(root.Path).Settings;
        settings.Save(root.Path);
        Assert.Equal("sideways", (string)Json.Obj(File.ReadAllText(path))["openIn"]!);      // not changed, not rewritten

        settings.OpenIn = TerminalOpenIn.Pane;
        settings.Save(root.Path);
        Assert.Equal("pane", (string)Json.Obj(File.ReadAllText(path))["openIn"]!);
        Assert.Equal(1, (int)Json.Obj(File.ReadAllText(path))["futureField"]!);
        Assert.Equal(TerminalOpenIn.Pane, AppSettings.Load(root.Path).Settings.OpenIn);
    }
}

/// <summary>The choice next to the layout on both pages, at view-model level (fake launchers only).</summary>
public class OpenInBoardTests
{
    static MainViewModel Create(TempRoot root, ITerminalLauncher terminal, bool dryRun) =>
        new(new MainViewModel.Services(root.Path, dryRun, new TaskStore(root.Path), new ProviderRegistry([new FakeProvider(ToolIds.Claude, [])]), terminal,
            new FakeRunner(), new PromptFiles(TestPrompts.Dir()), ShellExists: name => name == "pwsh"), Strings.Load());

    static void Pending(TempRoot root, params string[] ids)
    {
        foreach (var id in ids)
        {
            var t = PmTask.Create(id, "mail", "pending");
            t.Title = "Task " + id;
            t.Cwd = root.Dir("work", id);
            new TaskStore(root.Path).Save(t);
        }
    }

    [Fact]
    public void The_choice_is_saved_at_once_without_making_the_settings_page_unsaved_and_pane_disables_the_layout()
    {
        using var root = new TempRoot();
        var vm = Create(root, new DryRunTerminalLauncher(new WindowsTerminalDescriber(() => true)), dryRun: true);
        Assert.Equal((true, false, false, true), (vm.OpenInNew, vm.OpenInWindow, vm.OpenInPane, vm.CanChooseLayout));
        Assert.False(File.Exists(AppSettings.PathIn(root.Path)));              // nothing is written while nothing changes

        vm.OpenInWindow = true;

        Assert.Equal("window", (string)Json.Obj(File.ReadAllText(AppSettings.PathIn(root.Path)))["openIn"]!);
        Assert.False(vm.IsSettingsDirty);
        Assert.True(vm.CanChooseLayout);
        vm.OpenInPane = true;
        Assert.Equal((false, false, true, false), (vm.OpenInNew, vm.OpenInWindow, vm.OpenInPane, vm.CanChooseLayout));
        Assert.False(vm.IsSettingsDirty);

        var again = Create(root, new DryRunTerminalLauncher(new WindowsTerminalDescriber(() => true)), dryRun: true);
        Assert.Equal((TerminalOpenIn.Pane, false), (again.OpenIn, again.CanChooseLayout));
        again.SaveSettingsCommand.Execute(null);                                // a save from the settings page keeps it
        Assert.Equal(TerminalOpenIn.Pane, AppSettings.Load(root.Path).Settings.OpenIn);
    }

    [Fact]
    public void An_unreadable_settings_file_is_not_overwritten_but_the_choice_applies_for_this_run()
    {
        using var root = new TempRoot();
        var path = root.File(AppSettings.FileName, "{ not json");
        var vm = Create(root, new DryRunTerminalLauncher(new WindowsTerminalDescriber(() => true)), dryRun: true);
        vm.OpenInPane = true;
        Assert.Equal("{ not json", File.ReadAllText(path));
        Assert.True(vm.StatusIsError);
        Assert.Equal(Strings.Load().Get("fileRefused.settings"), vm.StatusText);
        Assert.False(vm.CanChooseLayout);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_dry_run_shows_the_command_that_would_really_start(bool terminalRunning)
    {
        using var root = new TempRoot();
        Pending(root, "QA00000901", "QA00000902");
        var vm = Create(root, new DryRunTerminalLauncher(new WindowsTerminalDescriber(() => terminalRunning)), dryRun: true);
        vm.SelectedTab = 1;
        vm.OpenInPane = true;
        foreach (var row in vm.PendingRows) row.IsChecked = true;

        await vm.StartAndOpenCommand.ExecuteAsync(null);

        Assert.StartsWith(terminalRunning ? "wt -w last sp --title " : "wt nt --title ", vm.PendingCommand);
        Assert.Contains(terminalRunning ? " ; sp --title " : " ; sp -V --title ", vm.PendingCommand);   // without a terminal: today's grid
    }

    [Fact]
    public async Task Every_launch_hands_the_choice_to_the_launcher()
    {
        using var root = new TempRoot();
        Pending(root, "QA00000901");
        var started = PmTask.Create("QA00000902", "mail", "active");          // on Active without a session
        started.Cwd = root.Dir("work", "QA00000902");
        new TaskStore(root.Path).Save(started);
        var terminal = new CallbackLauncher(() => { });
        var vm = Create(root, terminal, dryRun: false);
        vm.SelectedTab = 1;
        vm.OpenInWindow = true;
        vm.SelectById("pending", "QA00000901");
        await vm.StartAndOpenCommand.ExecuteAsync(null);                     // "Start and open"

        var other = Create(root, terminal, dryRun: false);                    // a second board: no launch lock yet
        Assert.True(other.OpenInWindow);                                      // read back from settings.json
        other.OpenInPane = true;
        other.ActiveRows.Single(r => r.Id == "QA00000902").IsChecked = true;
        await other.OpenSelectedCommand.ExecuteAsync(null);                  // "Open selected"

        Assert.Equal([PaneTarget.LastWindow, PaneTarget.FocusedPane], terminal.Targets);
        Assert.Equal(["QA00000901", "QA00000902"], terminal.Launched.Select(p => Assert.Single(p).Title).ToArray());
    }

    [Fact]
    public void Both_pages_show_the_choice_with_tooltips_and_grey_the_layout_in_pane_mode()
    {
        var main = File.ReadAllText(Path.Combine(Repo.App, "Views", "MainWindow.axaml"));
        var choices = Regex.Matches(main, @"<RadioButton Classes=""segment"" GroupName=""(\w+)"" Content=""\{l:Tr ui\.active\.openIn(\w+)\}"" IsChecked=""\{Binding OpenIn(\w+)\}"" ToolTip\.Tip=""\{l:Tr ui\.active\.openIn(\w+)Tip\}""/>");
        Assert.Equal(["OpenIn:New", "OpenIn:Window", "OpenIn:Pane", "PendingOpenIn:New", "PendingOpenIn:Window", "PendingOpenIn:Pane"],
            choices.Select(m => m.Groups[1].Value + ":" + m.Groups[2].Value).ToArray());
        Assert.All(choices, m => Assert.True(m.Groups[2].Value == m.Groups[3].Value && m.Groups[3].Value == m.Groups[4].Value));
        Assert.Equal(2, Regex.Matches(main, @"Padding=""2"" IsEnabled=""\{Binding CanChooseLayout\}"">\s*<StackPanel Orientation=""Horizontal"" Spacing=""2"">\s*<RadioButton Classes=""segment"" GroupName=""\w*Layout""").Count);
    }
}
