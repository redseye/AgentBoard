using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AgentBoard.Core;
using AgentBoard.Core.Platform;

namespace AgentBoard.App.ViewModels;

/// <summary>
/// A file that could not be read at start: what the app does meanwhile, the parser's own words as a separate "Details" line,
/// and whether it is in the profile folder (else the data folder).
/// </summary>
public sealed record FileProblem(string Text, bool InProfile, string Detail = "")
{
    public bool InDataFolder => !InProfile;
    public bool HasDetail => Detail.Length > 0;
}

/// <summary>One "I want to ..." entry of the settings page's storage block.</summary>
public sealed record HelpItem(string Title, string Text);

/// <summary>
/// The settings page in sections (general, starting work, tools, mail, categories), one Save for the whole page, the
/// unsaved-changes guard, which file each section saves to, the files that could not be read, and the shared parts
/// (mail, tickets, terminal, Claude Code) the setup wizard shows too.
/// </summary>
public sealed partial class MainViewModel
{
    public const int SettingsTab = 3;
    public const string SectionGeneral = "general";
    public const string SectionStart = "start";
    public const string SectionTools = "tools";
    public const string SectionMail = "mail";
    public const string SectionCategories = "categories";
    public static readonly string[] SettingsSections = [SectionGeneral, SectionStart, SectionTools, SectionMail, SectionCategories];

    [ObservableProperty] private string _settingsSection = SectionGeneral;
    public bool IsGeneralSection { get => SettingsSection == SectionGeneral; set { if (value) SettingsSection = SectionGeneral; } }
    public bool IsStartSection { get => SettingsSection == SectionStart; set { if (value) SettingsSection = SectionStart; } }
    public bool IsToolsSection { get => SettingsSection == SectionTools; set { if (value) SettingsSection = SectionTools; } }
    public bool IsMailSection { get => SettingsSection == SectionMail; set { if (value) SettingsSection = SectionMail; } }
    public bool IsCategoriesSection { get => SettingsSection == SectionCategories; set { if (value) SettingsSection = SectionCategories; } }

    partial void OnSettingsSectionChanged(string value)
    {
        foreach (var name in new[] { nameof(IsGeneralSection), nameof(IsStartSection), nameof(IsToolsSection), nameof(IsMailSection), nameof(IsCategoriesSection),
            nameof(SectionFileCaption), nameof(SectionFileTip) })
            OnPropertyChanged(name);
    }

    // ------------------------------------------------------------------ the shared parts (the setup wizard uses the same view models and controls)

    /// <summary>Mail: the switch, the search, days, sender, own senders, connector name and the connector check.</summary>
    public MailFormViewModel Mail { get; }

    /// <summary>The ticket pattern, its example and the test box.</summary>
    public TicketFormViewModel Ticket { get; }

    /// <summary>Windows Terminal and PowerShell, and the shell setting (Starting work).</summary>
    public TerminalStatusViewModel Terminal { get; }

    /// <summary>Claude Code found and signed in (Tools).</summary>
    public ClaudeStatusViewModel ClaudeStatus { get; }

    Func<string, bool> ShellOnPath => _svc.ShellExists ?? (name => ExecutableLocator.FindOnPath(name) is not null);

    // ------------------------------------------------------------------ dirty state and the leave guard

    string? _formSnapshot;
    bool _revertingTab;

    /// <summary>True while the page shows values that differ from the saved files.</summary>
    [ObservableProperty] private bool _isSettingsDirty;

    /// <summary>The guard started by leaving the settings page, or an open note editor, with unsaved changes (tests await it).</summary>
    public Task? PendingLeave { get; private set; }

    string FormSnapshot() => string.Join("\u0001", new[]
    {
        AutoStartBrief.ToString(), DefaultTool?.Id ?? "", SelectedLanguage?.Value ?? "", Terminal.Shell,
        Mail.Enabled.ToString(), Mail.Query, Mail.Days?.ToString(CultureInfo.InvariantCulture) ?? "", Mail.Sender, Mail.OwnSenders, Mail.Server, Ticket.Pattern, Ticket.Example,
        string.Join("|", ToolRows.Select(r => $"{r.Id}:{r.Enabled}:{r.Executable}:{r.ExtraArguments}")),
        Categories.Json,
    });

