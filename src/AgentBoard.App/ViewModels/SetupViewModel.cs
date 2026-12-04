using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.App.ViewModels;

/// <summary>A tool the setup wizard lists: its id, name, whether it was detected and the executable found (if any).</summary>
public sealed record SetupTool(string Id, string Name, bool Detected, string? Executable);

/// <summary>What the wizard ended with: the data folder and language it saved, and the paths it wrote and kept.</summary>
public sealed record SetupOutcome(string DataRoot, string Language, SetupResult Files);

/// <summary>One entry of the wizard's step list.</summary>
public sealed partial class SetupStep(int index, string id, string title, bool optional) : ObservableObject
{
    public int Index { get; } = index;
    public string Id { get; } = id;
    public string Title { get; } = title;
    public bool IsOptional { get; } = optional;
    public string Number { get; } = (index + 1).ToString(CultureInfo.InvariantCulture);

    [ObservableProperty] private bool _isCurrent;
    [ObservableProperty] private bool _isDone;
    [ObservableProperty] private bool _isSkipped;

    /// <summary>The "optional" caption, unless the step shows "skipped".</summary>
    public bool ShowOptional => IsOptional && !IsSkipped;

    partial void OnIsSkippedChanged(bool value) => OnPropertyChanged(nameof(ShowOptional));
}

/// <summary>One tool on the tools step: detected or not, and the user's switch (an undetected tool stays off).</summary>
public sealed partial class SetupToolRow : ToolTagged
{
    readonly Action<SetupToolRow> _changed;
    readonly bool _ready;

    public SetupToolRow(SetupTool tool, bool enabled, Action<SetupToolRow> changed) : base(tool.Id)
    {
        _changed = changed;
        Name = tool.Name;
        Detected = tool.Detected;
        PathText = tool.Executable ?? "";
        Enabled = enabled && tool.Detected;
        _ready = true;
    }

    public string Id => ToolId;
    public string Name { get; }
    public bool Detected { get; }
    public string PathText { get; }
    public bool HasPath => PathText.Length > 0;

    [ObservableProperty] private bool _enabled;

    partial void OnEnabledChanged(bool value)
    {
        if (value && !Detected) { Enabled = false; return; }
        if (_ready) _changed(this);
    }
}

/// <summary>One line of the summary: what Finish does with a path, what the file is for, and what goes into it.</summary>
public sealed record SetupSummaryItem(string Action, string Path, string Detail, bool IsWritten, string Purpose = "")
{
    public bool HasDetail => Detail.Length > 0;
    public bool HasPurpose => Purpose.Length > 0;
}

