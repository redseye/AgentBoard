using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AgentBoard.Core;

namespace AgentBoard.App.ViewModels;

/// <summary>
/// "Delete" on the active and to-start pages, and the deleted page. Deleting keeps the task file with status deleted (a
/// later mail fetch still knows its threads, a day-end record leaves the status alone), so nothing is asked first: the
/// deleted page's "Restore" puts it back to the status it was deleted from. The deleted page lists and shows its tasks as the done page does.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<DoneRow> DeletedRows { get; } = [];

    [ObservableProperty] private DoneRow? _selectedDeleted;
    [ObservableProperty] private int _deletedCount;
    [ObservableProperty] private string _deletedSubtitle = "";
    [ObservableProperty] private bool _canRestoreDeleted;

    public bool HasDeleted => DeletedRows.Count > 0;
    public bool HasDeletedSelection => SelectedDeleted is not null;

    partial void OnSelectedDeletedChanged(DoneRow? value)
    {
        OnPropertyChanged(nameof(HasDeletedSelection));
        UpdateButtons();
    }

    [RelayCommand]
    Task DeleteActive() => Delete(SelectedActive?.Task);

    [RelayCommand]
    Task DeletePending() => Delete(SelectedPending?.Task);

    async Task Delete(PmTask? task)
    {
        if (task is null) { SetStatus(_s.Get("needSelection")); return; }
        var title = BoardRules.TitleOf(task) ?? _s.Get("untitled");
        if (!await MayLeaveNoteAsync(task.Id)) return;
        try { _svc.Store.Delete(task.Id); }
        catch (Exception ex) { SetStatus(_s.Format("error", ex.Message), true); return; }
        Reload();
        SetStatus(_s.Format("deleteOk", title));
    }

    /// <summary>The deleted page's "Restore": back to the status it was deleted from, selected on that page's list; the status line says which.</summary>
    [RelayCommand]
    async Task RestoreDeleted()
    {
        var task = SelectedDeleted?.Task;
        if (task is null) { SetStatus(_s.Get("needSelection")); return; }
        var title = BoardRules.TitleOf(task) ?? _s.Get("untitled");
        if (!await MayLeaveNoteAsync(task.Id)) return;
        string status;
        try { status = _svc.Store.Undelete(task.Id); }
        catch (Exception ex) { SetStatus(_s.Format("error", ex.Message), true); return; }
        Reload();
        SelectById(status, task.Id);
        SetStatus(_s.Format("restoreOk", title, _s.Get("statusName." + status)));
    }
}