    /// <summary>Compares the page with the snapshot taken when it was loaded or saved.</summary>
    public void UpdateDirty() => IsSettingsDirty = _formSnapshot is not null && FormSnapshot() != _formSnapshot;

    partial void OnSelectedTabChanged(int oldValue, int newValue)
    {
        // Leaving the active or done page with an unsaved note asks first (MainViewModel.Notes).
        if (GuardNoteTab(oldValue, newValue)) return;
        // Opening the page checks Claude Code, the mail connector and the terminal (no model call; a few seconds, in the background).
        if (newValue == SettingsTab && oldValue != SettingsTab)
        {
            _ = Mail.CheckAsync();
            _ = ClaudeStatus.CheckAsync();
            Terminal.Check();
        }
        if (oldValue != SettingsTab || newValue == SettingsTab || _revertingTab || !IsSettingsDirty || Host is null) return;
        PendingLeave = ConfirmLeaveAsync(newValue);
    }

    async Task ConfirmLeaveAsync(int target)
    {
        await Task.Yield();
        _revertingTab = true;
        SelectedTab = SettingsTab;
        _revertingTab = false;
        if (!await Host!.ConfirmAsync(_s.Get("settingsUnsaved"), _s.Get("settingsUnsavedCaption"))) return;
        ResetSettingsForm(reloadFile: true);
        SelectedTab = target;
    }

    /// <summary>The form from the files: settings.json, the rules file and the language (after loading, saving or discarding).</summary>
    void ResetSettingsForm(bool reloadFile)
    {
        if (reloadFile)
        {
            _settings = AppSettings.Load(_svc.Root).Settings;
            LoadTools();
            LoadLanguage();
        }
        var mail = _settings.Mail;
        Mail.Enabled = mail.IsEnabled;
        Mail.Query = mail.Query;
        Mail.Days = mail.Days;
        Mail.Sender = mail.Sender;
        Mail.OwnSenders = string.Join(", ", mail.OwnSenders);
        Mail.Server = mail.Server;
        Ticket.Pattern = _settings.TicketPattern;
        Ticket.Example = _settings.TicketExample;
        Ticket.Test = "";
        LoadShell();
        OpenIn = _settings.OpenIn;
        Categories.Load(_svc.Root);
        _formSnapshot = FormSnapshot();
        // From now on turning the switch on checks the connector at once.
        Mail.CheckOnSwitch = true;
        UpdateDirty();
        CheckFiles();
    }

    /// <summary>What blocks saving the page (an invalid field), or null.</summary>
    string? SettingsFormProblem()
    {
        if (Mail.Error is { Length: > 0 } mail) return mail;
        if (Ticket.Invalid) return Ticket.Text;
        return Categories.ProblemSummary() is { Length: > 0 } rules ? _s.Format("ui.settings.cat.invalid", rules) : null;
    }

    /// <summary>The mail, ticket and shell fields into the settings object (the tool cards are applied by SaveSettings).</summary>
    void ApplySettingsForm()
    {
        var mail = _settings.Mail;
        if (Mail.Enabled != mail.IsEnabled) mail.Enabled = Mail.Enabled;
        mail.Query = PmJson.OneLine(Mail.Query);
        mail.Days = Mail.DaysValue ?? mail.Days;
        mail.Sender = PmJson.OneLine(Mail.Sender);
        mail.OwnSenders = MailSettings.SplitSenders(Mail.OwnSenders);
        mail.Server = Mail.CheckedServer;
        _settings.TicketPattern = Ticket.Pattern;
        _settings.TicketExample = PmJson.OneLine(Ticket.Example);
        _settings.Shell = TerminalShell.Normalize(Terminal.Shell);
    }

    // ------------------------------------------------------------------ which file each part is saved in (the caption under the sections, and General)

    public string UserConfigFileName => AppConfig.FileName;
    public string SettingsFileName => AppSettings.FileName;
    public string SettingsPath => AppSettings.PathIn(_svc.Root);
    public string RulesPath => RulesFile.PathIn(_svc.Root);
    public string RulesFileName => Path.GetFileName(RulesPath);
    public string UserConfigPath => _svc.ProfileDirectory is { } profile ? AppConfig.PathIn(profile) : _s.Get("ui.settings.general.noProfile");

