using System.Security.Cryptography;
using System.Text.Json.Nodes;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>Helpers for the config file tests: a settings page and a wizard on scratch folders, with fakes for every check.</summary>
static class ConfigFixture
{
    public static readonly Strings S = Strings.Load();

    /// <summary>A host that picks one folder, answers every question the same way, and never shows a dialog.</summary>
    public sealed class PickingHost(string? pick, bool answer = true) : IUiHost
    {
        public Task<bool> ConfirmAsync(string message, string caption) => Task.FromResult(answer);
        public Task<string?> PickFolderAsync(string title, string? startFolder) => Task.FromResult(pick);
        public Task<string?> ShowAddTaskAsync(AddTaskViewModel dialog) => Task.FromResult<string?>(null);
    }

    public static MainViewModel Page(string root, string? profile = null, IUiHost? host = null) =>
        new(new MainViewModel.Services(root, true, new TaskStore(root), new ProviderRegistry([new FakeProvider(ToolIds.Claude, [])]),
            new DryRunTerminalLauncher(new WindowsTerminalDescriber()), new FakeRunner(), new PromptFiles(TestPrompts.Dir()), ProfileDirectory: profile,
            ShellExists: _ => true), S) { Host = host };

    public static string PromptsRoot => Path.Combine(AppContext.BaseDirectory, "Prompts");

    /// <summary>Wizard services that run nothing: Claude Code signed in, Gmail connected, everything on PATH.</summary>
    public static SetupViewModel.Services Wizard(string profile, string documents, string? promptsRoot = null, ConnectorStatus? mail = null) =>
        SetupViewModel.Services.ForScreenshots(profile, documents, mail) with
        {
            DetectTools = () => [new SetupTool(ToolIds.Claude, "Claude Code", true, @"C:\bin\claude.exe"), new SetupTool(ToolIds.Codex, "Codex", true, null)],
            OnPath = _ => true,
            Clock = () => new DateTime(2026, 11, 23, 9, 0, 0),
            PickFolder = (_, _) => Task.FromResult<string?>(null),
            PromptsRoot = promptsRoot,
        };

    public static void WalkTo(SetupViewModel vm, string stepId)
    {
        for (var guard = 0; vm.CurrentStep.Id != stepId; guard++)
        {
            Assert.True(vm.CanNext, $"Next is blocked on {vm.CurrentStep.Id}");
            Assert.True(guard < 20);
            vm.NextCommand.Execute(null);
        }
    }

    public static async Task<SetupOutcome> Finish(SetupViewModel vm)
    {
        WalkTo(vm, SetupViewModel.StepSummary);
        vm.FinishCommand.Execute(null);
        Assert.Equal("", vm.FinishError);
        return (await vm.Result)!;
    }

    /// <summary>Every file and folder below <paramref name="dir"/>, with each file's size, time and hash.</summary>
    public static List<string> Listing(string dir) => !Directory.Exists(dir) ? []
        : Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)
            .Select(p => File.Exists(p)
                ? $"{Path.GetRelativePath(dir, p)}|{new FileInfo(p).Length}|{File.GetLastWriteTimeUtc(p).Ticks}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))}"
                : Path.GetRelativePath(dir, p) + "\\")
            .ToList();

    public static JsonObject Read(string path) => (JsonObject)PmJson.ReadFile(path)!;

    public static string FirstKey(string path) => Read(path).First().Key;

    /// <summary>A data folder in use: settings (with unknown fields), categories, a task, a record and a Mission folder.</summary>
    public static string DataFolder(TempRoot t, string name = "data", string rulesName = RulesFile.FileName)
    {
        t.File($@"{name}\settings.json", """
            { "mail": { "query": "from:example.com", "sender": "example.com", "extra": 1 }, "ticketPattern": "(?<![A-Za-z0-9])[A-Z]{2}[0-9]{8}(?![0-9])",
              "ticketExample": "AB00000001", "future": { "x": 1 } }
            """);
        t.File($@"{name}\{rulesName}", TestRules.RulesFile);
        t.File($@"{name}\tasks\AB00000001.json", """{ "id": "AB00000001", "status": "pending", "source": "manual", "title": "t", "category": "WEB" }""");
        t.File($@"{name}\records\claude-sessions_20261120_1620.json", """{ "sessions": [] }""");
        t.File($@"{name}\Mission\WEB\PRO1\INFO.TXT", "mission");
        return Path.Combine(t.Path, name);
    }
}

