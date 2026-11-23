using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AgentBoard.Core;

namespace AgentBoard.App.ViewModels;

/// <summary>
/// The categories section of the settings page over <see cref="RulesDocument"/> (the rules file): ordered categories with
/// a description and folders, the brands, and which folders apply to which brand. Nothing is written until the page saves;
/// tasks are never touched (a task keeps the category it was given). A rules file that cannot be read is shown as an
/// error and never saved over.
/// </summary>
public sealed partial class CategoriesEditorViewModel : ObservableObject
{
    readonly Strings _s;
    readonly Action _changed;
    RulesDocument _doc = RulesDocument.FromJson(null);
    string _saved = "";
    bool _rebuilding;

    public CategoriesEditorViewModel(Strings strings, Action changed)
    {
        _s = strings;
        _changed = changed;
        _saved = Json;
    }

    internal RulesDocument Document => _doc;
    internal Strings Strings => _s;

    /// <summary>Opens a folder picker (title, start folder); set by the view model that owns the window.</summary>
    public Func<string, string?, Task<string?>>? PickFolder { get; set; }

    public ObservableCollection<CategoryItem> Categories { get; } = [];
    public ObservableCollection<BrandItem> Brands { get; } = [];

    [ObservableProperty] private CategoryItem? _selected;
    [ObservableProperty] private string _newCategoryName = "";
    [ObservableProperty] private string _newBrandCode = "";
    [ObservableProperty] private string _problemText = "";

    public bool HasSelection => Selected is not null;
    public bool HasCategories => Categories.Count > 0;
    public bool HasBrands => Brands.Count > 0;
    public bool HasProblem => ProblemText.Length > 0;

    /// <summary>Why the rules file could not be read (the section is read-only then and never saves), or null.</summary>
    [ObservableProperty] private string? _loadError;
    public bool HasLoadError => LoadError is not null;
    public bool CanEdit => LoadError is null;
    partial void OnLoadErrorChanged(string? value)
    {
        OnPropertyChanged(nameof(HasLoadError));
        OnPropertyChanged(nameof(CanEdit));
    }

    /// <summary>The file as it would be written now (the dirty check compares it with what was loaded or saved).</summary>
    public string Json => _doc.ToJson().ToJsonString();
    public bool IsDirty => Json != _saved;

    partial void OnSelectedChanged(CategoryItem? value) => OnPropertyChanged(nameof(HasSelection));
    partial void OnProblemTextChanged(string value) => OnPropertyChanged(nameof(HasProblem));

    /// <summary>Reads the root's rules file; one that cannot be read gives an empty, read-only section and <see cref="LoadError"/>.</summary>
    public void Load(string root)
    {
        try
        {
            _doc = RulesDocument.Load(root);
            LoadError = null;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _doc = RulesDocument.FromJson(null);
            LoadError = PmJson.ShortReason(ex);
        }
        _saved = Json;
        Rebuild(null);
        Changed();
    }

    /// <summary>Writes the rules file (a new one gets <paramref name="about"/>); refused while the file could not be read.</summary>
    public void Save(string root, string? about = null)
    {
        if (LoadError is not null) throw new InvalidOperationException("The rules file could not be read, so it is not overwritten: " + LoadError);
        _doc.Save(root, about);
        _saved = Json;
    }

    /// <summary>The validation problems as one line of text, or '' (the page refuses to save while there are any).</summary>
    public string ProblemSummary() =>
        string.Join(_s.Get("listSeparator"), _doc.Problems().Distinct().Select(p => _s.Find("ui.settings.cat.problem." + p) ?? p));

    internal void Changed()
    {
        if (_rebuilding) return;
        ProblemText = ProblemSummary();
        _changed();
    }

    void Rebuild(string? select)
    {
        _rebuilding = true;
        try
        {
            Categories.Clear();
            foreach (var c in _doc.Categories) Categories.Add(new CategoryItem(this, c));
            Brands.Clear();
            foreach (var b in _doc.Brands) Brands.Add(new BrandItem(this, b));
            Selected = Categories.FirstOrDefault(c => c.Rule.Name == select) ?? Categories.FirstOrDefault();
        }
        finally { _rebuilding = false; }
        OnPropertyChanged(nameof(HasCategories));
        OnPropertyChanged(nameof(HasBrands));
    }

    [RelayCommand]
    void AddCategory()
    {
        var name = NewCategoryName.Trim();
        if (name.Length == 0) return;
        var rule = _doc.AddCategory(name);
        NewCategoryName = "";
        Rebuild(rule.Name);
        Changed();
    }

    [RelayCommand]
    void RemoveCategory()
    {
        if (Selected is not { } item) return;
        var index = Categories.IndexOf(item);
        _doc.RemoveCategory(item.Rule);
        Rebuild(null);
        Selected = Categories.Count == 0 ? null : Categories[Math.Min(index, Categories.Count - 1)];
        Changed();
    }

