using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AgentBoard.Core;

namespace AgentBoard.App.ViewModels;

/// <summary>
/// Progress and next step written by hand on the active, done and deleted detail panels: one field at a time, with its draft here.
/// Saving re-reads the task file and writes only that field and its manual flag, which the day-end record then leaves
/// alone; "use the summary again" clears the flag. Nothing is edited while a job runs (the single-job rule).
/// </summary>
public sealed partial class MainViewModel
{
    const int ActivePageIndex = 0;
    const int DonePageIndex = 2;
    const int DeletedPageIndex = DeletedTab;

    /// <summary>The field open in the editor: its task, which field, the page it is on and the text it started from.</summary>
    sealed record NoteEdit(string TaskId, string TaskTitle, NoteField Field, string Label, int Page, string Original);

    NoteEdit? _noteEdit;
    NoteView? _noteView;
    bool _keepNoteEdit;
    bool _reloading;

    /// <summary>The editor's text (one editor at a time; it survives a reload of the lists).</summary>
    [ObservableProperty] private string _noteDraft = "";

    /// <summary>False while a job runs: the pencil, Save and "use the summary again" are disabled then.</summary>
    [ObservableProperty] private bool _canEditNotes = true;

    /// <summary>The editor holds text that differs from what was there when it opened.</summary>
    public bool HasUnsavedNote => _noteEdit is { } e && NoteDraft != e.Original;

    /// <summary>The question that discarding the editor's text asks.</summary>
    public string UnsavedNoteQuestion => _noteEdit is { } e ? _s.Format("noteUnsaved", e.TaskTitle, e.Label) : "";

    [RelayCommand]
    async Task EditNote(NoteView? note)
    {
        if (note is null || _job is not null || note.IsEditing) return;
        // Only a field of the task selected on the active, done or deleted page.
        var page = ReferenceEquals(SelectedActive?.Note(note.Field), note) ? ActivePageIndex
            : ReferenceEquals(SelectedDone?.Note(note.Field), note) ? DonePageIndex
            : ReferenceEquals(SelectedDeleted?.Note(note.Field), note) ? DeletedPageIndex : -1;
        if (page < 0) return;
        if (HasUnsavedNote && !await ConfirmDiscardNoteAsync()) return;
        CloseNoteEditor();
        _noteEdit = new NoteEdit(note.TaskId, note.TaskTitle, note.Field, note.Label, page, note.Text);
        _noteView = note;
        NoteDraft = note.Text;
        note.IsEditing = true;
    }

    [RelayCommand]
    void CancelNote() => CloseNoteEditor();

    /// <summary>Writes the draft (trimmed; empty clears the field) and marks the field as written by hand.</summary>
    [RelayCommand]
    void SaveNote()
    {
        if (_noteEdit is not { } e || _job is not null) return;
        var text = NoteDraft.Trim();
        if (WriteNote(e.TaskId, e.Field, text, manual: true) is not { } saved) return;
        CloseNoteEditor();
        Reload();
        SetStatus(_s.Format(text.Length == 0 ? "noteCleared" : "noteSaved", TitleOf(saved), e.Label));
    }

    /// <summary>"Use the summary again": the next day-end record writes this field again; its text stays until then.</summary>
    [RelayCommand]
    void UseSummary(NoteView? note)
    {
        if (note is not { IsManual: true } || _job is not null) return;
        if (WriteNote(note.TaskId, note.Field, null, manual: false) is not { } saved) return;
        Reload();
        SetStatus(_s.Format("noteReleased", TitleOf(saved), note.Label));
    }

    PmTask? WriteNote(string id, NoteField field, string? text, bool manual)
    {
        try
        {
            if (_svc.Store.EditNote(id, field, text, manual) is { } saved) return saved;
            SetStatus(_s.Format("noteSaveFailed", _s.Reason("unknown-task")), true);
        }
        catch (Exception ex) { SetStatus(_s.Format("noteSaveFailed", PmJson.ShortReason(ex)), true); }
        return null;
    }

    string TitleOf(PmTask task) => BoardRules.OneLine(BoardRules.TitleOf(task) ?? _s.Get("untitled"));

