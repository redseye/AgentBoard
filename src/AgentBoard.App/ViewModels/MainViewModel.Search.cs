using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using AgentBoard.Core;

namespace AgentBoard.App.ViewModels;

/// <summary>
/// The search box of the active, to-start, done and deleted pages: each list shows only the tasks whose title, mail subject,
/// ticket, category or brand hold every word typed (<see cref="BoardRules.Matches"/>). Each page keeps its own words while
/// another page is open; nothing is saved. ActiveRows and the other lists hold only the rows shown, so what acts on them never
/// reaches a hidden row: a row that gets hidden is unticked and, when selected, unselected. The counts stay those of all tasks.
/// </summary>
public sealed partial class MainViewModel
{
    // Every row of each page as the last reload built them; the lists the pages show hold the matching ones.
    readonly List<ActiveRow> _allActive = [];
    readonly List<PendingRow> _allPending = [];
    readonly List<DoneRow> _allDone = [];
    readonly List<DoneRow> _allDeleted = [];

    [ObservableProperty] private string _activeSearch = "";
    [ObservableProperty] private string _pendingSearch = "";
    [ObservableProperty] private string _doneSearch = "";
    [ObservableProperty] private string _deletedSearch = "";

    partial void OnActiveSearchChanged(string value) => ShowMatches();
    partial void OnPendingSearchChanged(string value) => ShowMatches();
    partial void OnDoneSearchChanged(string value) => ShowMatches();
    partial void OnDeletedSearchChanged(string value) => ShowMatches();

    /// <summary>The page has tasks, but its search hides every one: the list says so.</summary>
    public bool ActiveNoMatch => HasActive && ActiveRows.Count == 0;
    public bool PendingNoMatch => HasPending && PendingRows.Count == 0;
    public bool DoneNoMatch => HasDone && DoneRows.Count == 0;
    public bool DeletedNoMatch => HasDeleted && DeletedRows.Count == 0;

    /// <summary>Each list shows the rows its page's search matches; after every reload and whenever a search changes.</summary>
    void ShowMatches()
    {
        foreach (var row in Show(_allActive, ActiveRows, ActiveSearch, r => r.Task)) row.IsChecked = false;
        foreach (var row in Show(_allPending, PendingRows, PendingSearch, r => r.Task)) row.IsChecked = false;
        Show(_allDone, DoneRows, DoneSearch, r => r.Task);
        Show(_allDeleted, DeletedRows, DeletedSearch, r => r.Task);
        // Through the setters: an open note editor is left as when another row is chosen.
        if (SelectedActive is { } active && !ActiveRows.Contains(active)) SelectedActive = null;
        if (SelectedPending is { } pending && !PendingRows.Contains(pending)) SelectedPending = null;
        if (SelectedDone is { } done && !DoneRows.Contains(done)) SelectedDone = null;
        if (SelectedDeleted is { } deleted && !DeletedRows.Contains(deleted)) SelectedDeleted = null;
        foreach (var name in new[] { nameof(ActiveNoMatch), nameof(PendingNoMatch), nameof(DoneNoMatch), nameof(DeletedNoMatch) }) OnPropertyChanged(name);
        UpdateButtons();
    }

    /// <summary>
    /// Puts the rows of <paramref name="all"/> that match <paramref name="search"/> into <paramref name="shown"/>, in their
    /// order, and returns the others. A row shown before and after stays where it is, so the list keeps its selection.
    /// </summary>
    static List<T> Show<T>(List<T> all, ObservableCollection<T> shown, string search, Func<T, PmTask> taskOf) where T : class
    {
        var match = all.Where(r => BoardRules.Matches(taskOf(r), search)).ToList();
        var keep = match.ToHashSet();
        for (var i = shown.Count - 1; i >= 0; i--) if (!keep.Contains(shown[i])) shown.RemoveAt(i);
        for (var i = 0; i < match.Count; i++) if (i == shown.Count || !ReferenceEquals(shown[i], match[i])) shown.Insert(i, match[i]);
        return all.Where(r => !keep.Contains(r)).ToList();
    }
}
