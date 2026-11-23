using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>One repo folder of a category: its key in "repos" and its path. Rename it with <see cref="RulesDocument.RenameFolder"/>.</summary>
public sealed class FolderRule
{
    internal FolderRule(string key, string path)
    {
        Key = key;
        Path = path;
    }

    public string Key { get; internal set; }
    public string Path { get; set; }
}

/// <summary>One row of a category's "brandMapping": a brand code (or "*" for any other brand) and its folder keys, the preferred one first.</summary>
public sealed class MappingRow
{
    internal MappingRow(string code, IEnumerable<string>? keys = null)
    {
        Code = code;
        Keys = keys?.ToList() ?? [];
    }

    public string Code { get; }
    public List<string> Keys { get; }
}

/// <summary>A category of the rules file: its name, description, folders and brand mapping, plus what was read from the file.</summary>
public sealed class CategoryRule
{
    internal CategoryRule(string name) => Name = name;

    public string Name { get; set; }
    public string Description { get; set; } = "";
    public List<FolderRule> Folders { get; } = [];
    public List<MappingRow> Mapping { get; } = [];

    /// <summary>True when the category was added after the file was read.</summary>
    public bool IsNew => OriginalName is null;

    // What the file held (the key as written); null for a new category.
    internal string? OriginalName { get; set; }
    internal string OriginalDescription { get; set; } = "";
    internal List<(string Key, string Path)> OriginalFolders { get; set; } = [];
    internal List<(string Code, List<string> Keys)> OriginalMapping { get; set; } = [];

    // A new category's "*" row lists all its folders until "*" is mapped by hand.
    internal bool StarFollowsFolders { get; set; }

    internal MappingRow? Row(string code) => Mapping.FirstOrDefault(r => RulesDocument.Same(r.Code, code));

    internal int FolderIndex(string key) => Folders.FindIndex(f => RulesDocument.Same(f.Key, key));
}

/// <summary>A brand of "brands". Aliases is the one alias field: brands[].aliases plus the brandAlias keys that map to the code.</summary>
public sealed class BrandRule
{
    internal BrandRule(string code) => Code = code;

    public string Code { get; }
    public string Name { get; set; } = "";
    public List<string> Aliases { get; } = [];
    public string Description { get; set; } = "";

    /// <summary>True when the brand was added after the file was read.</summary>
    public bool IsNew => OriginalIndex < 0;

    // Its index in the "brands" array as read (-1 for a new brand) and its fields as read.
    internal int OriginalIndex { get; set; } = -1;
    internal string OriginalName { get; set; } = "";
    internal List<string> OriginalAliases { get; set; } = [];
    internal string OriginalDescription { get; set; } = "";

    internal string CleanName => PmJson.OneLine(Name);
    internal string CleanDescription => PmJson.OneLine(Description);
    internal List<string> CleanAliases => RulesDocument.AliasField(CleanName, Aliases);

    // Name or aliases changed: its brandAlias entries are written again.
    internal bool NamesChanged => CleanName != OriginalName || !CleanAliases.SequenceEqual(OriginalAliases);
    internal bool Changed => NamesChanged || CleanDescription != OriginalDescription;
}

/// <summary>
/// The rules file (<see cref="RulesFile"/>) as an editable model (the settings page edits it; <see cref="RepoConfig"/>
/// reads it). Saving starts from the file as read: unknown keys and every part that was not edited stay as
/// they were, so loading and saving without an edit gives the same JSON. Only the rules file is touched, never a task.
/// </summary>
public sealed class RulesDocument
{
    public const string BackupSuffix = RulesFile.BackupSuffix;
    public const string AnyBrand = "*";

    // Top-level keys that are never categories (as in RepoConfig).
    static readonly string[] Reserved = ["brandAlias", "brands", "brandHint", "categoryOrder", PmJson.AboutKey];

    // A brand code, as a Mission site name may carry it.
    static readonly Regex BrandCode = new("^[A-Za-z0-9]{1,20}$");

    readonly JsonObject? _original;
    readonly HashSet<string> _originalCategories = new(StringComparer.OrdinalIgnoreCase);
    readonly List<BrandRule> _loadedBrands;

    // The file name it was read from; a save writes back to it (null: the root's rules file at save time).
    readonly string? _fileName;

