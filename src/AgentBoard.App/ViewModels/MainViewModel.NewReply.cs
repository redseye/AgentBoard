using CommunityToolkit.Mvvm.Input;
using AgentBoard.Core;

namespace AgentBoard.App.ViewModels;

/// <summary>
/// "New reply": a flag a mail fetch puts on a task ("newReplyAt") when someone else wrote in one of its threads. Its chip shows
/// on To start, Active and Done; "Got it" in the detail panel clears it, and so does Mark done. The status stays as it is.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>
    /// "Got it". A task with a Mission folder first gets the messages of its threads that INFO.TXT does not hold yet, with their
    /// attachments: one headless call through the Mission builder, behind the mail gate, as a job; only then does the flag go,
    /// and a failure leaves the folder and the flag as they were. A task without one (or without a Mission runner, never so
    /// in the app) is cleared at once. A dry run never calls Claude Code: for a task with a Mission folder it only says so.
    /// </summary>
    [RelayCommand]
    async Task ClearNewReply(PmTask? task)
    {
        if (task is null) { SetStatus(_s.Get("needSelection")); return; }
        if (_job is not null) return;
        var title = BoardRules.OneLine(BoardRules.TitleOf(task) ?? _s.Get("untitled"));
        if (MissionFolders.FolderOf(_svc.Root, task) is null || _svc.MissionRunner is not { } runner)
        {
            try { _svc.Store.ClearNewReply(task.Id); }
            catch (Exception ex) { SetStatus(_s.Format("error", ex.Message), true); return; }
            Reload();
            SetStatus(_s.Format("newReplyCleared", title));
            return;
        }
        // Like Create Mission folder: a dry run never calls Claude Code or writes into a Mission folder.
        if (_svc.DryRun) { SetStatus(_s.Get("newReplyDryRun")); return; }
        if (!await MailReadyAsync()) return;
        var progress = JobProgress<string>(SetStatusText);
        var step = _s.Format("newReplyAdding", title);
        var exe = ClaudeExecutable;
        await RunJob(_s.Get("newReplyRunning"), "newReplyFailed", ct =>
        {
            progress.Report(step);
            return new MissionBuilder(runner).AddRepliesAsync(_svc.Store, task, _svc.Prompts, exe, DateTime.Now, ct);
        }, outcome =>
        {
            if (outcome.Failure is { } why) return (_s.Format("newReplyFailed", _s.Reason(why)), true);
            if (outcome.Added == 0) return (_s.Format("newReplyNothingNew", title), false);
            var text = _s.Count("newReplyAdded", outcome.Added, title) + _s.Count("newReplyFiles", outcome.Saved);
            if (outcome.NotSaved > 0) text += _s.Count("missionNotSaved", outcome.NotSaved);
            return (text, false);
        });
    }
}