    /// <summary>The section's file: app-config.json (this Windows account) for General, the rules file for Categories, else settings.json.</summary>
    public string SectionFileCaption => SettingsSection switch
    {
        SectionGeneral => _s.Format("ui.settings.file.general", AppConfig.FileName),
        SectionCategories => _s.Format("ui.settings.file.data", RulesFileName),
        _ => _s.Format("ui.settings.file.data", AppSettings.FileName),
    };

    /// <summary>The full path of the section's file (the caption's tooltip).</summary>
    public string SectionFileTip => SettingsSection switch
    {
        SectionGeneral => UserConfigPath,
        SectionCategories => RulesPath,
        _ => SettingsPath,
    };

    /// <summary>Both rules files are in the data folder: categories.json is used and the old one is ignored.</summary>
    public bool LegacyRulesIgnored => RulesFile.LegacyIgnoredIn(_svc.Root);
    public string LegacyRulesText => _s.Format("ui.settings.where.legacyIgnored", RulesFile.LegacyFileName, RulesFile.FileName);
    public string RuleOfThumb => _s.Format("ui.settings.where.rule", AppSettings.FileName, RulesFileName);

    /// <summary>The "I want to ..." list of the storage block.</summary>
    public IReadOnlyList<HelpItem> StorageHelp =>
    [
        new(_s.Get("ui.settings.where.want.move.title"), _s.Get("ui.settings.where.want.move.text")),
        new(_s.Get("ui.settings.where.want.relocate.title"), _s.Get("ui.settings.where.want.relocate.text")),
        new(_s.Get("ui.settings.where.want.reset.title"), _s.Format("ui.settings.where.want.reset.text", AppSettings.FileName)),
        new(_s.Get("ui.settings.where.want.share.title"), _s.Format("ui.settings.where.want.share.text", RulesFileName)),
        new(_s.Get("ui.settings.where.want.edit.title"), _s.Get("ui.settings.where.want.edit.text")),
    ];

    /// <summary>The categories section's note while the rules file cannot be read.</summary>
    public string CategoriesUnreadableText => _s.Format("ui.settings.cat.unreadable", RulesFileName);

    void RaiseStorage()
    {
        foreach (var name in new[] { nameof(RulesPath), nameof(RulesFileName), nameof(SectionFileCaption), nameof(SectionFileTip), nameof(LegacyRulesIgnored),
            nameof(RuleOfThumb), nameof(StorageHelp), nameof(CategoriesUnreadableText) })
            OnPropertyChanged(name);
    }

    // ------------------------------------------------------------------ files that could not be read

    string? _userConfigError;

    /// <summary>The files that could not be read at start (the banner): the app runs with their defaults and never overwrites them.</summary>
    public ObservableCollection<FileProblem> FileProblems { get; } = [];
    public bool HasFileProblems => FileProblems.Count > 0;

    void CheckFiles()
    {
        FileProblems.Clear();
        if (_settings.LoadError is { } settings && File.Exists(SettingsPath))
            FileProblems.Add(new(_s.Get("fileProblem.settings") + BackupNote(SettingsPath), false, ParserDetail(settings)));
        if (Categories.LoadError is { } rules)
            FileProblems.Add(new(_s.Format("fileProblem.rules", RulesFileName) + BackupNote(RulesPath), false, ParserDetail(rules)));
        if (_userConfigError is { } user && _svc.ProfileDirectory is { } profile)
            FileProblems.Add(new(_s.Get("fileProblem.userConfig") + BackupNote(AppConfig.PathIn(profile)), true, ParserDetail(user)));
        OnPropertyChanged(nameof(HasFileProblems));
        RaiseStorage();
    }

    // The parser's message is English whatever the language: it follows the localized sentence instead of sitting inside it.
    string ParserDetail(string raw) => _s.Format("fileProblem.detail", raw);

    string BackupNote(string path) => File.Exists(RulesFile.BackupOf(path)) ? " " + _s.Format("fileProblem.backup", Path.GetFileName(RulesFile.BackupOf(path))) : "";

    /// <summary>The "_about" note of a file the app creates now (it names the guide when the data folder has one).</summary>
    string? Guide => ConfigFiles.GuideIn(_svc.Root);

    // ------------------------------------------------------------------ general: version, data folder and setup