    [RelayCommand]
    void MoveCategoryUp() => MoveCategory(-1);

    [RelayCommand]
    void MoveCategoryDown() => MoveCategory(1);

    void MoveCategory(int delta)
    {
        if (Selected is not { } item) return;
        var from = Categories.IndexOf(item);
        var to = from + delta;
        if (to < 0 || to >= Categories.Count) return;
        _doc.MoveCategory(from, to);
        Rebuild(item.Rule.Name);
        Changed();
    }

    [RelayCommand]
    void AddBrand()
    {
        var code = NewBrandCode.Trim();
        if (code.Length == 0) return;
        _doc.AddBrand(code);
        NewBrandCode = "";
        Rebuild(Selected?.Rule.Name);
        Changed();
    }

    [RelayCommand]
    void RemoveBrand(BrandItem? brand)
    {
        if (brand is null) return;
        _doc.RemoveBrand(brand.Rule);
        Rebuild(Selected?.Rule.Name);
        Changed();
    }
}

/// <summary>One category in the editor: name, description, folders and (when brands exist) the brand matrix.</summary>
public sealed partial class CategoryItem : ObservableObject
{
    readonly CategoriesEditorViewModel _owner;
    readonly bool _ready;

    public CategoryItem(CategoriesEditorViewModel owner, CategoryRule rule)
    {
        _owner = owner;
        Rule = rule;
        _name = rule.Name;
        _description = rule.Description;
        RebuildFolders();
        RebuildMapping();
        _ready = true;
    }

    public CategoryRule Rule { get; }
    public ObservableCollection<FolderItem> Folders { get; } = [];
    public ObservableCollection<MappingRowItem> Mapping { get; } = [];

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _description;
    [ObservableProperty] private string _newFolderLabel = "";
    [ObservableProperty] private string _newFolderPath = "";

    /// <summary>The matrix shows when brands exist (in the brand list or in this category's mapping).</summary>
    public bool ShowMapping => Mapping.Count > 0;
    public bool HasFolders => Folders.Count > 0;

    partial void OnNameChanged(string value)
    {
        if (!_ready) return;
        _owner.Document.RenameCategory(Rule, value.Trim());
        _owner.Changed();
    }

    partial void OnDescriptionChanged(string value)
    {
        if (!_ready) return;
        Rule.Description = value;
        _owner.Changed();
    }

    internal void RebuildFolders()
    {
        Folders.Clear();
        for (var i = 0; i < Rule.Folders.Count; i++) Folders.Add(new FolderItem(_owner, this, Rule.Folders[i], i == 0));
        OnPropertyChanged(nameof(HasFolders));
    }

    internal void RebuildMapping()
    {
        Mapping.Clear();
        var doc = _owner.Document;
        if (!doc.IsSimpleMode(Rule))
        {
            var codes = doc.Brands.Select(b => b.Code)
                .Concat(Rule.Mapping.Select(r => r.Code).Where(c => c != RulesDocument.AnyBrand))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            codes.Add(RulesDocument.AnyBrand);
            foreach (var code in codes) Mapping.Add(new MappingRowItem(_owner, this, code));
        }
        OnPropertyChanged(nameof(ShowMapping));
    }

    void FoldersChanged()
    {
        RebuildFolders();
        RebuildMapping();
        _owner.Changed();
    }

    [RelayCommand]
    void AddFolder()
    {
        var label = NewFolderLabel.Trim();
        var path = NewFolderPath.Trim();
        if (label.Length == 0 || path.Length == 0) return;
        _owner.Document.AddFolder(Rule, label, path);
        NewFolderLabel = "";
        NewFolderPath = "";
        FoldersChanged();
    }

    [RelayCommand]
    async Task BrowseNewFolder()
    {
        if (_owner.PickFolder is not { } pick) return;
        if (await pick(_owner.Strings.Get("browseTitle"), NewFolderPath.Length > 0 ? NewFolderPath : null) is { } chosen)
        {
            NewFolderPath = chosen;
            if (NewFolderLabel.Trim().Length == 0) NewFolderLabel = Path.GetFileName(chosen.TrimEnd('\\', '/'));
        }
    }

    internal void RemoveFolder(FolderItem folder)
    {
        _owner.Document.RemoveFolder(Rule, folder.Rule);
        FoldersChanged();
    }

    internal void MoveFolder(FolderItem folder, int delta)
    {
        var from = Rule.Folders.IndexOf(folder.Rule);
        var to = from + delta;
        if (from < 0 || to < 0 || to >= Rule.Folders.Count) return;
        _owner.Document.MoveFolder(Rule, from, to);
        FoldersChanged();
    }