    RulesDocument(JsonObject? json, string? fileName = null)
    {
        _original = json;
        _fileName = fileName;
        foreach (var name in new RepoConfig(json).Categories())
        {
            var o = (JsonObject)json![name]!;
            var cat = new CategoryRule(name) { OriginalName = name, Description = PmJson.Str(o["description"]) };
            cat.OriginalDescription = cat.Description;
            if (o["repos"] is JsonObject repos)
                foreach (var (key, value) in repos) cat.Folders.Add(new FolderRule(key, PmJson.Str(value)));
            if (o["brandMapping"] is JsonObject map)
                foreach (var (code, value) in map) cat.Mapping.Add(new MappingRow(code, PmJson.Strings(value)));
            cat.OriginalFolders = cat.Folders.Select(f => (f.Key, f.Path)).ToList();
            cat.OriginalMapping = cat.Mapping.Select(r => (r.Code, r.Keys.ToList())).ToList();
            Categories.Add(cat);
            _originalCategories.Add(name);
        }

        // The brands RepoConfig.BrandDefinitions() sees: objects with a code, the first one per code.
        var aliasMap = json?["brandAlias"] as JsonObject;
        var elements = Elements(json?["brands"]);
        for (var i = 0; i < elements.Count; i++)
        {
            if (elements[i] is not JsonObject b) continue;
            var code = PmJson.OneLine(PmJson.Str(b["code"]));
            if (code.Length == 0 || Brands.Any(x => Same(x.Code, code))) continue;
            var brand = new BrandRule(code) { Name = PmJson.OneLine(PmJson.Str(b["name"])), Description = PmJson.OneLine(PmJson.Str(b["description"])), OriginalIndex = i };
            brand.Aliases.AddRange(AliasField(brand.Name, PmJson.Strings(b["aliases"]).Concat(AliasKeys(aliasMap, code))));
            brand.OriginalName = brand.Name;
            brand.OriginalAliases = [.. brand.Aliases];
            brand.OriginalDescription = brand.Description;
            Brands.Add(brand);
        }
        _loadedBrands = [.. Brands];
    }

    /// <summary>The categories in the order RepoConfig.Categories() gives (the order of the file once saved).</summary>
    public List<CategoryRule> Categories { get; } = [];

    /// <summary>The brands of "brands", in file order.</summary>
    public List<BrandRule> Brands { get; } = [];

    /// <summary>The rules file of the root; a missing file gives an empty document. A file that does not parse throws, so it is never replaced by an empty one.</summary>
    public static RulesDocument Load(string root)
    {
        var path = RulesFile.PathIn(root);
        if (!File.Exists(path)) return new RulesDocument(null);
        var name = Path.GetFileName(path);
        return PmJson.ReadFile(path) is JsonObject json ? new RulesDocument(json, name) : throw new InvalidDataException(name + " does not hold a JSON object.");
    }

    /// <summary>The file <see cref="Save"/> writes in a root: the one this document was read from, else the root's rules file (categories.json when there is none).</summary>
    public string PathIn(string root) => _fileName is { } name ? Path.Combine(root, name) : RulesFile.PathIn(root);

    /// <summary>A document of the given rules (copied; the caller's object is never changed).</summary>
    public static RulesDocument FromJson(JsonObject? json) => new(json is null ? null : PmJson.Parse(json.ToJsonString()) as JsonObject);

    // ---- Validation ----

