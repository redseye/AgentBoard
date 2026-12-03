using CommunityToolkit.Mvvm.Input;
using AgentBoard.Core;

namespace AgentBoard.App.ViewModels;

/// <summary>
/// "New reply": a flag a mail fetch puts on a task ("newReplyAt") when someone else wrote in one of its threads. Its chip shows
/// on To start, Active and Done; "Got it" in the detail panel clears it, and so does Mark done. The status stays as it is.
/// </summary>
public sealed partial class MainViewModel
{
    [RelayCommand]
    void ClearNewReply(PmTask? task)
    {
        if (task is null) { SetStatus(_s.Get("needSelection")); return; }
        try { _svc.Store.ClearNewReply(task.Id); }
        catch (Exception ex) { SetStatus(_s.Format("error", ex.Message), true); return; }
        Reload();
        SetStatus(_s.Format("newReplyCleared", BoardRules.TitleOf(task) ?? _s.Get("untitled")));
    }
}
