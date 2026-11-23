using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AgentBoard.Core;

namespace AgentBoard.App.ViewModels;

/// <summary>
/// The add-task dialog: title (required), ticket, category, brand (only where the category maps brands), working
/// folder (the rules file's candidates for the category/brand, the first one preselected, or any folder) and a
/// description. The ticket is checked as it is typed; the other fields when saving, and live after that.
/// </summary>
public sealed partial class AddTaskViewModel : ObservableObject
{
    readonly TaskStore _store;
    readonly RepoConfig _config;
    readonly Strings _s;
    readonly Func<DateTime> _clock;
    // The tasks as they were when the dialog opened, for the live duplicate check; saving checks the files again.
    readonly List<PmTask> _existing;
    readonly Choice _noBrand;
    List<string> _candidates = [];
    bool _triedSave;

    public AddTaskViewModel(TaskStore store, RepoConfig config, Strings strings, Func<DateTime>? clock = null, string ticketExample = "")
    {
        _store = store;
        _config = config;
        _s = strings;
        TicketPlaceholder = ticketExample.Length > 0 ? _s.Format("ui.addTask.ticketPlaceholder", ticketExample) : _s.Get("ui.addTask.ticketPlaceholderPlain");
        _clock = clock ?? (() => DateTime.Now);
        _existing = store.LoadAll();
        _noBrand = new Choice("", _s.Get("addTask.noBrand"));
        foreach (var c in ManualTasks.CategoryChoices(config)) Categories.Add(c);
        Category = ManualTasks.DefaultCategory;
    }

    /// <summary>Opens a folder picker (title, start folder) and returns the chosen folder; set by the window.</summary>
    public Func<string, string?, Task<string?>>? PickFolder { get; set; }

    /// <summary>The ticket box's placeholder: the example ticket of settings.json when there is one.</summary>
    public string TicketPlaceholder { get; }

    public ObservableCollection<string> Categories { get; } = [];
    public ObservableCollection<Choice> Brands { get; } = [];
    public ObservableCollection<string> FolderChoices { get; } = [];

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _ticket = "";
    [ObservableProperty] private string? _category;
    [ObservableProperty] private Choice? _brand;
    [ObservableProperty] private string? _folderText = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string _titleError = "";
    [ObservableProperty] private string _ticketError = "";
    [ObservableProperty] private string _folderError = "";
    [ObservableProperty] private string _saveError = "";

    public bool HasBrands => Brands.Count > 0;
    public bool HasTitleError => TitleError.Length > 0;
    public bool HasTicketError => TicketError.Length > 0;
    public bool HasFolderError => FolderError.Length > 0;
    public bool HasSaveError => SaveError.Length > 0;

    /// <summary>The created task's id and title after a successful <see cref="TrySave"/>.</summary>
    public string? CreatedId { get; private set; }
    public string CreatedTitle { get; private set; } = "";

    partial void OnTitleChanged(string value) { if (_triedSave) CheckTitle(); }
    partial void OnTicketChanged(string value) => CheckTicket();
    partial void OnFolderTextChanged(string? value) { if (_triedSave) CheckFolder(); }
    partial void OnTitleErrorChanged(string value) => OnPropertyChanged(nameof(HasTitleError));
    partial void OnTicketErrorChanged(string value) => OnPropertyChanged(nameof(HasTicketError));
    partial void OnFolderErrorChanged(string value) => OnPropertyChanged(nameof(HasFolderError));
    partial void OnSaveErrorChanged(string value) => OnPropertyChanged(nameof(HasSaveError));

    partial void OnCategoryChanged(string? value)
    {
        // Brands are offered only where the category maps folders by brand; a brand of the new category is kept.
        var keep = Brand?.Value;
        Brands.Clear();
        var brands = _config.Brands(value);
        if (brands.Count > 0)
        {
            Brands.Add(_noBrand);
            foreach (var b in brands) Brands.Add(new Choice(b, b));
        }
        OnPropertyChanged(nameof(HasBrands));
        var same = Brands.FirstOrDefault(b => b.Value.Length > 0 && string.Equals(b.Value, keep, StringComparison.OrdinalIgnoreCase));
        var target = same ?? (Brands.Count > 0 ? _noBrand : null);
        // Setting an equal brand raises nothing, but the folders still belong to the new category.
        if (Equals(Brand, target)) UpdateCandidates();
        else Brand = target;
    }

