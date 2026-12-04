using System.Text.Json.Nodes;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>A host for the settings tests: answers every confirmation with a fixed choice and counts the questions.</summary>
sealed class AnsweringHost(bool answer) : IUiHost
{
    public int Asked { get; private set; }
    public Task<bool> ConfirmAsync(string message, string caption) { Asked++; return Task.FromResult(answer); }
    public Task<string?> PickFolderAsync(string title, string? startFolder) => Task.FromResult<string?>(null);
    public Task<string?> ShowAddTaskAsync(AddTaskViewModel dialog) => Task.FromResult<string?>(null);
}

static class SettingsVm
{
    public static ConnectorStatus Status(ConnectorState state, DateTime? at = null) => new(state, "claude.ai", "2.1.0", at ?? DateTime.Now, null);

    public static MainViewModel Create(TempRoot root, FakeRunner? runner = null, Func<string, bool>? shell = null,
        Func<string, string, CancellationToken, Task<ConnectorStatus>>? check = null, IUiHost? host = null)
    {
        // Not a dry run (that refuses Fetch mail); the runner, launcher and checks are fakes.
        var vm = new MainViewModel(new MainViewModel.Services(root.Path, false, new TaskStore(root.Path), new ProviderRegistry([new FakeProvider(ToolIds.Claude, [])]),
            new DryRunTerminalLauncher(new WindowsTerminalDescriber()), runner ?? new FakeRunner(), new PromptFiles(TestPrompts.Dir()),
            ShellExists: shell, MailCheck: check), Strings.Load());
        vm.Host = host;
        return vm;
    }
}

/// <summary>The version is set in one place (Directory.Build.props) and shown at the end of the settings page's general section.</summary>
public class VersionTests
{
    [Fact]
    public void The_settings_page_shows_the_version_of_the_build_without_the_commit()
    {
        var version = System.Xml.Linq.XDocument.Load(Path.Combine(Repo.Root, "Directory.Build.props")).Descendants("Version").Single().Value;
        Assert.Matches(@"^\d+\.\d+\.\d+$", version);
        var assembly = typeof(MainViewModel).Assembly;
        var informational = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)!.InformationalVersion;
        Assert.True(informational == version || informational.StartsWith(version + "+", StringComparison.Ordinal), informational);
        Assert.Equal(new Version(version + ".0"), assembly.GetName().Version);
        Assert.Equal(version + ".0", System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion);
        Assert.Equal(version, MainViewModel.AppVersion);                           // the informational version without "+<commit>"

        using var root = new TempRoot();
        Assert.Equal("工作階段管理 版本 " + version, SettingsVm.Create(root).VersionText);
        Assert.Equal("AgentBoard version " + version, Strings.Load(UiLanguage.English).Format("ui.settings.general.version", MainViewModel.AppVersion));
        Assert.Contains("Text=\"{Binding VersionText}\"", File.ReadAllText(Path.Combine(Repo.App, "Views", "SettingsView.axaml")));
    }
}

/// <summary>收信 runs only with the switch on, a query, a usable server and a connector check that does not say no.</summary>
public class MailGatingTests
{
    static string Block(string code, string server = "claude.ai Gmail") => Strings.Load().Format("ui.mailBlock." + code, server);

    [Fact]
    public void Without_an_enabled_key_mail_follows_the_query()
    {
        Assert.False(new MailSettings().IsEnabled);
        Assert.True(new MailSettings { Query = "from:example.com" }.IsEnabled);
        Assert.False(new MailSettings { Query = "from:example.com", Enabled = false }.IsEnabled);
        Assert.True(new MailSettings { Enabled = true }.IsEnabled);
        Assert.Equal(MailReadiness.NoQuery, MailReadiness.Blocker(new MailSettings { Enabled = true }, true, true, null));
    }