    /// <summary>The version of this build (Version in Directory.Build.props), without the "+commit" the SDK appends.</summary>
    public static string AppVersion { get; } =
        (typeof(MainViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];

    /// <summary>The line at the end of the general section that names the version.</summary>
    public string VersionText => _s.Format("ui.settings.general.version", AppVersion);

    /// <summary>Opens the data folder in the file manager (a folder only; a file is never opened).</summary>
    [RelayCommand]
    void OpenDataFolder() => OpenFolder(_svc.Root);

    /// <summary>Opens the per-user folder that holds app-config.json.</summary>
    [RelayCommand]
    void OpenProfileFolder()
    {
        if (_svc.ProfileDirectory is not { } profile) { SetStatus(_s.Get("ui.settings.general.noProfile"), true); return; }
        if (!Directory.Exists(profile)) { SetStatus(_s.Get("ui.settings.where.noProfileYet"), true); return; }
        OpenFolder(profile);
    }

    void OpenFolder(string folder)
    {
        if (_svc.Folders is not { IsSupported: true } opener) { SetStatus(_s.Get("missionOpenUnsupported"), true); return; }
        try { opener.Open(folder); }
        catch (Exception ex) { SetStatus(_s.Format("missionOpenFailed", PmJson.ShortReason(ex)), true); }
    }

    /// <summary>
    /// Another data folder, written to the per-user app-config.json; it is used from the next start. The same checks as the
    /// setup wizard's data step; nothing is moved, copied or deleted.
    /// </summary>
    [RelayCommand]
    async Task ChangeDataFolder()
    {
        if (Host is null || _svc.ProfileDirectory is not { } profile) { SetStatus(_s.Get("ui.settings.general.noProfile"), true); return; }
        if (await Host.PickFolderAsync(_s.Get("ui.settings.general.pickTitle"), _svc.Root) is not { } folder) return;
        // The setup wizard's checks, a path that needs quoting included: nothing is written for a folder that is refused.
        if (SetupWriter.ChoiceProblem(folder) is { } problem) { SetStatus(_s.Get("setup.data.error." + problem), true); return; }
        var target = SetupWriter.Normalize(folder);
        if (string.Equals(target, Path.TrimEndingDirectorySeparator(Path.GetFullPath(_svc.Root)), StringComparison.OrdinalIgnoreCase)) return;
        var (config, error) = AppConfig.Load(profile);
        if (error is not null) { SetStatus(_s.Get("fileRefused.dataFolder"), true); return; }
        try
        {
            config.DataRoot = target;
            config.Save(profile, ConfigFiles.UserConfigAbout(_s, ConfigFiles.GuideIn(target)));
            NextDataRoot = target;
            var text = _s.Format("ui.settings.general.changed", target) + " "
                + _s.Get(SetupWriter.HoldsData(target) ? "ui.settings.general.changedData" : "ui.settings.general.changedEmpty");
            if (SetupWriter.IsInCloudFolder(target, SetupWriter.CloudFolders())) text += " " + _s.Get("setup.data.warnCloud");
            SetStatus(text);
        }
        catch (Exception ex) { SetStatus(_s.Format("languageSaveFailed", PmJson.ShortReason(ex)), true); }
    }

    /// <summary>The data folder app-config.json names for the next start, when it differs from this one.</summary>
    [ObservableProperty] private string? _nextDataRoot;
    public bool HasNextDataRoot => NextDataRoot is not null;
    partial void OnNextDataRootChanged(string? value) => OnPropertyChanged(nameof(HasNextDataRoot));

    /// <summary>
    /// Settings page: the setup wizard again, from the current values. Finish changes only what was changed there; a new
    /// data folder or language applies on the next start, the rest at once (the page shows the files again afterwards).
    /// </summary>
    [RelayCommand]
    async Task RunSetup()
    {
        if (Host is null || _svc.ProfileDirectory is not { } profile) { SetStatus(_s.Get("ui.settings.general.noProfile"), true); return; }
        if (IsSettingsDirty && !await Host.ConfirmAsync(_s.Get("settingsUnsaved"), _s.Get("settingsUnsavedCaption"))) return;
        var prefill = SetupWriter.Current(AppConfig.Load(profile).Config.Language, _svc.Root);
        var promptsRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(_svc.Prompts.Directory));
        var dialog = new SetupViewModel(SetupViewModel.Services.Create(profile, _svc.Providers, _settings, promptsRoot), _s, prefill, rerun: true);
        if (await Host.ShowSetupAsync(dialog) is not { } outcome) return;
        ResetSettingsForm(reloadFile: true);
        LoadMailRules();
        Reload();
        if (!string.Equals(Path.GetFullPath(outcome.DataRoot), Path.GetFullPath(_svc.Root), StringComparison.OrdinalIgnoreCase)) NextDataRoot = outcome.DataRoot;
        SetStatus(_s.Format("setup.rerunDone", outcome.DataRoot));
    }