/// <summary>categories.json for new installs, repo-config.json still read, one resolver for every use.</summary>
public class RulesFileNameTests
{
    [Fact]
    public void Only_categories_json_is_read_saved_and_backed_up_under_its_own_name()
    {
        using var t = new TempRoot();
        var path = t.File(RulesFile.FileName, TestRules.RulesFile);
        Assert.Equal(path, RulesFile.PathIn(t.Path));
        Assert.Equal(TestRules.Categories, RepoConfig.Load(t.Path).Categories());
        Assert.Equal(TestRules.Categories, RootRules.Load(t.Path).Categories);
        Assert.True(SetupWriter.HoldsData(t.Path));
        var doc = RulesDocument.Load(t.Path);
        doc.AddCategory("NEW");
        doc.Save(t.Path);
        Assert.Equal(TestRules.RulesFile, File.ReadAllText(path + ".bak"));
        Assert.Equal([RulesFile.FileName, RulesFile.FileName + ".bak"], Directory.GetFiles(t.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.False(RulesFile.LegacyIgnoredIn(t.Path));
    }

    [Fact]
    public void Only_repo_config_json_is_still_read_and_saved_back_to_itself()
    {
        using var t = new TempRoot();
        var path = t.File(RepoConfig.FileName, TestRules.RulesFile);
        Assert.Equal(path, RulesFile.PathIn(t.Path));
        Assert.Equal(TestRules.Categories, RepoConfig.Load(t.Path).Categories());
        Assert.True(SetupWriter.HoldsData(t.Path));
        var doc = RulesDocument.Load(t.Path);
        Assert.Equal(path, doc.PathIn(t.Path));
        doc.AddCategory("NEW");
        doc.Save(t.Path);
        Assert.Equal(TestRules.RulesFile, File.ReadAllText(path + ".bak"));
        Assert.Contains("NEW", RepoConfig.Load(t.Path).Categories());
        Assert.False(File.Exists(Path.Combine(t.Path, RulesFile.FileName)));          // never renamed or copied
    }

    [Fact]
    public void With_both_categories_json_wins_and_the_old_file_is_left_alone_and_named()
    {
        using var t = new TempRoot();
        var legacy = t.File(RepoConfig.FileName, """{ "OLD": { "repos": {} } }""");
        var current = t.File(RulesFile.FileName, TestRules.RulesFile);
        var legacyBytes = File.ReadAllBytes(legacy);
        Assert.Equal(current, RulesFile.PathIn(t.Path));
        Assert.True(RulesFile.LegacyIgnoredIn(t.Path));
        Assert.Equal(TestRules.Categories, RepoConfig.Load(t.Path).Categories());

        var vm = ConfigFixture.Page(t.Path);
        Assert.Equal(TestRules.Categories, vm.Categories.Categories.Select(c => c.Name));
        Assert.True(vm.LegacyRulesIgnored);
        Assert.Equal(ConfigFixture.S.Format("ui.settings.where.legacyIgnored", "repo-config.json", "categories.json"), vm.LegacyRulesText);
        Assert.Equal(RulesFile.FileName, vm.RulesFileName);
        vm.Categories.NewCategoryName = "JOBS";
        vm.Categories.AddCategoryCommand.Execute(null);
        vm.SaveSettingsCommand.Execute(null);
        Assert.Contains("JOBS", RepoConfig.Load(t.Path).Categories());
        Assert.Equal(legacyBytes, File.ReadAllBytes(legacy));                         // never merged, renamed or deleted
        Assert.False(File.Exists(legacy + ".bak"));
    }

    [Fact]
    public void With_neither_the_first_save_of_the_categories_editor_creates_categories_json()
    {
        using var t = new TempRoot();
        Assert.Equal(Path.Combine(t.Path, RulesFile.FileName), RulesFile.PathIn(t.Path));
        Assert.False(SetupWriter.HoldsData(t.Path));
        var vm = ConfigFixture.Page(t.Path);
        vm.SettingsSection = MainViewModel.SectionCategories;
        Assert.Equal(ConfigFixture.S.Format("ui.settings.file.data", "categories.json"), vm.SectionFileCaption);
        vm.Categories.NewCategoryName = "WEB";
        vm.Categories.AddCategoryCommand.Execute(null);
        vm.SaveSettingsCommand.Execute(null);
        Assert.False(vm.StatusIsError, vm.StatusText);
        Assert.Equal(["WEB"], RepoConfig.Load(t.Path).Categories());
        Assert.True(File.Exists(Path.Combine(t.Path, RulesFile.FileName)));
        Assert.False(File.Exists(Path.Combine(t.Path, RepoConfig.FileName)));
        Assert.False(File.Exists(Path.Combine(t.Path, RulesFile.FileName + ".bak")));
    }

    [Fact]
    public void A_save_writes_back_to_the_file_it_was_loaded_from()
    {
        using var t = new TempRoot();
        var legacy = t.File(RepoConfig.FileName, TestRules.RulesFile);
        var doc = RulesDocument.Load(t.Path);
        // categories.json appears meanwhile: the document still saves to the file it was read from.
        var later = t.File(RulesFile.FileName, """{ "LATER": { "repos": {} } }""");
        var laterBytes = File.ReadAllBytes(later);
        doc.AddCategory("NEW");
        doc.Save(t.Path);
        Assert.Contains("NEW", new RepoConfig(ConfigFixture.Read(legacy)).Categories());
        Assert.Equal(laterBytes, File.ReadAllBytes(later));
    }

    [Theory]
    [InlineData(RulesFile.FileName)]
    [InlineData(RepoConfig.FileName)]
    public void The_categories_editor_round_trips_on_both_names(string name)
    {
        using var t = new TempRoot();
        var path = t.File(name, File.ReadAllText(Path.Combine(Repo.App, "Samples", "categories.sample.json")));
        var before = File.ReadAllBytes(path);
        var vm = ConfigFixture.Page(t.Path);
        vm.SaveSettingsCommand.Execute(null);
        Assert.Equal(before, File.ReadAllBytes(path));                                // no edit: untouched, no backup
        Assert.False(File.Exists(path + ".bak"));
        vm.Categories.Selected = vm.Categories.Categories.Single(c => c.Name == "ADMIN");
        vm.Categories.Selected.Description = "staff tools";
        vm.SaveSettingsCommand.Execute(null);
        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
        Assert.Equal("staff tools", RepoConfig.Load(t.Path).Description("ADMIN"));
        Assert.Equal([name, name + ".bak", AppSettings.FileName], Directory.GetFiles(t.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_legacy_walk_up_ignores_a_folder_that_holds_only_categories_json()
    {
        using var t = new TempRoot();
        t.File(@"new\" + RulesFile.FileName, "{}");
        var exe = t.Dir("new", "publish");
        Assert.Null(RootLocator.FindFrom(exe));
        Assert.Equal(new RootResolution(null, RootSource.None), RootLocator.Locate(null, null, exe));
        t.File(@"new\" + RepoConfig.FileName, "{}");
        Assert.Equal(Path.Combine(t.Path, "new"), RootLocator.FindFrom(exe));
    }

    [Fact]
    public void The_wizard_plans_the_resolved_rules_file()
    {
        using var t = new TempRoot();
        var legacy = t.Dir("legacy");
        t.File(@"legacy\repo-config.json", "{}");
        var plan = SetupWriter.Plan(new SetupChoices { DataRoot = legacy, Category = new SetupCategory("WEB", "", "", "") }, Path.Combine(t.Path, "profile"));
        Assert.Equal((Path.Combine(legacy, "repo-config.json"), SetupAction.Keep), plan.Where(i => i.Kind == SetupItemKind.Rules).Select(i => (i.Path, i.Action)).Single());
        var fresh = Path.Combine(t.Path, "fresh");
        plan = SetupWriter.Plan(new SetupChoices { DataRoot = fresh, Category = new SetupCategory("WEB", "", "", "") }, Path.Combine(t.Path, "profile"));
        Assert.Equal((Path.Combine(fresh, "categories.json"), SetupAction.Create), plan.Where(i => i.Kind == SetupItemKind.Rules).Select(i => (i.Path, i.Action)).Single());
    }
}

/// <summary>A file that cannot be read runs on defaults, is reported at start, and is never overwritten; the other files still save.</summary>
public class InvalidFileTests
{
    [Fact]
    public void A_broken_settings_json_runs_on_defaults_is_reported_and_is_never_overwritten()
    {
        using var t = new TempRoot();
        var root = t.Dir("data");
        var path = t.File(@"data\settings.json", "{ \"mail\": { broken");
        var bytes = File.ReadAllBytes(path);
        var (settings, error) = AppSettings.Load(root);
        Assert.NotNull(error);
        Assert.Equal(error, settings.LoadError);
        Assert.Equal((ToolIds.Claude, false), (settings.DefaultTool, settings.Mail.IsEnabled));
        Assert.Throws<InvalidOperationException>(() => settings.Save(root));
        Assert.Equal(bytes, File.ReadAllBytes(path));

        t.File(@"data\categories.json", TestRules.RulesFile);
        var vm = ConfigFixture.Page(root);                                                 // starts, on the defaults
        var problem = Assert.Single(vm.FileProblems);
        Assert.Equal((ConfigFixture.S.Get("fileProblem.settings"), false, true), (problem.Text, problem.InProfile, problem.InDataFolder));
        // The localized sentence first, the parser's words on their own line; the status line does not repeat them.
        Assert.Equal("詳細：" + error, problem.Detail);
        Assert.DoesNotContain(error!, problem.Text);
        Assert.DoesNotContain(error!, vm.StatusText);
        Assert.False(vm.StatusIsError);
        Assert.Equal("Details: " + error, Strings.Load(UiLanguage.English).Format("fileProblem.detail", error));
        vm.Categories.NewCategoryName = "JOBS";
        vm.Categories.AddCategoryCommand.Execute(null);
        vm.Mail.Query = "from:changed.example";
        vm.SaveSettingsCommand.Execute(null);
        Assert.True(vm.StatusIsError);
        Assert.Contains(ConfigFixture.S.Get("fileRefused.settings"), vm.StatusText);
        Assert.Equal(bytes, File.ReadAllBytes(path));                                // refused
        Assert.Contains("JOBS", RepoConfig.Load(root).Categories());                  // the other file still saved
        Assert.True(vm.IsSettingsDirty);                                              // the refused options stay unsaved on the page
    }

    [Fact]
    public void A_broken_rules_file_runs_without_categories_is_reported_with_its_backup_and_is_never_overwritten()
    {
        using var t = new TempRoot();
        var root = t.Dir("data");
        var path = t.File(@"data\categories.json", "{ \"WEB\": ");
        t.File(@"data\categories.json.bak", TestRules.RulesFile);
        var bytes = File.ReadAllBytes(path);
        var config = RepoConfig.Load(root);
        Assert.NotNull(config.LoadError);
        Assert.Empty(config.Categories());
        Assert.Equal(config.LoadError, RootRules.Load(root).RulesError);
        Assert.Equal(["OTHER"], MailFetcher.CategoriesOf(config));

        var vm = ConfigFixture.Page(root);                                                 // a broken rules file does not stop the page
        var problem = Assert.Single(vm.FileProblems);
        Assert.Equal(ConfigFixture.S.Format("fileProblem.rules", "categories.json") + " " + ConfigFixture.S.Format("fileProblem.backup", "categories.json.bak"),
            problem.Text);
        Assert.Equal(ConfigFixture.S.Format("fileProblem.detail", config.LoadError), problem.Detail);
        Assert.True(problem.InDataFolder);
        Assert.False(vm.Categories.CanEdit);
        Assert.Throws<InvalidOperationException>(() => vm.Categories.Save(root));
        vm.Categories.NewCategoryName = "X";                                          // the page disables the section; the model still refuses
        vm.Categories.AddCategoryCommand.Execute(null);
        vm.Mail.Enabled = true;
        vm.Mail.Query = "from:example.com";
        vm.SaveSettingsCommand.Execute(null);
        Assert.Contains(ConfigFixture.S.Format("fileRefused.rules", "categories.json"), vm.StatusText);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal("from:example.com", AppSettings.Load(root).Settings.Mail.Query);  // settings.json still saved
    }

    [Fact]
    public async Task A_broken_app_config_uses_the_default_language_is_reported_and_is_never_overwritten()
    {
        using var t = new TempRoot();
        var root = t.Dir("data");
        var profile = Path.Combine(t.Path, "profile");
        var path = t.File(@"profile\app-config.json", "{ broken");
        var bytes = File.ReadAllBytes(path);
        var (cfg, error) = AppConfig.Load(profile);
        Assert.NotNull(error);
        Assert.Equal((error, UiLanguage.System), (cfg.LoadError, cfg.Language));
        Assert.Throws<InvalidOperationException>(() => cfg.Save(profile));

        var vm = ConfigFixture.Page(root, profile, new ConfigFixture.PickingHost(t.Dir("elsewhere")));
        var problem = Assert.Single(vm.FileProblems);
        Assert.Equal((ConfigFixture.S.Get("fileProblem.userConfig"), true, ConfigFixture.S.Format("fileProblem.detail", error)), (problem.Text, problem.InProfile, problem.Detail));
        vm.SelectedLanguage = vm.LanguageChoices.Single(c => c.Value == UiLanguage.English);
        vm.SaveSettingsCommand.Execute(null);
        Assert.Contains(ConfigFixture.S.Get("fileRefused.language"), vm.StatusText);
        Assert.True(File.Exists(AppSettings.PathIn(root)));                         // the other file still saved
        await vm.ChangeDataFolderCommand.ExecuteAsync(null);
        Assert.Equal(ConfigFixture.S.Get("fileRefused.dataFolder"), vm.StatusText);

        // The wizard says so before it writes anything.
        var docs = t.Dir("docs");
        var target = Path.Combine(t.Path, "new-root");
        var wizard = new SetupViewModel(ConfigFixture.Wizard(profile, docs), ConfigFixture.S, new SetupChoices { DataRoot = target });
        ConfigFixture.WalkTo(wizard, SetupViewModel.StepSummary);
        wizard.FinishCommand.Execute(null);
        Assert.Equal(ConfigFixture.S.Format("setup.userConfigBroken", path, error), wizard.FinishError);
        Assert.False(wizard.IsFinished);
        Assert.False(Directory.Exists(target));
        Assert.Throws<InvalidOperationException>(() => SetupWriter.Apply(new SetupChoices { DataRoot = target }, profile));
        Assert.False(Directory.Exists(target));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }
}

/// <summary>The "_about" note of a file the app creates fresh; readers ignore it and saves keep it.</summary>
public class AboutNoteTests
{
    [Fact]
    public void Files_created_fresh_get_the_note_first_and_existing_files_never_get_one()
    {
        using var t = new TempRoot();
        var root = t.Dir("data");
        var profile = Path.Combine(t.Path, "profile");
        AppSettings.CreateDefault().Save(root, "S");
        var doc = RulesDocument.FromJson(null);
        doc.AddCategory("WEB");
        doc.Save(root, "R");
        new AppConfig { Language = UiLanguage.English }.Save(profile, "U");
        Assert.Equal(("_about", "S"), (ConfigFixture.FirstKey(AppSettings.PathIn(root)), PmJson.Str(ConfigFixture.Read(AppSettings.PathIn(root))["_about"])));
        Assert.Equal(("_about", "R"), (ConfigFixture.FirstKey(RulesFile.PathIn(root)), PmJson.Str(ConfigFixture.Read(RulesFile.PathIn(root))["_about"])));
        Assert.Equal(("_about", "U"), (ConfigFixture.FirstKey(AppConfig.PathIn(profile)), PmJson.Str(ConfigFixture.Read(AppConfig.PathIn(profile))["_about"])));

        var other = t.Dir("other");
        var otherProfile = Path.Combine(t.Path, "profile2");
        t.File(@"other\settings.json", """{ "defaultTool": "claude" }""");
        t.File(@"other\categories.json", "{}");
        t.File(@"profile2\app-config.json", "{}");
        AppSettings.Load(other).Settings.Save(other, "S");
        var existing = RulesDocument.Load(other);
        existing.AddCategory("X");
        existing.Save(other, "R");
        AppConfig.Load(otherProfile).Config.Save(otherProfile, "U");
        foreach (var file in new[] { AppSettings.PathIn(other), RulesFile.PathIn(other), AppConfig.PathIn(otherProfile) })
            Assert.Null(ConfigFixture.Read(file)["_about"]);
    }

    [Fact]
    public void Every_reader_ignores_the_note_and_every_save_keeps_it()
    {
        using var t = new TempRoot();
        var root = t.Dir("data");
        var profile = t.Dir("profile");
        const string rules = """{ "_about": "note", "WEB": { "repos": { "ROOT": "C:\\w" }, "brandMapping": { "*": ["ROOT"] } } }""";
        Assert.Equal(["WEB"], new RepoConfig(Json.Obj(rules)).Categories());
        Assert.Equal(["WEB"], new RepoConfig(Json.Obj("""{ "_about": { "description": "an object" }, "WEB": { "repos": {} } }""")).Categories());
        var named = RulesDocument.FromJson(Json.Obj(rules));
        named.AddCategory("_about");
        Assert.Equal(["category-name"], named.Problems());

        var rulesPath = t.File(@"data\categories.json", rules);
        var settingsPath = t.File(@"data\settings.json", """{ "_about": "note", "shell": "pwsh" }""");
        var configPath = t.File(@"profile\app-config.json", """{ "_about": "note", "language": "en" }""");
        Assert.Equal(["WEB"], RootRules.Load(root).Categories);
        Assert.Equal((TerminalShell.Pwsh, null), (AppSettings.Load(root).Settings.Shell, AppSettings.Load(root).Error));
        Assert.Equal((UiLanguage.English, null), (AppConfig.Load(profile).Config.Language, AppConfig.Load(profile).Error));

        var vm = ConfigFixture.Page(root, profile);
        Assert.Equal(["WEB"], vm.Categories.Categories.Select(c => c.Name));
        vm.Categories.NewCategoryName = "JOBS";
        vm.Categories.AddCategoryCommand.Execute(null);
        vm.Mail.Query = "from:example.com";
        vm.SelectedLanguage = vm.LanguageChoices.Single(c => c.Value == UiLanguage.Chinese);
        vm.SaveSettingsCommand.Execute(null);
        Assert.False(vm.StatusIsError, vm.StatusText);
        foreach (var file in new[] { rulesPath, settingsPath, configPath })
            Assert.Equal(("_about", "note"), (ConfigFixture.FirstKey(file), PmJson.Str(ConfigFixture.Read(file)["_about"])));
        Assert.Equal(["WEB", "JOBS"], RepoConfig.Load(root).Categories());
    }

    [Fact]
    public async Task The_wizard_writes_the_notes_in_the_chosen_language_and_names_the_guide()
    {
        using var t = new TempRoot();
        var profile = Path.Combine(t.Path, "profile");
        var root = Path.Combine(t.Path, "new-data");
        var vm = new SetupViewModel(ConfigFixture.Wizard(profile, t.Dir("docs"), ConfigFixture.PromptsRoot), ConfigFixture.S, new SetupChoices { DataRoot = root });
        vm.LanguageEnglish = true;
        ConfigFixture.WalkTo(vm, SetupViewModel.StepCategories);
        vm.CategoryName = "WEB";
        await ConfigFixture.Finish(vm);
        var en = Strings.Load(UiLanguage.English);
        var guide = ConfigFiles.GuideName(en);
        Assert.Equal("ABOUT-THIS-FOLDER.txt", guide);
        Assert.Equal(ConfigFiles.SettingsAbout(en, guide), PmJson.Str(ConfigFixture.Read(AppSettings.PathIn(root))["_about"]));
        Assert.Equal(ConfigFiles.RulesAbout(en, guide), PmJson.Str(ConfigFixture.Read(RulesFile.PathIn(root))["_about"]));
        Assert.Equal(ConfigFiles.UserConfigAbout(en, guide), PmJson.Str(ConfigFixture.Read(AppConfig.PathIn(profile))["_about"]));
        Assert.Contains(guide, ConfigFiles.SettingsAbout(en, guide));
        Assert.DoesNotContain(guide, ConfigFiles.SettingsAbout(en, null));
    }
}

/// <summary>The plain-text guide Finish writes into a new data folder only, in the chosen language.</summary>
public class FolderGuideTests
{
    [Theory]
    [InlineData(UiLanguage.Chinese)]
    [InlineData(UiLanguage.English)]
    public async Task A_new_data_folder_gets_the_guide_in_the_chosen_language(string language)
    {
        using var t = new TempRoot();
        var profile = Path.Combine(t.Path, "profile");
        var root = Path.Combine(t.Path, "new-data");
        var vm = new SetupViewModel(ConfigFixture.Wizard(profile, t.Dir("docs"), ConfigFixture.PromptsRoot), ConfigFixture.S, new SetupChoices { DataRoot = root, Language = language });
        ConfigFixture.WalkTo(vm, SetupViewModel.StepSummary);
        var name = ConfigFiles.GuideName(Strings.Load(language));
        var item = vm.SummaryItems.Single(i => i.Path == Path.Combine(root, name));
        Assert.Equal((ConfigFixture.S.Get("setup.summary.purpose.guide"), true), (item.Purpose, item.IsWritten));
        // The summary says what each file is for.
        Assert.All(vm.SummaryItems.Where(i => i.Path.EndsWith(".json", StringComparison.Ordinal) || i.Path.EndsWith(".txt", StringComparison.Ordinal)),
            i => Assert.True(i.HasPurpose, i.Path));
        var outcome = await ConfigFixture.Finish(vm);
        var path = Path.Combine(root, name);
        Assert.Contains(path, outcome.Files.Written);
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("{{", text);
        foreach (var part in new[] { "settings.json", "categories.json", @"tasks\", @"records\", @"Mission\", "TASK_SPEC_TEMPLATE.md", "*.bak", AppConfig.PathIn(profile), name })
            Assert.Contains(part, text);
        // Mission folders come from fetching mail or from the detail panel's button: the guide names both, the button as the UI does.
        Assert.Contains(Strings.Load(language).Get("ui.mission.create"), text);
        Assert.Equal(language == UiLanguage.English, text.StartsWith("ABOUT THIS FOLDER", StringComparison.Ordinal));
        var other = ConfigFiles.GuideName(Strings.Load(language == UiLanguage.English ? UiLanguage.Chinese : UiLanguage.English));
        Assert.False(File.Exists(Path.Combine(root, other)));
        Assert.Equal(name, ConfigFiles.GuideIn(root));
    }

    [Fact]
    public async Task An_existing_empty_folder_gets_the_guide_but_an_adopted_one_or_one_with_other_files_does_not()
    {
        using var t = new TempRoot();
        var docs = t.Dir("docs");
        var guide = ConfigFiles.GuideName(Strings.Load(UiLanguage.English));
        async Task<string> Run(string folder)
        {
            var vm = new SetupViewModel(ConfigFixture.Wizard(Path.Combine(t.Path, "profile-" + Path.GetFileName(folder)), docs, ConfigFixture.PromptsRoot), ConfigFixture.S,
                new SetupChoices { DataRoot = folder, Language = UiLanguage.English });
            await ConfigFixture.Finish(vm);
            return folder;
        }
        Assert.True(File.Exists(Path.Combine(await Run(t.Dir("empty")), guide)));
        var adopted = ConfigFixture.DataFolder(t, "adopted");
        var before = ConfigFixture.Listing(adopted);
        await Run(adopted);
        Assert.Equal(before, ConfigFixture.Listing(adopted));                               // adopted: nothing added, nothing changed
        var busy = t.Dir("busy");
        t.File(@"busy\notes.txt", "mine");
        var notes = ConfigFiles.Notes(UiLanguage.English, ConfigFixture.PromptsRoot, t.Path, busy);
        Assert.Equal((guide, true), (notes.GuideName, notes.GuideText.Length > 0));
        Assert.DoesNotContain(SetupWriter.Plan(new SetupChoices { DataRoot = busy }, t.Path, notes), i => i.Kind == SetupItemKind.Guide);
        await Run(busy);
        Assert.False(File.Exists(Path.Combine(busy, guide)));
    }

    [Fact]
    public async Task A_root_found_by_the_legacy_walk_up_never_gets_the_guide()
    {
        using var t = new TempRoot();
        var root = ConfigFixture.DataFolder(t, "legacy", RepoConfig.FileName);
        Assert.Equal(root, RootLocator.FindFrom(t.Dir("legacy", "publish")));
        var before = ConfigFixture.Listing(root);
        var vm = new SetupViewModel(ConfigFixture.Wizard(Path.Combine(t.Path, "profile"), t.Dir("docs"), ConfigFixture.PromptsRoot), ConfigFixture.S,
            SetupWriter.Current(UiLanguage.English, root), rerun: true);
        await ConfigFixture.Finish(vm);
        Assert.Null(ConfigFiles.GuideIn(root));
        Assert.Equal(before, ConfigFixture.Listing(root));
    }
}

/// <summary>"Run setup again" starts from the current values and Finish writes only what the user changed.</summary>
public class RunAgainTests
{
    static SetupViewModel Rerun(TempRoot t, string root, string profile, string language = UiLanguage.System) =>
        new(ConfigFixture.Wizard(profile, t.Dir("docs"), ConfigFixture.PromptsRoot), ConfigFixture.S, SetupWriter.Current(language, root), rerun: true);

    [Theory]
    [InlineData(RulesFile.FileName)]
    [InlineData(RepoConfig.FileName)]
    public async Task Finish_without_edits_leaves_every_file_as_it_was_and_creates_no_app_config(string rulesName)
    {
        using var t = new TempRoot();
        var root = ConfigFixture.DataFolder(t, "data", rulesName);
        var profile = Path.Combine(t.Path, "profile");
        var vm = Rerun(t, root, profile);
        var before = ConfigFixture.Listing(t.Path);
        Assert.True(vm.IsRerun);
        ConfigFixture.WalkTo(vm, SetupViewModel.StepSummary);
        Assert.All(vm.SummaryItems, i => Assert.False(i.IsWritten, i.Path));
        Assert.DoesNotContain(vm.SummaryItems, i => i.Path == AppConfig.PathIn(profile));
        var outcome = await ConfigFixture.Finish(vm);
        Assert.Empty(outcome.Files.Written);
        Assert.Equal(before, ConfigFixture.Listing(t.Path));                                // byte for byte, same times, nothing new
        Assert.False(Directory.Exists(profile));
    }

    [Fact]
    public async Task Finish_writes_only_the_changed_fields_and_keeps_everything_else()
    {
        using var t = new TempRoot();
        var root = ConfigFixture.DataFolder(t);
        var profile = Path.Combine(t.Path, "profile");
        var config = t.File(@"profile\app-config.json", $$"""{ "dataRoot": "{{root.Replace("\\", "\\\\")}}", "language": "zh-TW", "window": { "w": 900 } }""");
        var configBytes = File.ReadAllBytes(config);
        var rulesBytes = File.ReadAllBytes(RulesFile.PathIn(root));
        var settingsBefore = ConfigFixture.Read(AppSettings.PathIn(root));
        var vm = Rerun(t, root, profile, UiLanguage.Chinese);
        ConfigFixture.WalkTo(vm, SetupViewModel.StepTerminal);
        vm.Terminal.ShellPowerShell = true;
        ConfigFixture.WalkTo(vm, SetupViewModel.StepMail);
        vm.Mail.Days = 30;
        ConfigFixture.WalkTo(vm, SetupViewModel.StepSummary);
        var settingsItem = vm.SummaryItems[1];
        Assert.Equal(ConfigFixture.S.Get("setup.summary.update"), settingsItem.Action);
        Assert.Equal(ConfigFixture.S.Format("setup.summary.settingsUpdate",
            ConfigFixture.S.Get("setup.terminal.shellTitle") + ConfigFixture.S.Get("listSeparator") + ConfigFixture.S.Get("setup.steps.mail")), settingsItem.Detail);
        var outcome = await ConfigFixture.Finish(vm);
        Assert.Equal([AppSettings.PathIn(root)], outcome.Files.Written);

        var after = ConfigFixture.Read(AppSettings.PathIn(root));
        Assert.Equal(("powershell", 30), (PmJson.Str(after["shell"]), after["mail"]!["days"]!.GetValue<int>()));
        foreach (var (key, value) in settingsBefore)
            if (key != "mail") Assert.True(JsonNode.DeepEquals(value, after[key]), key);
        foreach (var (key, value) in (JsonObject)settingsBefore["mail"]!)
            Assert.True(JsonNode.DeepEquals(value, after["mail"]![key]), "mail." + key);   // the unknown "extra" too
        var (reread, _) = AppSettings.Load(root);
        Assert.Equal((TestRules.TicketPattern, "from:example.com", "example.com", ToolIds.Claude), (reread.TicketPattern, reread.Mail.Query, reread.Mail.Sender, reread.DefaultTool));
        Assert.Equal(rulesBytes, File.ReadAllBytes(RulesFile.PathIn(root)));
        Assert.Equal(configBytes, File.ReadAllBytes(config));                         // language and folder unchanged
    }

    [Fact]
    public async Task Finish_adds_the_first_category_only_when_it_is_new()
    {
        using var t = new TempRoot();
        var root = ConfigFixture.DataFolder(t);
        var profile = Path.Combine(t.Path, "profile");
        var rules = RulesFile.PathIn(root);
        var bytes = File.ReadAllBytes(rules);

        var vm = Rerun(t, root, profile);
        ConfigFixture.WalkTo(vm, SetupViewModel.StepCategories);
        Assert.Equal(("PORTAL", true, ConfigFixture.S.Get("setup.keptRulesRerun")), (vm.CategoryName, vm.ShowRulesKept, vm.RulesKeptText));
        vm.CategoryDescription = "an edited description";                          // the name exists: nothing is added or changed
        await ConfigFixture.Finish(vm);
        Assert.Equal(bytes, File.ReadAllBytes(rules));

        var work = t.Dir("work", "jobs");
        vm = Rerun(t, root, profile);
        ConfigFixture.WalkTo(vm, SetupViewModel.StepCategories);
        vm.CategoryName = "JOBS";
        vm.CategoryDescription = "scheduled jobs";
        vm.FolderLabel = "main";
        vm.FolderPath = work;
        ConfigFixture.WalkTo(vm, SetupViewModel.StepSummary);
        Assert.Equal(ConfigFixture.S.Format("setup.summary.rulesAdd", "JOBS"), vm.SummaryItems.Single(i => i.Path == rules).Detail);
        await ConfigFixture.Finish(vm);
        var config = RepoConfig.Load(root);
        Assert.Equal([.. TestRules.Categories, "JOBS"], config.Categories());
        Assert.Equal([work], config.CwdCandidates("JOBS", ""));
        Assert.Equal(bytes, File.ReadAllBytes(rules + ".bak"));
        var before = ConfigFixture.Read(rules + ".bak");
        var after = ConfigFixture.Read(rules);
        foreach (var (key, value) in before) Assert.True(JsonNode.DeepEquals(value, after[key]), key);
    }

    [Fact]
    public async Task App_config_is_written_only_for_a_changed_language_or_folder_and_only_those_fields()
    {
        using var t = new TempRoot();
        var root = ConfigFixture.DataFolder(t);
        var profile = Path.Combine(t.Path, "profile");
        var config = t.File(@"profile\app-config.json", """{ "dataRoot": "", "language": "system", "x": 1 }""");
        var vm = Rerun(t, root, profile);
        vm.LanguageEnglish = true;
        var outcome = await ConfigFixture.Finish(vm);
        Assert.Equal([config], outcome.Files.Written);
        var json = ConfigFixture.Read(config);
        Assert.Equal(("", "en", 1), (PmJson.Str(json["dataRoot"]), PmJson.Str(json["language"]), json["x"]!.GetValue<int>()));
        Assert.Null(json["_about"]);                                                 // an existing file never gets the note
    }
}

/// <summary>Each "I want to ..." claim of the settings page, checked against the code.</summary>
public class StorageClaimTests
{
    [Fact]
    public async Task Moving_to_a_new_pc_adopts_the_copied_data_folder_untouched()
    {
        using var t = new TempRoot();
        var copy = ConfigFixture.DataFolder(t, "copied");
        var before = ConfigFixture.Listing(copy);
        var profile = Path.Combine(t.Path, "new-pc-profile");
        var vm = new SetupViewModel(ConfigFixture.Wizard(profile, t.Dir("docs"), ConfigFixture.PromptsRoot), ConfigFixture.S);
        vm.NextCommand.Execute(null);
        vm.DataRoot = copy;
        Assert.Equal(ConfigFixture.S.Get("setup.data.statusData"), vm.DataStatus);
        ConfigFixture.WalkTo(vm, SetupViewModel.StepCategories);
        vm.CategoryName = "IGNORED";                                                 // the folder has categories: kept as they are
        var outcome = await ConfigFixture.Finish(vm);
        Assert.Equal(before, ConfigFixture.Listing(copy));
        Assert.Equal(copy, AppConfig.Load(profile).Config.DataRoot);
        Assert.Equal([AppConfig.PathIn(profile)], outcome.Files.Written);
    }

    [Fact]
    public async Task Changing_the_data_folder_writes_only_app_config_and_moves_or_deletes_nothing()
    {
        using var t = new TempRoot();
        var old = ConfigFixture.DataFolder(t, "old");
        var target = t.Dir("target");
        var profile = Path.Combine(t.Path, "profile");
        var oldBefore = ConfigFixture.Listing(old);
        var vm = ConfigFixture.Page(old, profile, new ConfigFixture.PickingHost(target));
        await vm.ChangeDataFolderCommand.ExecuteAsync(null);
        Assert.Equal(target, vm.NextDataRoot);
        Assert.Equal(ConfigFixture.S.Format("ui.settings.general.changed", target) + " " + ConfigFixture.S.Get("ui.settings.general.changedEmpty"), vm.StatusText);
        Assert.Equal(oldBefore, ConfigFixture.Listing(old));
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
        Assert.Equal(["app-config.json"], Directory.GetFiles(profile).Select(Path.GetFileName));
        Assert.Equal(target, AppConfig.Load(profile).Config.DataRoot);

        // The same checks as the wizard's data step: a relative path is refused and nothing is written.
        var refused = ConfigFixture.Page(old, Path.Combine(t.Path, "profile2"), new ConfigFixture.PickingHost("relative"));
        await refused.ChangeDataFolderCommand.ExecuteAsync(null);
        Assert.Equal(ConfigFixture.S.Get("setup.data.error.relative"), refused.StatusText);
        Assert.False(Directory.Exists(Path.Combine(t.Path, "profile2")));

        // So is an existing folder whose path needs quoting: no session could be started from it.
        var spaced = ConfigFixture.Page(old, Path.Combine(t.Path, "profile3"), new ConfigFixture.PickingHost(t.Dir("First Last")));
        await spaced.ChangeDataFolderCommand.ExecuteAsync(null);
        Assert.Equal((ConfigFixture.S.Get("setup.data.error.quoting"), true, (string?)null), (spaced.StatusText, spaced.StatusIsError, spaced.NextDataRoot));
        Assert.False(Directory.Exists(Path.Combine(t.Path, "profile3")));

        // A folder OneDrive would sync is taken, with the warning.
        var synced = t.Dir("OneDrive", "data");
        var cloud = ConfigFixture.Page(old, Path.Combine(t.Path, "profile4"), new ConfigFixture.PickingHost(synced));
        await cloud.ChangeDataFolderCommand.ExecuteAsync(null);
        Assert.Equal((synced, false), (cloud.NextDataRoot, cloud.StatusIsError));
        Assert.EndsWith(" " + ConfigFixture.S.Get("setup.data.warnCloud"), cloud.StatusText);
    }

    [Fact]
    public void Deleting_settings_json_resets_the_options_and_leaves_tasks_records_and_mission_alone()
    {
        using var t = new TempRoot();
        var root = ConfigFixture.DataFolder(t);
        t.File(@"data\settings.json", """{ "shell": "powershell", "mail": { "query": "from:example.com", "enabled": true }, "autoStartBrief": true }""");
        File.Delete(AppSettings.PathIn(root));
        var before = ConfigFixture.Listing(root);
        var vm = ConfigFixture.Page(root);
        Assert.Equal((false, "", TerminalShell.Auto, false), (vm.Mail.Enabled, vm.Mail.Query, vm.Terminal.Shell, vm.AutoStartBrief));
        Assert.Equal(["AB00000001"], vm.PendingRows.Select(r => r.Id));
        Assert.Equal(TestRules.Categories, vm.Categories.Categories.Select(c => c.Name));
        Assert.Empty(vm.FileProblems);
        Assert.Equal(before, ConfigFixture.Listing(root));                                  // starting writes nothing, so settings.json stays gone
    }

    [Fact]
    public void A_shared_rules_file_keeps_its_folder_paths_for_the_colleague_to_fix()
    {
        using var t = new TempRoot();
        var mine = t.Dir("mine");
        var work = t.Dir("mine-work");
        t.File(@"mine\categories.json", $$"""{ "WEB": { "repos": { "ROOT": "{{work.Replace("\\", "\\\\")}}" }, "brandMapping": { "*": ["ROOT"] } } }""");
        Assert.Equal([work], RepoConfig.Load(mine).CwdCandidates("WEB", ""));
        Directory.Delete(work);                                                       // the colleague's PC has no such folder
        var theirs = t.Dir("theirs");
        File.Copy(Path.Combine(mine, "categories.json"), Path.Combine(theirs, "categories.json"));
        Assert.Contains(work, File.ReadAllText(Path.Combine(theirs, "categories.json")).Replace(@"\\", @"\"));
        Assert.Empty(RepoConfig.Load(theirs).CwdCandidates("WEB", ""));               // no suggestion until they fix the path
        var vm = ConfigFixture.Page(theirs);
        var own = t.Dir("their-work");
        vm.Categories.Selected!.Folders.Single().Path = own;
        vm.SaveSettingsCommand.Execute(null);
        Assert.Equal([own], RepoConfig.Load(theirs).CwdCandidates("WEB", ""));
    }

    [Fact]
    public void Editing_by_hand_keeps_unknown_fields_in_all_three_files_when_the_app_saves()
    {
        using var t = new TempRoot();
        var root = t.Dir("data");
        var profile = t.Dir("profile");
        var settings = t.File(@"data\settings.json", """{ "future": { "a": [1, 2] }, "mail": { "query": "q", "later": true } }""");
        var rules = t.File(@"data\categories.json", """{ "x-extra": { "deep": [true] }, "WEB": { "repos": {}, "owner": "blue" } }""");
        var config = t.File(@"profile\app-config.json", """{ "language": "system", "window": { "w": 900 } }""");
        var vm = ConfigFixture.Page(root, profile);
        vm.Mail.Query = "from:example.com";
        vm.Categories.Selected!.Description = "the site";
        vm.SelectedLanguage = vm.LanguageChoices.Single(c => c.Value == UiLanguage.English);
        vm.SaveSettingsCommand.Execute(null);
        Assert.False(vm.StatusIsError, vm.StatusText);
        Assert.Equal("[1,2]", ConfigFixture.Read(settings)["future"]!["a"]!.ToJsonString());
        Assert.True(ConfigFixture.Read(settings)["mail"]!["later"]!.GetValue<bool>());
        Assert.Equal(("[true]", "blue"), (ConfigFixture.Read(rules)["x-extra"]!["deep"]!.ToJsonString(), PmJson.Str(ConfigFixture.Read(rules)["WEB"]!["owner"])));
        Assert.Equal(900, ConfigFixture.Read(config)["window"]!["w"]!.GetValue<int>());
    }

    [Fact]
    public void The_storage_block_names_the_three_files_with_their_real_paths_and_each_section_its_file()
    {
        using var t = new TempRoot();
        var root = t.Dir("data");
        var profile = Path.Combine(t.Path, "profile");
        var vm = ConfigFixture.Page(root, profile);
        Assert.Equal((AppConfig.PathIn(profile), AppSettings.PathIn(root), Path.Combine(root, "categories.json")), (vm.UserConfigPath, vm.SettingsPath, vm.RulesPath));
        Assert.Equal(ConfigFixture.S.Format("ui.settings.where.rule", "settings.json", "categories.json"), vm.RuleOfThumb);
        Assert.Equal(5, vm.StorageHelp.Count);
        Assert.Contains("categories.json", vm.StorageHelp[3].Text);
        foreach (var (section, caption, tip) in new[]
        {
            (MainViewModel.SectionGeneral, ConfigFixture.S.Format("ui.settings.file.general", "app-config.json"), AppConfig.PathIn(profile)),
            (MainViewModel.SectionStart, ConfigFixture.S.Format("ui.settings.file.data", "settings.json"), AppSettings.PathIn(root)),
            (MainViewModel.SectionTools, ConfigFixture.S.Format("ui.settings.file.data", "settings.json"), AppSettings.PathIn(root)),
            (MainViewModel.SectionMail, ConfigFixture.S.Format("ui.settings.file.data", "settings.json"), AppSettings.PathIn(root)),
            (MainViewModel.SectionCategories, ConfigFixture.S.Format("ui.settings.file.data", "categories.json"), Path.Combine(root, "categories.json")),
        })
        {
            vm.SettingsSection = section;
            Assert.Equal((caption, tip), (vm.SectionFileCaption, vm.SectionFileTip));
        }
    }
}

/// <summary>Every item the wizard asks or checks has a home in settings, through the same view models and controls.</summary>
public class WizardSettingsParityTests
{
    [Fact]
    public void The_wizard_and_the_settings_page_use_the_same_view_models_with_the_same_validation()
    {
        using var t = new TempRoot();
        var page = ConfigFixture.Page(t.Dir("data"));
        var wizard = new SetupViewModel(ConfigFixture.Wizard(Path.Combine(t.Path, "profile"), t.Dir("docs")), ConfigFixture.S);
        Assert.Equal((typeof(MailFormViewModel), typeof(TicketFormViewModel), typeof(TerminalStatusViewModel), typeof(ClaudeStatusViewModel)),
            (page.Mail.GetType(), page.Ticket.GetType(), page.Terminal.GetType(), page.ClaudeStatus.GetType()));
        Assert.Equal((typeof(MailFormViewModel), typeof(TicketFormViewModel), typeof(TerminalStatusViewModel), typeof(ClaudeStatusViewModel)),
            (wizard.Mail.GetType(), wizard.Ticket.GetType(), wizard.Terminal.GetType(), wizard.ClaudeStatus.GetType()));
        Assert.Equal((false, true), (wizard.Mail.ShowAdvanced, page.Mail.ShowAdvanced));

        foreach (var mail in new[] { page.Mail, wizard.Mail })
        {
            mail.Enabled = true;
            mail.Query = "";
        }
        Assert.Equal(ConfigFixture.S.Get("setup.mail.queryRequired"), page.Mail.Error);
        Assert.Equal(page.Mail.Error, wizard.Mail.Error);
        page.Mail.Days = wizard.Mail.Days = 0;
        Assert.Equal((ConfigFixture.S.Get("ui.settings.mail.badDays"), page.Mail.Error), (wizard.Mail.Error, wizard.Mail.Error));
        page.Ticket.Pattern = wizard.Ticket.Pattern = "([";
        Assert.Equal((true, true, page.Ticket.Text), (page.Ticket.Invalid, wizard.Ticket.Invalid, wizard.Ticket.Text));
        page.Terminal.Shell = wizard.Terminal.Shell = TerminalShell.WindowsPowerShell;
        Assert.Equal(page.Terminal.ShellText, wizard.Terminal.ShellText);
        Assert.Equal(ConfigFixture.S.Get("ui.settings.mail.notChecked"), page.ClaudeStatus.StateText);

        // The page refuses to save what the wizard refuses to go past.
        page.SaveSettingsCommand.Execute(null);
        Assert.Equal(ConfigFixture.S.Get("ui.settings.mail.badDays"), page.StatusText);
        wizard.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepMail));
        Assert.False(wizard.CanNext);
    }

    [Fact]
    public void Every_wizard_step_has_a_home_in_the_settings_page_through_the_shared_controls()
    {
        var setup = File.ReadAllText(Path.Combine(Repo.App, "Views", "SetupWindow.axaml"));
        var settings = File.ReadAllText(Path.Combine(Repo.App, "Views", "SettingsView.axaml"));
        foreach (var (control, data) in new[]
        {
            ("<views:ClaudeStatusView", "{Binding ClaudeStatus}"), ("<views:TerminalStatusView", "{Binding Terminal}"),
            ("<views:MailFormView", "{Binding Mail}"), ("<views:TicketFormView", "{Binding Ticket}"),
        })
        {
            Assert.Contains($"{control} DataContext=\"{data}\"", setup);
            Assert.Contains($"{control} DataContext=\"{data}\"", settings);
        }
        // Language, data folder, tools with the default tool, categories and the setup itself.
        foreach (var binding in new[] { "LanguageChoices", "ChangeDataFolderCommand", "ToolRows", "DefaultToolChoices", "Categories.Categories", "RunSetupCommand",
            "OpenProfileFolderCommand", "SectionFileCaption" })
            Assert.Contains(binding, settings);
        Assert.Contains("{l:Tr ui.settings.defaultToolTitle}", setup);                 // the same wording for the default tool
    }

    [Theory]
    [InlineData(ConnectorState.NeedsAuthorization, ClaudeSignIn.SignedIn)]
    [InlineData(ConnectorState.NotSignedIn, ClaudeSignIn.SignedOut)]
    [InlineData(ConnectorState.ClaudeNotFound, ClaudeSignIn.NotFound)]
    public void A_canned_mail_state_drives_the_wizard_steps_as_it_drives_the_settings_page(ConnectorState state, ClaudeSignIn signIn)
    {
        using var t = new TempRoot();
        var canned = new ConnectorStatus(state, "claude.ai", "2.1.0", new DateTime(2026, 11, 23, 9, 30, 0), null);
        var vm = new SetupViewModel(SetupViewModel.Services.ForScreenshots(Path.Combine(t.Path, "profile"), t.Dir("docs"), canned), ConfigFixture.S);
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepMail));
        Assert.Same(canned, vm.Mail.Status);
        vm.GoTo(SetupViewModel.IndexOf(SetupViewModel.StepClaude));
        Assert.Equal(signIn, vm.ClaudeStatus.Result!.State);
        Assert.Equal(signIn, SetupViewModel.Services.SignInOf(canned).State);
    }
}

/// <summary>Small layout fixes: the terminal block sits in a card, and long paths in the wizard's summary never break mid-name.</summary>
public class LayoutPolishTests
{
    [Fact]
    public void The_terminal_block_of_starting_work_is_a_card_like_its_neighbours()
    {
        var settings = File.ReadAllText(Path.Combine(Repo.App, "Views", "SettingsView.axaml"));
        var card = settings.IndexOf("<Border Classes=\"card terminal\"", StringComparison.Ordinal);
        Assert.True(card > settings.IndexOf("IsVisible=\"{Binding IsStartSection}\"", StringComparison.Ordinal));
        // The card holds the heading, the shared control and the hint, and closes the section.
        var block = settings[card..settings.IndexOf("<!-- ======================= Tools", StringComparison.Ordinal)];
        Assert.Contains("{l:Tr setup.steps.terminal}", block);
        Assert.Contains("<views:TerminalStatusView DataContext=\"{Binding Terminal}\"/>", block);
        Assert.Contains("{l:Tr ui.settings.shellHint}", block);
        Assert.Matches(@"</Border>\s*</StackPanel>\s*$", block);
    }

    [Fact]
    public void Summary_paths_stay_on_one_line_or_break_only_after_a_separator()
    {
        var setup = File.ReadAllText(Path.Combine(Repo.App, "Views", "SetupWindow.axaml"));
        Assert.Contains("Text=\"{Binding Path}\" TextTrimming=\"LeadingCharacterEllipsis\" ToolTip.Tip=\"{Binding Path}\"", setup);

        using var t = new TempRoot();
        var profile = Path.Combine(t.Path, "profile");
        var target = Path.Combine(t.Path, "new-root");
        var wizard = new SetupViewModel(ConfigFixture.Wizard(profile, t.Dir("docs")), ConfigFixture.S, new SetupChoices { DataRoot = target });
        ConfigFixture.WalkTo(wizard, SetupViewModel.StepSummary);
        var detail = wizard.SummaryItems.Single(i => i.Path == AppConfig.PathIn(profile)).Detail;
        // A zero-width space after each separator, a word joiner after the drive's colon; the text reads the same.
        Assert.Contains(target.Replace(":\\", ":\u2060\\").Replace("\\", "\\\u200B"), detail);
        Assert.Contains(target, detail.Replace("\u200B", "").Replace("\u2060", ""));
    }
}
