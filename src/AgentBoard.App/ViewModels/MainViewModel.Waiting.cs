using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentBoard.App.ViewModels;

/// <summary>
/// "Waiting" on the active page: a flag on the selected active task ("waitingSince") for work blocked on someone else. The
/// task stays active; the button sets the flag, or clears it when the task already waits, and Mark done clears it too.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The button's label: "Waiting" sets the flag; "Not waiting" (the selected task waits) clears it.</summary>
    [ObservableProperty] private string _waitingButtonText = "";

    [RelayCommand]
    void ToggleWaiting()
    {
        if (SelectedActive is not { } row) { SetStatus(_s.Get("needSelection")); return; }
        var waiting = !row.IsWaiting;
        try { _svc.Store.SetWaiting(row.Id, waiting); }
        catch (Exception ex) { SetStatus(_s.Format("error", ex.Message), true); return; }
        Reload();
        SetStatus(_s.Format(waiting ? "waitingOn" : "waitingOff", row.FullTitle));
    }
}