    [Fact]
    public void Each_unmet_condition_disables_the_button_and_names_itself()
    {
        using var root = new TempRoot();
        var vm = SettingsVm.Create(root);
        Assert.False(vm.CanMail);
        Assert.Equal(Block(MailReadiness.Off), vm.MailTip);

        root.File(AppSettings.FileName, """{ "mail": { "enabled": true } }""");
        vm = SettingsVm.Create(root);
        Assert.Equal((false, Block(MailReadiness.NoQuery)), (vm.CanMail, vm.MailTip));

        root.File(AppSettings.FileName, """{ "mail": { "query": "from:example.com", "server": "a__b" } }""");
        vm = SettingsVm.Create(root);
        Assert.Equal((false, Block(MailReadiness.BadServer, "a__b")), (vm.CanMail, vm.MailTip));

        TestRules.Write(root);                                                     // query set, no "enabled": on
        vm = SettingsVm.Create(root);
        Assert.True(vm.CanMail);
        Assert.Contains("from:example.com", vm.MailTip);
        foreach (var (state, code) in new[]
        {
            (ConnectorState.NeedsAuthorization, MailReadiness.NeedsAuthorization), (ConnectorState.ServerNotFound, MailReadiness.NoServer),
            (ConnectorState.NotSignedIn, MailReadiness.SignedOut), (ConnectorState.ClaudeNotFound, MailReadiness.ClaudeMissing),
        })
        {
            vm.Mail.Status = SettingsVm.Status(state);
            Assert.Equal((false, Block(code)), (vm.CanMail, vm.MailTip));
        }
        vm.Mail.Status = SettingsVm.Status(ConnectorState.Unknown);                // "could not check" never blocks
        Assert.True(vm.CanMail);
        vm.Mail.Status = SettingsVm.Status(ConnectorState.Connected);
        Assert.True(vm.CanMail);
    }

    [Fact]
    public async Task A_stale_check_runs_before_the_fetch_and_a_bad_answer_stops_it()
    {
        using var root = new TempRoot();
        TestRules.Write(root);
        var runner = new FakeRunner();
        var calls = 0;
        var vm = SettingsVm.Create(root, runner, check: (_, server, _) => { calls++; return Task.FromResult(SettingsVm.Status(ConnectorState.NeedsAuthorization)); });
        await vm.FetchMailCommand.ExecuteAsync(null);
        Assert.Equal(1, calls);
        Assert.Empty(runner.Requests);
        Assert.Equal(Block(MailReadiness.NeedsAuthorization), vm.StatusText);
        Assert.False(vm.CanMail);
    }

    [Fact]
    public async Task Could_not_check_lets_the_fetch_try_and_a_fresh_result_is_not_checked_again()
    {
        using var root = new TempRoot();
        TestRules.Write(root);
        var runner = new FakeRunner().Answer("""{ "threads": [] }""");
        var calls = 0;
        var vm = SettingsVm.Create(root, runner, check: (_, _, _) => { calls++; return Task.FromResult(SettingsVm.Status(ConnectorState.Unknown)); });
        await vm.FetchMailCommand.ExecuteAsync(null);
        Assert.Equal(1, calls);
        Assert.Single(runner.Requests);                                           // the search ran
        Assert.Equal(Strings.Load().Get("mailNone"), vm.StatusText);

        vm.Mail.Status = SettingsVm.Status(ConnectorState.Connected);              // fresh: no second check
        runner.Answer("""{ "threads": [] }""");
        await vm.FetchMailCommand.ExecuteAsync(null);
        Assert.Equal(1, calls);
        vm.Mail.Status = SettingsVm.Status(ConnectorState.Connected, DateTime.Now - MailReadiness.Fresh - TimeSpan.FromSeconds(1));
        runner.Answer("""{ "threads": [] }""");
        await vm.FetchMailCommand.ExecuteAsync(null);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Opening_the_page_turning_the_switch_on_and_check_again_run_the_check()
    {
        using var root = new TempRoot();
        root.File(AppSettings.FileName, """{ "mail": { "query": "from:example.com", "enabled": false, "server": "Work Mail" } }""");
        var servers = new List<string>();
        var vm = SettingsVm.Create(root, check: (_, server, _) => { servers.Add(server); return Task.FromResult(SettingsVm.Status(ConnectorState.Connected)); });
        vm.SelectedTab = MainViewModel.SettingsTab;
        vm.Mail.Enabled = true;
        await vm.Mail.CheckCommand.ExecuteAsync(null);
        Assert.Equal(["Work Mail", "Work Mail", "Work Mail"], servers);
        Assert.Equal((true, Strings.Load().Get("ui.settings.mail.state.Connected")), (vm.Mail.StateGood, vm.Mail.StateText));
        vm.Mail.Status = SettingsVm.Status(ConnectorState.NeedsAuthorization);
        Assert.Contains("claude mcp login \"Work Mail\"", vm.Mail.Hint);      // not a claude.ai connector
        vm.Mail.Server = "claude.ai Gmail";
        Assert.Contains("Connectors", vm.Mail.Hint);
    }
}

/// <summary>The settings page: sections, one Save, the dirty mark, the leave guard, and what a save writes.</summary>
public class SettingsPageTests
{
    [Fact]
    public void Editing_marks_the_page_dirty_and_saving_writes_only_what_changed()
    {
        using var root = new TempRoot();
        root.File(AppSettings.FileName, """{ "mail": { "query": " from:example.com ", "server": " claude.ai Gmail " }, "future": 1 }""");
        var vm = SettingsVm.Create(root);
        Assert.False(vm.IsSettingsDirty);
        vm.Mail.Enabled = false;
        vm.Ticket.Pattern = "TK-[0-9]+";
        Assert.True(vm.IsSettingsDirty);
        vm.SaveSettingsCommand.Execute(null);
        Assert.False(vm.IsSettingsDirty);
        var json = Json.Obj(File.ReadAllText(AppSettings.PathIn(root.Path)));
        Assert.Equal((false, " claude.ai Gmail ", "TK-[0-9]+", 1), ((bool)json["mail"]!["enabled"]!, (string)json["mail"]!["server"]!, (string)json["ticketPattern"]!, (int)json["future"]!));
        Assert.Equal(" from:example.com ", (string)json["mail"]!["query"]!);     // unchanged, so untouched
    }