    internal void FolderRenamed() => RebuildMapping();
}

/// <summary>One folder of a category: its label (the key in "repos") and its path; the first one is the default working folder.</summary>
public sealed partial class FolderItem : ObservableObject
{
    readonly CategoriesEditorViewModel _owner;
    readonly CategoryItem _category;
    readonly bool _ready;

    public FolderItem(CategoriesEditorViewModel owner, CategoryItem category, FolderRule rule, bool isDefault)
    {
        _owner = owner;
        _category = category;
        Rule = rule;
        IsDefault = isDefault;
        _key = rule.Key;
        _path = rule.Path;
        _ready = true;
    }

    public FolderRule Rule { get; }
    public bool IsDefault { get; }

    [ObservableProperty] private string _key;
    [ObservableProperty] private string _path;

    partial void OnKeyChanged(string value)
    {
        if (!_ready) return;
        _owner.Document.RenameFolder(_category.Rule, Rule, value.Trim());
        _category.FolderRenamed();
        _owner.Changed();
    }

    partial void OnPathChanged(string value)
    {
        if (!_ready) return;
        Rule.Path = value.Trim();
        _owner.Changed();
    }

    [RelayCommand]
    async Task Browse()
    {
        if (_owner.PickFolder is not { } pick) return;
        if (await pick(_owner.Strings.Get("browseTitle"), Path.Length > 0 ? Path : null) is { } chosen) Path = chosen;
    }

    [RelayCommand]
    void Remove() => _category.RemoveFolder(this);

    [RelayCommand]
    void MoveUp() => _category.MoveFolder(this, -1);

    [RelayCommand]
    void MoveDown() => _category.MoveFolder(this, 1);
}

/// <summary>One brand row of a category's matrix ("*" is any other brand, or none): which folders apply, in folder order.</summary>
public sealed class MappingRowItem
{
    public MappingRowItem(CategoriesEditorViewModel owner, CategoryItem category, string code)
    {
        Code = code;
        Label = code == RulesDocument.AnyBrand ? owner.Strings.Get("ui.settings.cat.anyBrand") : code;
        var row = category.Rule.Mapping.FirstOrDefault(r => string.Equals(r.Code, code, StringComparison.OrdinalIgnoreCase));
        foreach (var f in category.Rule.Folders)
            Cells.Add(new MappingCell(owner, category.Rule, code, f.Key, row?.Keys.Contains(f.Key, StringComparer.OrdinalIgnoreCase) == true));
    }

    public string Code { get; }
    public string Label { get; }
    public ObservableCollection<MappingCell> Cells { get; } = [];
}

/// <summary>One tick of the matrix: whether a folder applies to a brand.</summary>
public sealed partial class MappingCell : ObservableObject
{
    readonly CategoriesEditorViewModel _owner;
    readonly CategoryRule _rule;
    readonly string _code;
    readonly bool _ready;

    public MappingCell(CategoriesEditorViewModel owner, CategoryRule rule, string code, string folderKey, bool isChecked)
    {
        _owner = owner;
        _rule = rule;
        _code = code;
        FolderKey = folderKey;
        _isChecked = isChecked;
        _ready = true;
    }

    public string FolderKey { get; }

    [ObservableProperty] private bool _isChecked;

    partial void OnIsCheckedChanged(bool value)
    {
        if (!_ready) return;
        _owner.Document.SetMapped(_rule, _code, FolderKey, value);
        _owner.Changed();
    }
}

/// <summary>One brand: code (fixed once added), name, aliases (one field for both the classifier and the brand lookup) and description.</summary>
public sealed partial class BrandItem : ObservableObject
{
    static readonly char[] Separators = [',', ';', '\u3001', '\uFF0C', '\uFF1B'];
    readonly CategoriesEditorViewModel _owner;
    readonly bool _ready;

    public BrandItem(CategoriesEditorViewModel owner, BrandRule rule)
    {
        _owner = owner;
        Rule = rule;
        _name = rule.Name;
        _aliases = string.Join(", ", rule.Aliases);
        _description = rule.Description;
        _ready = true;
    }

    public BrandRule Rule { get; }
    public string Code => Rule.Code;

    [ObservableProperty] private string _name;
    [ObservableProperty] private string _aliases;
    [ObservableProperty] private string _description;

    partial void OnNameChanged(string value) => Apply();
    partial void OnAliasesChanged(string value) => Apply();
    partial void OnDescriptionChanged(string value) => Apply();

    void Apply()
    {
        if (!_ready) return;
        var aliases = Aliases.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _owner.Document.SetBrandFields(Rule, Name.Trim(), aliases, Description.Trim());
        _owner.Changed();
    }
}