/// <summary>
/// The setup wizard: language, data folder, Claude Code, agent tools, terminal, mail, ticket pattern, a first category and
/// a summary. Back and Next keep every value; Skip (optional steps only) clears that step and leaves it out. Nothing is
/// written before Finish, which hands the choices to <see cref="SetupWriter"/>; Cancel writes nothing. The Claude Code,
/// terminal, mail and ticket parts are the same view models (and controls) the settings page uses. A run-again starts
/// from the current values and Finish writes only what the user changed. <see cref="Result"/> completes with the
/// outcome, or null when cancelled.
/// </summary>
public sealed partial class SetupViewModel : ObservableObject
{
    /// <summary>
    /// What the wizard works with. <paramref name="CheckClaude"/> runs "claude --version" and "claude auth status";
    /// <paramref name="CheckConnector"/> is the full connector check of a server; <paramref name="OnPath"/> says whether a
    /// command is on PATH (nothing is launched). <paramref name="PickFolder"/> (title, start folder) may be set by the window.
    /// <paramref name="PromptsRoot"/> is the Prompts folder next to the exe (the guide template of each language; null: no guide).
    /// <paramref name="SuggestedDataRoot"/> is the data folder a first run starts with (null: Documents\AgentBoard).
    /// </summary>
    public sealed record Services(
        string ProfileDirectory,
        string DocumentsFolder,
        Func<IReadOnlyList<SetupTool>> DetectTools,
        Func<CancellationToken, Task<ClaudeCheck>> CheckClaude,
        Func<string, DateTime, CancellationToken, Task<ConnectorStatus>> CheckConnector,
        Func<string, bool> OnPath,
        Func<DateTime> Clock,
        Func<string, string?, Task<string?>>? PickFolder = null,
        string? PromptsRoot = null,
        string? SuggestedDataRoot = null)
    {
        /// <summary>The real services: the providers' detection (with the overrides of <paramref name="settings"/>), the claude commands and PATH.</summary>
        public static Services Create(string profileDirectory, ProviderRegistry providers, AppSettings? settings = null, string? promptsRoot = null)
        {
            var claude = settings?.For(ToolIds.Claude).ExecutableOverride ?? ClaudeProvider.DefaultExecutable;
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            // Documents only when no session would be refused there and OneDrive does not sync it (see SetupWriter.SuggestedRoot).
            var suggested = SetupWriter.SuggestedRoot(documents, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Path.GetPathRoot(Environment.SystemDirectory) is { Length: > 0 } drive ? drive : @"C:\", SetupWriter.CloudFolders());
            return new Services(
                profileDirectory,
                documents,
                () => providers.All.Select(p =>
                {
                    var d = p.Detect(settings?.For(p.Id).ExecutableOverride);
                    return new SetupTool(p.Id, p.DisplayName, d.Detected, d.OverrideExists ? d.OverridePath : d.FoundExecutable);
                }).ToList(),
                ct => new ClaudeSignInChecker(new ProcessCommandRunner()).CheckAsync(claude, ct),
                (server, now, ct) => new ConnectorChecker(new ProcessCommandRunner()).CheckAsync(claude, server, now, ct),
                name => ExecutableLocator.FindOnPath(name) is not null,
                () => DateTime.Now,
                null,
                promptsRoot ?? Path.Combine(AppContext.BaseDirectory, "Prompts"),
                suggested);
        }

        /// <summary>
        /// Canned answers for screenshots: Claude Code and Codex found and signed in, Gmail connected (or <paramref name="mail"/>,
        /// with the sign-in it implies), wt and pwsh on PATH. Nothing is run.
        /// </summary>
        public static Services ForScreenshots(string profileDirectory, string documentsFolder, ConnectorStatus? mail = null) => new(
            profileDirectory,
            documentsFolder,
            () =>
            [
                new SetupTool(ToolIds.Claude, "Claude Code", true, @"C:\Users\you\.local\bin\claude.exe"),
                new SetupTool(ToolIds.Codex, "Codex", true, null),
                new SetupTool(ToolIds.Antigravity, "Antigravity (agy)", false, null),
                new SetupTool(ToolIds.OpenCode, "OpenCode", false, null),
            ],
            _ => Task.FromResult(SignInOf(mail)),
            (_, now, _) => Task.FromResult(mail ?? new ConnectorStatus(ConnectorState.Connected, "claude.ai", "2.1.0", now, null)),
            name => name != TerminalShell.WindowsPowerShell,
            () => DateTime.Now);

        /// <summary>The sign-in state a connector state implies (canned checks only).</summary>
        public static ClaudeCheck SignInOf(ConnectorStatus? mail) => mail?.State switch
        {
            ConnectorState.ClaudeNotFound => new ClaudeCheck(ClaudeSignIn.NotFound, null, null, null),
            ConnectorState.NotSignedIn => new ClaudeCheck(ClaudeSignIn.SignedOut, "2.1.0", null, null),
            _ => new ClaudeCheck(ClaudeSignIn.SignedIn, "2.1.0", "claude.ai", null),
        };
    }

    public const string StepLanguage = "language";
    public const string StepData = "data";
    public const string StepClaude = "claude";
    public const string StepTools = "tools";
    public const string StepTerminal = "terminal";
    public const string StepMail = "mail";
    public const string StepTicket = "ticket";
    public const string StepCategories = "categories";
    public const string StepSummary = "summary";

    static readonly string[] StepIds = [StepLanguage, StepData, StepClaude, StepTools, StepTerminal, StepMail, StepTicket, StepCategories, StepSummary];
    static readonly string[] OptionalSteps = [StepMail, StepTicket, StepCategories];

    // Steps whose values go into settings.json (kept as it is when the data folder already has one, unless this is a run-again on it).
    static readonly string[] SettingsSteps = [StepTools, StepTerminal, StepMail, StepTicket];

    readonly Services _svc;
    readonly Strings _s;
    readonly CancellationTokenSource _cts = new();
    readonly TaskCompletionSource<SetupOutcome?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Dictionary<string, bool> _toolChoice = new(StringComparer.OrdinalIgnoreCase);
    readonly bool _rerun;
    readonly SetupChoices? _baseline;
    string _defaultToolId;
    bool _updatingTools;
    bool _clearing;
    bool _settingsExist;
    bool _rulesExist;

    /// <summary>
    /// A first run starts from <paramref name="prefill"/> (or the defaults). With <paramref name="rerun"/> the prefill is the
    /// current state of the files, and Finish writes only what differs from it.
    /// </summary>
    public SetupViewModel(Services services, Strings strings, SetupChoices? prefill = null, bool rerun = false)
    {
        _svc = services;
        _s = strings;
        _rerun = rerun;
        PickFolder = services.PickFolder;
        Steps = StepIds.Select((id, i) => new SetupStep(i, id, _s.Get("setup.steps." + id), OptionalSteps.Contains(id))).ToList();
        ClaudeStatus = new ClaudeStatusViewModel(_s, services.CheckClaude, _cts.Token);
        Terminal = new TerminalStatusViewModel(_s, services.OnPath, UpdateNavigation);
        Mail = new MailFormViewModel(_s, (server, ct) => services.CheckConnector(server, services.Clock(), ct), MailChanged, services.Clock, _cts.Token);
        Ticket = new TicketFormViewModel(_s, TicketChanged);

        // A re-run starts from the current values; a first run from the defaults (the suggested data folder).
        var p = prefill ?? new SetupChoices();
        Language = UiLanguage.Normalize(p.Language);
        DataRoot = p.DataRoot.Trim().Length > 0 ? p.DataRoot.Trim() : services.SuggestedDataRoot ?? SetupWriter.DefaultRoot(services.DocumentsFolder);
        foreach (var (tool, on) in p.Tools) _toolChoice[tool] = on;
        _defaultToolId = p.DefaultTool;
        Terminal.Shell = TerminalShell.Normalize(p.Shell);
        if (p.Mail is { } mail)
        {
            Mail.Enabled = mail.Enabled;
            Mail.Query = mail.Query;
            Mail.Days = Math.Clamp(mail.Days, 1, MailSettings.MaxDays);
            Mail.Server = mail.Server;
        }
        if (p.Ticket is { } ticket)
        {
            Ticket.Pattern = ticket.Pattern;
            Ticket.Example = ticket.Example;
        }
        if (p.Category is { } category)
        {
            CategoryName = category.Name;
            CategoryDescription = category.Description;
            FolderLabel = category.FolderLabel;
            FolderPath = category.FolderPath;
        }

        LoadTools();
        // What a run-again started from, as Finish would write it: anything that differs later is the user's change.
        _baseline = rerun ? BuildChoices() : null;
        UpdateData();
        UpdateNavigation();
    }

    /// <summary>Opens a folder picker (title, start folder) and returns the chosen folder; the window sets it when the services have none.</summary>
    public Func<string, string?, Task<string?>>? PickFolder { get; set; }

    /// <summary>Completes once: with the outcome after Finish, or null after Cancel.</summary>
    public Task<SetupOutcome?> Result => _result.Task;

    public IReadOnlyList<SetupStep> Steps { get; }

    /// <summary>The shared parts (the settings page shows the same view models with the same controls).</summary>
    public ClaudeStatusViewModel ClaudeStatus { get; }
    public TerminalStatusViewModel Terminal { get; }
    public MailFormViewModel Mail { get; }
    public TicketFormViewModel Ticket { get; }

    /// <summary>True for "Run setup again" (started from the current values).</summary>
    public bool IsRerun => _rerun;

    [ObservableProperty] private int _currentIndex;
    [ObservableProperty] private string _finishError = "";

    public SetupStep CurrentStep => Steps[CurrentIndex];
    public string StepTitle => CurrentStep.Title;
    public string StepPosition => _s.Format("setup.position", CurrentIndex + 1, Steps.Count);
    public bool CanBack => CurrentIndex > 0 && !IsFinished;
    public bool IsOptional => CurrentStep.IsOptional;
    public bool IsLast => CurrentIndex == Steps.Count - 1;
    public bool CanNext => !IsLast && !IsFinished && StepError(CurrentStep.Id) is null;
    public bool CanFinish => IsLast && !IsFinished && Steps.All(s => StepError(s.Id) is null);
    public bool CanSkip => IsOptional && !IsFinished;
    public bool IsFinished => _result.Task.IsCompleted;
    public bool HasFinishError => FinishError.Length > 0;

    public bool IsLanguageStep => CurrentStep.Id == StepLanguage;
    public bool IsDataStep => CurrentStep.Id == StepData;
    public bool IsClaudeStep => CurrentStep.Id == StepClaude;
    public bool IsToolsStep => CurrentStep.Id == StepTools;
    public bool IsTerminalStep => CurrentStep.Id == StepTerminal;
    public bool IsMailStep => CurrentStep.Id == StepMail;
    public bool IsTicketStep => CurrentStep.Id == StepTicket;
    public bool IsCategoriesStep => CurrentStep.Id == StepCategories;
    public bool IsSummaryStep => CurrentStep.Id == StepSummary;

    /// <summary>A run-again on the data folder it started from: the files there get the changes instead of being kept as they are.</summary>
    bool EditsExisting => _baseline is not null && SetupWriter.RootProblem(DataRoot) is null
        && string.Equals(SetupWriter.Normalize(DataRoot), SetupWriter.Normalize(_baseline.DataRoot), StringComparison.OrdinalIgnoreCase);

    /// <summary>The settings steps' choices are written (no settings.json yet, or a run-again on this folder).</summary>
    bool WritesSettings => !_settingsExist || EditsExisting;

    /// <summary>The data folder already has settings.json (or a rules file): this step's choices are not written.</summary>
    public bool ShowSettingsKept => _settingsExist && !EditsExisting && SettingsSteps.Contains(CurrentStep.Id);
    public bool ShowRulesKept => _rulesExist && CurrentStep.Id == StepCategories;

    /// <summary>Why the rules file stays as it is: a first run keeps it whole; a run-again adds the category only when it is new.</summary>
    public string RulesKeptText => EditsExisting ? _s.Get("setup.keptRulesRerun") : _s.Get("setup.keptRules");

    /// <summary>The index of a step id (StepLanguage ... StepSummary), or -1.</summary>
    public static int IndexOf(string stepId) => Array.IndexOf(StepIds, stepId);

    /// <summary>Shows a step directly (screenshots, tests); the steps before it count as done. Runs the step's checks like Next does.</summary>
    public void GoTo(int index)
    {
        CurrentIndex = Math.Clamp(index, 0, Steps.Count - 1);
        Enter();
    }

    partial void OnCurrentIndexChanged(int value) => UpdateNavigation();
    partial void OnFinishErrorChanged(string value) => OnPropertyChanged(nameof(HasFinishError));

    [RelayCommand(CanExecute = nameof(CanNext))]
    void Next()
    {
        if (!CanNext) return;
        CurrentIndex++;
        Enter();
    }

    [RelayCommand(CanExecute = nameof(CanBack))]
    void Back()
    {
        if (!CanBack) return;
        CurrentIndex--;
        Enter();
    }

    /// <summary>Optional steps only: clears the step's values, marks it skipped (left out by Finish) and moves on.</summary>
    [RelayCommand(CanExecute = nameof(CanSkip))]
    void Skip()
    {
        if (!CanSkip) return;
        var step = CurrentStep;
        ClearStep(step.Id);
        step.IsSkipped = true;
        CurrentIndex++;
        Enter();
    }

    /// <summary>Writes nothing; the result is null.</summary>
    [RelayCommand]
    public void Cancel()
    {
        if (IsFinished) return;
        _cts.Cancel();
        _result.TrySetResult(null);
        UpdateNavigation();
    }

    [RelayCommand(CanExecute = nameof(CanFinish))]
    void Finish()
    {
        if (!CanFinish) return;
        FinishError = "";
        var choices = BuildChoices();
        SetupResult files;
        try
        {
            var notes = Notes(choices);
            // A per-user file that cannot be read is never overwritten; say so before anything is written.
            if (SetupWriter.Plan(choices, _svc.ProfileDirectory, notes, _baseline).Any(i => i.Kind == SetupItemKind.UserConfig && i.Action != SetupAction.Keep)
                && AppConfig.Load(_svc.ProfileDirectory).Error is { } broken)
            {
                FinishError = _s.Format("setup.userConfigBroken", AppConfig.PathIn(_svc.ProfileDirectory), broken);
                return;
            }
            files = SetupWriter.Apply(choices, _svc.ProfileDirectory, notes, _baseline);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            FinishError = _s.Format("setup.finishFailed", PmJson.ShortReason(ex));
            return;
        }
        _cts.Cancel();
        _result.TrySetResult(new SetupOutcome(choices.DataRoot, choices.Language, files));
        UpdateNavigation();
    }

    /// <summary>The "_about" notes and the folder guide in the chosen language.</summary>
    SetupNotes Notes(SetupChoices choices) =>
        ConfigFiles.Notes(UiLanguage.Resolve(choices.Language, CultureInfo.CurrentUICulture), _svc.PromptsRoot, _svc.ProfileDirectory, choices.DataRoot);

    /// <summary>What a step needs when it is shown: the checks run the first time, the terminal and tools are looked up again, the summary is built.</summary>
    void Enter()
    {
        switch (CurrentStep.Id)
        {
            case StepClaude when ClaudeStatus.Result is null && !ClaudeStatus.IsChecking: _ = ClaudeStatus.CheckAsync(); break;
            case StepTools: LoadTools(); break;
            case StepTerminal: Terminal.Check(); break;
            case StepMail when Mail.Status is null && !Mail.IsChecking: _ = Mail.CheckAsync(); break;
            case StepSummary: BuildSummary(); break;
        }
    }

    void UpdateNavigation()
    {
        foreach (var step in Steps)
        {
            step.IsCurrent = step.Index == CurrentIndex;
            step.IsDone = step.Index < CurrentIndex;
        }
        Raise(nameof(CurrentStep), nameof(StepTitle), nameof(StepPosition), nameof(CanBack), nameof(IsOptional), nameof(IsLast), nameof(CanNext),
            nameof(CanFinish), nameof(CanSkip), nameof(IsFinished), nameof(IsLanguageStep), nameof(IsDataStep), nameof(IsClaudeStep), nameof(IsToolsStep),
            nameof(IsTerminalStep), nameof(IsMailStep), nameof(IsTicketStep), nameof(IsCategoriesStep), nameof(IsSummaryStep), nameof(ShowSettingsKept),
            nameof(ShowRulesKept), nameof(RulesKeptText));
        NextCommand.NotifyCanExecuteChanged();
        BackCommand.NotifyCanExecuteChanged();
        SkipCommand.NotifyCanExecuteChanged();
        FinishCommand.NotifyCanExecuteChanged();
    }

    void Raise(params string[] names)
    {
        foreach (var name in names) OnPropertyChanged(name);
    }

    /// <summary>Why Next cannot leave the step (shown on the step), or null. A step whose file is kept writes nothing, so it never blocks.</summary>
    string? StepError(string id) => id switch
    {
        StepData when DataError.Length > 0 => DataError,
        StepMail when WritesSettings && Mail.Error.Length > 0 => Mail.Error,
        StepTicket when WritesSettings && Ticket.Invalid => Ticket.Text,
        StepCategories when WritesCategory && CategoryError.Length > 0 => CategoryError,
        _ => null,
    };

    /// <summary>The category is written: there is no rules file yet, or a run-again on this folder adds a new one.</summary>
    bool WritesCategory => !_rulesExist
        || EditsExisting && _baseline is not null && SetupWriter.AddsCategory(SetupWriter.Normalize(DataRoot), BuildChoices(), _baseline);

    /// <summary>Any edit on an optional step takes it back from "skipped".</summary>
    void Touched(string stepId)
    {
        if (!_clearing) Steps[IndexOf(stepId)].IsSkipped = false;
    }

    void ClearStep(string id)
    {
        _clearing = true;
        try
        {
            switch (id)
            {
                case StepMail:
                    Mail.Enabled = false;
                    Mail.Query = "";
                    Mail.Days = MailSettings.DefaultDays;
                    break;
                case StepTicket:
                    Ticket.Pattern = "";
                    Ticket.Example = "";
                    Ticket.Test = "";
                    break;
                case StepCategories:
                    CategoryName = "";
                    CategoryDescription = "";
                    FolderLabel = "";
                    FolderPath = "";
                    break;
            }
        }
        finally { _clearing = false; }
    }

    // ---- Language ----

    [ObservableProperty] private string _language = UiLanguage.System;

    public bool LanguageSystem { get => Language == UiLanguage.System; set { if (value) Language = UiLanguage.System; } }
    public bool LanguageChinese { get => Language == UiLanguage.Chinese; set { if (value) Language = UiLanguage.Chinese; } }
    public bool LanguageEnglish { get => Language == UiLanguage.English; set { if (value) Language = UiLanguage.English; } }

    partial void OnLanguageChanged(string value) => Raise(nameof(LanguageSystem), nameof(LanguageChinese), nameof(LanguageEnglish));

    // ---- Data folder ----

    [ObservableProperty] private string _dataRoot = "";
    [ObservableProperty] private string _dataError = "";
    [ObservableProperty] private string _dataStatus = "";
    [ObservableProperty] private string _dataWarning = "";

    public bool HasDataError => DataError.Length > 0;
    public bool HasDataStatus => DataStatus.Length > 0;
    public bool HasDataWarning => DataWarning.Length > 0;

    partial void OnDataRootChanged(string value) => UpdateData();
    partial void OnDataErrorChanged(string value) => OnPropertyChanged(nameof(HasDataError));
    partial void OnDataStatusChanged(string value) => OnPropertyChanged(nameof(HasDataStatus));
    partial void OnDataWarningChanged(string value) => OnPropertyChanged(nameof(HasDataWarning));

    void UpdateData()
    {
        // A path with a space, a quote or a semicolon is refused here: no session could be started from it later.
        var problem = SetupWriter.ChoiceProblem(DataRoot);
        DataError = problem is null ? "" : _s.Get("setup.data.error." + problem);
        if (problem is null)
        {
            var root = SetupWriter.Normalize(DataRoot);
            DataStatus = _s.Get(!Directory.Exists(root) ? "setup.data.statusNew" : SetupWriter.HoldsData(root) ? "setup.data.statusData" : "setup.data.statusEmpty");
            DataWarning = SetupWriter.IsInCloudFolder(root, SetupWriter.CloudFolders()) ? _s.Get("setup.data.warnCloud") : "";
            _settingsExist = File.Exists(AppSettings.PathIn(root));
            _rulesExist = RulesFile.ExistsIn(root);
        }
        else
        {
            DataStatus = "";
            DataWarning = "";
            _settingsExist = _rulesExist = false;
        }
        UpdateNavigation();
    }

    [RelayCommand]
    async Task BrowseData()
    {
        if (PickFolder is null) return;
        var current = DataRoot.Trim();
        var start = SetupWriter.RootProblem(current) is null && Directory.Exists(current) ? current
            : Directory.Exists(_svc.DocumentsFolder) ? _svc.DocumentsFolder : null;
        var folder = await PickFolder(_s.Get("setup.data.browseTitle"), start);
        if (folder is not null) DataRoot = folder;
    }

    // ---- Agent tools ----

    public ObservableCollection<SetupToolRow> ToolRows { get; } = [];
    public ObservableCollection<ToolChoice> DefaultToolChoices { get; } = [];

    [ObservableProperty] private ToolChoice? _defaultTool;

    public bool HasEnabledTool => DefaultToolChoices.Count > 0;

    partial void OnDefaultToolChanged(ToolChoice? value)
    {
        if (!_updatingTools && value is not null) _defaultToolId = value.Id;
    }

    /// <summary>The detected tools; a tool's switch keeps the user's choice, else Claude Code is on when detected.</summary>
    void LoadTools()
    {
        ToolRows.Clear();
        foreach (var tool in _svc.DetectTools())
        {
            var on = _toolChoice.TryGetValue(tool.Id, out var chosen) ? chosen : tool.Id == ToolIds.Claude;
            ToolRows.Add(new SetupToolRow(tool, on, ToolToggled));
        }
        UpdateDefaultChoices();
    }

    void ToolToggled(SetupToolRow row)
    {
        _toolChoice[row.Id] = row.Enabled;
        UpdateDefaultChoices();
    }

    /// <summary>The default tool is one of the enabled tools: the user's choice while it is enabled, else the first.</summary>
    void UpdateDefaultChoices()
    {
        _updatingTools = true;
        try
        {
            DefaultToolChoices.Clear();
            foreach (var row in ToolRows.Where(r => r.Enabled)) DefaultToolChoices.Add(new ToolChoice(row.Id, row.Name));
            DefaultTool = DefaultToolChoices.FirstOrDefault(c => string.Equals(c.Id, _defaultToolId, StringComparison.OrdinalIgnoreCase))
                ?? DefaultToolChoices.FirstOrDefault();
        }
        finally { _updatingTools = false; }
        OnPropertyChanged(nameof(HasEnabledTool));
    }

    // ---- Mail and ticket (shared parts) ----

    void MailChanged()
    {
        Touched(StepMail);
        UpdateNavigation();
    }

    void TicketChanged()
    {
        Touched(StepTicket);
        UpdateNavigation();
    }

    // ---- First category ----

    [ObservableProperty] private string _categoryName = "";
    [ObservableProperty] private string _categoryDescription = "";
    [ObservableProperty] private string _folderLabel = "";
    [ObservableProperty] private string _folderPath = "";

    /// <summary>The category as entered, or null when every field is empty (then no rules file is written).</summary>
    SetupCategory? CategoryDraft =>
        new[] { CategoryName, CategoryDescription, FolderLabel, FolderPath }.All(f => f.Trim().Length == 0) ? null
        : new SetupCategory(CategoryName.Trim(), CategoryDescription.Trim(), FolderLabel.Trim(), FolderPath.Trim());

    public string CategoryError => CategoryDraft is { } draft && SetupWriter.CategoryProblems(draft).FirstOrDefault() is { } code
        ? _s.Get("setup.categories.error." + code) : "";

    public bool HasCategoryError => CategoryError.Length > 0;

    partial void OnCategoryNameChanged(string value) => CategoryChanged();
    partial void OnCategoryDescriptionChanged(string value) => CategoryChanged();
    partial void OnFolderLabelChanged(string value) => CategoryChanged();
    partial void OnFolderPathChanged(string value) => CategoryChanged();

    void CategoryChanged()
    {
        Touched(StepCategories);
        Raise(nameof(CategoryError), nameof(HasCategoryError));
        UpdateNavigation();
    }

    [RelayCommand]
    async Task BrowseFolder()
    {
        if (PickFolder is null) return;
        var current = FolderPath.Trim();
        var folder = await PickFolder(_s.Get("browseTitle"), current.Length > 0 && Path.IsPathFullyQualified(current) && Directory.Exists(current) ? current : null);
        if (folder is not null) FolderPath = folder;
    }

    // ---- Summary and Finish ----

    public ObservableCollection<SetupSummaryItem> SummaryItems { get; } = [];

    /// <summary>
    /// The choices as Finish writes them: a skipped (or empty) optional step gives null. On a run-again an emptied ticket
    /// step is kept as an empty pattern, so that clearing it is a change Finish writes.
    /// </summary>
    public SetupChoices BuildChoices() => new()
    {
        DataRoot = SetupWriter.RootProblem(DataRoot) is null ? SetupWriter.Normalize(DataRoot) : DataRoot.Trim(),
        Language = UiLanguage.Normalize(Language),
        Tools = ToolRows.ToDictionary(r => r.Id, r => r.Enabled, StringComparer.OrdinalIgnoreCase),
        DefaultTool = DefaultTool?.Id ?? ToolIds.Claude,
        Shell = TerminalShell.Normalize(Terminal.Shell),
        Mail = IsSkipped(StepMail) ? null : new SetupMail(Mail.Enabled, Mail.Query.Trim(), Mail.DaysValue ?? MailSettings.DefaultDays, Mail.CheckedServer),
        Ticket = IsSkipped(StepTicket) || (!_rerun && Ticket.Pattern.Trim().Length == 0 && Ticket.Example.Trim().Length == 0) ? null
            : new SetupTicket(Ticket.Pattern, Ticket.Example.Trim()),
        Category = IsSkipped(StepCategories) ? null : CategoryDraft,
    };

    bool IsSkipped(string stepId) => Steps[IndexOf(stepId)].IsSkipped;

    void BuildSummary()
    {
        SummaryItems.Clear();
        if (SetupWriter.RootProblem(DataRoot) is not null) return;
        var choices = BuildChoices();
        foreach (var item in SetupWriter.Plan(choices, _svc.ProfileDirectory, Notes(choices), _baseline))
        {
            var action = _s.Get(item.Action switch
            {
                SetupAction.Create => "setup.summary.create",
                SetupAction.Update => "setup.summary.update",
                _ => "setup.summary.keep",
            });
            SummaryItems.Add(new SetupSummaryItem(action, item.Path, SummaryDetail(item, choices), item.Action != SetupAction.Keep, Purpose(item.Kind)));
        }
    }

    /// <summary>What a file is for, in one line (nothing for the folders).</summary>
    string Purpose(SetupItemKind kind) => kind switch
    {
        SetupItemKind.Settings => _s.Get("setup.summary.purpose.settings"),
        SetupItemKind.Rules => _s.Get("setup.summary.purpose.rules"),
        SetupItemKind.Guide => _s.Get("setup.summary.purpose.guide"),
        SetupItemKind.UserConfig => _s.Get("setup.summary.purpose.userConfig"),
        _ => "",
    };

    string SummaryDetail(SetupItem item, SetupChoices c)
    {
        var keep = item.Action == SetupAction.Keep;
        switch (item.Kind)
        {
            case SetupItemKind.DataFolder:
                return keep ? _s.Get("setup.summary.folderKept") : "";
            case SetupItemKind.Settings:
                if (item.Action == SetupAction.Update) return _s.Format("setup.summary.settingsUpdate", ChangesText(SetupWriter.SettingsChanges(c, _baseline!)));
                if (!keep) return SettingsDetail(c);
                return AppSettings.Load(SetupWriter.Normalize(c.DataRoot)).Error is not null ? _s.Get("setup.summary.settingsUnreadable")
                    : EditsExisting ? _s.Get("setup.summary.settingsUnchanged") : _s.Get("setup.summary.settingsKept");
            case SetupItemKind.Rules:
                if (item.Action == SetupAction.Update) return _s.Format("setup.summary.rulesAdd", c.Category!.Name);
                if (keep) return c.Category is null ? "" : EditsExisting ? _s.Get("setup.summary.rulesUnchanged") : _s.Get("setup.summary.rulesKept");
                var cat = c.Category!;
                return cat.FolderPath.Length > 0 ? _s.Format("setup.summary.rules", cat.Name, cat.FolderLabel, WrapAtSeparators(cat.FolderPath)) : _s.Format("setup.summary.rulesNoFolder", cat.Name);
            case SetupItemKind.UserConfig:
                return keep ? _s.Get("setup.summary.userConfigKept") : _s.Format("setup.summary.userConfig", WrapAtSeparators(c.DataRoot), _s.Get("language." + c.Language));
            default:
                return "";
        }
    }

    /// <summary>
    /// A path inside a wrapping summary line: a zero-width space after each separator lets the line break there, and a word
    /// joiner keeps the drive's colon on the path (otherwise "C:" stays behind and the rest of the path starts the next line).
    /// </summary>
    static string WrapAtSeparators(string path) =>
        path.Replace(":\\", ":\u2060\\", StringComparison.Ordinal).Replace("\\", "\\\u200B", StringComparison.Ordinal);

    /// <summary>The changed parts of settings.json, named as the steps name them.</summary>
    string ChangesText(IReadOnlyList<string> changes) => string.Join(_s.Get("listSeparator"), changes.Select(code => _s.Get(code switch
    {
        SetupWriter.ChangeTools => "setup.steps.tools",
        SetupWriter.ChangeDefaultTool => "ui.settings.defaultToolTitle",
        SetupWriter.ChangeShell => "setup.terminal.shellTitle",
        SetupWriter.ChangeMail => "setup.steps.mail",
        _ => "setup.steps.ticket",
    })));

    string SettingsDetail(SetupChoices c)
    {
        var tools = ToolRows.Where(r => r.Enabled)
            .Select(r => string.Equals(r.Id, c.DefaultTool, StringComparison.OrdinalIgnoreCase) ? _s.Format("setup.summary.defaultTool", r.Name) : r.Name).ToList();
        var toolText = tools.Count > 0 ? string.Join(_s.Get("listSeparator"), tools) : _s.Get("setup.summary.noTools");
        var shell = _s.Get(c.Shell switch
        {
            TerminalShell.Pwsh => "setup.terminal.pwsh",
            TerminalShell.WindowsPowerShell => "setup.terminal.powershell",
            _ => "setup.summary.shellAuto",
        });
        var mail = c.Mail is not { } m ? _s.Get("setup.summary.notSet")
            : m.Enabled ? _s.Format("setup.summary.mailOn", m.Query, m.Days) : _s.Get("setup.summary.mailOff");
        var ticket = c.Ticket is { Pattern.Length: > 0 } t && t.Pattern.Trim().Length > 0 ? t.Pattern : _s.Get("setup.summary.notSet");
        return _s.Format("setup.summary.settings", toolText, shell, mail, ticket);
    }

    /// <summary>Screenshot-only: sample values on the optional steps (a mail query, a ticket pattern with a test text, a category).</summary>
    public void FillSampleForScreenshot()
    {
        Mail.Enabled = true;
        Mail.Query = "from:example.com";
        Ticket.Pattern = @"(?<![A-Za-z0-9])TK-[0-9]{5}(?![0-9])";
        Ticket.Example = "TK-12345";
        Ticket.Test = "[TK-12345] Fix the login page";
        CategoryName = "WEB";
        CategoryDescription = "the public website";
    }
}