    // ------------------------------------------------------------------ starting work: the shell

    PaneShell? _paneShell = PaneShell.Pwsh;

    /// <summary>The missing-shell text for a shell setting (the same lines the terminal check shows).</summary>
    string ShellMissingFor(string shell) => _s.Get(TerminalShell.Normalize(shell) switch
    {
        TerminalShell.Pwsh => "setup.terminal.pwshMissing",
        TerminalShell.WindowsPowerShell => "setup.terminal.powershellMissing",
        _ => "setup.terminal.noShell",
    });

    /// <summary>Set when the saved shell cannot be found: opening and starting are disabled and this says why.</summary>
    [ObservableProperty] private string? _shellMissingText;
    public bool ShellMissing => ShellMissingText is not null;
    partial void OnShellMissingTextChanged(string? value) => OnPropertyChanged(nameof(ShellMissing));

    void LoadShell()
    {
        Terminal.Shell = TerminalShell.Normalize(_settings.Shell);
        RefreshPaneShell();
    }

    /// <summary>The shell the board opens panes with: the saved one, looked up on PATH (again after "check again").</summary>
    void RefreshPaneShell()
    {
        _paneShell = TerminalShell.Resolve(_settings.Shell, ShellOnPath);
        ShellMissingText = _paneShell is null ? ShellMissingFor(_settings.Shell) : null;
        UpdateButtons();
    }

    // ------------------------------------------------------------------ where launches open (next to the layout on Active and To start)

    /// <summary>
    /// The "openIn" setting: a new window, the last used window, or its focused pane. It is chosen on the board, not in the
    /// settings form, and saved to settings.json as soon as it changes, so the settings page never counts it as unsaved.
    /// </summary>
    [ObservableProperty] private string _openIn = TerminalOpenIn.New;

    public bool OpenInNew { get => OpenIn == TerminalOpenIn.New; set { if (value) OpenIn = TerminalOpenIn.New; } }
    public bool OpenInWindow { get => OpenIn == TerminalOpenIn.Window; set { if (value) OpenIn = TerminalOpenIn.Window; } }
    public bool OpenInPane { get => OpenIn == TerminalOpenIn.Pane; set { if (value) OpenIn = TerminalOpenIn.Pane; } }

    /// <summary>The layout does not apply when every new pane splits the focused one.</summary>
    public bool CanChooseLayout => OpenIn != TerminalOpenIn.Pane;

    partial void OnOpenInChanged(string value)
    {
        foreach (var name in new[] { nameof(OpenInNew), nameof(OpenInWindow), nameof(OpenInPane), nameof(CanChooseLayout) }) OnPropertyChanged(name);
        if (value == _settings.OpenIn) return;
        // It applies at once, also when it cannot be saved; a file that could not be read at start is never overwritten.
        _settings.OpenIn = value;
        if (_settings.LoadError is not null && File.Exists(SettingsPath)) { SetStatus(_s.Get("fileRefused.settings"), true); return; }
        try { _settings.Save(_svc.Root, ConfigFiles.SettingsAbout(_s, Guide)); }
        catch (Exception ex) { SetStatus(_s.Format("settingsSaveFailed", PmJson.ShortReason(ex)), true); }
    }

    // ------------------------------------------------------------------ mail readiness

    /// <summary>Why mail cannot be fetched now (the first unmet condition), or null.</summary>
    string? MailBlocker() =>
        MailReadiness.Blocker(_rules.Mail, _rules.Tools is not null, ClaudeInstalled, Mail.Status) is { } code ? _s.Format("ui.mailBlock." + code, _rules.Mail.Server) : null;

    // ------------------------------------------------------------------ categories

    CategoriesEditorViewModel? _categories;

    /// <summary>The categories section (the rules file).</summary>
    public CategoriesEditorViewModel Categories => _categories ??= new CategoriesEditorViewModel(_s, UpdateDirty)
    {
        PickFolder = (title, start) => Host?.PickFolderAsync(title, start) ?? Task.FromResult<string?>(null),
    };
}