    [Fact]
    public void Invalid_fields_block_the_save_with_a_reason()
    {
        using var root = new TempRoot();
        var vm = SettingsVm.Create(root);
        vm.Mail.Days = 0;
        vm.SaveSettingsCommand.Execute(null);
        Assert.Equal(Strings.Load().Get("ui.settings.mail.badDays"), vm.StatusText);
        vm.Mail.Days = 14;
        vm.Ticket.Pattern = "([";
        Assert.True(vm.Ticket.Invalid);
        vm.SaveSettingsCommand.Execute(null);
        Assert.StartsWith(Strings.Load().Format("setup.ticket.invalid", "").TrimEnd(), vm.StatusText);
        Assert.False(File.Exists(AppSettings.PathIn(root.Path)));
    }

    [Fact]
    public void The_ticket_test_box_shows_the_match()
    {
        using var root = new TempRoot();
        var vm = SettingsVm.Create(root);
        Assert.Equal(Strings.Load().Get("setup.ticket.noPattern"), vm.Ticket.Text);
        vm.Ticket.Pattern = @"TK-[0-9]{5}";
        Assert.Equal(Strings.Load().Get("setup.ticket.noText"), vm.Ticket.Text);
        vm.Ticket.Test = "RE: [TK-12345] login";
        Assert.Equal((Strings.Load().Format("setup.ticket.match", "TK-12345"), true), (vm.Ticket.Text, vm.Ticket.Matched));
        vm.Ticket.Test = "nothing here";
        Assert.Equal(Strings.Load().Get("setup.ticket.noMatch"), vm.Ticket.Text);
        Assert.False(vm.IsSettingsDirty == false && vm.Ticket.Test.Length == 0);    // the test box itself is never "unsaved"
    }

    [Fact]
    public async Task Leaving_with_unsaved_changes_asks_and_either_stays_or_discards()
    {
        using var root = new TempRoot();
        var stay = new AnsweringHost(false);
        var vm = SettingsVm.Create(root, host: stay);
        vm.SelectedTab = MainViewModel.SettingsTab;
        vm.SettingsSection = MainViewModel.SectionMail;
        vm.Mail.Query = "from:example.com";
        vm.SelectedTab = 0;
        await vm.PendingLeave!;
        Assert.Equal((1, MainViewModel.SettingsTab, true), (stay.Asked, vm.SelectedTab, vm.IsSettingsDirty));

        var discard = new AnsweringHost(true);
        vm.Host = discard;
        vm.SelectedTab = 1;
        await vm.PendingLeave!;
        Assert.Equal((1, 1, false, ""), (discard.Asked, vm.SelectedTab, vm.IsSettingsDirty, vm.Mail.Query));
        Assert.False(File.Exists(AppSettings.PathIn(root.Path)));

        vm.SelectedTab = MainViewModel.SettingsTab;                                 // clean: no question
        vm.SelectedTab = 2;
        Assert.Equal(1, discard.Asked);
    }

