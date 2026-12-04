using System.Security.Cryptography;
using System.Text.Json.Nodes;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>
/// The first-run setup wizard: SetupWriter (plan and apply) and SetupViewModel with fakes for every injected function.
/// Nothing here runs claude, wt or a shell, and every write goes to a scratch folder (profile and data root alike).
/// </summary>
public class SetupTests
{
    /// <summary>The injected functions, with what they were asked.</summary>
    sealed class Fakes
    {
        public List<SetupTool> Tools { get; set; } =
        [
            new(ToolIds.Claude, "Claude Code", true, @"C:\bin\claude.exe"),
            new(ToolIds.Codex, "Codex", true, null),
            new(ToolIds.Antigravity, "Antigravity (agy)", false, null),
        ];
        public ClaudeCheck Claude { get; set; } = new(ClaudeSignIn.SignedIn, "2.1.0", "claude.ai", null);
        public ConnectorState Connector { get; set; } = ConnectorState.Connected;
        public HashSet<string> OnPath { get; } = new(StringComparer.OrdinalIgnoreCase) { "wt", "pwsh", "powershell" };
        public List<string> OnPathAsked { get; } = [];
        public List<string> Servers { get; } = [];
        public Queue<string?> Picks { get; } = new();
        public int ClaudeChecks { get; private set; }
        public int ConnectorChecks { get; private set; }
        public DateTime Now { get; } = new(2026, 11, 23, 9, 0, 0);

        public SetupViewModel.Services Services(string profile, string documents) => new(
            profile,
            documents,
            () => Tools,
            _ => { ClaudeChecks++; return Task.FromResult(Claude); },
            (server, now, _) =>
            {
                ConnectorChecks++;
                Servers.Add(server);
                return Task.FromResult(new ConnectorStatus(Connector, "claude.ai", "2.1.0", now, Connector == ConnectorState.Unknown ? "mcp: timeout" : null));
            },
            name => { OnPathAsked.Add(name); return OnPath.Contains(name); },
            () => Now,
            (_, _) => Task.FromResult(Picks.Count > 0 ? Picks.Dequeue() : null));
    }

    /// <summary>A scratch profile folder (not created) and Documents folder; the default data folder is Documents\AgentBoard.</summary>
    sealed class Setup : IDisposable
    {
        public Setup() => Documents = Temp.Dir("docs");

        public TempRoot Temp { get; } = new();
        public Fakes Fakes { get; } = new();
        public Strings S { get; } = Strings.Load();
        public string Profile => Path.Combine(Temp.Path, "profile");
        public string Documents { get; }
        public string DefaultRoot => Path.Combine(Documents, AppIdentity.ProfileFolderName);

        public SetupViewModel Vm(SetupChoices? prefill = null) => new(Fakes.Services(Profile, Documents), S, prefill);

        public void Dispose() => Temp.Dispose();
    }

    static void NextTo(SetupViewModel vm, string stepId)
    {
        var guard = 0;
        while (vm.CurrentStep.Id != stepId)
        {
            Assert.True(vm.CanNext, $"Next is blocked on {vm.CurrentStep.Id}");
            vm.NextCommand.Execute(null);
            Assert.True(++guard < 20);
        }
    }

