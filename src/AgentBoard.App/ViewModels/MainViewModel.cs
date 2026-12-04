using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.App.ViewModels;

/// <summary>What the view model needs from the window: confirmation prompts, the folder picker and the add-task dialog.</summary>
public interface IUiHost
{
    Task<bool> ConfirmAsync(string message, string caption);
    Task<string?> PickFolderAsync(string title, string? startFolder);

    /// <summary>Shows the add-task dialog; the id of the task it created, or null when it was cancelled.</summary>
    Task<string?> ShowAddTaskAsync(AddTaskViewModel dialog);

    /// <summary>Shows the setup wizard; its outcome, or null when it was cancelled (a host without one cancels).</summary>
    Task<SetupOutcome?> ShowSetupAsync(SetupViewModel dialog) => Task.FromResult<SetupOutcome?>(null);
}

/// <summary>
/// The task board: three task lists, the settings tab, the buttons and their enabled state, and the long
/// operations, which run off the UI thread one at a time.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>
    /// What the view model works with. <paramref name="MissionRunner"/> (the Mission step of the mail fetch, and the detail
    /// panels' "create Mission folder") is skipped when null;
    /// <paramref name="Folders"/> opens a Mission or working folder; <paramref name="ProfileDirectory"/> is where the per-user
    /// app-config.json lives (the language setting is saved there; null: it cannot be saved). <paramref name="MailCheck"/>
    /// (executable, server) and <paramref name="ClaudeCheck"/> (executable) are the token-free checks; null: never run.
    /// </summary>
    public sealed record Services(string Root, bool DryRun, TaskStore Store, ProviderRegistry Providers, ITerminalLauncher Terminal,
        IHeadlessRunner Runner, PromptFiles Prompts, IHeadlessTranscriptRunner? MissionRunner = null, IFolderOpener? Folders = null,
        string? ProfileDirectory = null, Func<string, bool>? ShellExists = null,
        Func<string, string, CancellationToken, Task<ConnectorStatus>>? MailCheck = null,
        Func<string, CancellationToken, Task<ClaudeCheck>>? ClaudeCheck = null)
    {
        /// <summary>The real services; prompts and templates come from Prompts\&lt;language&gt; next to the exe.</summary>
        public static Services Create(string root, bool dryRun, string exeDirectory, string language = UiLanguage.Chinese, string? profileDirectory = null) => new(
            root, dryRun, new TaskStore(root),
            ProviderRegistry.CreateDefault(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), PlatformServices.CreateProcessIdentity(),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
            // In a dry run the launcher only describes the command; nothing is ever started.
            PlatformServices.CreateTerminalLauncher(dryRun),
            new HeadlessClaudeRunner(),
            new PromptFiles(PromptDirectory(exeDirectory, language)),
            new HeadlessTranscriptRunner(),
            PlatformServices.CreateFolderOpener(),
            profileDirectory,
            null,
            // The token-free checks: claude --version, auth status and mcp get (no window, no model call).
            (exe, server, ct) => new ConnectorChecker(new ProcessCommandRunner()).CheckAsync(exe, server, DateTime.Now, ct),
            (exe, ct) => new ClaudeSignInChecker(new ProcessCommandRunner()).CheckAsync(exe, ct));

        /// <summary>Prompts\zh-TW or Prompts\en: the language of everything the models write and of the files made from templates.</summary>
        public static string PromptDirectory(string exeDirectory, string language) =>
            Path.Combine(exeDirectory, "Prompts", UiLanguage.Supported.Contains(language) ? language : UiLanguage.Chinese);
    }

    const int LaunchLockSeconds = 10;
    const int RunningCheckSeconds = 5;

    readonly Services _svc;
    readonly Strings _s;
    AppSettings _settings = AppSettings.CreateDefault();
    List<ToolDetection> _detections = [];
    RunningSessions _running = RunningSessions.Empty;
    CancellationTokenSource? _cts;
    Task? _job;
    DateTime _lockUntil = DateTime.MinValue;
    DateTime _nextRunningCheck = DateTime.Now.AddSeconds(RunningCheckSeconds);
    bool _checkingRunning;
    string _lastWarningKey = "";
    const int FindSessionSeconds = 60;

    public MainViewModel(Services services, Strings strings)
    {
        _svc = services;
        _s = strings;
        // The parts the setup wizard shares; the checks use the Claude Code executable of the saved settings.
        Terminal = new TerminalStatusViewModel(_s, ShellOnPath, UpdateDirty) { Rechecked = RefreshPaneShell };
        Mail = new MailFormViewModel(_s, _svc.MailCheck is { } mailCheck ? (server, ct) => mailCheck(ClaudeExecutable, server, ct) : null, UpdateDirty)
        {
            ShowAdvanced = true,
            StatusChanged = UpdateButtons,
        };
        Ticket = new TicketFormViewModel(_s, UpdateDirty);
        ClaudeStatus = new ClaudeStatusViewModel(_s, _svc.ClaudeCheck is { } claudeCheck ? ct => claudeCheck(ClaudeExecutable, ct) : null);
        var (settings, error) = AppSettings.Load(_svc.Root);
        _settings = settings;
        LoadLanguage();
        LoadTools();
        LoadMailRules();
        ResetSettingsForm(reloadFile: false);
        Reload();
        // An unreadable settings.json is told once: by the file banner (CheckFiles), here only when the banner does not show it.
        var untold = error is not null && !File.Exists(SettingsPath);
        SetStatus(untold
            ? _s.Format("settingsLoadFailed", error)
            : _s.Format("statusLoaded", ActiveRows.Count, PendingRows.Count, DoneRows.Count), untold);
        if (error is null) ShowRunningWarnings();
        if (error is null && RulesWarning() is { } warning) SetStatus(warning, true);
    }

    /// <summary>The mail button's tooltip and the empty To-start page: they name the configured query, or say it is not set up.</summary>
    [ObservableProperty] private string _mailTip = "";
    [ObservableProperty] private string _pendingEmptyText = "";

    RootRules _rules = RootRules.Neutral;

    void LoadMailRules()
    {
        _rules = RootRules.Load(_svc.Root);
        var mail = _rules.Mail;
        MailTip = mail.IsConfigured ? _s.Format("ui.rail.mailTip", mail.Query, mail.Days) : _s.Get("ui.rail.mailTipOff");
        PendingEmptyText = mail.IsConfigured ? _s.Format("ui.pending.emptyText", mail.Query) : _s.Get("ui.pending.emptyTextNoMail");
        _mailTipBase = MailTip;
        UpdateButtons();
    }

    string _mailTipBase = "";

    /// <summary>What is wrong with the mail and ticket settings (an unusable ticket pattern or server name), or null.</summary>
    string? RulesWarning() =>
        _rules.Tickets.Error is { } why ? _s.Format("ticketPatternInvalid", why)
        : _rules.Mail.IsConfigured && _rules.Tools is null ? _s.Format("mailServerInvalid", _rules.Mail.Server)
        : null;

    public IUiHost? Host { get; set; }
    public Strings Strings => _s;
    public bool DryRun => _svc.DryRun;
    public string WindowTitle => _s.Get(_svc.DryRun ? "titleDryRun" : "title");
    public bool IsBusy => _job is not null;

    /// <summary>Raised on the UI thread after a long operation finished and the status line shows its result.</summary>
    public event EventHandler? JobFinished;

    public ObservableCollection<ActiveRow> ActiveRows { get; } = [];
    public ObservableCollection<PendingRow> PendingRows { get; } = [];
    public ObservableCollection<DoneRow> DoneRows { get; } = [];
    public ObservableCollection<ToolRow> ToolRows { get; } = [];
    public ObservableCollection<string> FolderChoices { get; } = [];
    public ObservableCollection<ToolChoice> StartTools { get; } = [];
    public ObservableCollection<ToolChoice> DefaultToolChoices { get; } = [];
    public ObservableCollection<RecordRow> Records { get; } = [];

    [ObservableProperty] private ActiveRow? _selectedActive;
    [ObservableProperty] private RecordRow? _selectedRecord;
    [ObservableProperty] private string _recordsSubtitle = "";
    [ObservableProperty] private bool _canAddTask;
    /// <summary>The settings page's switch for handing every new session of a task its brief (saved with the other settings).</summary>
    [ObservableProperty] private bool _autoStartBrief;
    [ObservableProperty] private PendingRow? _selectedPending;
    [ObservableProperty] private DoneRow? _selectedDone;
    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private int _activeCount;
    [ObservableProperty] private int _pendingCount;
    [ObservableProperty] private int _doneCount;
    [ObservableProperty] private string _activeSubtitle = "";
    [ObservableProperty] private string _pendingSubtitle = "";
    [ObservableProperty] private string _doneSubtitle = "";
    [ObservableProperty] private string _statusText = " ";
    [ObservableProperty] private bool _statusIsError;
    [ObservableProperty] private bool _layoutGrid = true;
    [ObservableProperty] private bool _layoutTabs;
    [ObservableProperty] private string? _activeCommand;
    [ObservableProperty] private string? _pendingCommand;
    [ObservableProperty] private string? _folderText;
    [ObservableProperty] private ToolChoice? _startTool;
    [ObservableProperty] private ToolChoice? _defaultTool;
    [ObservableProperty] private string? _claudeMissingText;
    [ObservableProperty] private bool _canOpen;
    [ObservableProperty] private bool _canSelectAll;
    [ObservableProperty] private bool _canDoneActive;
    [ObservableProperty] private bool _canSave;
    [ObservableProperty] private bool _canMail;
    /// <summary>"Start" (status only) needs a ticked or selected pending task; "Start and open" also the launch guards.</summary>
    [ObservableProperty] private bool _canStart;
    [ObservableProperty] private bool _canStartOpen;
    [ObservableProperty] private bool _canDonePending;
    [ObservableProperty] private bool _canPickFolder;
    [ObservableProperty] private bool _canRestore;
    [ObservableProperty] private bool _canRefresh;

    /// <summary>The detail panels' "create Mission folder": the mail gate, one job at a time; the tooltip names what is missing.</summary>
    [ObservableProperty] private bool _canCreateMission;
    [ObservableProperty] private string _createMissionTip = "";

    // The pages of the navigation rail (SelectedTab stays the single source, as --tab sets it; the indexes are AppOptions.Tabs).
    public const int RecordsTab = 4;
    public const int DeletedTab = 5;
    public bool IsActivePage { get => SelectedTab == 0; set { if (value) SelectedTab = 0; } }
    public bool IsPendingPage { get => SelectedTab == 1; set { if (value) SelectedTab = 1; } }
    public bool IsDonePage { get => SelectedTab == 2; set { if (value) SelectedTab = 2; } }
    public bool IsSettingsPage { get => SelectedTab == 3; set { if (value) SelectedTab = 3; } }
    public bool IsRecordsPage { get => SelectedTab == RecordsTab; set { if (value) SelectedTab = RecordsTab; } }
    public bool IsDeletedPage { get => SelectedTab == DeletedTab; set { if (value) SelectedTab = DeletedTab; } }

    partial void OnSelectedTabChanged(int value)
    {
        OnPropertyChanged(nameof(IsActivePage));
        OnPropertyChanged(nameof(IsPendingPage));
        OnPropertyChanged(nameof(IsDonePage));
        OnPropertyChanged(nameof(IsSettingsPage));
        OnPropertyChanged(nameof(IsRecordsPage));
        OnPropertyChanged(nameof(IsDeletedPage));
        // The records are read from disk whenever their page is opened (a save may have added one meanwhile).
        if (value == RecordsTab) LoadRecords();
        SeedChoices();
    }

    public bool HasRecords => Records.Count > 0;
    public bool HasRecordSelection => SelectedRecord is not null;

    partial void OnSelectedRecordChanged(RecordRow? value) => OnPropertyChanged(nameof(HasRecordSelection));

    public bool HasActive => _allActive.Count > 0;
    public bool HasPending => _allPending.Count > 0;
    public bool HasDone => _allDone.Count > 0;
    public bool HasActiveSelection => SelectedActive is not null;
    public bool HasPendingSelection => SelectedPending is not null;
    public bool HasDoneSelection => SelectedDone is not null;
    public string RootPath => _svc.Root;

    public bool ShowActiveCommand => ActiveCommand is not null;
    public bool ShowPendingCommand => PendingCommand is not null;
    public bool ClaudeMissing => ClaudeMissingText is not null;

    partial void OnActiveCommandChanged(string? value) => OnPropertyChanged(nameof(ShowActiveCommand));
    partial void OnPendingCommandChanged(string? value) => OnPropertyChanged(nameof(ShowPendingCommand));
    partial void OnClaudeMissingTextChanged(string? value) => OnPropertyChanged(nameof(ClaudeMissing));
    partial void OnSelectedActiveChanged(ActiveRow? value)
    {
        OnPropertyChanged(nameof(HasActiveSelection));
        SeedChoices();
        UpdateButtons();
    }
    partial void OnSelectedDoneChanged(DoneRow? value)
    {
        OnPropertyChanged(nameof(HasDoneSelection));
        UpdateButtons();
    }
    partial void OnFolderTextChanged(string? value) => UpdateButtons();

    partial void OnStartToolChanged(ToolChoice? value)
    {
        // A tool picked for the task is kept in its file at once ("startTool"; the default tool is kept as no field).
        if (!_seeding && value is not null && _choiceTask is { } task)
        {
            var tool = string.Equals(value.Id, _settings.EffectiveDefault(_detections), StringComparison.OrdinalIgnoreCase) ? "" : value.Id;
            if (!string.Equals(tool, task.StartTool, StringComparison.OrdinalIgnoreCase)) UpdateTask(task, t => t.StartTool = tool);
        }
        UpdateButtons();
    }

    partial void OnSelectedPendingChanged(PendingRow? value)
    {
        OnPropertyChanged(nameof(HasPendingSelection));
        SeedChoices();
        UpdateButtons();
    }

    // ------------------------------------------------------------------ the folder and tool of a task to open a new session for

    PmTask? _choiceTask;
    string _choiceFolder = "";
    bool _seeding;

    /// <summary>
    /// The task whose folder and tool the folder box and tool list show (the same controls on both pages): the selected task
    /// on To start, the selected task without a session on Active; none elsewhere.
    /// </summary>
    PmTask? ChoiceTarget => IsPendingPage ? SelectedPending?.Task : IsActivePage && SelectedActive is { State: RunState.NotOpened } row ? row.Task : null;

    /// <summary>
    /// Shows the folder and tool of the task <see cref="ChoiceTarget"/> names: its saved cwd (its candidates in the list) and its
    /// startTool, else the default tool. A folder still being typed for the task shown before is saved first.
    /// </summary>
    void SeedChoices()
    {
        var task = ChoiceTarget;
        if (ReferenceEquals(task, _choiceTask)) return;
        SaveFolderChoice();
        _seeding = true;
        try
        {
            _choiceTask = task;
            _choiceFolder = task?.Cwd ?? "";
            FolderChoices.Clear();
            if (task is not null) foreach (var f in BoardRules.FolderChoices(task)) FolderChoices.Add(f);
            FolderText = _choiceFolder;
            StartTool = ToolFor(task);
        }
        finally { _seeding = false; }
        UpdateButtons();
    }

    /// <summary>
    /// The folder typed or picked in the folder box goes into its task's file (cwd) once it differs from the saved one: when
    /// another task is shown, before a start, a job or a reload, and when the window closes; never on every keystroke.
    /// </summary>
    void SaveFolderChoice()
    {
        var folder = (FolderText ?? "").Trim();
        if (_choiceTask is not { } task || folder == _choiceFolder) return;
        if (UpdateTask(task, t => t.Cwd = folder)) _choiceFolder = folder;
    }

    /// <summary>Re-reads a task file, changes it and saves it; the board's copy gets the change too. False (the status line says why) when it failed.</summary>
    bool UpdateTask(PmTask task, Action<PmTask> change)
    {
        try
        {
            if (_svc.Store.Load(task.Id) is not { } saved)
            {
                SetStatus(_s.Format("choiceSaveFailed", _s.Reason(LaunchReasons.UnknownTask)), true);
                return false;
            }
            change(saved);
            _svc.Store.Save(saved);
            change(task);
            return true;
        }
        catch (Exception ex)
        {
            SetStatus(_s.Format("choiceSaveFailed", PmJson.ShortReason(ex)), true);
            return false;
        }
    }

    /// <summary>The tool a task's new session starts with, as the tool list shows it: its startTool when that one is usable, else the default (null: no tool is usable).</summary>
    ToolChoice? ToolFor(PmTask? task)
    {
        var effective = _settings.EffectiveDefault(_detections);
        return StartTools.FirstOrDefault(t => task is not null && string.Equals(t.Id, task.StartTool, StringComparison.OrdinalIgnoreCase))
            ?? StartTools.FirstOrDefault(t => t.Id == effective);
    }

    // ------------------------------------------------------------------ tools and settings

    IAgentProvider Claude => _svc.Providers.Get(ToolIds.Claude)!;

    ToolDetection DetectionOf(string tool) => _detections.First(d => string.Equals(d.Tool, tool, StringComparison.OrdinalIgnoreCase));

    bool ClaudeInstalled => DetectionOf(ToolIds.Claude).Detected;

    /// <summary>The executable for headless Claude: the override path, else "claude" from PATH.</summary>
    string ClaudeExecutable => _settings.For(ToolIds.Claude).ExecutableOverride ?? ClaudeProvider.DefaultExecutable;

    string ToolName(string tool) => _svc.Providers.Get(tool)?.DisplayName ?? tool;

    void LoadTools()
    {
        _detections = _svc.Providers.All.Select(p => p.Detect(_settings.For(p.Id).ExecutableOverride)).ToList();
        ToolRows.Clear();
        foreach (var p in _svc.Providers.All) ToolRows.Add(new ToolRow(p, DetectionOf(p.Id), _settings.For(p.Id), _s, OnToolRowChanged));
        ClaudeMissingText = ClaudeInstalled ? null : _s.Format("claudeMissing", DetectionOf(ToolIds.Claude).ProfilePath);

        _seeding = true;
        try
        {
            StartTools.Clear();
            foreach (var d in _detections.Where(_settings.IsUsable)) StartTools.Add(new ToolChoice(d.Tool, ToolName(d.Tool)));
            StartTool = ToolFor(_choiceTask);
        }
        finally { _seeding = false; }
        RebuildDefaultChoices(_settings.EffectiveDefault(_detections));
        AutoStartBrief = _settings.AutoStartBrief;
    }

    void OnToolRowChanged()
    {
        RebuildDefaultChoices(DefaultTool?.Id ?? _settings.DefaultTool);
        UpdateDirty();
    }

    partial void OnAutoStartBriefChanged(bool value) => UpdateDirty();
    partial void OnDefaultToolChanged(ToolChoice? value) => UpdateDirty();
    partial void OnSelectedLanguageChanged(Choice? value) => UpdateDirty();

    /// <summary>The default-tool choices are the tools ticked on the settings tab (not yet saved).</summary>
    void RebuildDefaultChoices(string? keep)
    {
        DefaultToolChoices.Clear();
        foreach (var row in ToolRows.Where(r => r.Enabled)) DefaultToolChoices.Add(new ToolChoice(row.Id, row.DisplayName));
        DefaultTool = DefaultToolChoices.FirstOrDefault(t => string.Equals(t.Id, keep, StringComparison.OrdinalIgnoreCase)) ?? DefaultToolChoices.FirstOrDefault();
    }

    [RelayCommand]
    void SaveSettings()
    {
        // Both values end up in the Terminal command line: refuse the whole save while any of them is invalid
        // (each card already shows its error next to the field).
        var invalid = ToolRows.Where(r => !r.IsValid).Select(r => r.DisplayName).ToList();
        if (invalid.Count > 0)
        {
            SetStatus(_s.Format("settingsInvalid", string.Join(_s.Get("listSeparator"), invalid)), true);
            return;
        }
        if (SettingsFormProblem() is { } problem)
        {
            SetStatus(problem, true);
            return;
        }
        // A file that could not be read when the app started is never overwritten: its part is refused, the others still save.
        var refused = new List<string>();
        var guide = Guide;
        if (_settings.LoadError is not null && File.Exists(AppSettings.PathIn(_svc.Root))) refused.Add(_s.Get("fileRefused.settings"));
        else
        {
            ApplySettingsForm();
            foreach (var row in ToolRows)
            {
                var ts = _settings.For(row.Id);
                ts.Enabled = row.Enabled && row.Detected;
                ts.Executable = (row.Executable ?? "").Trim();
                ts.ExtraArguments = (row.ExtraArguments ?? "").Trim();
            }
            if (DefaultTool is not null) _settings.DefaultTool = DefaultTool.Id;
            _settings.AutoStartBrief = AutoStartBrief;
            try { _settings.Save(_svc.Root, ConfigFiles.SettingsAbout(_s, guide)); }
            catch (Exception ex) { SetStatus(_s.Format("settingsSaveFailed", PmJson.ShortReason(ex)), true); return; }
        }
        // The rules file only when the categories section changed (one rolling backup next to it).
        if (Categories.IsDirty)
        {
            if (Categories.LoadError is not null) refused.Add(_s.Format("fileRefused.rules", RulesFileName));
            else
            {
                try { Categories.Save(_svc.Root, ConfigFiles.RulesAbout(_s, guide)); }
                catch (Exception ex) { SetStatus(_s.Format("ui.settings.cat.saveFailed", RulesFileName, PmJson.ShortReason(ex)), true); return; }
            }
        }
        LoadTools();
        LoadMailRules();
        Reload();
        var saved = _s.Format("settingsSaved", AppSettings.PathIn(_svc.Root));
        // The language lives in the per-user app-config.json, which is written only when the choice changed.
        var language = SelectedLanguage?.Value ?? _savedLanguage;
        if (language != _savedLanguage && _svc.ProfileDirectory is { } profile)
        {
            var (config, error) = AppConfig.Load(profile);
            if (error is not null) refused.Add(_s.Get("fileRefused.language"));
            else
            {
                try
                {
                    config.Language = language;
                    config.Save(profile, ConfigFiles.UserConfigAbout(_s, guide));
                    _savedLanguage = language;
                    saved += _s.Get("listSeparator") + _s.Format("languageSaved", SelectedLanguage!.Label);
                }
                catch (Exception ex) { SetStatus(_s.Format("languageSaveFailed", PmJson.ShortReason(ex)), true); return; }
            }
        }
        if (refused.Count > 0)
        {
            // The refused part stays on the page as unsaved; everything else was written.
            CheckFiles();
            SetStatus(string.Join(" ", refused) + " " + _s.Get("fileRefused.restSaved"), true);
            return;
        }
        ResetSettingsForm(reloadFile: false);
        SetStatus(saved);
    }

    // ------------------------------------------------------------------ language

    string _savedLanguage = UiLanguage.System;

    /// <summary>System / Traditional Chinese / English; each language is named in its own language.</summary>
    public ObservableCollection<Choice> LanguageChoices { get; } = [];

    [ObservableProperty] private Choice? _selectedLanguage;

    /// <summary>The saved language setting (read only; nothing is written until the user saves a change).</summary>
    void LoadLanguage()
    {
        _savedLanguage = UiLanguage.System;
        _userConfigError = null;
        if (_svc.ProfileDirectory is { } profile)
        {
            var (config, error) = AppConfig.Load(profile);
            (_savedLanguage, _userConfigError) = (config.Language, error);
        }
        LanguageChoices.Clear();
        LanguageChoices.Add(new Choice(UiLanguage.System, _s.Get("language.system")));
        foreach (var l in UiLanguage.Supported) LanguageChoices.Add(new Choice(l, _s.Get("language." + l)));
        SelectedLanguage = LanguageChoices.FirstOrDefault(c => c.Value == _savedLanguage) ?? LanguageChoices[0];
    }

    IReadOnlyList<IAgentProvider> EnabledProviders() =>
        _svc.Providers.All.Where(p => _settings.IsUsable(DetectionOf(p.Id))).ToList();

    // ------------------------------------------------------------------ board

    /// <summary>Reloads every task from disk, keeping ticks, the selected row of each list and an open note editor.</summary>
    public void Reload()
    {
        SaveFolderChoice();
        // The board moves the selection itself here: the note editor's leave guard stays out of it.
        _reloading = true;
        try { ReloadLists(); }
        finally { _reloading = false; }
        SyncNoteEditor();
        SyncMoveEditor();
    }

    void ReloadLists()
    {
        var all = _svc.Store.LoadAll();
        _running = RunningSessions.Collect(_svc.Providers.All);
        // Each list keeps its own ticks: a task started from To start does not arrive ticked on Active.
        var ticked = ActiveRows.Where(r => r.IsChecked).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var tickedPending = PendingRows.Where(r => r.IsChecked).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var selActive = SelectedActive?.Id;
        var selPending = SelectedPending?.Id;
        var selDone = SelectedDone?.Id;
        var selDeleted = SelectedDeleted?.Id;

        ActiveRows.Clear();
        _allActive.Clear();
        foreach (var t in BoardRules.Active(all))
        {
            var row = new ActiveRow(t, ToolName(t.Session?.Tool ?? ToolIds.Claude), _s, UpdateButtons, MissionFolders.FolderOf(_svc.Root, t));
            row.SetState(BoardRules.StateOf(t, _running, _svc.Providers), _s);
            if (row.CanTick && ticked.Contains(row.Id)) row.IsChecked = true;
            _allActive.Add(row);
        }
        PendingRows.Clear();
        _allPending.Clear();
        foreach (var t in BoardRules.Pending(all))
            _allPending.Add(new PendingRow(t, _s, MissionFolders.FolderOf(_svc.Root, t), UpdateButtons) { IsChecked = tickedPending.Contains(t.Id) });
        DoneRows.Clear();
        _allDone.Clear();
        foreach (var t in BoardRules.Done(all)) _allDone.Add(new DoneRow(t, _s, MissionFolders.FolderOf(_svc.Root, t)));
        DeletedRows.Clear();
        _allDeleted.Clear();
        foreach (var t in BoardRules.Deleted(all)) _allDeleted.Add(new DoneRow(t, _s, MissionFolders.FolderOf(_svc.Root, t)));
        // Each list shows what its page's search matches (a row it hides is unticked), so a reload never shows more.
        ShowMatches();

        SelectedActive = ActiveRows.FirstOrDefault(r => r.Id == selActive);
        SelectedPending = PendingRows.FirstOrDefault(r => r.Id == selPending);
        SelectedDone = DoneRows.FirstOrDefault(r => r.Id == selDone);
        SelectedDeleted = DeletedRows.FirstOrDefault(r => r.Id == selDeleted);
        UpdateCounts();
        UpdateButtons();
    }

    /// <summary>
    /// Re-reads Root\records (read-only), newest first. The record named by <paramref name="select"/> is selected,
    /// else the one selected before, else the newest.
    /// </summary>
    public void LoadRecords(string? select = null)
    {
        var keep = select ?? SelectedRecord?.Path;
        Records.Clear();
        foreach (var r in ShutdownRecords.LoadAll(_svc.Root)) Records.Add(new RecordRow(r, ToolName, _s));
        SelectedRecord = Records.FirstOrDefault(r => string.Equals(r.Path, keep, StringComparison.OrdinalIgnoreCase)) ?? Records.FirstOrDefault();
        RecordsSubtitle = _s.Count("recordsSubtitle", Records.Count);
        OnPropertyChanged(nameof(HasRecords));
    }

    /// <summary>Read problems of the running check (e.g. agy's database) go to the status line once, not on every tick.</summary>
    void ShowRunningWarnings()
    {
        var key = string.Join("|", _running.Warnings.Select(w => w.Tool + w.Warning));
        if (key == _lastWarningKey) return;
        _lastWarningKey = key;
        if (key.Length > 0) SetStatus(WarningText(_running.Warnings), true);
    }

    string WarningText(IEnumerable<(string Tool, string Warning)> warnings) =>
        string.Join(_s.Get("listSeparator"), warnings.Select(w => _s.Format("toolWarning", ToolName(w.Tool), _s.Reason(w.Warning))));

    /// <summary>Selects a row by task id on one of the lists (on the records page: a record by file name, with or without .json); false when there is none (or the page's search hides it).</summary>
    public bool SelectById(string tab, string id)
    {
        switch (tab)
        {
            case "records":
                var record = Records.FirstOrDefault(r => string.Equals(r.FileName, id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileNameWithoutExtension(r.FileName), id, StringComparison.OrdinalIgnoreCase));
                if (record is not null) SelectedRecord = record;
                return record is not null;
            case "pending": SelectedPending = PendingRows.FirstOrDefault(r => r.Id == id); return SelectedPending is not null;
            case "done": SelectedDone = DoneRows.FirstOrDefault(r => r.Id == id); return SelectedDone is not null;
            case "deleted": SelectedDeleted = DeletedRows.FirstOrDefault(r => r.Id == id); return SelectedDeleted is not null;
            default: SelectedActive = ActiveRows.FirstOrDefault(r => r.Id == id); return SelectedActive is not null;
        }
    }

    /// <summary>Called every second by the window: ends the launch lock and checks the running state every 5 s.</summary>
    public async Task TickAsync()
    {
        // Typing in a tool card does not notify the page: compare once a second as well.
        if (IsSettingsPage) UpdateDirty();
        if (_lockUntil != DateTime.MinValue && DateTime.Now >= _lockUntil)
        {
            _lockUntil = DateTime.MinValue;
            UpdateButtons();
        }
        if (DateTime.Now < _nextRunningCheck || _checkingRunning) return;
        _nextRunningCheck = DateTime.Now.AddSeconds(RunningCheckSeconds);
        _checkingRunning = true;
        try
        {
            // Cheap periodic check: only the running / not-running state of the active rows; ticks and selection kept.
            var running = await Task.Run(() => RunningSessions.Collect(_svc.Providers.All));
            var changed = running.Key != _running.Key;
            _running = running;
            if (changed)
            {
                foreach (var row in _allActive) row.SetState(BoardRules.StateOf(row.Task, _running, _svc.Providers), _s);
                UpdateCounts();
                UpdateButtons();
            }
            if (_job is null) ShowRunningWarnings();
        }
        catch (Exception ex) { SetStatus(_s.Format("error", ex.Message), true); }
        finally { _checkingRunning = false; }
    }

    public void UpdateButtons()
    {
        // The folder picker of a launch counts as busy: nothing else may write task files or launch meanwhile.
        var busy = _job is not null || _askingFolders;
        var locked = DateTime.Now < _lockUntil;
        var hasPending = SelectedPending is not null;
        CanOpen = !busy && !locked && ActiveRows.Any(r => r.IsChecked) && _paneShell is not null;
        CanSelectAll = ActiveRows.Any(r => r.CanTick && r.State == RunState.Closed);
        CanDoneActive = !busy && SelectedActive is not null;
        WaitingButtonText = _s.Get(SelectedActive is { IsWaiting: true } ? "ui.active.notWaiting" : "ui.active.waiting");
        CanSave = !busy && ClaudeInstalled;
        var mailBlocked = MailBlocker();
        CanMail = !busy && ClaudeInstalled && mailBlocked is null;
        MailTip = mailBlocked ?? _mailTipBase;
        CanCreateMission = CanMail && _svc.MissionRunner is not null;
        CreateMissionTip = mailBlocked ?? _s.Get("ui.mission.createTip");
        // "Start" only changes the status: it needs no terminal, shell or tool. "Start and open" checks each task's folder and tool itself.
        var startable = hasPending || PendingRows.Any(r => r.IsChecked);
        CanStart = !busy && startable;
        CanStartOpen = !busy && !locked && startable && StartTools.Count > 0 && _paneShell is not null;
        CanDonePending = !busy && hasPending;
        // Not while a job runs: picking writes the task file.
        CanPickFolder = !busy && _choiceTask is not null;
        CanRestore = !busy && SelectedDone is not null;
        CanRestoreDeleted = !busy && SelectedDeleted is not null;
        CanRefresh = !busy;
        // Not while a save or mail fetch runs: they write task files too.
        CanAddTask = !busy;
        CanEditNotes = !busy;
        CanMoveMission = !busy;
    }

    void SetStatus(string text, bool isError = false)
    {
        StatusText = text;
        StatusIsError = isError;
    }

    /// <summary>Navigation badges, page subtitles and the empty states.</summary>
    void UpdateCounts()
    {
        // Every task of the page, whatever its search hides.
        ActiveCount = _allActive.Count;
        PendingCount = _allPending.Count;
        DoneCount = _allDone.Count;
        DeletedCount = _allDeleted.Count;
        ActiveSubtitle = _s.Count("activeSubtitle", ActiveCount, _allActive.Count(r => r.State == RunState.Running));
        PendingSubtitle = _s.Count("pendingSubtitle", PendingCount);
        DoneSubtitle = _s.Count("doneSubtitle", DoneCount);
        DeletedSubtitle = _s.Count("deletedSubtitle", DeletedCount);
        OnPropertyChanged(nameof(HasActive));
        OnPropertyChanged(nameof(HasPending));
        OnPropertyChanged(nameof(HasDone));
        OnPropertyChanged(nameof(HasDeleted));
    }

    // ------------------------------------------------------------------ long operations

    /// <summary>
    /// Runs one operation off the UI thread; afterwards the board is reloaded and the status line shows the result
    /// (Complete-ChildScript). Only one runs at a time; <see cref="CancelJob"/> stops it and kills its child process.
    /// </summary>
    /// <summary>
    /// Progress for a job's status line. On the UI thread's context reports are posted in order, before the job's
    /// final status. Without a context (tests, a headless host) Progress&lt;T&gt; would queue each report on the thread pool,
    /// where a late one could overwrite the final status: there the report runs at once on the reporting thread instead.
    /// </summary>
    static IProgress<T> JobProgress<T>(Action<T> handler) =>
        SynchronizationContext.Current is null ? new ImmediateProgress<T>(handler) : new Progress<T>(handler);

    sealed class ImmediateProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    async Task RunJob<T>(string startText, string failKey, Func<CancellationToken, Task<T>> work, Func<T, (string Text, bool IsError)> finish)
    {
        if (_job is not null) return;
        // Before the job writes task files itself (a save, a mail fetch, a launch).
        SaveFolderChoice();
        var cts = new CancellationTokenSource();
        _cts = cts;
        var job = Task.Run(() => work(cts.Token));
        _job = job;
        OnPropertyChanged(nameof(IsBusy));
        SetStatus(startText);
        UpdateButtons();
        (string Text, bool IsError) result;
        try
        {
            var value = await job;
            Reload();
            result = finish(value);
        }
        catch (OperationCanceledException)
        {
            result = (_s.Get("cancelled"), true);
        }
        catch (Exception ex)
        {
            try { Reload(); } catch (Exception) { }
            result = (_s.Format(failKey, PmJson.ShortReason(ex)), true);
        }
        finally
        {
            _job = null;
            _cts = null;
            cts.Dispose();
            OnPropertyChanged(nameof(IsBusy));
        }
        SetStatus(result.Text, result.IsError);
        UpdateButtons();
        JobFinished?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The window wants to close. True: close now. While a save or mail fetch runs: cancel it (which kills the headless
    /// Claude child and its tree) and call <paramref name="closeAgain"/> once it has wound down, instead of orphaning it.
    /// </summary>
    public bool RequestClose(Action closeAgain)
    {
        SaveFolderChoice();
        if (_job is null) return true;
        if (!_closeRequested)
        {
            _closeRequested = true;
            JobFinished += (_, _) => closeAgain();
            CancelJob();
        }
        return false;
    }

    bool _closeRequested;

    /// <summary>Cancels the running operation; a headless Claude child is killed (with its tree) synchronously.</summary>
    public void CancelJob()
    {
        try { _cts?.Cancel(); }
        catch (ObjectDisposedException) { }
        SetStatus(_s.Get("closingWait"));
    }

    bool CanLaunch => _job is null && !_askingFolders && DateTime.Now >= _lockUntil;

    /// <summary>A launch is asking for the folders of its tasks (see <see cref="OpenTasks"/>): no second launch starts meanwhile.</summary>
    bool _askingFolders;

    /// <summary>Locks the launching buttons for 10 s, so a double click can never launch twice.</summary>
    void LockLaunch()
    {
        _lockUntil = DateTime.Now.AddSeconds(LaunchLockSeconds);
        UpdateButtons();
    }

    [RelayCommand]
    void SelectAllClosed()
    {
        // Only rows known to be closed: a session whose tool cannot tell may be open already.
        foreach (var row in ActiveRows) if (row.CanTick && row.State == RunState.Closed) row.IsChecked = true;
        UpdateButtons();
    }

    /// <summary>
    /// Open selected: the ticked tasks with a session are resumed, the ticked ones without a session (not opened yet) get a
    /// new one with their folder and tool, all in one terminal launch. A session that can never be resumed (it left no
    /// conversation log) is replaced by a new one, and a task without a session and without a folder is asked for one first
    /// (see <see cref="OpenTasks"/>).
    /// </summary>
    [RelayCommand]
    async Task OpenSelected()
    {
        if (!CanLaunch) return;
        var rows = ActiveRows.Where(r => r.IsChecked && r.CanTick).ToList();
        if (rows.Count == 0) { SetStatus(_s.Get("openNothingTicked")); return; }
        await OpenTasks(rows.Where(r => !r.IsNotOpenedState).Select(r => r.Task).ToList(), rows.Where(r => r.IsNotOpenedState).Select(r => r.Task).ToList(),
            rows.ToDictionary(r => r.Id, r => r.Title), onPending: false);
    }

    /// <summary>The tasks the start buttons act on: the ticked rows, else the selected one.</summary>
    List<PendingRow> StartTargets()
    {
        var ticked = PendingRows.Where(r => r.IsChecked).ToList();
        return ticked.Count > 0 ? ticked : SelectedPending is { } row ? [row] : [];
    }

    /// <summary>
    /// Start: the ticked tasks (none ticked: the selected one) become active with the folder and tool they show. Only the
    /// status changes: no terminal, no brief, no session, so it is written in a dry run too (like Mark done). A new session
    /// is opened later from Active ("Open selected"), or at once with "Start and open".
    /// </summary>
    [RelayCommand]
    void Start()
    {
        if (_job is not null || _askingFolders) return;
        var rows = StartTargets();
        if (rows.Count == 0) { SetStatus(_s.Get("startNeedTask")); return; }
        SaveFolderChoice();
        var started = new List<string>();
        var skipped = new List<string>();
        try
        {
            foreach (var row in rows)
            {
                // Read again: the file may have changed since the list was loaded.
                var task = _svc.Store.Load(row.Id);
                var reason = task is null ? LaunchReasons.UnknownTask : !PmStatus.Is(task, PmStatus.Pending) ? LaunchReasons.NotPending : null;
                if (reason is not null) { skipped.Add(_s.Format("reasonDetail", _s.Format("taskName", row.Title), _s.Reason(reason))); continue; }
                task!.Status = PmStatus.Active;
                _svc.Store.Save(task);
                started.Add(_s.Format("taskName", row.Title));
            }
        }
        catch (Exception ex)
        {
            Reload();
            SetStatus(_s.Format("startFailed", PmJson.ShortReason(ex)), true);
            return;
        }
        Reload();
        var text = started.Count > 0 ? _s.Count("startDone", started.Count, string.Join(_s.Get("listSeparator"), started)) : _s.Get("startNothing");
        if (skipped.Count > 0) text += _s.Format("openSkipped", skipped.Count, string.Join(_s.Get("listSeparator"), skipped));
        SetStatus(text, started.Count == 0);
    }

    /// <summary>
    /// Start and open: a new session for each ticked task (none ticked: the selected one), all in one terminal launch; a task
    /// without a folder is asked for one first (see <see cref="OpenTasks"/>).
    /// </summary>
    [RelayCommand]
    Task StartAndOpen()
    {
        if (!CanLaunch) return Task.CompletedTask;
        var rows = StartTargets();
        if (rows.Count == 0) { SetStatus(_s.Get("startNeedTask")); return Task.CompletedTask; }
        return OpenTasks([], rows.Select(r => r.Task).ToList(), rows.ToDictionary(r => r.Id, r => r.Title), onPending: true);
    }

    /// <summary>
    /// What one launch planned and did: the resumes, the new sessions (those of the start tasks in their order, then those of
    /// Replaced: the tasks to resume whose session left no conversation log), their outcomes (null: nothing was launched) and
    /// the command.
    /// </summary>
    sealed record Opening(RestorePlan? Restore, IReadOnlyList<StartPlan> Starts, IReadOnlyList<string> Replaced, IReadOnlyList<StartTaskPlanner.Outcome>? Outcomes, string? Command);

    /// <summary>
    /// One terminal launch in the chosen layout: <paramref name="resumeTasks"/> are resumed as RestorePlanner plans them, every
    /// task of <paramref name="startTasks"/> gets a new session in its folder with its tool (StartTaskPlanner: brief, Mission
    /// folder, autoStartBrief). A task to resume whose session left no conversation log (and is not running) can never be
    /// resumed: it gets a new session the same way, which replaces that one. A start task without a folder is asked for one
    /// first, one task at a time in list order (the folder picker; cancelled: skipped as no-cwd); the folder picked is kept in
    /// its file like one chosen in the folder box. A task that cannot be opened stays as it is and is named with its reason.
    /// In a dry run only the command is shown and nothing changes (a folder picked is only used for the command).
    /// <paramref name="names"/> are the titles the status line names the tasks by.
    /// </summary>
    async Task OpenTasks(List<PmTask> resumeTasks, List<PmTask> startTasks, Dictionary<string, string> names, bool onPending)
    {
        // A folder still being typed for the task shown counts as its folder.
        SaveFolderChoice();
        var picked = new Dictionary<string, string>(StringComparer.Ordinal);
        var ask = startTasks.Where(t => string.IsNullOrWhiteSpace(t.Cwd)).ToList();
        if (Host is { } host && ask.Count > 0)
        {
            _askingFolders = true;
            UpdateButtons();
            try
            {
                foreach (var task in ask)
                {
                    if (await host.PickFolderAsync(_s.Format("browseTitleFor", names[task.Id]), null) is not { Length: > 0 } folder) continue;
                    picked[task.Id] = folder;
                    if (_svc.DryRun) continue;
                    if (!ReferenceEquals(task, _choiceTask)) UpdateTask(task, t => t.Cwd = folder);
                    else
                    {
                        // The task the folder box shows: the box shows the folder, so saving the box later writes nothing stale.
                        FolderText = folder;
                        SaveFolderChoice();
                    }
                }
            }
            finally { _askingFolders = false; }
        }
        LockLaunch();
        var layout = LayoutTabs ? PaneLayout.Tabs : PaneLayout.Grid;
        var target = TerminalOpenIn.TargetOf(OpenIn);
        var settings = _settings;
        var shell = _paneShell;
        IAgentProvider? ProviderFor(PmTask t) => ToolFor(t) is { } tool ? _svc.Providers.Get(tool.Id) : null;
        var starts = startTasks.Select(t => (Task: t, Provider: ProviderFor(t))).ToList();
        // A task to resume whose session turns out to be one that can never be resumed gets its tool as a task without one does.
        var resumes = resumeTasks.ToDictionary(t => t.Id, t => (Task: t, Provider: ProviderFor(t)));
        var resumeIds = resumeTasks.Select(t => t.Id).ToList();
        var waiting = JobProgress<string>(SetStatusText);
        var waitingText = _s.Format("startWaiting", FindSessionSeconds);
        await RunJob(_s.Get(onPending ? "startRunning" : "openRunning"), onPending ? "startFailed" : "openFailed", async ct =>
        {
            // Never without ids: then the planner would take every active task with a session.
            var restore = resumeIds.Count > 0
                ? RestorePlanner.Plan(_svc.Store, resumeIds, layout, _svc.Providers, settings, RunningSessions.Collect(_svc.Providers.All), _svc.Terminal, shell)
                : null;
            // Only this reason: a session that is running is skipped as already-running before its log is looked for.
            var replaced = (restore?.Lines ?? []).Where(l => l.Kind == "SKIP" && l.Detail == LaunchReasons.TranscriptMissing).Select(l => resumes[l.TaskId]).ToList();
            // A task added by hand gets the brief without the mail lines; the command line is the same either way.
            string Brief(PmTask t) => File.ReadAllText(_svc.Prompts.BriefFor(t), System.Text.Encoding.UTF8);
            var plans = starts.Select(s => StartTaskPlanner.Plan(_svc.Store, s.Task.Id, picked.GetValueOrDefault(s.Task.Id), s.Provider, settings,
                    Brief(s.Task), _svc.Terminal, shell: shell))
                .Concat(replaced.Select(s => StartTaskPlanner.Plan(_svc.Store, s.Task.Id, null, s.Provider, settings,
                    Brief(s.Task), _svc.Terminal, shell: shell, replaceSessionId: s.Task.Session?.SessionId)))
                .ToList();
            var replacedIds = replaced.Select(s => s.Task.Id).ToList();
            var resumed = restore?.Panes ?? [];
            var ready = plans.Where(p => p.Error is null).ToList();
            if (restore?.Error is not null || resumed.Count + ready.Count == 0) return new Opening(restore, plans, replacedIds, null, null);
            // The command that would really be started (an existing window only while Windows Terminal runs).
            var command = _svc.Terminal.Describe([.. resumed, .. ready.Select(p => p.Pane!)], layout, target);
            if (_svc.DryRun) return new Opening(restore, plans, replacedIds, null, command);
            // Tools that cannot take a preset id are polled for the new session after launch (about a minute).
            if (ready.Any(p => _svc.Providers.Get(p.Tool) is { Capabilities.PresetSessionId: false })) ((IProgress<string>)waiting).Report(waitingText);
            var outcomes = await StartTaskPlanner.ExecuteAsync(ready, resumed, layout, target, _svc.Store, _svc.Terminal, _svc.Providers,
                TimeSpan.FromSeconds(FindSessionSeconds), TimeSpan.FromSeconds(3), ct);
            return new Opening(restore, plans, replacedIds, outcomes, command);
        }, o => OpenResult(o, startTasks.Select(t => t.Id).ToList(), names, onPending));
    }

    /// <summary>How many were resumed and how many new sessions were opened, then each skipped task with its reason and the new ones left without a session.</summary>
    (string, bool) OpenResult(Opening o, List<string> startIds, Dictionary<string, string> names, bool onPending)
    {
        if (o.Restore?.Error is { } error) return (_s.Format(onPending ? "startFailed" : "openFailed", _s.Reason(error)), true);
        if (_svc.DryRun && o.Command is not null)
        {
            if (onPending) PendingCommand = o.Command;
            else ActiveCommand = o.Command;
        }
        var separator = _s.Get("listSeparator");
        string Name(string id) => _s.Format("taskName", names.TryGetValue(id, out var title) ? title : id);
        var resumed = o.Restore?.Open.Count ?? 0;
        var ready = o.Starts.Where(p => p.Error is null).ToList();
        // The task of each plan in o.Starts. A replaced task is named by its new session (or why that one cannot open), not by the resume.
        var ids = startIds.Concat(o.Replaced).ToList();
        var skipped = (o.Restore?.Lines ?? []).Where(l => l.Kind != "OPEN" && !o.Replaced.Contains(l.TaskId))
            .Select(l => _s.Format("reasonDetail", Name(l.TaskId), _s.Reason(l.Kind == "UNKNOWN" ? "unknown" : l.Detail)))
            .Concat(o.Starts.Select((p, i) => (Plan: p, Id: ids[i])).Where(x => x.Plan.Error is not null)
                .Select(x => _s.Format("reasonDetail", Name(x.Id), _s.Reason(x.Plan.Error))))
            .ToList();
        var text = resumed + ready.Count == 0 ? _s.Get("openNothing")
            : _svc.DryRun ? _s.Format("openDryRun", resumed, ready.Count)
            : ready.Count == 0 ? _s.Format("openDone", resumed)
            : resumed == 0 ? _s.Count("openDoneNew", ready.Count)
            : _s.Format("openDoneBoth", resumed, ready.Count);
        if (skipped.Count > 0) text += _s.Format("openSkipped", skipped.Count, string.Join(separator, skipped));
        // Said apart: these tasks were ticked to be resumed, but got a new session.
        var replaced = o.Starts.Skip(startIds.Count).Where(p => p.Error is null).Select(p => Name(p.Task!.Id)).ToList();
        if (replaced.Count > 0) text += _s.Format(_svc.DryRun ? "openReplacedDryRun" : "openReplaced", string.Join(separator, replaced));
        // A skipped task is shown as an error even when others opened: otherwise it is easily taken for "nothing happened".
        if (o.Outcomes is not { } outcomes) return (text, skipped.Count > 0);
        // A new session that was not found, or could not be told apart, is attached by the next day-end record.
        var unattached = ready.Where((_, i) => outcomes[i].SessionId is null).Select(p => Name(p.Task!.Id)).ToList();
        if (unattached.Count > 0) text += _s.Format("openNotAttached", string.Join(separator, unattached), FindSessionSeconds);
        // Without the brief as first prompt the new sessions wait: say where the briefs are.
        if (ready.Count > 0 && !ready[0].AutoStart) text += _s.Get("openBriefs");
        return (text, unattached.Count > 0 || skipped.Count > 0);
    }

    void SetStatusText(string text) => SetStatus(text);

    [RelayCommand]
    Task Save()
    {
        if (_job is not null || !ClaudeInstalled) return Task.CompletedTask;
        // A dry run never records: the record would hold the sessions really open on this computer.
        if (_svc.DryRun) { SetStatus(_s.Get("saveDryRun")); return Task.CompletedTask; }
        var steps = JobProgress<string>(ShowStep);
        var providers = EnabledProviders();
        var exe = ClaudeExecutable;
        return RunJob(_s.Get("saveRunning"), "saveFailed",
            ct => new SavePipeline(_svc.Runner).RunAsync(_svc.Root, providers, _svc.Prompts, exe, steps, ct),
            r =>
            {
                // The new record is the one the records page shows (selected, on top) when it is opened next.
                LoadRecords(r.RecordPath);
                var skipped = r.Skipped.Count == 0 ? ""
                    : _s.Format("saveSkipped", string.Join(_s.Get("listSeparator"), r.Skipped.Select(k => _s.Format("toolNotRecorded", ToolName(k.Tool), _s.Reason(k.Reason)))));
                if (r.Warnings.Count > 0) skipped += _s.Format("saveWarnings", WarningText(r.Warnings.Select(w => (w.Tool, w.Reason))));
                if (r.SummaryFailure is not null) return (_s.Format("saveSummaryFailed", _s.Reason(r.SummaryFailure)) + skipped, true);
                var kept = r.KeptManual > 0 ? _s.Count("saveKeptManual", r.KeptManual) : "";
                return (_s.Count("saveDone", r.Tasks.Count) + kept + skipped, r.Warnings.Count > 0);
            });
    }

    [RelayCommand]
    async Task FetchMail()
    {
        if (_job is not null || !ClaudeInstalled) return;
        // A dry run never calls Claude Code and never writes tasks or Mission folders from real mail (not even the connector check runs).
        if (_svc.DryRun) { SetStatus(_s.Get("mailDryRun")); return; }
        if (!await MailReadyAsync()) return;
        var progress = JobProgress<MailFetcher.Progress>(p =>
        {
            if (p.Found is int n) SetStatus(_s.Count("mailFound", n));
            else if (p.Step == MailFetcher.StepMission) SetStatus(_s.Format("step.mission", p.Index, p.Total, p.Label));
            else ShowStep(p.Step);
        });
        var exe = ClaudeExecutable;
        await RunJob(_s.Get("mailRunning"), "mailFailed",
            ct => new MailFetcher(_svc.Runner, _svc.MissionRunner).RunAsync(_svc.Root, _svc.Prompts, exe, progress, ct),
            r =>
            {
                LoadMailRules();
                if (r.NotRun == MailFetcher.NotSetUp) return (_s.Get("mailNotSetUp"), true);
                if (r.NotRun == MailFetcher.BadServer) return (_s.Format("mailServerInvalid", _rules.Mail.Server), true);
                if (r.SearchFailed) return (_s.Format("mailFailed", _s.Reason(r.FailReason)), true);
                var text = r.Created > 0 ? _s.Count("mailDone", r.Created) : _s.Get("mailNone");
                var attached = r.Lines.Count(l => l.Action == "attached");
                if (attached > 0) text += _s.Format("mailAttached", attached);
                var replied = r.Lines.Count(l => l.Action == "replied");
                if (replied > 0) text += _s.Format("mailReplied", replied);
                if (r.ClassifyFailure is not null) text += _s.Format("mailClassifyFailed", _s.Reason(r.ClassifyFailure));
                if (r.RepliesFailure is not null) text += _s.Format("mailRepliesFailed", _s.Reason(r.RepliesFailure));
                if (r.MissionsCreated > 0) text += _s.Format("mailMissions", r.MissionsCreated);
                var failures = r.MissionFailures ?? [];
                if (failures.Count > 0)
                    text += _s.Format("mailMissionFailed", string.Join(_s.Get("listSeparator"), failures.Select(f => _s.Format("missionFailure", f.TaskId, _s.Reason(f.Reason)))));
                if (r.TicketTimeout) text += _s.Get("ticketPatternTimeout");
                return (text, failures.Count > 0 || r.TicketTimeout);
            });
    }

    /// <summary>
    /// The gate of a job that reads Gmail (mail, a Mission folder): the switch, the query and a fresh connector check first
    /// (a check that cannot run does not block). False: the status line says what is missing.
    /// </summary>
    async Task<bool> MailReadyAsync()
    {
        if (MailBlocker() is { } blocked) { SetStatus(blocked, true); return false; }
        if (_svc.MailCheck is not null && MailReadiness.IsStale(Mail.Status, DateTime.Now))
        {
            SetStatus(_s.Get("setup.mail.checking"));
            await Mail.CheckAsync();
            if (MailBlocker() is { } now) { SetStatus(now, true); return false; }
        }
        return true;
    }

    /// <summary>
    /// The Mission folder of one mail task that has none (or whose folder is gone), in any state: one headless call through
    /// the Mission builder, behind the mail gate. Only the task's site, mission and timestamp change; a failure leaves nothing.
    /// </summary>
    [RelayCommand]
    async Task CreateMission(MissionView? mission)
    {
        if (_job is not null || !ClaudeInstalled || mission is not { CanCreate: true } || _svc.MissionRunner is not { } runner) return;
        // Like the mail fetch: a dry run never calls Claude Code or writes a Mission folder.
        if (_svc.DryRun) { SetStatus(_s.Get("missionCreateDryRun")); return; }
        if (!await MailReadyAsync()) return;
        var task = _svc.Store.Load(mission.TaskId);
        if (task?.Mail is not { ThreadId.Length: > 0 }) { SetStatus(_s.Format("missionCreateFailed", _s.Reason("unknown-task")), true); return; }
        var title = BoardRules.OneLine(BoardRules.TitleOf(task) ?? _s.Get("untitled"));
        var progress = JobProgress<string>(SetStatusText);
        var step = _s.Format("missionCreating", title);
        var exe = ClaudeExecutable;
        await RunJob(_s.Get("missionRunning"), "missionCreateFailed", ct =>
        {
            progress.Report(step);
            return new MissionBuilder(runner).BuildAsync(_svc.Store, task, _svc.Prompts, exe, DateTime.Now, ct);
        }, outcome =>
        {
            if (outcome.Mission is null) return (_s.Format("missionCreateFailed", _s.Reason(outcome.Failure)), true);
            var text = _s.Count("missionCreated", outcome.Saved, title, outcome.Mission);
            if (outcome.NotSaved > 0) text += _s.Count("missionNotSaved", outcome.NotSaved);
            // A running session was started without --add-dir for this folder: it can read it only when told where it is.
            if (_allActive.FirstOrDefault(r => r.Id == task.Id) is { State: RunState.Running })
                text += _s.Format("missionRunningSession", Path.Combine(_svc.Root, outcome.Mission));
            return (text, false);
        });
    }

    void ShowStep(string step) => SetStatus(_s.Find("step." + step) ?? _s.Format("stepOther", step));

    // ------------------------------------------------------------------ quick actions

    [RelayCommand]
    void Refresh()
    {
        LoadMailRules();
        Reload();
        LoadRecords();
        SetStatus(_s.Format("statusRefreshed", DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)));
    }

    /// <summary>Opens a task's Mission folder in the file manager; only a folder under Root\Mission is ever opened.</summary>
    [RelayCommand]
    void OpenMissionFolder(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return;
        var opener = _svc.Folders;
        if (opener is not { IsSupported: true }) { SetStatus(_s.Get("missionOpenUnsupported"), true); return; }
        try
        {
            var full = Path.GetFullPath(folder);
            var missionRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(MissionFolders.MissionRoot(_svc.Root))) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(missionRoot, StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException(full);
            opener.Open(full);
        }
        catch (Exception ex) { SetStatus(_s.Format("missionOpenFailed", PmJson.ShortReason(ex)), true); }
    }

    /// <summary>Opens an active task's working folder in the file manager: an existing directory only, never a file.</summary>
    [RelayCommand]
    void OpenWorkFolder(ActiveRow? row)
    {
        if (row is null) return;
        var opener = _svc.Folders;
        if (opener is not { IsSupported: true }) { SetStatus(_s.Get("missionOpenUnsupported"), true); return; }
        // Checked again on the click: the folder may have gone since the list was loaded.
        if (IFolderOpener.ExistingDirectory(row.Cwd) is not { } full) { SetStatus(ActiveRow.FolderRefusal(row.Cwd, _s), true); return; }
        try { opener.Open(full); }
        catch (Exception ex) { SetStatus(_s.Format("missionOpenFailed", PmJson.ShortReason(ex)), true); }
    }

    /// <summary>The add-task dialog's view model, on this root's store and rules file.</summary>
    public AddTaskViewModel CreateAddTaskDialog()
    {
        var rules = RootRules.Load(_svc.Root);
        return new(_svc.Store, rules.Config, _s, ticketExample: rules.TicketExample);
    }

    /// <summary>Add task: the dialog writes the new pending task; then the pending page is shown with it selected.</summary>
    [RelayCommand]
    async Task AddTask()
    {
        if (_job is not null || Host is null) return;
        var dialog = CreateAddTaskDialog();
        var id = await Host.ShowAddTaskAsync(dialog);
        if (id is null) return;
        Reload();
        SelectedTab = 1;
        SelectById("pending", id);
        SetStatus(_s.Format("addTaskDone", dialog.CreatedTitle, id));
    }

    [RelayCommand]
    Task MarkDoneActive() => MarkDone(SelectedActive?.Task);

    [RelayCommand]
    Task MarkDonePending() => MarkDone(SelectedPending?.Task);

    async Task MarkDone(PmTask? task)
    {
        if (task is null) { SetStatus(_s.Get("needSelection")); return; }
        var title = BoardRules.TitleOf(task) ?? _s.Get("untitled");
        if (!await MayLeaveNoteAsync(task.Id)) return;
        if (Host is null || !await Host.ConfirmAsync(_s.Format("confirmDone", title), _s.Get("confirmCaption"))) return;
        try { _svc.Store.SetStatus(task.Id, PmStatus.Done); }
        catch (Exception ex) { SetStatus(_s.Format("error", ex.Message), true); return; }
        Reload();
        SetStatus(_s.Format("doneOk", title));
    }

    [RelayCommand]
    async Task Restore()
    {
        var task = SelectedDone?.Task;
        if (task is null) { SetStatus(_s.Get("needSelection")); return; }
        var title = BoardRules.TitleOf(task) ?? _s.Get("untitled");
        var status = BoardRules.RestoreStatus(task);
        var target = _s.Get("statusName." + status);
        if (!await MayLeaveNoteAsync(task.Id)) return;
        if (Host is null || !await Host.ConfirmAsync(_s.Format("confirmRestore", title, target), _s.Get("confirmCaption"))) return;
        try { _svc.Store.SetStatus(task.Id, status); }
        catch (Exception ex) { SetStatus(_s.Format("error", ex.Message), true); return; }
        Reload();
        SetStatus(_s.Format("restoreOk", title, target));
    }

    [RelayCommand]
    async Task Browse()
    {
        if (Host is null) return;
        var current = (FolderText ?? "").Trim();
        var folder = await Host.PickFolderAsync(_s.Get("browseTitle"), current.Length > 0 && Directory.Exists(current) ? current : null);
        if (folder is null) return;
        // A folder picked in the dialog is a choice made: kept in the task's file at once.
        FolderText = folder;
        SaveFolderChoice();
    }

    // ------------------------------------------------------------------ self-test hooks (only used with --dry-run)

    public void TickAllClosed() => SelectAllClosed();

    /// <summary>
    /// Selects the first pending task and ticks the first two, each with the folder and tool it shows (its own; nothing is
    /// typed, so nothing is written before the action runs).
    /// </summary>
    public void PrepareStartSelfTest()
    {
        SelectedTab = 1;
        SelectedPending = PendingRows.FirstOrDefault();
        foreach (var row in PendingRows.Take(2)) row.IsChecked = true;
    }

    /// <summary>--self-test activate: "Start" on the rows <see cref="PrepareStartSelfTest"/> ticks (written for real), then the first of them selected on Active.</summary>
    public void ActivateSelfTest()
    {
        PrepareStartSelfTest();
        var first = PendingRows.FirstOrDefault(r => r.IsChecked)?.Id;
        StartCommand.Execute(null);
        SelectedTab = 0;
        if (first is not null) SelectById("active", first);
    }
}