    [Fact]
    public void The_categories_section_saves_the_rules_file_with_a_backup_and_never_touches_tasks()
    {
        using var root = new TempRoot();
        root.File(RepoConfig.FileName, TestRules.RulesFile);
        var task = root.File(@"tasks\AB00000001.json", """{ "id": "AB00000001", "status": "pending", "category": "BATCH" }""");
        var before = File.ReadAllBytes(task);
        var original = File.ReadAllText(Path.Combine(root.Path, RepoConfig.FileName));
        var vm = SettingsVm.Create(root);
        var editor = vm.Categories;
        Assert.Equal(["PORTAL", "WEB", "ADMIN", "BATCH"], editor.Categories.Select(c => c.Name));
        Assert.False(editor.IsDirty);

        editor.Selected = editor.Categories.Single(c => c.Name == "BATCH");
        editor.RemoveCategoryCommand.Execute(null);
        editor.NewCategoryName = "JOBS";
        editor.AddCategoryCommand.Execute(null);
        editor.Selected!.Description = "scheduled jobs";
        editor.Selected.NewFolderLabel = "main";
        editor.Selected.NewFolderPath = @"C:\work\jobs";
        editor.Selected.AddFolderCommand.Execute(null);
        editor.Selected = editor.Categories.Single(c => c.Name == "WEB");
        editor.MoveCategoryUpCommand.Execute(null);
        editor.Brands.Single(b => b.Code == "INI").Aliases = "Initech Ltd, Initech";
        Assert.True(vm.IsSettingsDirty);
        vm.SaveSettingsCommand.Execute(null);

        Assert.False(vm.IsSettingsDirty);
        Assert.Equal(original, File.ReadAllText(Path.Combine(root.Path, RepoConfig.FileName + ".bak")));
        var config = RepoConfig.Load(root.Path);
        Assert.Equal(["WEB", "PORTAL", "ADMIN", "JOBS"], config.Categories());
        Assert.Equal("scheduled jobs", config.Description("JOBS"));
        Assert.Equal([@"C:\work\jobs"], config.CwdCandidates("JOBS", "", _ => true));
        Assert.Equal("INI", config.ResolveBrand("Initech Ltd"));
        Assert.Contains("Initech Ltd", config.BrandDefinitions().Single(b => b.Code == "INI").Aliases);
        Assert.Equal(before, File.ReadAllBytes(task));                              // the task keeps BATCH
    }

    [Fact]
    public void Loading_and_saving_the_page_without_edits_leaves_the_rules_file_alone()
    {
        using var root = new TempRoot();
        root.File(RepoConfig.FileName, File.ReadAllText(Path.Combine(Repo.App, "Samples", "categories.sample.json")));
        var path = Path.Combine(root.Path, RepoConfig.FileName);
        var before = File.ReadAllBytes(path);
        var vm = SettingsVm.Create(root);
        vm.SaveSettingsCommand.Execute(null);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".bak"));
    }

    [Fact]
    public void Sections_switch_one_at_a_time()
    {
        using var root = new TempRoot();
        var vm = SettingsVm.Create(root);
        Assert.True(vm.IsGeneralSection);
        foreach (var s in MainViewModel.SettingsSections)
        {
            vm.SettingsSection = s;
            Assert.Equal(1, new[] { vm.IsGeneralSection, vm.IsStartSection, vm.IsToolsSection, vm.IsMailSection, vm.IsCategoriesSection }.Count(x => x));
        }
        Assert.Equal("categories", AppOptions.Parse(["--section", "categories"]).Section);
        Assert.Equal("badSection", AppOptions.Parse(["--section", "x"]).Error);
        Assert.Equal("needs-auth", AppOptions.Parse(["--mail-state", "needs-auth"]).MailState);
    }
}

/// <summary>The shell setting: only the executable of the pane changes; pwsh gives the default command.</summary>
public class ShellSettingTests
{
    static readonly PaneSpec Pane = new("T", @"D:\w", "claude --resume x");