    void CloseNoteEditor()
    {
        if (_noteView is not null) _noteView.IsEditing = false;
        _noteView = null;
        _noteEdit = null;
        NoteDraft = "";
    }

    NoteView? SelectedNote(int page, NoteField field) => page switch
    {
        ActivePageIndex => SelectedActive?.Note(field),
        DonePageIndex => SelectedDone?.Note(field),
        DeletedPageIndex => SelectedDeleted?.Note(field),
        _ => null,
    };

    /// <summary>After a reload: the editor moves to the new row of the same task, or closes when the task is no longer selected there.</summary>
    void SyncNoteEditor()
    {
        if (_noteEdit is not { } e) return;
        if (SelectedNote(e.Page, e.Field) is { } view && view.TaskId == e.TaskId)
        {
            _noteView = view;
            view.IsEditing = true;
        }
        else
        {
            _noteView = null;
            _noteEdit = null;
            NoteDraft = "";
        }
    }

    async Task<bool> ConfirmDiscardNoteAsync() =>
        Host is not null && await Host.ConfirmAsync(UnsavedNoteQuestion, _s.Get("settingsUnsavedCaption"));

    /// <summary>Before marking done, deleting or restoring a task: true when nothing unsaved is lost (the user agreed, or there was nothing).</summary>
    async Task<bool> MayLeaveNoteAsync(string taskId)
    {
        if (_noteEdit?.TaskId != taskId) return true;
        if (HasUnsavedNote && !await ConfirmDiscardNoteAsync()) return false;
        CloseNoteEditor();
        return true;
    }

    partial void OnSelectedActiveChanged(ActiveRow? oldValue, ActiveRow? newValue) =>
        GuardNoteLeave(ActivePageIndex, oldValue?.Id, newValue?.Id, () => SelectedActive = oldValue, () => SelectedActive = newValue);

    partial void OnSelectedDoneChanged(DoneRow? oldValue, DoneRow? newValue) =>
        GuardNoteLeave(DonePageIndex, oldValue?.Id, newValue?.Id, () => SelectedDone = oldValue, () => SelectedDone = newValue);

    partial void OnSelectedDeletedChanged(DoneRow? oldValue, DoneRow? newValue) =>
        GuardNoteLeave(DeletedPageIndex, oldValue?.Id, newValue?.Id, () => SelectedDeleted = oldValue, () => SelectedDeleted = newValue);

    /// <summary>Leaving the page of an open editor (called by the tab change); true when the question was started.</summary>
    bool GuardNoteTab(int oldTab, int newTab) =>
        newTab != oldTab && GuardNoteLeave(oldTab, _noteEdit?.TaskId, null, () => SelectedTab = oldTab, () => SelectedTab = newTab);

    /// <summary>
    /// Another task (or page) is chosen while the editor is open: without unsaved text the editor just closes; with it the
    /// choice is undone and the unsaved-changes question asked, as the settings page does (<see cref="PendingLeave"/>).
    /// </summary>
    bool GuardNoteLeave(int page, string? fromId, string? toId, Action stay, Action go)
    {
        if (_reloading || _keepNoteEdit || _noteEdit is not { } e || e.Page != page || fromId != e.TaskId || toId == e.TaskId) return false;
        if (!HasUnsavedNote || Host is null)
        {
            CloseNoteEditor();
            return false;
        }
        PendingLeave = ConfirmNoteLeaveAsync(stay, go);
        return true;
    }

    async Task ConfirmNoteLeaveAsync(Action stay, Action go)
    {
        await Task.Yield();
        _keepNoteEdit = true;
        stay();
        _keepNoteEdit = false;
        if (!await ConfirmDiscardNoteAsync()) return;
        CloseNoteEditor();
        go();
    }

    /// <summary>Screenshot hook (--edit): opens the editor on a field of the task selected on the current page.</summary>
    public void EditNoteForScreenshot(string field)
    {
        if (SelectedNote(SelectedTab, field == "next" ? NoteField.Next : NoteField.Progress) is { } note) EditNoteCommand.Execute(note);
    }
}
