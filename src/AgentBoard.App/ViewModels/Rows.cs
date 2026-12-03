using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.App.ViewModels;

/// <summary>Which per-tool accent a tag uses (the styles key on these flags).</summary>
public abstract class ToolTagged(string toolId) : ObservableObject
{
    public string ToolId { get; } = toolId;
    public bool IsClaude => ToolId == ToolIds.Claude;
    public bool IsCodex => ToolId == ToolIds.Codex;
    public bool IsAgy => ToolId == ToolIds.Antigravity;
    public bool IsOpenCode => ToolId == ToolIds.OpenCode;
}

/// <summary>One entry of a Mission folder as a detail panel lists it (folders end with a backslash).</summary>
public sealed record MissionFileItem(string Name, string Size);

/// <summary>
/// A task's Mission folder for the detail panels (one box in every state): its path and what is in it (top level). A mail
/// task (one with a thread) without a folder, or whose recorded folder is gone, offers to make one instead; a task without
/// a thread shows no box. A folder that exists can be moved to another group (the editor's draft lives in the board).
/// </summary>
public sealed partial class MissionView : ObservableObject
{
    const int MaxEntries = 60;

    public MissionView(PmTask task, string? folder, Strings s)
    {
        TaskId = task.Id;
        Folder = folder ?? "";
        Relative = folder is null ? "" : task.Mission.Length > 0 ? task.Mission : folder;
        Group = folder is null ? "" : Path.GetFileName(Path.GetDirectoryName(folder)) ?? "";
        CanCreate = folder is null && task.Mail is { ThreadId.Length: > 0 };
        if (CanCreate) NoneText = MissionFolders.IsValidRelative(task.Mission) ? s.Format("ui.mission.missing", task.Mission) : s.Get("ui.mission.none");
        if (folder is null) return;
        try
        {
            var dir = new DirectoryInfo(folder);
            Files = dir.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(d => new MissionFileItem(d.Name + "\\", ""))
                .Concat(dir.EnumerateFiles().OrderBy(f => f.Name.Equals(MissionFolders.InfoFileName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Select(f => new MissionFileItem(f.Name, SizeText(f.Length))))
                .Take(MaxEntries).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Files = []; }
    }

    public string TaskId { get; }
    public string Folder { get; }

    /// <summary>The folder as the task records it (Mission\site\PRO&lt;n&gt;), shorter to show than the full path.</summary>
    public string Relative { get; }
    public bool HasMission => Folder.Length > 0;
    public IReadOnlyList<MissionFileItem> Files { get; } = [];

    /// <summary>A mail task without a usable folder: the box says so (<see cref="NoneText"/>) and offers to make one.</summary>
    public bool CanCreate { get; }
    public string NoneText { get; } = "";
    public bool ShowBox => HasMission || CanCreate;

    /// <summary>The group (site folder) the Mission folder is in now; '' without one.</summary>
    public string Group { get; }

    /// <summary>"Move to another group" is open on this box: the group box with Move and Cancel shows, the button does not.</summary>
    [ObservableProperty] private bool _isMoving;

    public bool ShowMoveButton => HasMission && !IsMoving;

    partial void OnIsMovingChanged(bool value) => OnPropertyChanged(nameof(ShowMoveButton));

    static string SizeText(long bytes) => bytes switch
    {
        < 1024 => Strings.Current.Format("size.bytes", bytes.ToString(CultureInfo.InvariantCulture)),
        < 1024 * 1024 => Strings.Current.Format("size.kb", (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture)),
        _ => Strings.Current.Format("size.mb", (bytes / 1024.0 / 1024.0).ToString("0.#", CultureInfo.InvariantCulture)),
    };
}

/// <summary>
/// Progress or next step of an active or done task in its detail panel: the text, whether the user wrote it by hand
/// (then a day-end record leaves it alone), and whether it is open in the editor (the draft lives in the board).
/// </summary>
public sealed partial class NoteView : ObservableObject
{
    public NoteView(PmTask task, NoteField field, Strings s)
    {
        TaskId = task.Id;
        TaskTitle = BoardRules.OneLine(BoardRules.TitleOf(task) ?? s.Get("untitled"));
        Field = field;
        Label = s.Get(field == NoteField.Progress ? "ui.common.progress" : "ui.common.next");
        Text = task.NoteOf(field);
        IsManual = task.IsNoteManual(field);
        EditTip = s.Format("ui.note.editTip", Label);
    }

    public string TaskId { get; }
    public string TaskTitle { get; }
    public NoteField Field { get; }
    public string Label { get; }
    public string Text { get; }
    public bool IsManual { get; }
    public string EditTip { get; }

    [ObservableProperty] private bool _isEditing;

    public bool ShowText => !IsEditing && Text.Length > 0;
    public bool ShowEmpty => !IsEditing && Text.Length == 0;
    public bool ShowEditButton => !IsEditing;
    public bool ShowUseSummary => !IsEditing && IsManual;

    partial void OnIsEditingChanged(bool value)
    {
        foreach (var name in new[] { nameof(ShowText), nameof(ShowEmpty), nameof(ShowEditButton), nameof(ShowUseSummary) }) OnPropertyChanged(name);
    }
}

/// <summary>One row of the active list, plus what its detail panel shows.</summary>
public sealed partial class ActiveRow : ToolTagged
{
    readonly Action _tickChanged;

    public ActiveRow(PmTask task, string toolName, Strings s, Action tickChanged, string? missionFolder = null) : base(task.Session?.Tool ?? "")
    {
        _tickChanged = tickChanged;
        Mission = new MissionView(task, missionFolder, s);
        ProgressNote = new NoteView(task, NoteField.Progress, s);
        NextNote = new NoteView(task, NoteField.Next, s);
        Task = task;
        var title = BoardRules.TitleOf(task) ?? s.Get("untitled");
        Title = BoardRules.OneLine(title);
        Next = BoardRules.OneLine(task.Next);
        Folder = BoardRules.ShortFolder(task.Cwd);
        LastActivity = task.Session?.LastActivity ?? "";
        Date = BoardRules.DateOf(task);
        DateDetail = PendingRow.DateDetailOf(task, s, labelled: true);
        WaitingTip = task.IsWaiting ? s.Format("ui.active.waitingSince", task.WaitingSince) : "";
        NewReplyTip = PendingRow.NewReplyTipOf(task, s);
        ToolName = task.Session is null ? "" : toolName;
        FullTitle = title;
        // The working folder's button: only an existing directory opens; otherwise the tooltip says why.
        CanOpenFolder = IFolderOpener.ExistingDirectory(task.Cwd) is not null;
        OpenFolderTip = CanOpenFolder ? s.Get("ui.active.openFolder") : FolderRefusal(task.Cwd, s);
    }

    /// <summary>Why a working folder that is not an existing directory cannot be opened: none recorded, or it no longer exists.</summary>
    public static string FolderRefusal(string cwd, Strings s) =>
        string.IsNullOrWhiteSpace(cwd) ? s.Get("ui.active.noFolder") : s.Format("ui.active.folderMissing", cwd);

    public PmTask Task { get; }
    public MissionView Mission { get; }
    public NoteView ProgressNote { get; }
    public NoteView NextNote { get; }
    public NoteView Note(NoteField field) => field == NoteField.Progress ? ProgressNote : NextNote;
    public string Id => Task.Id;
    public string SessionId => Task.Session?.SessionId ?? "";
    public string Ticket => Task.Ticket;
    public bool HasTicket => Ticket.Length > 0;
    public bool HasTool => ToolName.Length > 0;
    public string Title { get; }
    public string Next { get; }
    public string Folder { get; }
    public string LastActivity { get; }
    public string ToolName { get; }

    /// <summary>The mail date as the pending page shows it: in the list (<see cref="BoardRules.DateOf"/>) and in the detail line.</summary>
    public string Date { get; }
    public string DateDetail { get; }
    public bool HasDateDetail => DateDetail.Length > 0;

    /// <summary>The task waits on someone else: a chip under its state, and "waiting since" with the time.</summary>
    public bool IsWaiting => Task.IsWaiting;
    public string WaitingTip { get; }

    /// <summary>A mail fetch found a new reply in one of the task's threads: a chip under its state, and when in the detail panel.</summary>
    public bool HasNewReply => Task.HasNewReply;
    public string NewReplyTip { get; }

    public string FullTitle { get; }
    public string Cwd => Task.Cwd;
    public bool CanOpenFolder { get; }
    public string OpenFolderTip { get; }
    public string NextText => Task.Next;
    public string LastPrompt => Task.LastPrompt;
    public string SessionName => Task.Session?.Name ?? "";
    public string RecordedAt => Task.RecordedAt;
    public bool HasLastPrompt => LastPrompt.Length > 0;

    [ObservableProperty] private bool _isChecked;
    [ObservableProperty] private bool _canTick;
    [ObservableProperty] private RunState _state;
    [ObservableProperty] private string _stateText = "";

    public bool IsRunningState => State == RunState.Running;
    public bool IsUnknownState => State == RunState.Unknown;

    /// <summary>No session yet: ticked, it gets a new one; its detail panel lets the user set its folder and tool.</summary>
    public bool IsNotOpenedState => State == RunState.NotOpened;

    partial void OnStateChanged(RunState value)
    {
        OnPropertyChanged(nameof(IsRunningState));
        OnPropertyChanged(nameof(IsUnknownState));
        OnPropertyChanged(nameof(IsNotOpenedState));
    }

    partial void OnIsCheckedChanged(bool value)
    {
        // A task whose session is known to be open cannot be ticked.
        if (value && !CanTick) { IsChecked = false; return; }
        _tickChanged();
    }

    /// <summary>Running, closed, unknown when the tool cannot detect running sessions, or not opened yet; shown as a pill with a word.</summary>
    public void SetState(RunState state, Strings s)
    {
        State = state;
        CanTick = BoardRules.CanTick(state);
        StateText = s.Get(state switch
        {
            RunState.Running => "stateRunning",
            RunState.Unknown => "stateUnknown",
            RunState.NotOpened => "stateNotOpened",
            _ => "stateClosed",
        });
        if (!CanTick) IsChecked = false;
    }
}

/// <summary>
/// One row of the pending list, plus what its detail panel shows. A task added by hand has no mail: it shows
/// "added by hand" where the sender would be, its creation date, and its description instead of a mail summary
/// (both, once a mail with its ticket has been attached). Ticked rows are the ones the start buttons act on.
/// </summary>
public sealed partial class PendingRow(PmTask task, Strings s, string? missionFolder = null, Action? tickChanged = null) : ObservableObject
{
    [ObservableProperty] private bool _isChecked;

    partial void OnIsCheckedChanged(bool value) => tickChanged?.Invoke();

    public PmTask Task { get; } = task;
    public MissionView Mission { get; } = new(task, missionFolder, s);
    public string Id => Task.Id;
    public string Ticket => Task.Ticket;
    public bool HasTicket => Ticket.Length > 0;
    public string Title { get; } = BoardRules.OneLine(BoardRules.TitleOf(task) ?? s.Get("untitled"));
    public string Category => Task.Category;
    public bool HasCategory => Category.Length > 0;
    public string Brand => Task.Brand;
    public bool HasBrand => Brand.Length > 0;
    public bool IsManual => Task.IsManual;
    public bool HasMail => Task.Mail is not null;

    /// <summary>The list's date column: the mail date, else the day the task was created.</summary>
    public string Date { get; } = BoardRules.DateOf(task);

    /// <summary>The list's second line: the sender, or "added by hand".</summary>
    public string From { get; } = task.Mail is not null ? BoardRules.OneLine(task.Mail.From) : task.IsManual ? s.Get("manualSource") : "";

    public string Summary => Task.Mail?.Summary ?? "";
    public bool HasSummary => Summary.Length > 0;
    public string Subject { get; } = task.Mail is { Subject.Length: > 0 } m ? m.Subject : BoardRules.TitleOf(task) ?? s.Get("untitled");
    public string FromFull { get; } = task.Mail is not null ? task.Mail.From : task.IsManual ? s.Get("manualSource") : "";

    /// <summary>The detail line's date: the mail date, or "created on" with the creation time.</summary>
    public string DateDetail { get; } = DateDetailOf(task, s);

    /// <summary>
    /// The detail line's date of any page. The other pages pass <paramref name="labelled"/>: there no sender stands beside
    /// it, so the mail date reads "mail received ...", and a task without a date shows nothing.
    /// </summary>
    public static string DateDetailOf(PmTask task, Strings s, bool labelled = false) =>
        task.Mail is not null ? (labelled && task.Mail.Date.Length > 0 ? s.Format("mailReceivedOn", task.Mail.Date) : task.Mail.Date)
        : labelled && task.CreatedAt.Length == 0 ? "" : s.Format("createdOn", task.CreatedAt);

    /// <summary>A mail fetch found a new reply in one of the task's threads: a chip under its ticket, and when in the detail panel.</summary>
    public bool HasNewReply => Task.HasNewReply;
    public string NewReplyTip { get; } = NewReplyTipOf(task, s);

    /// <summary>The new-reply chip's tooltip on every page (the detail panel's chip shows it as its text): when the fetch found it; '' without one.</summary>
    public static string NewReplyTipOf(PmTask task, Strings s) => task.HasNewReply ? s.Format("ui.common.newReplyAt", task.NewReplyAt) : "";

    public string Description => Task.Description;
    public bool HasDescription => Description.Length > 0;
    public bool ShowDescription => IsManual || HasDescription;
    public bool ShowMailSummary => HasMail || !IsManual;
}

/// <summary>A value in a choice list with the text it is shown as.</summary>
public sealed record Choice(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One shutdown record on the records page (date, time, session count) and its sessions.</summary>
public sealed class RecordRow
{
    public RecordRow(ShutdownRecord record, Func<string, string> toolName, Strings s)
    {
        Record = record;
        DateText = record.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        TimeText = record.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
        CountText = s.Count("recordSessions", record.Sessions.Count);
        Header = s.Format("recordHeader", DateText, TimeText);
        FileName = System.IO.Path.GetFileName(record.Path);
        FileText = s.Count("recordFile", record.Sessions.Count, FileName);
        Sessions = record.Sessions.Select(x => new RecordSessionRow(x, toolName(x.Tool), s, record.HasNotes)).ToList();
    }

    public ShutdownRecord Record { get; }
    public string Path => Record.Path;
    public string DateText { get; }
    public string TimeText { get; }
    public string CountText { get; }
    public string Header { get; }
    public string FileName { get; }
    public string FileText { get; }
    public bool HasNotes => Record.HasNotes;
    public bool HasSessions => Sessions.Count > 0;
    public IReadOnlyList<RecordSessionRow> Sessions { get; }
}

/// <summary>One session of a shutdown record: what it was, and its topic / progress / next step when summarised.</summary>
public sealed class RecordSessionRow : ToolTagged
{
    public RecordSessionRow(RecordedSession session, string toolName, Strings s, bool recordHasNotes) : base(session.Tool)
    {
        ToolName = toolName;
        Name = session.Name;
        Cwd = session.Cwd;
        LastActivity = session.LastActivity;
        var status = session.Status.Trim();
        StateText = status.Length == 0 ? "" : s.Find("recordState." + status.ToLowerInvariant()) ?? status;
        IsBusyState = string.Equals(status, "busy", StringComparison.OrdinalIgnoreCase);
        Topic = session.Note?.Topic ?? "";
        Progress = session.Note?.Progress ?? "";
        Next = session.Note?.Next ?? "";
        HasNote = session.Note is not null;
        Title = session.Title.Length > 0 ? session.Title : BoardRules.OneLine(session.FirstPrompt);
        LastPrompt = session.LastPrompt;
        MissingNote = recordHasNotes && !HasNote;
    }

    public string ToolName { get; }
    public string Name { get; }
    public bool HasName => Name.Length > 0;
    public string Cwd { get; }
    public bool HasCwd => Cwd.Length > 0;
    public string LastActivity { get; }
    public bool HasLastActivity => LastActivity.Length > 0;
    public string StateText { get; }
    public bool HasState => StateText.Length > 0;
    public bool IsBusyState { get; }

    public bool HasNote { get; }
    public bool NoNote => !HasNote;
    public string Topic { get; }
    public string Progress { get; }
    public string Next { get; }
    public bool HasTopic => Topic.Length > 0;
    public bool HasProgress => Progress.Length > 0;
    public bool HasNext => Next.Length > 0;

    /// <summary>What the snapshot itself has, shown when there is no note.</summary>
    public string Title { get; }
    public bool HasTitle => Title.Length > 0;
    public string LastPrompt { get; }
    public bool HasLastPrompt => LastPrompt.Length > 0;

    /// <summary>The record has notes, but none for this session (the record-wide banner covers a record without notes).</summary>
    public bool MissingNote { get; }
}

/// <summary>One row of the done list (or of the deleted list, which shows the same), plus what its detail panel shows.</summary>
public sealed class DoneRow(PmTask task, Strings s, string? missionFolder = null)
{
    public PmTask Task { get; } = task;
    public MissionView Mission { get; } = new(task, missionFolder, s);
    public NoteView ProgressNote { get; } = new(task, NoteField.Progress, s);
    public NoteView NextNote { get; } = new(task, NoteField.Next, s);
    public NoteView Note(NoteField field) => field == NoteField.Progress ? ProgressNote : NextNote;
    public string Id => Task.Id;
    public string Ticket => Task.Ticket;
    public bool HasTicket => Ticket.Length > 0;
    public string Title { get; } = BoardRules.OneLine(BoardRules.TitleOf(task) ?? s.Get("untitled"));
    public string Folder => BoardRules.ShortFolder(Task.Cwd);
    public string Cwd => Task.Cwd;
    public bool HasCwd => Cwd.Length > 0;
    public string DoneAt => Task.UpdatedAt;
    public string DeletedAt => BoardRules.DeletedAtOf(Task);

    /// <summary>The mail date as the pending page shows it: in the list (<see cref="BoardRules.DateOf"/>) and in the detail line.</summary>
    public string Date { get; } = BoardRules.DateOf(task);
    public string DateDetail { get; } = PendingRow.DateDetailOf(task, s, labelled: true);
    public bool HasDateDetail => DateDetail.Length > 0;

    /// <summary>A mail fetch found a new reply in one of the task's threads: a chip under its ticket, and when in the detail panel.</summary>
    public bool HasNewReply => Task.HasNewReply;
    public string NewReplyTip { get; } = PendingRow.NewReplyTipOf(task, s);
}

/// <summary>A tool in a choice list (start row, default tool).</summary>
public sealed record ToolChoice(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>One capability line on a tool card: supported (check), not supported (cross) or not applicable (dash).</summary>
public sealed record CapabilityItem(string Text, bool Supported, bool NotApplicable)
{
    public bool Missing => !Supported && !NotApplicable;
}

/// <summary>One tool on the settings page.</summary>
public sealed partial class ToolRow : ToolTagged
{
    readonly Action _changed;
    readonly Strings _s;

    public ToolRow(IAgentProvider provider, ToolDetection detection, ToolSettings settings, Strings s, Action changed) : base(provider.Id)
    {
        _changed = changed;
        _s = s;
        DisplayName = provider.DisplayName;
        Detected = detection.Detected;
        ProfilePath = detection.ProfilePath;
        PathText = detection.FoundExecutable ?? s.Get("noExe");
        OverrideText = detection.OverridePath is null ? ""
            : s.Format(detection.OverrideExists ? "overrideOk" : "overrideMissing", detection.OverridePath);
        var c = provider.Capabilities;
        Capabilities =
        [
            new(s.Get("capListSessions"), c.ListSessions, false),
            new(s.Get("capDetectRunning"), c.DetectRunning, false),
            new(s.Get("capResume"), c.Resume, false),
            new(s.Get("capStart"), c.StartWithPrompt, false),
            new(s.Get("capPreset"), c.PresetSessionId, !c.StartWithPrompt),
        ];
        NoteText = s.Find("toolNote." + provider.Id) ?? "";
        Enabled = settings.Enabled && detection.Detected;
        Executable = settings.Executable;
        ExtraArguments = settings.ExtraArguments;
        _ready = true;
    }

    readonly bool _ready;

    public string Id => ToolId;
    public string DisplayName { get; }
    public bool Detected { get; }
    public string ProfilePath { get; }
    public string PathText { get; }
    public string OverrideText { get; }
    public bool HasOverrideText => OverrideText.Length > 0;
    public IReadOnlyList<CapabilityItem> Capabilities { get; }
    public string NoteText { get; }
    public bool HasNote => NoteText.Length > 0;

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _executable = "";
    [ObservableProperty] private string _extraArguments = "";
    [ObservableProperty] private string _executableError = "";
    [ObservableProperty] private string _argumentsError = "";

    public bool HasExecutableError => ExecutableError.Length > 0;
    public bool HasArgumentsError => ArgumentsError.Length > 0;
    public bool IsValid => !HasExecutableError && !HasArgumentsError;

    partial void OnEnabledChanged(bool value)
    {
        // An undetected tool cannot be enabled.
        if (value && !Detected) { Enabled = false; return; }
        if (_ready) _changed();
    }

    // Inline validation as the user types; saving checks again.
    partial void OnExecutableChanged(string value) =>
        ExecutableError = LaunchValidation.IsValidExecutablePath(value) ? "" : _s.Get("reasons." + ProviderReasons.BadExecutable);

    partial void OnExtraArgumentsChanged(string value) =>
        ArgumentsError = LaunchValidation.IsValidExtraArguments(value) ? "" : _s.Get("reasons." + ProviderReasons.BadArguments);

    partial void OnExecutableErrorChanged(string value) => OnPropertyChanged(nameof(HasExecutableError));
    partial void OnArgumentsErrorChanged(string value) => OnPropertyChanged(nameof(HasArgumentsError));
}