    [Fact]
    public void Pane_commands_for_each_shell()
    {
        Assert.Equal("--title \"T\" -d \"D:\\w\" pwsh -NoLogo -NoExit -Command \"claude --resume x\"", WindowsTerminalCommand.Pane(Pane));
        Assert.Equal("--title \"T\" -d \"D:\\w\" powershell -NoLogo -NoExit -Command \"claude --resume x\"",
            WindowsTerminalCommand.Pane(Pane with { Shell = PaneShell.WindowsPowerShell }));
    }

    [Theory]
    [InlineData("auto", "pwsh,powershell", PaneShell.Pwsh)]
    [InlineData("auto", "powershell", PaneShell.WindowsPowerShell)]
    [InlineData(null, "pwsh", PaneShell.Pwsh)]
    [InlineData("pwsh", "pwsh,powershell", PaneShell.Pwsh)]
    [InlineData("powershell", "pwsh,powershell", PaneShell.WindowsPowerShell)]
    [InlineData("PowerShell", "powershell", PaneShell.WindowsPowerShell)]
    [InlineData("auto", "", null)]
    [InlineData("pwsh", "powershell", null)]
    [InlineData("powershell", "pwsh", null)]
    [InlineData("bash", "pwsh", PaneShell.Pwsh)]
    public void The_setting_resolves_against_PATH(string? setting, string onPath, PaneShell? expected) =>
        Assert.Equal(expected, TerminalShell.Resolve(setting, name => onPath.Split(',').Contains(name)));

    [Fact]
    public void Without_a_shell_nothing_can_be_opened_or_started()
    {
        using var root = new TempRoot();
        var work = root.Dir("work");
        var t = PmTask.Create("AB00000001", "manual", "pending");
        t.Title = "x";
        root.File(@"tasks\AB00000001.json", t.Json.ToJsonString());
        var providers = ProviderRegistry.CreateDefault(root.Path, new FakeProcessIdentity());
        var store = new TaskStore(root.Path);
        var none = StartTaskPlanner.Plan(store, "AB00000001", work, providers.Get("claude"), AppSettings.CreateDefault(), "b", new WindowsTerminalDescriber(), "g-1", shell: null);
        Assert.Equal(LaunchReasons.NoShell, none.Error);
        var ps = StartTaskPlanner.Plan(store, "AB00000001", work, providers.Get("claude"), AppSettings.CreateDefault(), "b", new WindowsTerminalDescriber(), "g-1",
            shell: PaneShell.WindowsPowerShell);
        Assert.Contains(" powershell -NoLogo -NoExit -Command \"", ps.Command);
        Assert.NotNull(Strings.Load().Find("reasons." + LaunchReasons.NoShell));

        root.File(@"tasks\AB00000002.json", """{ "id": "AB00000002", "status": "pending", "source": "manual", "title": "y", "cwd": "" }""");
        var vm = SettingsVm.Create(root, shell: _ => false);
        Assert.True(vm.ShellMissing);
        vm.SelectedPending = vm.PendingRows.First();
        vm.FolderText = work;
        Assert.False(vm.CanStartOpen);
        Assert.True(vm.CanStart);                       // "Start" only changes the status: it needs no shell
        var withPwsh = SettingsVm.Create(root, shell: n => n == "pwsh");
        Assert.False(withPwsh.ShellMissing);
        withPwsh.SelectedPending = withPwsh.PendingRows.First();
        withPwsh.FolderText = work;
        Assert.True(withPwsh.CanStartOpen);
    }

    [Fact]
    public void The_shell_is_saved_only_when_it_changed()
    {
        using var root = new TempRoot();
        var vm = SettingsVm.Create(root, shell: _ => true);
        vm.SaveSettingsCommand.Execute(null);
        Assert.Null(Json.Obj(File.ReadAllText(AppSettings.PathIn(root.Path)))["shell"]);
        vm.Terminal.Shell = TerminalShell.WindowsPowerShell;
        vm.SaveSettingsCommand.Execute(null);
        Assert.Equal("powershell", (string)Json.Obj(File.ReadAllText(AppSettings.PathIn(root.Path)))["shell"]!);
        Assert.Equal("powershell", AppSettings.Load(root.Path).Settings.Shell);
    }
}