    partial void OnBrandChanged(Choice? value) => UpdateCandidates();

    /// <summary>The folders the rules file gives for the category/brand; the first is preselected unless a folder was typed or picked.</summary>
    void UpdateCandidates()
    {
        var previous = _candidates;
        _candidates = _config.CwdCandidates(Category, Brand?.Value ?? "");
        FolderChoices.Clear();
        foreach (var c in _candidates) FolderChoices.Add(c);
        var current = (FolderText ?? "").Trim();
        if (current.Length == 0 || previous.Contains(current, StringComparer.OrdinalIgnoreCase)) FolderText = _candidates.FirstOrDefault() ?? "";
    }

    [RelayCommand]
    async Task Browse()
    {
        if (PickFolder is null) return;
        var current = (FolderText ?? "").Trim();
        var folder = await PickFolder(_s.Get("browseTitle"), current.Length > 0 && Directory.Exists(current) ? current : null);
        if (folder is not null) FolderText = folder;
    }

    bool CheckTitle()
    {
        TitleError = Title.Trim().Length == 0 ? _s.Get("addTask.titleRequired") : "";
        return TitleError.Length == 0;
    }

    bool CheckTicket()
    {
        var ticket = Ticket.Trim();
        TicketError = ticket.Length == 0 ? ""
            : !ManualTasks.IsValidTicket(ticket) ? _s.Get("addTask.badTicket")
            : ManualTasks.FindConflict(_existing, ticket) is { } other ? ExistsText(other, other.Id)
            : "";
        return TicketError.Length == 0;
    }

    bool CheckFolder()
    {
        var folder = (FolderText ?? "").Trim();
        FolderError = folder.Length > 0 && !Directory.Exists(folder) ? _s.Get("addTask.cwdMissing") : "";
        return FolderError.Length == 0;
    }

    /// <summary>Which task is in the way, with its state (pending / active / done, in the UI's words).</summary>
    string ExistsText(PmTask? task, string id)
    {
        if (task is null) return _s.Format("addTask.existsUnreadable", id);
        var state = _s.Find("statusName." + task.Status.ToLowerInvariant()) ?? task.Status;
        return _s.Format("addTask.exists", task.Id, BoardRules.TitleOf(task) ?? _s.Get("untitled"), state);
    }

    /// <summary>Validates and writes the new pending task; false (with the errors shown) when nothing was written.</summary>
    public bool TrySave()
    {
        _triedSave = true;
        SaveError = "";
        var ok = CheckTitle() & CheckTicket() & CheckFolder();
        if (!ok) return false;
        var draft = new ManualTasks.Draft(Title, Ticket, Category ?? ManualTasks.DefaultCategory, Brand?.Value ?? "", FolderText ?? "",
            _candidates, Description);
        ManualTasks.Result result;
        try { result = ManualTasks.Create(_store, draft, _clock()); }
        catch (Exception ex) { SaveError = _s.Format("addTaskFailed", PmJson.ShortReason(ex)); return false; }
        switch (result.Error)
        {
            case null:
                CreatedId = result.Task!.Id;
                CreatedTitle = result.Task.Title;
                return true;
            case ManualTasks.TitleRequired: CheckTitle(); return false;
            case ManualTasks.BadTicket: TicketError = _s.Get("addTask.badTicket"); return false;
            case ManualTasks.CwdMissing: FolderError = _s.Get("addTask.cwdMissing"); return false;
            case ManualTasks.Exists: TicketError = ExistsText(result.Existing, result.ExistingId ?? Ticket.Trim()); return false;
            default: SaveError = _s.Format("addTaskFailed", result.Error); return false;
        }
    }

    /// <summary>Screenshot-only (--dialog add-task-sample): a category with brands, its first brand and a ticket, then a save attempt that shows the title error.</summary>
    public void FillSampleForScreenshot()
    {
        Category = Categories.FirstOrDefault(c => _config.Brands(c).Count > 0) ?? Category;
        Brand = Brands.FirstOrDefault(b => b.Value.Length > 0) ?? Brand;
        Ticket = "AB00000001";
        TrySave();
    }
}