    /// <summary>
    /// What would make the file wrong, as codes: category-name (empty, not one line, OTHER or a reserved key),
    /// category-duplicate (ignoring case, also against other top-level keys), folder-key (empty), folder-duplicate,
    /// mapping-duplicate, brand-code (not 1-20 letters or digits) and brand-duplicate. Each code is listed once.
    /// </summary>
    public IReadOnlyList<string> Problems()
    {
        var list = new List<string>();
        void Add(string code)
        {
            if (!list.Contains(code)) list.Add(code);
        }

        // Top-level keys that are not categories (unknown keys included) cannot be taken by one.
        var taken = (_original?.Select(p => p.Key) ?? []).Where(k => !_originalCategories.Contains(k)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cat in Categories)
        {
            var name = cat.Name ?? "";
            if (name.Trim().Length == 0 || PmJson.OneLine(name) != name || Same(name, RepoConfig.Other) || Reserved.Contains(name, StringComparer.OrdinalIgnoreCase))
                Add("category-name");
            else if (!names.Add(name) || taken.Contains(name)) Add("category-duplicate");

            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in cat.Folders)
            {
                if (folder.Key.Trim().Length == 0) Add("folder-key");
                else if (!keys.Add(folder.Key.Trim())) Add("folder-duplicate");
            }
            var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in cat.Mapping)
                if (!codes.Add(row.Code)) Add("mapping-duplicate");
        }

        var brands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var brand in Brands)
        {
            if (!BrandCode.IsMatch(brand.Code)) Add("brand-code");
            else if (!brands.Add(brand.Code)) Add("brand-duplicate");
        }
        return list;
    }

    // ---- Categories ----

    /// <summary>Appends a category with a "*" row that lists all its folders (until "*" is mapped by hand).</summary>
    public CategoryRule AddCategory(string name, string description = "")
    {
        var cat = new CategoryRule(PmJson.OneLine(name)) { Description = description ?? "", StarFollowsFolders = true };
        cat.Mapping.Add(new MappingRow(AnyBrand));
        Categories.Add(cat);
        return cat;
    }

    public void RenameCategory(CategoryRule cat, string newName)
    {
        Own(cat);
        cat.Name = PmJson.OneLine(newName);
    }

    /// <summary>Drops the category from the file (tasks that use it are not touched).</summary>
    public void RemoveCategory(CategoryRule cat)
    {
        Own(cat);
        Categories.Remove(cat);
    }

    public void MoveCategory(int from, int to) => Move(Categories, from, to);

    // ---- Folders ----

    public FolderRule AddFolder(CategoryRule cat, string key, string path)
    {
        Own(cat);
        var folder = new FolderRule((key ?? "").Trim(), (path ?? "").Trim());
        cat.Folders.Add(folder);
        FolderListChanged(cat);
        return folder;
    }

    /// <summary>Renames the folder and its key in every mapping row of the category.</summary>
    public void RenameFolder(CategoryRule cat, FolderRule folder, string newKey)
    {
        Own(cat, folder);
        var old = folder.Key;
        folder.Key = (newKey ?? "").Trim();
        if (!cat.Folders.Any(f => f != folder && Same(f.Key, old)))
            foreach (var row in cat.Mapping)
                for (var i = 0; i < row.Keys.Count; i++)
                    if (Same(row.Keys[i], old)) row.Keys[i] = folder.Key;
        FolderListChanged(cat);
    }

    /// <summary>Removes the folder and drops its key from every mapping row of the category.</summary>
    public void RemoveFolder(CategoryRule cat, FolderRule folder)
    {
        Own(cat, folder);
        cat.Folders.Remove(folder);
        if (!cat.Folders.Any(f => Same(f.Key, folder.Key)))
            foreach (var row in cat.Mapping) row.Keys.RemoveAll(k => Same(k, folder.Key));
        FolderListChanged(cat);
    }

    public void MoveFolder(CategoryRule cat, int from, int to)
    {
        Own(cat);
        Move(cat.Folders, from, to);
        FolderListChanged(cat);
    }

    /// <summary>
    /// Maps a folder for a brand code (or "*") or unmaps it. A new key goes before the first listed key that comes after it
    /// in the folder order; the other keys keep their order. A row that does not exist yet is appended.
    /// </summary>
    public void SetMapped(CategoryRule cat, string brandCodeOrStar, string folderKey, bool mapped)
    {
        Own(cat);
        var code = (brandCodeOrStar ?? "").Trim();
        var key = (folderKey ?? "").Trim();
        if (code == AnyBrand) cat.StarFollowsFolders = false;
        var row = cat.Row(code);
        if (!mapped)
        {
            row?.Keys.RemoveAll(k => Same(k, key));
            return;
        }
        var index = cat.FolderIndex(key);
        if (index < 0) throw new ArgumentException($"The category has no folder '{key}'.", nameof(folderKey));
        if (row is null) cat.Mapping.Add(row = new MappingRow(code));
        if (row.Keys.Any(k => Same(k, key))) return;
        var position = row.Keys.FindIndex(k => cat.FolderIndex(k) > index);
        row.Keys.Insert(position < 0 ? row.Keys.Count : position, cat.Folders[index].Key);
    }

    /// <summary>
    /// Simple mode: no brands at all (none in Brands and no mapping row but "*"). Editing the folder list then sets
    /// "*" to all folder keys in order.
    /// </summary>
    public bool IsSimpleMode(CategoryRule cat) => Brands.Count == 0 && cat.Mapping.All(r => r.Code == AnyBrand);

    // ---- Brands ----

    /// <summary>Appends a brand. Without aliases it starts with the brandAlias keys that already map to the code.</summary>
    public BrandRule AddBrand(string code, string name = "", IEnumerable<string>? aliases = null, string description = "")
    {
        var brand = new BrandRule((code ?? "").Trim()) { Name = PmJson.OneLine(name), Description = PmJson.OneLine(description) };
        brand.Aliases.AddRange(AliasField(brand.Name, aliases ?? AliasKeys(_original?["brandAlias"] as JsonObject, brand.Code)));
        Brands.Add(brand);
        return brand;
    }

    /// <summary>Drops the brand: its "brands" entry, its brandAlias entries and its mapping rows in every category.</summary>
    public void RemoveBrand(BrandRule brand)
    {
        if (!Brands.Remove(brand)) throw new ArgumentException("The brand is not part of this document.", nameof(brand));
        if (Brands.Any(b => Same(b.Code, brand.Code))) return;
        foreach (var cat in Categories) cat.Mapping.RemoveAll(r => Same(r.Code, brand.Code));
    }

    /// <summary>Sets the fields; the aliases are trimmed, without empty ones, the name or duplicates (ignoring case).</summary>
    public void SetBrandFields(BrandRule brand, string name, IEnumerable<string> aliases, string description)
    {
        if (!Brands.Contains(brand)) throw new ArgumentException("The brand is not part of this document.", nameof(brand));
        brand.Name = PmJson.OneLine(name);
        brand.Description = PmJson.OneLine(description);
        var field = AliasField(brand.Name, aliases ?? []);
        brand.Aliases.Clear();
        brand.Aliases.AddRange(field);
    }

    // ---- Writing ----

    /// <summary>The rules as they will be written. Throws InvalidOperationException when <see cref="Problems"/> lists any.</summary>
    public JsonObject ToJson()
    {
        if (Problems() is { Count: > 0 } problems) throw new InvalidOperationException("The rules cannot be written: " + string.Join(", ", problems));
        var source = _original ?? new JsonObject(PmJson.NodeOptions);
        var json = new JsonObject(PmJson.NodeOptions);
        var kept = Categories.Where(c => !c.IsNew).ToDictionary(c => c.OriginalName!, StringComparer.OrdinalIgnoreCase);
        var renamed = kept.Values.Where(c => c.Name != c.OriginalName).ToDictionary(c => c.OriginalName!, c => c.Name, StringComparer.OrdinalIgnoreCase);
        string? brandsKey = KeyOf(source, "brands"), aliasKey = KeyOf(source, "brandAlias"), orderKey = KeyOf(source, "categoryOrder");

        // Every key in its place: categories under their (new) name or dropped, the brand keys updated, the rest as it was.
        foreach (var (key, value) in source)
        {
            if (_originalCategories.Contains(key))
            {
                if (kept.TryGetValue(key, out var cat)) json.Add(cat.Name, WriteCategory(cat, (JsonObject)value!));
            }
            else if (key == brandsKey) json.Add(key, WriteBrands(value));
            else if (key == aliasKey) json.Add(key, WriteAliases(value));
            else if (key == orderKey) json.Add(key, RenameInOrder(value, renamed));
            else json.Add(key, value?.DeepClone());
        }
        foreach (var cat in Categories.Where(c => c.IsNew)) json.Add(cat.Name, NewCategory(cat));
        if (brandsKey is null && Brands.Count > 0) json.Add("brands", WriteBrands(null));
        if (aliasKey is null && WriteAliases(null) is JsonObject { Count: > 0 } aliases) json.Add("brandAlias", aliases);

        // categoryOrder only changes when the file would not give the model's order by itself.
        var names = Categories.Select(c => c.Name).ToList();
        if (!new RepoConfig(json).Categories().SequenceEqual(names, StringComparer.Ordinal))
        {
            var order = PmJson.Array(names);
            if (orderKey is null) json.Add("categoryOrder", order);
            else json.SetAt(json.IndexOf(orderKey), order);
        }
        return json;
    }

    /// <summary>
    /// Writes the rules file (<see cref="PathIn"/>) atomically (UTF-8 without BOM). The file it replaces is kept as
    /// &lt;file&gt;.bak (one backup, overwritten each time). A file created here gets <paramref name="about"/> as its
    /// "_about" note. Throws InvalidOperationException when <see cref="Problems"/> lists any.
    /// </summary>
    public void Save(string root, string? about = null)
    {
        var json = ToJson();
        Directory.CreateDirectory(root);
        var path = PathIn(root);
        if (File.Exists(path)) File.Copy(path, RulesFile.BackupOf(path), overwrite: true);
        else if (_original is null && about is { Length: > 0 }) json.Insert(0, PmJson.AboutKey, about);
        PmJson.WriteFileAtomic(path, json);
    }

    JsonObject WriteCategory(CategoryRule cat, JsonObject original)
    {
        var o = (JsonObject)original.DeepClone();
        if (cat.Description != cat.OriginalDescription)
        {
            var key = KeyOf(o, "description");
            var text = (cat.Description ?? "").Trim();
            if (text.Length == 0)
            {
                if (key is not null) o.Remove(key);
            }
            else if (key is null) o.Insert(0, "description", text);
            else o.SetAt(o.IndexOf(key), text);
        }
        if (!cat.Folders.Select(f => (f.Key, f.Path)).SequenceEqual(cat.OriginalFolders)) Put(o, "repos", Repos(cat));
        if (!SameMapping(cat)) Put(o, "brandMapping", Mapping(cat, original["brandMapping"] as JsonObject));
        // Still a category for RepoConfig when its only marker (the description) was cleared.
        if (KeyOf(o, "repos") is null && KeyOf(o, "brandMapping") is null && KeyOf(o, "description") is null) o.Add("repos", new JsonObject(PmJson.NodeOptions));
        return o;
    }

    static JsonObject NewCategory(CategoryRule cat)
    {
        var o = new JsonObject(PmJson.NodeOptions);
        if (!string.IsNullOrWhiteSpace(cat.Description)) o.Add("description", cat.Description.Trim());
        o.Add("repos", Repos(cat));
        var map = new JsonObject(PmJson.NodeOptions);
        foreach (var row in cat.Mapping)
            if (row.Keys.Count > 0 || row.Code == AnyBrand) map.Add(row.Code, PmJson.Array(row.Keys));
        o.Add("brandMapping", map);
        return o;
    }

    static JsonObject Repos(CategoryRule cat)
    {
        var repos = new JsonObject(PmJson.NodeOptions);
        foreach (var folder in cat.Folders) repos.Add(folder.Key, folder.Path ?? "");
        return repos;
    }

    static bool SameMapping(CategoryRule cat) =>
        cat.Mapping.Count == cat.OriginalMapping.Count
        && cat.Mapping.Zip(cat.OriginalMapping).All(p => p.First.Code == p.Second.Code && p.First.Keys.SequenceEqual(p.Second.Keys));

    // Rows in their original order (an untouched row as it was), new rows appended; empty rows go, except "*" when it was there.
    static JsonObject Mapping(CategoryRule cat, JsonObject? original)
    {
        var map = new JsonObject(PmJson.NodeOptions);
        var used = new HashSet<MappingRow>();
        foreach (var (code, keys) in cat.OriginalMapping)
        {
            var row = cat.Mapping.FirstOrDefault(r => Same(r.Code, code) && !used.Contains(r));
            if (row is null) continue;
            used.Add(row);
            if (row.Keys.SequenceEqual(keys)) map.Add(code, original?[code]?.DeepClone());
            else if (row.Keys.Count > 0 || code == AnyBrand) map.Add(code, PmJson.Array(row.Keys));
        }
        foreach (var row in cat.Mapping.Where(r => !used.Contains(r)))
            if (row.Keys.Count > 0) map.Add(row.Code, PmJson.Array(row.Keys));
        return map;
    }

    IEnumerable<BrandRule> RemovedBrands => _loadedBrands.Where(b => !Brands.Contains(b));

    JsonNode? WriteBrands(JsonNode? original)
    {
        var removed = RemovedBrands.Select(b => b.Code).ToList();
        if (removed.Count == 0 && !Brands.Any(b => b.IsNew || b.Changed)) return original?.DeepClone();
        var array = new JsonArray(PmJson.NodeOptions);
        var elements = Elements(original);
        for (var i = 0; i < elements.Count; i++)
        {
            var element = elements[i];
            var brand = Brands.FirstOrDefault(b => b.OriginalIndex == i);
            if (brand is not null) array.Add(brand.Changed ? UpdatedBrand(brand, (JsonObject)element!) : element!.DeepClone());
            else if (_loadedBrands.Any(b => b.OriginalIndex == i)) continue;
            // A second entry with a removed brand's code would otherwise take its place.
            else if (element is JsonObject o && removed.Contains(PmJson.OneLine(PmJson.Str(o["code"])), StringComparer.OrdinalIgnoreCase)) continue;
            else array.Add(element?.DeepClone());
        }
        foreach (var brand in Brands.Where(b => b.IsNew))
            array.Add(new JsonObject(PmJson.NodeOptions)
            {
                ["code"] = brand.Code,
                ["name"] = brand.CleanName,
                ["aliases"] = PmJson.Array(brand.CleanAliases),
                ["description"] = brand.CleanDescription,
            });
        return array;
    }

    static JsonObject UpdatedBrand(BrandRule brand, JsonObject original)
    {
        var o = (JsonObject)original.DeepClone();
        if (brand.CleanName != brand.OriginalName) Put(o, "name", brand.CleanName);
        if (!brand.CleanAliases.SequenceEqual(brand.OriginalAliases)) Put(o, "aliases", PmJson.Array(brand.CleanAliases));
        if (brand.CleanDescription != brand.OriginalDescription) Put(o, "description", brand.CleanDescription);
        return o;
    }

    // The entries of removed, new and renamed brands are written again from the alias field; all others stay as they are.
    JsonNode? WriteAliases(JsonNode? original)
    {
        var rewritten = Brands.Where(b => b.IsNew || b.NamesChanged).ToList();
        var codes = RemovedBrands.Concat(rewritten).Select(b => b.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (codes.Count == 0) return original?.DeepClone();
        var map = original is JsonObject o ? (JsonObject)o.DeepClone() : new JsonObject(PmJson.NodeOptions);
        foreach (var key in map.Where(p => codes.Contains(PmJson.Str(p.Value).Trim())).Select(p => p.Key).ToList()) map.Remove(key);
        foreach (var brand in rewritten)
        {
            var name = brand.CleanName;
            IEnumerable<string> keys = name.Length > 0 && !Same(name, brand.Code) ? [name, .. brand.CleanAliases] : brand.CleanAliases;
            foreach (var key in keys)
            {
                // Never take over another code's entry, nor another brand's own code.
                if (KeyOf(map, key) is not null || Brands.Any(b => b != brand && Same(b.Code, key))) continue;
                map.Add(key, brand.Code);
            }
        }
        return map;
    }

    static JsonNode? RenameInOrder(JsonNode? order, Dictionary<string, string> renamed)
    {
        JsonNode? Renamed(JsonNode? n) =>
            n is JsonValue v && v.TryGetValue(out string? s) && renamed.TryGetValue(s.Trim(), out var to) ? JsonValue.Create(to) : n?.DeepClone();
        if (renamed.Count == 0) return order?.DeepClone();
        if (order is not JsonArray a) return Renamed(order);
        var copy = new JsonArray(PmJson.NodeOptions);
        foreach (var item in a) copy.Add(Renamed(item));
        return copy;
    }

    // ---- Helpers ----

    void Own(CategoryRule cat, FolderRule? folder = null)
    {
        if (!Categories.Contains(cat)) throw new ArgumentException("The category is not part of this document.", nameof(cat));
        if (folder is not null && !cat.Folders.Contains(folder)) throw new ArgumentException("The folder is not part of the category.", nameof(folder));
    }

    void FolderListChanged(CategoryRule cat)
    {
        if (!cat.StarFollowsFolders && !IsSimpleMode(cat)) return;
        var star = cat.Row(AnyBrand);
        if (star is null) cat.Mapping.Add(star = new MappingRow(AnyBrand));
        star.Keys.Clear();
        star.Keys.AddRange(cat.Folders.Select(f => f.Key));
    }

    static void Move<T>(List<T> list, int from, int to)
    {
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
    }

    internal static bool Same(string? a, string? b) => string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The alias field: one-line, non-empty, not the name, without duplicates (ignoring case), in order.</summary>
    internal static List<string> AliasField(string name, IEnumerable<string> aliases)
    {
        var list = new List<string>();
        foreach (var alias in aliases.Select(a => PmJson.OneLine(a)))
            if (alias.Length > 0 && !Same(alias, name) && !list.Any(x => Same(x, alias))) list.Add(alias);
        return list;
    }

    static IEnumerable<string> AliasKeys(JsonObject? aliasMap, string code) =>
        aliasMap is null ? [] : aliasMap.Where(p => Same(PmJson.Str(p.Value), code)).Select(p => p.Key).ToList();

    static List<JsonNode?> Elements(JsonNode? node) => node switch
    {
        JsonArray a => [.. a],
        JsonObject => [node],
        _ => [],
    };

    static string? KeyOf(JsonObject o, string name) => o.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

    // Replaces the value under the key as written (same place), or appends the key.
    static void Put(JsonObject o, string name, JsonNode? value)
    {
        var key = KeyOf(o, name);
        if (key is null) o.Add(name, value);
        else o.SetAt(o.IndexOf(key), value);
    }
}
