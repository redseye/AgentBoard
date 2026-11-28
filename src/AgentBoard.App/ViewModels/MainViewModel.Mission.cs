using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AgentBoard.Core;

namespace AgentBoard.App.ViewModels;

/// <summary>
/// "Move to another group" in the Mission box of the detail panels: one box at a time opens a group box (the groups under
/// Root\Mission without the task's own, or a new name typed in) with Move and Cancel; the draft lives here. Moving is quick
/// file work on the UI thread, but never while a job runs (the single-job rule); in a dry run it only says what it would do.
/// </summary>
public sealed partial class MainViewModel
{
    MissionView? _moveView;

    /// <summary>The groups the open editor offers.</summary>
    public ObservableCollection<string> MoveGroupChoices { get; } = [];

    /// <summary>The group picked or typed in the open editor.</summary>
    [ObservableProperty] private string _moveGroupText = "";

    /// <summary>False while a job runs (or a launch asks for folders): the button and Move are disabled then.</summary>
    [ObservableProperty] private bool _canMoveMission = true;

    [RelayCommand]
    void StartMoveMission(MissionView? mission)
    {
        if (mission is not { HasMission: true } || _job is not null || _askingFolders) return;
        CloseMoveEditor();
        foreach (var site in MissionFolders.ExistingSites(_svc.Root).Where(s => !string.Equals(s, mission.Group, StringComparison.OrdinalIgnoreCase)))
            MoveGroupChoices.Add(site);
        _moveView = mission;
        mission.IsMoving = true;
    }

    [RelayCommand]
    void CancelMoveMission() => CloseMoveEditor();

    /// <summary>
    /// Moves the open box's folder to the group in the editor. Success: the editor closes and the box shows the new folder;
    /// a failure stays in the editor with the reason in the status line, and nothing has changed.
    /// </summary>
    [RelayCommand]
    void MoveMission()
    {
        if (_moveView is not { } view || _job is not null || _askingFolders) return;
        MissionMover.Outcome outcome;
        string title;
        try
        {
            if (_svc.Store.Load(view.TaskId) is not { } task)
            {
                SetStatus(_s.Format("missionMoveFailed", _s.Reason(LaunchReasons.UnknownTask)), true);
                return;
            }
            title = TitleOf(task);
            outcome = MissionMover.Move(_svc.Store, task, MoveGroupText, _rules.Tickets, _svc.Prompts, _svc.DryRun);
        }
        catch (Exception ex)
        {
            SetStatus(_s.Format("missionMoveFailed", PmJson.ShortReason(ex)), true);
            return;
        }
        if (outcome.Failure is { } why)
        {
            SetStatus(_s.Format("missionMoveFailed", _s.Reason(why)), true);
            return;
        }
        CloseMoveEditor();
        if (!_svc.DryRun) Reload();
        var text = _s.Format(_svc.DryRun ? "missionMoveDryRun" : "missionMoved", title, outcome.Site, outcome.Mission);
        if (outcome.Cwd is { } cwd) text += _s.Format(_svc.DryRun ? "missionMoveDryRunCwd" : "missionMovedCwd", cwd);
        SetStatus(text);
    }

    void CloseMoveEditor()
    {
        if (_moveView is not null) _moveView.IsMoving = false;
        _moveView = null;
        MoveGroupChoices.Clear();
        MoveGroupText = "";
    }

    /// <summary>After a reload: the editor moves to the new box of the same task when that task is still selected, else it closes.</summary>
    void SyncMoveEditor()
    {
        if (_moveView is not { } open) return;
        var view = new[] { SelectedActive?.Mission, SelectedPending?.Mission, SelectedDone?.Mission, SelectedDeleted?.Mission }
            .FirstOrDefault(m => m is { HasMission: true } && m.TaskId == open.TaskId && m.Group == open.Group);
        if (view is null)
        {
            CloseMoveEditor();
            return;
        }
        _moveView = view;
        view.IsMoving = true;
    }
}