    /// <summary>Every file and folder below <paramref name="dir"/>, with each file's size, time and hash.</summary>
    static List<string> Listing(string dir) => !Directory.Exists(dir) ? []
        : Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)
            .Select(p => File.Exists(p)
                ? $"{Path.GetRelativePath(dir, p)}|{new FileInfo(p).Length}|{File.GetLastWriteTimeUtc(p).Ticks}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}"
                : Path.GetRelativePath(dir, p) + "\\")
            .ToList();

    static List<string> Names(string dir) => Directory.EnumerateFileSystemEntries(dir).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal).ToList();

    static JsonObject ReadJson(string path) => (JsonObject)PmJson.ReadFile(path)!;

    static List<string> Keys(JsonObject o) => o.Select(p => p.Key).ToList();

    [Fact]
    public async Task The_full_path_to_finish_writes_exactly_the_expected_files()
    {
        using var t = new Setup();
        var work = t.Temp.Dir("work", "web");
        var vm = t.Vm();

        Assert.Equal((SetupViewModel.StepLanguage, false, false, false), (vm.CurrentStep.Id, vm.CanBack, vm.IsOptional, vm.IsLast));
        Assert.Equal(9, vm.Steps.Count);
        Assert.True(vm.LanguageSystem);
        vm.LanguageEnglish = true;
        vm.NextCommand.Execute(null);

        Assert.True(vm.IsDataStep);
        Assert.Equal(t.DefaultRoot, vm.DataRoot);
        Assert.Equal(t.S.Get("setup.data.statusNew"), vm.DataStatus);
        vm.NextCommand.Execute(null);

        Assert.True(vm.IsClaudeStep);
        Assert.Equal(1, t.Fakes.ClaudeChecks);                         // checked on entering the step
        Assert.True(vm.ClaudeStatus.Ok);
        vm.NextCommand.Execute(null);

        Assert.True(vm.IsToolsStep);
        Assert.Equal([true, false, false], vm.ToolRows.Select(r => r.Enabled));   // Claude Code on by default when detected
        vm.ToolRows[1].Enabled = true;
        vm.ToolRows[2].Enabled = true;                                  // not detected: stays off
        Assert.False(vm.ToolRows[2].Enabled);
        Assert.Equal([ToolIds.Claude, ToolIds.Codex], vm.DefaultToolChoices.Select(c => c.Id));
        vm.DefaultTool = vm.DefaultToolChoices[1];
        vm.NextCommand.Execute(null);

        Assert.True(vm.IsTerminalStep);
        vm.Terminal.ShellPwsh = true;
        vm.NextCommand.Execute(null);

        Assert.True(vm.IsMailStep && vm.IsOptional);
        Assert.Equal(1, t.Fakes.ConnectorChecks);
        Assert.Equal([MailSettings.DefaultServer], t.Fakes.Servers);
        vm.Mail.Enabled = true;
        Assert.False(vm.CanNext);                                       // mail on needs a query
        vm.Mail.Query = "from:example.com";
        vm.Mail.Days = 7;
        vm.NextCommand.Execute(null);

        Assert.True(vm.IsTicketStep);
        vm.Ticket.Pattern = TestRules.TicketPattern;
        vm.Ticket.Example = TestRules.TicketExample;
        vm.NextCommand.Execute(null);

        Assert.True(vm.IsCategoriesStep);
        vm.CategoryName = "WEB";
        vm.CategoryDescription = "the public website";
        vm.FolderLabel = "main";
        vm.FolderPath = work;
        vm.NextCommand.Execute(null);

        Assert.True(vm.IsSummaryStep && vm.IsLast && vm.CanFinish && !vm.CanNext);
        var root = t.DefaultRoot;
        // A new install's rules file is categories.json.
        var expected = new[]
        {
            root, Path.Combine(root, "settings.json"), Path.Combine(root, "categories.json"), Path.Combine(root, "tasks"),
            Path.Combine(root, "records"), Path.Combine(t.Profile, "app-config.json"),
        };
        Assert.Equal(expected, vm.SummaryItems.Select(i => i.Path));
        Assert.All(vm.SummaryItems, i => Assert.True(i.IsWritten));
        Assert.False(Directory.Exists(root));                          // the summary writes nothing
        Assert.False(Directory.Exists(t.Profile));

        vm.FinishCommand.Execute(null);
        var outcome = await vm.Result;
        Assert.NotNull(outcome);
        Assert.Equal((root, UiLanguage.English), (outcome!.DataRoot, outcome.Language));
        Assert.Equal(expected, outcome.Files.Written);
        Assert.Empty(outcome.Files.Kept);

        // Exactly these files and folders, nothing else.
        Assert.Equal(["app-config.json"], Names(t.Profile));
        Assert.Equal(["categories.json", "records", "settings.json", "tasks"], Names(root));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "tasks")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(root, "records")));

        var config = AppConfig.Load(t.Profile).Config;
        Assert.Equal((root, UiLanguage.English), (config.DataRoot, config.Language));

        // A file created fresh starts with its "_about" note.
        var settings = ReadJson(Path.Combine(root, "settings.json"));
        Assert.Equal(["_about", "defaultTool", "autoStartBrief", "tools", "mail", "ticketPattern", "ticketExample", "shell"], Keys(settings));
        Assert.Equal(ToolIds.Codex, PmJson.Str(settings["defaultTool"]));
        Assert.Equal(["claude", "codex", "antigravity", "opencode"], Keys((JsonObject)settings["tools"]!));
        Assert.Equal([true, true, false, false], ToolIds.All.Select(id => settings["tools"]![id]!["enabled"]!.GetValue<bool>()));
        Assert.Equal(["query", "days", "enabled"], Keys((JsonObject)settings["mail"]!));
        Assert.Equal(("from:example.com", 7, true), (PmJson.Str(settings["mail"]!["query"]), settings["mail"]!["days"]!.GetValue<int>(),
            settings["mail"]!["enabled"]!.GetValue<bool>()));
        Assert.Equal((TestRules.TicketPattern, TestRules.TicketExample, "pwsh"),
            (PmJson.Str(settings["ticketPattern"]), PmJson.Str(settings["ticketExample"]), PmJson.Str(settings["shell"])));

        var rules = RepoConfig.Load(root);
        Assert.Equal(["WEB"], rules.Categories());
        Assert.Equal("the public website", rules.Description("WEB"));
        Assert.Equal([work], rules.CwdCandidates("WEB", ""));
        Assert.False(File.Exists(Path.Combine(root, "categories.json.bak")));
    }

    [Fact]
    public async Task Skipping_every_optional_step_leaves_its_keys_and_the_rules_file_out()
    {
        using var t = new Setup();
        var vm = t.Vm();
        NextTo(vm, SetupViewModel.StepMail);
        vm.Mail.Enabled = true;
        vm.Mail.Query = "from:example.com";
        vm.Mail.Days = 30;
        vm.SkipCommand.Execute(null);
        Assert.True(vm.IsTicketStep);
        vm.Ticket.Pattern = TestRules.TicketPattern;
        vm.Ticket.Example = TestRules.TicketExample;
        vm.SkipCommand.Execute(null);
        vm.CategoryName = "WEB";
        vm.SkipCommand.Execute(null);
        Assert.True(vm.IsSummaryStep);

        // Skip cleared the steps' values and marks them skipped.
        Assert.Equal((false, "", (decimal?)14m, "", "", ""), (vm.Mail.Enabled, vm.Mail.Query, vm.Mail.Days, vm.Ticket.Pattern, vm.Ticket.Example, vm.CategoryName));
        Assert.All(vm.Steps.Where(s => s.IsOptional), s => Assert.True(s.IsSkipped));
        var choices = vm.BuildChoices();
        Assert.Null(choices.Mail);
        Assert.Null(choices.Ticket);
        Assert.Null(choices.Category);
        Assert.DoesNotContain(vm.SummaryItems, i => i.Path.EndsWith("repo-config.json", StringComparison.Ordinal) || i.Path.EndsWith("categories.json", StringComparison.Ordinal));

        vm.FinishCommand.Execute(null);
        var outcome = await vm.Result;
        var root = outcome!.DataRoot;
        Assert.Equal(["_about", "defaultTool", "autoStartBrief", "tools"], Keys(ReadJson(Path.Combine(root, "settings.json"))));   // the note of a new file
        Assert.False(File.Exists(Path.Combine(root, "repo-config.json")) || File.Exists(Path.Combine(root, "categories.json")));
        Assert.Equal(["records", "settings.json", "tasks"], Names(root));
    }

    [Fact]
    public async Task Mail_left_off_without_skipping_is_written_as_an_explicit_false()
    {
        using var t = new Setup();
        var vm = t.Vm();
        NextTo(vm, SetupViewModel.StepSummary);
        Assert.Equal(new SetupMail(false, "", 14), vm.BuildChoices().Mail);
        vm.FinishCommand.Execute(null);
        var settings = ReadJson(Path.Combine((await vm.Result)!.DataRoot, "settings.json"));
        Assert.Equal("{\"enabled\":false}", settings["mail"]!.ToJsonString());
        Assert.Null(settings["ticketPattern"]);
        Assert.False(MailSettings.From(settings["mail"]).IsEnabled);
    }

    [Fact]
    public void Back_and_Next_keep_every_value()
    {
        using var t = new Setup();
        var other = t.Temp.Dir("elsewhere");
        var vm = t.Vm();
        vm.LanguageChinese = true;
        vm.NextCommand.Execute(null);
        vm.DataRoot = other;
        NextTo(vm, SetupViewModel.StepTools);
        vm.ToolRows[1].Enabled = true;
        vm.DefaultTool = vm.DefaultToolChoices[1];
        vm.NextCommand.Execute(null);
        vm.Terminal.ShellPowerShell = true;
        vm.NextCommand.Execute(null);
        vm.Mail.Enabled = true;
        vm.Mail.Query = "label:tasks";
        vm.NextCommand.Execute(null);
        vm.SkipCommand.Execute(null);                                   // ticket skipped
        vm.CategoryName = "ADMIN";
        vm.NextCommand.Execute(null);
        Assert.True(vm.IsSummaryStep);

        while (vm.CanBack) vm.BackCommand.Execute(null);
        Assert.True(vm.IsLanguageStep);
        Assert.All(vm.Steps, s => Assert.False(s.IsDone));
        NextTo(vm, SetupViewModel.StepSummary);

        Assert.True(vm.LanguageChinese);
        Assert.Equal(other, vm.DataRoot);
        Assert.Equal([true, true, false], vm.ToolRows.Select(r => r.Enabled));
        Assert.Equal(ToolIds.Codex, vm.DefaultTool?.Id);
        Assert.True(vm.Terminal.ShellPowerShell);
        Assert.Equal((true, "label:tasks"), (vm.Mail.Enabled, vm.Mail.Query));
        Assert.Equal("ADMIN", vm.CategoryName);
        var choices = vm.BuildChoices();
        Assert.Null(choices.Ticket);                                    // still skipped: Next through it changed nothing
        Assert.Equal((UiLanguage.Chinese, other, ToolIds.Codex, TerminalShell.WindowsPowerShell), (choices.Language, choices.DataRoot, choices.DefaultTool, choices.Shell));
        Assert.Equal(1, t.Fakes.ClaudeChecks);                         // the checks ran once, not on every visit
        Assert.Equal(1, t.Fakes.ConnectorChecks);
    }

    [Fact]
    public async Task Cancel_writes_nothing()
    {
        using var t = new Setup();
        // An existing per-user file and an existing data folder with data: neither may change.
        var root = t.Temp.Dir("data");
        t.Temp.File(@"data\settings.json", TestRules.SettingsJson);
        t.Temp.File(@"profile\app-config.json", "{\"dataRoot\":\"\",\"language\":\"system\",\"extra\":1}");
        var before = Listing(t.Temp.Path);

        var vm = t.Vm();
        vm.LanguageEnglish = true;
        vm.NextCommand.Execute(null);
        vm.DataRoot = root;
        NextTo(vm, SetupViewModel.StepMail);
        vm.Mail.Enabled = true;
        vm.Mail.Query = "from:example.com";
        NextTo(vm, SetupViewModel.StepCategories);
        vm.CategoryName = "WEB";
        NextTo(vm, SetupViewModel.StepSummary);
        Assert.NotEmpty(vm.SummaryItems);

        vm.CancelCommand.Execute(null);
        Assert.Null(await vm.Result);
        Assert.True(vm.IsFinished);
        Assert.False(vm.CanFinish || vm.CanBack);
        vm.FinishCommand.Execute(null);                                 // ignored after Cancel
        Assert.Equal(before, Listing(t.Temp.Path));

        // A fresh first run cancelled at the first step: the profile folder is not even created.
        using var t2 = new Setup();
        var before2 = Listing(t2.Temp.Path);
        var vm2 = t2.Vm();
        vm2.Cancel();
        Assert.Null(await vm2.Result);
        Assert.Equal(before2, Listing(t2.Temp.Path));
        Assert.False(Directory.Exists(t2.Profile));
    }

    [Fact]
    public async Task Adopting_a_folder_with_settings_and_rules_leaves_both_byte_identical()
    {
        using var t = new Setup();
        var root = t.Temp.Dir("data");
        var settingsPath = t.Temp.File(@"data\settings.json", TestRules.SettingsJson);
        var rulesPath = t.Temp.File(@"data\repo-config.json", TestRules.RulesFile);
        var settingsBytes = File.ReadAllBytes(settingsPath);
        var rulesBytes = File.ReadAllBytes(rulesPath);
        var times = (File.GetLastWriteTimeUtc(settingsPath), File.GetLastWriteTimeUtc(rulesPath));

        var vm = t.Vm();
        vm.NextCommand.Execute(null);
        vm.DataRoot = root + "\\";                                      // a trailing separator is fine
        Assert.Equal(t.S.Get("setup.data.statusData"), vm.DataStatus);
        NextTo(vm, SetupViewModel.StepTools);
        Assert.True(vm.ShowSettingsKept);                               // the page says its choices are not written
        vm.NextCommand.Execute(null);
        vm.Terminal.ShellPwsh = true;
        NextTo(vm, SetupViewModel.StepCategories);
        Assert.True(vm.ShowRulesKept);
        vm.CategoryName = "NEW";
        vm.NextCommand.Execute(null);

        var plan = new (string, string)[]
        {
            ("Keep", root), ("Keep", settingsPath), ("Keep", rulesPath), ("Create", Path.Combine(root, "tasks")), ("Create", Path.Combine(root, "records")),
            ("Create", Path.Combine(t.Profile, "app-config.json")),
        };
        Assert.Equal(plan, vm.SummaryItems.Select(i => (i.IsWritten ? "Create" : "Keep", i.Path)));
        Assert.Equal(t.S.Get("setup.summary.settingsKept"), vm.SummaryItems[1].Detail);

        vm.FinishCommand.Execute(null);
        var outcome = await vm.Result;
        Assert.Equal(root, outcome!.DataRoot);
        Assert.Equal([root, settingsPath, rulesPath], outcome.Files.Kept);
        Assert.Equal([Path.Combine(root, "tasks"), Path.Combine(root, "records"), Path.Combine(t.Profile, "app-config.json")], outcome.Files.Written);
        Assert.Equal(settingsBytes, File.ReadAllBytes(settingsPath));
        Assert.Equal(rulesBytes, File.ReadAllBytes(rulesPath));
        Assert.Equal(times, (File.GetLastWriteTimeUtc(settingsPath), File.GetLastWriteTimeUtc(rulesPath)));
        Assert.Equal(["records", "repo-config.json", "settings.json", "tasks"], Names(root));   // no .bak either
        Assert.Equal(root, AppConfig.Load(t.Profile).Config.DataRoot);
    }

    [Fact]
    public void An_existing_app_config_is_updated_and_keeps_its_unknown_fields()
    {
        using var t = new Setup();
        t.Temp.File(@"profile\app-config.json", "{\"dataRoot\":\"C:\\\\old\",\"language\":\"zh-TW\",\"window\":{\"w\":900}}");
        var root = Path.Combine(t.Temp.Path, "new-root");
        var choices = new SetupChoices { DataRoot = root, Language = UiLanguage.English };
        Assert.Equal(SetupAction.Update, SetupWriter.Plan(choices, t.Profile).Single(i => i.Kind == SetupItemKind.UserConfig).Action);
        SetupWriter.Apply(choices, t.Profile);
        var json = ReadJson(Path.Combine(t.Profile, "app-config.json"));
        Assert.Equal((root, "en", 900), (PmJson.Str(json["dataRoot"]), PmJson.Str(json["language"]), json["window"]!["w"]!.GetValue<int>()));
    }

    [Theory]
    [InlineData("", SetupWriter.RootEmpty)]
    [InlineData("   ", SetupWriter.RootEmpty)]
    [InlineData(@"relative\folder", SetupWriter.RootRelative)]
    [InlineData(@"C:folder", SetupWriter.RootRelative)]
    [InlineData(@"\folder", SetupWriter.RootRelative)]
    [InlineData(@"C:\a|b", SetupWriter.RootInvalid)]
    [InlineData(@"C:\a?b\c", SetupWriter.RootInvalid)]
    [InlineData(@"C:\work\tasks", null)]
    [InlineData(@"C:\work\tasks\", null)]
    public void Data_folder_validation(string path, string? expected) => Assert.Equal(expected, SetupWriter.RootProblem(path));

    [Fact]
    public void Data_folder_step_refuses_bad_paths_and_says_what_a_folder_holds()
    {
        using var t = new Setup();
        var file = t.Temp.File("a-file.txt", "x");
        var empty = t.Temp.Dir("empty");
        var withTasks = t.Temp.Dir("old", "tasks");
        Assert.Equal(SetupWriter.RootIsFile, SetupWriter.RootProblem(file));

        var vm = t.Vm();
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepData));
        foreach (var (path, problem) in new[] { ("", "empty"), ("relative", "relative"), (file, "file"), (@"C:\a|b", "invalid") })
        {
            vm.DataRoot = path;
            Assert.Equal(t.S.Get("setup.data.error." + problem), vm.DataError);
            Assert.False(vm.CanNext);
            Assert.False(vm.NextCommand.CanExecute(null));
            vm.NextCommand.Execute(null);
            Assert.True(vm.IsDataStep);                                 // Next did not leave the step
        }
        vm.DataRoot = empty;
        Assert.Equal((false, t.S.Get("setup.data.statusEmpty")), (vm.HasDataError, vm.DataStatus));
        vm.DataRoot = Path.GetDirectoryName(withTasks)!;
        Assert.Equal(t.S.Get("setup.data.statusData"), vm.DataStatus);
        Assert.True(SetupWriter.HoldsData(vm.DataRoot));
        vm.DataRoot = Path.Combine(t.Temp.Path, "new");
        Assert.Equal(t.S.Get("setup.data.statusNew"), vm.DataStatus);
        Assert.True(vm.CanNext);
        Assert.False(vm.HasDataWarning);
        // A path the pane command would have to quote is refused up front (no session could be started from it later).
        foreach (var name in new[] { "with space", "o'brien", "a;b" })
        {
            vm.DataRoot = Path.Combine(t.Temp.Path, name);
            Assert.Equal((SetupWriter.RootNeedsQuoting, t.S.Get("setup.data.error.quoting")), (SetupWriter.ChoiceProblem(vm.DataRoot), vm.DataError));
            Assert.False(vm.CanNext);
            vm.NextCommand.Execute(null);
            Assert.True(vm.IsDataStep);
        }
        Assert.Null(SetupWriter.RootProblem(vm.DataRoot));               // a data folder already in use with one still opens
        // A folder OneDrive would sync is only warned about: it can be chosen.
        vm.DataRoot = Path.Combine(t.Temp.Path, "OneDrive", "AgentBoard");
        Assert.Equal((true, t.S.Get("setup.data.warnCloud"), true, ""), (vm.HasDataWarning, vm.DataWarning, vm.CanNext, vm.DataError));
    }

    [Fact]
    public void The_suggested_data_folder_is_Documents_only_when_sessions_can_start_there_and_OneDrive_does_not_sync_it()
    {
        // Invented profiles; nothing is read from or written to these paths.
        string Suggest(string docs, string local, string drive = @"C:\", params string[] clouds) => SetupWriter.SuggestedRoot(docs, local, drive, clouds);
        Assert.Equal(@"C:\Users\ana\Documents\AgentBoard", Suggest(@"C:\Users\ana\Documents", @"C:\Users\ana\AppData\Local"));
        // Documents synced by OneDrive (named by the environment, or by the folder name): the local application data folder.
        Assert.Equal(@"C:\Users\ana\AppData\Local\AgentBoard", Suggest(@"D:\Sync\Docs", @"C:\Users\ana\AppData\Local", @"C:\", @"D:\Sync"));
        Assert.Equal(@"C:\Users\ana\AppData\Local\AgentBoard", Suggest(@"C:\Users\ana\OneDrive\Documents", @"C:\Users\ana\AppData\Local"));
        Assert.Equal(@"C:\Users\ana\AppData\Local\AgentBoard", Suggest(@"C:\Users\ana\OneDrive - Example Org\Documents", @"C:\Users\ana\AppData\Local"));
        Assert.Equal(@"C:\Users\ana\AppData\Local\AgentBoard", Suggest("", @"C:\Users\ana\AppData\Local"));          // no Documents folder
        // A profile whose path needs quoting (a space, a quote or a semicolon): the root of the system drive.
        Assert.Equal(@"C:\AgentBoard", Suggest(@"C:\Users\Ana Lima\Documents", @"C:\Users\Ana Lima\AppData\Local"));
        Assert.Equal(@"D:\AgentBoard", Suggest(@"C:\Users\o'brien\Documents", @"C:\Users\o'brien\AppData\Local", @"D:\"));
        Assert.Equal(@"C:\AgentBoard", Suggest(@"C:\Users\a;b\OneDrive\Documents", @"C:\Users\a;b\AppData\Local"));

        Assert.False(SetupWriter.IsInCloudFolder(@"C:\Sync2\AgentBoard", [@"C:\Sync"]));                       // a prefix is not a parent
        Assert.True(SetupWriter.IsInCloudFolder(@"c:\sync\AgentBoard", [@"C:\Sync\"]));
        Assert.False(SetupWriter.IsInCloudFolder(@"C:\Users\ana\OneDriveBackup\AgentBoard", []));
        Assert.False(SetupWriter.IsInCloudFolder("relative", ["relative"]));
    }

    [Fact]
    public void A_first_run_starts_from_the_suggested_folder_and_a_prefill_keeps_its_own()
    {
        using var t = new Setup();
        var suggested = Path.Combine(t.Temp.Path, "local", AppIdentity.ProfileFolderName);
        var services = t.Fakes.Services(t.Profile, t.Documents) with { SuggestedDataRoot = suggested };
        Assert.Equal(suggested, new SetupViewModel(services, t.S).DataRoot);
        var own = Path.Combine(t.Temp.Path, "mine");
        Assert.Equal(own, new SetupViewModel(services, t.S, new SetupChoices { DataRoot = own }).DataRoot);
        Assert.Equal(t.DefaultRoot, t.Vm().DataRoot);                    // services without a suggestion: Documents\AgentBoard
    }

    [Fact]
    public async Task Browse_fills_the_picked_folders()
    {
        using var t = new Setup();
        var picked = t.Temp.Dir("picked");
        var repo = t.Temp.Dir("repo");
        t.Fakes.Picks.Enqueue(picked);
        t.Fakes.Picks.Enqueue(null);                                    // cancelled picker: no change
        t.Fakes.Picks.Enqueue(repo);
        var vm = t.Vm();
        await vm.BrowseDataCommand.ExecuteAsync(null);
        Assert.Equal(picked, vm.DataRoot);
        await vm.BrowseDataCommand.ExecuteAsync(null);
        Assert.Equal(picked, vm.DataRoot);
        await vm.BrowseFolderCommand.ExecuteAsync(null);
        Assert.Equal(repo, vm.FolderPath);
    }

    [Fact]
    public void The_ticket_test_box_shows_the_match_no_match_or_the_pattern_error()
    {
        using var t = new Setup();
        var vm = t.Vm();
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepTicket));
        Assert.Equal((TicketTestState.NoPattern, t.S.Get("setup.ticket.noPattern")), (vm.Ticket.State, vm.Ticket.Text));
        Assert.True(vm.CanNext);

        vm.Ticket.Pattern = "([A-Z";
        Assert.Equal(TicketTestState.Invalid, vm.Ticket.State);
        Assert.Equal(t.S.Format("setup.ticket.invalid", TicketMatcher.Create("([A-Z").Error), vm.Ticket.Text);
        Assert.True(vm.Ticket.Invalid);
        Assert.False(vm.CanNext);                                       // an invalid pattern blocks Next, Skip still works
        Assert.True(vm.SkipCommand.CanExecute(null));

        vm.Ticket.Pattern = TestRules.TicketPattern;
        Assert.Equal((TicketTestState.NoText, t.S.Get("setup.ticket.noText")), (vm.Ticket.State, vm.Ticket.Text));
        vm.Ticket.Test = "[AB00000001] Fix the login page";
        Assert.Equal((TicketTestState.Match, t.S.Format("setup.ticket.match", "AB00000001")), (vm.Ticket.State, vm.Ticket.Text));
        Assert.True(vm.Ticket.Matched);
        vm.Ticket.Test = "Fix the login page (AB0000001)";
        Assert.Equal((TicketTestState.NoMatch, t.S.Get("setup.ticket.noMatch")), (vm.Ticket.State, vm.Ticket.Text));
        Assert.True(vm.Ticket.NoMatch && vm.CanNext);
    }

    [Theory]
    [InlineData("none", TerminalShell.Auto, null, "setup.terminal.wtMissing|setup.terminal.noShell")]
    [InlineData("wt,pwsh", TerminalShell.Auto, PaneShell.Pwsh, "")]
    [InlineData("wt,pwsh", TerminalShell.Pwsh, PaneShell.Pwsh, "")]
    [InlineData("wt,pwsh", TerminalShell.WindowsPowerShell, null, "setup.terminal.powershellMissing")]
    [InlineData("wt,powershell", TerminalShell.Auto, PaneShell.WindowsPowerShell, "")]
    [InlineData("wt,powershell", TerminalShell.Pwsh, null, "setup.terminal.pwshMissing")]
    [InlineData("pwsh", TerminalShell.Auto, PaneShell.Pwsh, "setup.terminal.wtMissing")]
    [InlineData("powershell", TerminalShell.Auto, PaneShell.WindowsPowerShell, "setup.terminal.wtMissing")]
    public void The_terminal_step_says_what_is_missing(string onPath, string shell, PaneShell? expected, string problems)
    {
        using var t = new Setup();
        t.Fakes.OnPath.Clear();
        foreach (var name in onPath.Split(',').Where(n => n != "none")) t.Fakes.OnPath.Add(name);
        var vm = t.Vm();
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepTerminal));
        vm.Terminal.Shell = shell;

        Assert.Equal((onPath.Contains("wt"), onPath.Contains("pwsh"), onPath.Contains("powershell")), (vm.Terminal.HasWindowsTerminal, vm.Terminal.HasPwsh, vm.Terminal.HasWindowsPowerShell));
        Assert.Equal(expected, vm.Terminal.ResolvedShell);
        var lines = problems.Length == 0 ? Array.Empty<string>() : problems.Split('|').Select(t.S.Get).ToArray();
        Assert.Equal(string.Join("\n", lines), vm.Terminal.Problem);
        Assert.Equal(lines.Length == 0, vm.Terminal.Ready);
        Assert.Equal(expected is not null, vm.Terminal.HasShellText);
        Assert.True(vm.CanNext);                                        // missing tools never block the wizard
        // Only looked up on PATH; nothing was started.
        Assert.All(t.Fakes.OnPathAsked, n => Assert.Contains(n, new[] { "wt", "pwsh", "powershell" }));
    }

    [Theory]
    [InlineData(ClaudeSignIn.SignedIn, "setup.claude.hintSignedIn", false)]
    [InlineData(ClaudeSignIn.SignedOut, "setup.claude.hintSignedOut", true)]
    [InlineData(ClaudeSignIn.NotFound, "setup.claude.hintNotFound", true)]
    [InlineData(ClaudeSignIn.Unknown, "setup.claude.hintUnknown", true)]
    public async Task The_claude_step_says_what_to_do_and_allows_continuing(ClaudeSignIn state, string hint, bool warning)
    {
        using var t = new Setup();
        t.Fakes.Claude = new ClaudeCheck(state, state == ClaudeSignIn.NotFound ? null : "2.1.0", null, state == ClaudeSignIn.Unknown ? "auth: timeout" : null);
        var vm = t.Vm();
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepClaude));
        Assert.Equal((t.S.Get(hint), warning, !warning), (vm.ClaudeStatus.Hint, vm.ClaudeStatus.Problem, vm.ClaudeStatus.Ok));
        Assert.DoesNotContain("setup.", vm.ClaudeStatus.StateText, StringComparison.Ordinal);
        Assert.True(vm.CanNext);
        await vm.ClaudeStatus.CheckCommand.ExecuteAsync(null);                // Check again
        Assert.Equal(2, t.Fakes.ClaudeChecks);
    }

    [Fact]
    public void The_claude_check_failing_counts_as_unknown()
    {
        using var t = new Setup();
        var services = t.Fakes.Services(t.Profile, t.Documents) with { CheckClaude = _ => throw new IOException("pipe broke") };
        var vm = new SetupViewModel(services, t.S);
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepClaude));
        Assert.Equal((ClaudeSignIn.Unknown, "pipe broke"), (vm.ClaudeStatus.Result!.State, vm.ClaudeStatus.Result.Detail));
        Assert.True(vm.ClaudeStatus.Problem && vm.CanNext);
    }

    [Theory]
    [InlineData(ConnectorState.Connected)]
    [InlineData(ConnectorState.NeedsAuthorization)]
    [InlineData(ConnectorState.ServerNotFound)]
    [InlineData(ConnectorState.NotSignedIn)]
    [InlineData(ConnectorState.ClaudeNotFound)]
    [InlineData(ConnectorState.Unknown)]
    public async Task The_mail_step_shows_the_connector_state_with_a_hint(ConnectorState state)
    {
        using var t = new Setup();
        t.Fakes.Connector = state;
        var vm = t.Vm();
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepMail));
        Assert.Equal(state, vm.Mail.Status?.State);
        Assert.Equal(t.Fakes.Now, vm.Mail.Status!.CheckedAt);            // the injected clock
        // The shared mail control shows "could not check" as neutral, as on the settings page (it never blocks).
        Assert.Equal((state == ConnectorState.Connected, state is not ConnectorState.Connected and not ConnectorState.Unknown), (vm.Mail.StateGood, vm.Mail.StateBad));
        Assert.True(vm.Mail.HasHint);
        Assert.DoesNotContain("setup.", vm.Mail.StateText + vm.Mail.Hint, StringComparison.Ordinal);
        if (state == ConnectorState.Unknown) Assert.Contains("mcp: timeout", vm.Mail.Hint, StringComparison.Ordinal);
        await vm.Mail.CheckCommand.ExecuteAsync(null);
        Assert.Equal(2, t.Fakes.ConnectorChecks);
        Assert.True(vm.CanNext);                                        // mail off: the connector never blocks
    }

    [Fact]
    public void Undetected_claude_is_off_and_no_tool_means_no_default()
    {
        using var t = new Setup();
        t.Fakes.Tools = [new(ToolIds.Claude, "Claude Code", false, null), new(ToolIds.Codex, "Codex", false, null)];
        var vm = t.Vm();
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepTools));
        Assert.All(vm.ToolRows, r => Assert.False(r.Enabled));
        Assert.False(vm.HasEnabledTool);
        Assert.Null(vm.DefaultTool);
        var settings = SetupWriter.BuildSettings(vm.BuildChoices());
        Assert.Equal((false, false, ToolIds.Claude), (settings.For(ToolIds.Claude).Enabled, settings.For(ToolIds.Codex).Enabled, settings.DefaultTool));
    }

    [Fact]
    public void The_category_needs_a_valid_name_and_a_labelled_existing_folder()
    {
        using var t = new Setup();
        var folder = t.Temp.Dir("repo");
        Assert.Empty(SetupWriter.CategoryProblems(new SetupCategory("WEB", "", "main", folder)));
        Assert.Empty(SetupWriter.CategoryProblems(new SetupCategory("WEB", "only a name", "", "")));
        Assert.Equal([SetupWriter.CategoryName], SetupWriter.CategoryProblems(new SetupCategory("OTHER", "", "", "")));
        Assert.Equal([SetupWriter.CategoryName], SetupWriter.CategoryProblems(new SetupCategory("brands", "", "", "")));
        Assert.Equal([SetupWriter.CategoryName], SetupWriter.CategoryProblems(new SetupCategory(" ", "a description", "", "")));
        Assert.Equal([SetupWriter.FolderLabel], SetupWriter.CategoryProblems(new SetupCategory("WEB", "", "", folder)));
        Assert.Equal([SetupWriter.FolderPath], SetupWriter.CategoryProblems(new SetupCategory("WEB", "", "main", "")));
        Assert.Equal([SetupWriter.FolderPath], SetupWriter.CategoryProblems(new SetupCategory("WEB", "", "main", "relative")));
        Assert.Equal([SetupWriter.FolderMissing], SetupWriter.CategoryProblems(new SetupCategory("WEB", "", "main", Path.Combine(folder, "gone"))));

        var vm = t.Vm();
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepCategories));
        Assert.True(vm.CanNext);                                        // all empty: no category
        vm.FolderPath = folder;
        Assert.Equal(t.S.Get("setup.categories.error.category-name"), vm.CategoryError);
        Assert.False(vm.CanNext);
        vm.CategoryName = "WEB";
        Assert.Equal(t.S.Get("setup.categories.error.folder-label"), vm.CategoryError);
        vm.FolderLabel = "main";
        Assert.True(vm.CanNext);
        Assert.Equal(new SetupCategory("WEB", "", "main", folder), vm.BuildChoices().Category);
    }

    [Fact]
    public void A_rerun_starts_from_the_current_language_folder_settings_and_rules()
    {
        using var t = new Setup();
        var root = t.Temp.Dir("data");
        var settings = TestRules.Settings();
        settings.Shell = TerminalShell.WindowsPowerShell;
        settings.Mail.Days = 21;
        settings.For(ToolIds.Codex).Enabled = true;
        settings.DefaultTool = ToolIds.Codex;
        settings.Save(root);
        t.Temp.File(@"data\repo-config.json", TestRules.RulesFile);

        var current = SetupWriter.Current(UiLanguage.English, root);
        Assert.Equal(new SetupMail(true, "from:example.com", 21), current.Mail);
        Assert.Equal(new SetupTicket(TestRules.TicketPattern, TestRules.TicketExample), current.Ticket);
        Assert.Equal(new SetupCategory("PORTAL", "", "default", @"C:\work\portal"), current.Category);

        var vm = t.Vm(current);
        Assert.True(vm.LanguageEnglish);
        Assert.Equal(root, vm.DataRoot);
        Assert.Equal(t.S.Get("setup.data.statusData"), vm.DataStatus);
        Assert.Equal([true, true, false], vm.ToolRows.Select(r => r.Enabled));
        Assert.Equal(ToolIds.Codex, vm.DefaultTool?.Id);
        Assert.True(vm.Terminal.ShellPowerShell);
        Assert.Equal((true, "from:example.com", (decimal?)21m), (vm.Mail.Enabled, vm.Mail.Query, vm.Mail.Days));
        Assert.Equal((TestRules.TicketPattern, TestRules.TicketExample), (vm.Ticket.Pattern, vm.Ticket.Example));
        Assert.Equal(("PORTAL", "default", @"C:\work\portal"), (vm.CategoryName, vm.FolderLabel, vm.FolderPath));
        Assert.All(vm.Steps, s => Assert.False(s.IsSkipped));

        // A folder without files: only the language and folder, the rest stays at the defaults.
        var empty = SetupWriter.Current("klingon", t.Temp.Dir("empty"));
        Assert.Equal(UiLanguage.System, empty.Language);
        Assert.Null(empty.Mail);
        Assert.Null(empty.Ticket);
        Assert.Null(empty.Category);

        // The kept files' values never block Next, even when they would not be valid to write (the folder above does not exist).
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepCategories));
        Assert.True(vm.HasCategoryError && vm.ShowRulesKept && vm.CanNext);
    }

    [Fact]
    public void GoTo_shows_any_step_with_the_earlier_ones_done()
    {
        using var t = new Setup();
        var vm = t.Vm();
        vm.FillSampleForScreenshot();
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepSummary));
        Assert.True(vm.IsSummaryStep && vm.IsLast);
        Assert.Equal(Enumerable.Repeat(true, 8).Append(false), vm.Steps.Select(s => s.IsDone));
        Assert.True(vm.Steps[^1].IsCurrent);
        Assert.Equal(6, vm.SummaryItems.Count);                        // the sample adds a category, so the rules file too
        vm.GoTo(99);
        Assert.True(vm.IsSummaryStep);
        vm.GoTo(-1);
        Assert.True(vm.IsLanguageStep);
        Assert.Equal(-1, SetupViewModel.IndexOf("nope"));
        Assert.False(Directory.Exists(t.Profile));
    }

    [Fact]
    public void Every_text_the_wizard_shows_comes_from_the_string_files()
    {
        foreach (var language in UiLanguage.Supported)
        {
            using var t = new Setup();
            var s = Strings.Load(language);
            var file = t.Temp.File("x.txt", "x");
            var seen = new List<string>();
            void Look(SetupViewModel vm) => seen.AddRange(new[]
            {
                vm.StepTitle, vm.StepPosition, vm.DataError, vm.DataStatus, vm.DataWarning, vm.ClaudeStatus.StateText, vm.ClaudeStatus.Hint, vm.Terminal.ShellText,
                vm.Terminal.Problem, vm.Mail.Error, vm.Mail.StateText, vm.Mail.Hint, vm.Ticket.Text, vm.CategoryError,
            }.Concat(vm.Steps.Select(st => st.Title)).Concat(vm.SummaryItems.SelectMany(i => new[] { i.Action, i.Detail })));

            t.Fakes.OnPath.Clear();
            t.Fakes.Claude = new ClaudeCheck(ClaudeSignIn.NotFound, null, null, null);
            t.Fakes.Connector = ConnectorState.NeedsAuthorization;
            var vm = new SetupViewModel(t.Fakes.Services(t.Profile, t.Documents), s);
            for (var i = 0; i < vm.Steps.Count; i++) { vm.GoTo(i); Look(vm); }
            foreach (var path in new[] { "", "rel", file, @"C:\a|b", Path.Combine(t.Temp.Path, "a b") }) { vm.GoTo(1); vm.DataRoot = path; Look(vm); }
            vm.DataRoot = Path.Combine(t.Temp.Path, "root");
            foreach (var shell in TerminalShell.Choices) { vm.Terminal.Shell = shell; Look(vm); }
            vm.Mail.Enabled = true;
            Look(vm);
            vm.Mail.Query = "q";
            vm.Mail.Days = null;
            Look(vm);
            foreach (var (pattern, test) in new[] { ("(", ""), ("", ""), ("A+", ""), ("A+", "AAA"), ("A+", "bbb") }) { vm.Ticket.Pattern = pattern; vm.Ticket.Test = test; Look(vm); }
            vm.Ticket.Pattern = "";
            foreach (var (name, label, path) in new[] { ("OTHER", "", ""), ("W", "", t.Temp.Path), ("W", "x", ""), ("W", "x", Path.Combine(t.Temp.Path, "gone")) })
            {
                vm.CategoryName = name; vm.FolderLabel = label; vm.FolderPath = path; Look(vm);
            }
            vm.FolderPath = t.Temp.Path;
            vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepSummary));
            Look(vm);
            Assert.True(vm.SummaryItems.Count >= 6);
            Assert.DoesNotContain(seen, text => text.Contains("setup.", StringComparison.Ordinal) || text.Contains("language.", StringComparison.Ordinal));
            Assert.Contains(seen, text => text.Contains(s.Get("setup.terminal.noShell"), StringComparison.Ordinal));   // the texts are this language's
        }
    }

    /// <summary>Canned command results by first argument; records every call.</summary>
    sealed class CannedRunner : ICommandRunner
    {
        readonly Dictionary<string, CommandResult> _results = new(StringComparer.Ordinal);
        public List<string> Calls { get; } = [];

        public CannedRunner On(string firstArgument, CommandResult result) { _results[firstArgument] = result; return this; }

        public Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Calls.Add(executable + " " + string.Join(" ", arguments));
            return Task.FromResult(_results.TryGetValue(arguments[0], out var r) ? r : throw new InvalidOperationException("no canned result for " + arguments[0]));
        }
    }

    static CommandResult Ok(string stdout) => new(true, 0, stdout, "", false);

    [Fact]
    public async Task The_sign_in_check_runs_only_version_and_auth_status()
    {
        var signedIn = new CannedRunner().On("--version", Ok("2.1.330 (Claude Code)\n")).On("auth", Ok("{\"loggedIn\":true,\"authMethod\":\"claude.ai\"}"));
        Assert.Equal(new ClaudeCheck(ClaudeSignIn.SignedIn, "2.1.330", "claude.ai", null), await new ClaudeSignInChecker(signedIn).CheckAsync("claude", CancellationToken.None));
        Assert.Equal(["claude --version", "claude auth status"], signedIn.Calls);

        var signedOut = new CannedRunner().On("--version", Ok("2.1.330")).On("auth", Ok("{\"loggedIn\":false}"));
        Assert.Equal(ClaudeSignIn.SignedOut, (await new ClaudeSignInChecker(signedOut).CheckAsync("claude", CancellationToken.None)).State);

        var missing = new CannedRunner().On("--version", new CommandResult(false, null, "", "", false));
        Assert.Equal(new ClaudeCheck(ClaudeSignIn.NotFound, null, null, null), await new ClaudeSignInChecker(missing).CheckAsync("claude", CancellationToken.None));
        Assert.Single(missing.Calls);

        var garbled = new CannedRunner().On("--version", Ok("2.1.330")).On("auth", Ok("not json"));
        Assert.Equal(new ClaudeCheck(ClaudeSignIn.Unknown, "2.1.330", null, "auth: unreadable"), await new ClaudeSignInChecker(garbled).CheckAsync("claude", CancellationToken.None));

        var slow = new CannedRunner().On("--version", new CommandResult(true, null, "", "", true));
        Assert.Equal("version: timeout", (await new ClaudeSignInChecker(slow).CheckAsync("claude", CancellationToken.None)).Detail);
    }

    [Fact]
    public void Plan_refuses_an_unusable_folder_and_apply_refuses_a_bad_category()
    {
        using var t = new Setup();
        Assert.Throws<ArgumentException>(() => SetupWriter.Plan(new SetupChoices { DataRoot = "relative" }, t.Profile));
        var root = Path.Combine(t.Temp.Path, "root");
        var bad = new SetupChoices { DataRoot = root, Category = new SetupCategory("OTHER", "", "", "") };
        Assert.Throws<InvalidOperationException>(() => SetupWriter.Apply(bad, t.Profile));
        Assert.False(Directory.Exists(root));
        Assert.False(Directory.Exists(t.Profile));
    }
}
