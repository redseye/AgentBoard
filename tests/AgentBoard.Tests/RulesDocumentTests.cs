using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBoard.Core;

namespace AgentBoard.Tests;

/// <summary>
/// The rules file as an editable model: saving without an edit gives the same JSON, an edit changes only what it edits,
/// and what is written reads back the same through RulesDocument and RepoConfig.
/// </summary>
public class RulesDocumentTests
{
    static string Sample => File.ReadAllText(Path.Combine(Repo.App, "Samples", "categories.sample.json"));

    /// <summary>
    /// Unknown keys at every level, mixed-case keys, a category without brandMapping, one with repos only and one with only
    /// a description, brandAlias entries without a "brands" entry, a duplicate and a code-less brand, a "*" row written as a
    /// single string, OTHER as an object and a categoryOrder that names a missing category.
    /// </summary>
    const string Odd = """
        {
          "_comment": "invented rules with odd corners",
          "x-extra": { "nested": [1, 2.5, { "deep": true }], "empty": {} },
          "CategoryOrder": ["Missing", "web", "Batch"],
          "BrandAlias": { "_note": "not a code", "Acme Shop": "acm", "Foo Inc": "FOO" },
          "Brands": [
            { "code": "ACM", "name": "Acme", "aliases": ["Acme Corp"], "description": "", "color": "red" },
            { "code": "acm", "name": "a duplicate code" },
            { "name": "no code", "x": 1 }
          ],
          "brandHint": "use the English name",
          "Web": {
            "Description": "the site",
            "Repos": { "Root": "C:\\w", "acm": "C:\\w\\acm" },
            "BrandMapping": { "acm": ["Root", "acm"], "FOO": ["Root"], "*": "Root" },
            "owner": { "team": "blue" }
          },
          "Batch": { "repos": { "default": "C:\\b" } },
          "Admin": { "description": "staff tools", "repos": { "default": "C:\\a" } },
          "Notes": { "description": "only a description" },
          "OTHER": { "repos": { "x": "C:\\o" } },
          "notACategory": { "foo": 1 },
          "list": [1, "two", null]
        }
        """;

    /// <summary>No brands at all: both categories are in simple mode.</summary>
    const string NoBrands = """
        {
          "SHOP": { "repos": { "one": "C:\\one" }, "brandMapping": { "*": ["one"] } },
          "DOCS": { "repos": { "main": "C:\\docs" } }
        }
        """;

    static readonly Func<string, bool> Exists = _ => true;

    static string Text(string which) => which switch
    {
        "sample" => Sample,
        "test-rules" => TestRules.RulesFile,
        "no-brands" => NoBrands,
        _ => Odd,
    };

    static RulesDocument Doc(string text) => RulesDocument.FromJson(Json.Obj(text));

    static CategoryRule Cat(RulesDocument doc, string name) => doc.Categories.Single(c => c.Name == name);

    static FolderRule Folder(CategoryRule cat, string key) => cat.Folders.Single(f => f.Key == key);

    static BrandRule Brand(RulesDocument doc, string code) => doc.Brands.Single(b => b.Code == code);

    static List<string> Keys(JsonNode? node) => ((JsonObject)node!).Select(p => p.Key).ToList();

    static List<string> Row(JsonNode? json, string category, string code) => PmJson.Strings(json![category]!["brandMapping"]![code]);

    static void AssertJson(JsonNode? expected, JsonNode? actual) => Assert.True(JsonNode.DeepEquals(expected, actual), PmJson.Serialize(actual));

    /// <summary>A root that holds only the rules file.</summary>
    static TempRoot RootWith(string text)
    {
        var root = new TempRoot();
        root.File(RepoConfig.FileName, text);
        return root;
    }

    /// <summary>Saves, then reads the file back as RepoConfig does; saving the reloaded document again changes nothing.</summary>
    static (JsonObject Json, RepoConfig Config, RulesDocument Again) SaveAndReload(RulesDocument doc, TempRoot root)
    {
        doc.Save(root.Path);
        var json = (JsonObject)PmJson.ReadFile(RulesFile.PathIn(root.Path))!;
        var again = RulesDocument.FromJson(json);
        Assert.Empty(again.Problems());
        Assert.Equal(PmJson.Serialize(json), PmJson.Serialize(again.ToJson()));
        return (json, RepoConfig.Load(root.Path), again);
    }

    [Theory]
    [InlineData("sample")]
    [InlineData("test-rules")]
    [InlineData("odd")]
    [InlineData("no-brands")]
    public void Loading_and_saving_without_an_edit_gives_the_same_json(string which)
    {
        var original = Json.Obj(Text(which));
        var doc = RulesDocument.FromJson(original);
        Assert.Empty(doc.Problems());
        AssertJson(original, doc.ToJson());

        using var root = RootWith(Text(which));
        var (json, _, _) = SaveAndReload(RulesDocument.Load(root.Path), root);
        AssertJson(original, json);
        // Not only equal: the same keys, spelled the same, in the same order.
        Assert.Equal(PmJson.Serialize(original), PmJson.Serialize(json));
    }

    [Fact]
    public void The_model_holds_what_RepoConfig_reads()
    {
        var doc = Doc(Odd);
        var config = new RepoConfig(Json.Obj(Odd));
        Assert.Equal(["Web", "Batch", "Admin", "Notes"], config.Categories());
        Assert.Equal(config.Categories(), doc.Categories.Select(c => c.Name));
        Assert.Equal(["ACM"], config.BrandDefinitions().Select(b => b.Code));
        Assert.Equal(["ACM"], doc.Brands.Select(b => b.Code));
        var web = Cat(doc, "Web");
        Assert.Equal("the site", web.Description);
        Assert.Equal(["Root", "acm"], web.Folders.Select(f => f.Key));
        Assert.Equal([@"C:\w", @"C:\w\acm"], web.Folders.Select(f => f.Path));
        Assert.Equal(["acm", "FOO", "*"], web.Mapping.Select(r => r.Code));
        Assert.Equal(["Root"], web.Mapping[2].Keys);
        Assert.Empty(Cat(doc, "Batch").Mapping);
        Assert.False(web.IsNew);

        // The alias field: brands[].aliases, then the brandAlias keys of the code (any case), without the name or duplicates.
        Assert.Equal(["Acme Corp", "Acme Shop"], Brand(doc, "ACM").Aliases);
        var aliases = Doc("""
            {
              "brandAlias": { "Acme": "ACM", "acme corp": "acm", "Other": "XYZ", "Shop": " ACM " },
              "brands": [ { "code": "ACM", "name": "Acme", "aliases": ["Acme Corp", "AC", "ac", ""] } ]
            }
            """);
        Assert.Equal(["Acme Corp", "AC", "Shop"], Brand(aliases, "ACM").Aliases);
        Assert.Equal(["Globex Inc"], Brand(Doc(Sample), "GLX").Aliases);
    }

    [Fact]
    public void A_missing_file_is_an_empty_document_and_a_broken_one_is_refused()
    {
        using var root = new TempRoot();
        var doc = RulesDocument.Load(root.Path);
        Assert.Empty(doc.Categories);
        Assert.Empty(doc.Brands);
        AssertJson(new JsonObject(), doc.ToJson());

        var one = doc.AddCategory("ONE");
        doc.AddFolder(one, "main", @"C:\one");
        var (json, config, _) = SaveAndReload(doc, root);
        // With no rules file at all, the first save creates categories.json (and no backup).
        Assert.Equal([RulesFile.FileName], Directory.GetFiles(root.Path).Select(Path.GetFileName));
        AssertJson(Json.Obj("""{ "ONE": { "repos": { "main": "C:\\one" }, "brandMapping": { "*": ["main"] } } }"""), json);
        Assert.Equal(["ONE"], config.Categories());
        Assert.Equal([@"C:\one"], config.CwdCandidates("ONE", "", Exists));

        root.File(@"bad\" + RepoConfig.FileName, "{ not json");
        Assert.ThrowsAny<JsonException>(() => RulesDocument.Load(Path.Combine(root.Path, "bad")));
        root.File(@"list\" + RepoConfig.FileName, "[1]");
        Assert.Throws<InvalidDataException>(() => RulesDocument.Load(Path.Combine(root.Path, "list")));
    }

    [Fact]
    public void A_new_category_is_appended_with_star_listing_its_folders()
    {
        using var root = RootWith(TestRules.RulesFile);
        var doc = RulesDocument.Load(root.Path);
        var cat = doc.AddCategory("REPORTS", "monthly reports");
        Assert.True(cat.IsNew);
        doc.AddFolder(cat, "main", @"C:\work\reports");
        doc.AddFolder(cat, "extra", @"C:\work\reports\extra");
        var (json, config, again) = SaveAndReload(doc, root);
        AssertJson(Json.Obj("""
            { "description": "monthly reports", "repos": { "main": "C:\\work\\reports", "extra": "C:\\work\\reports\\extra" }, "brandMapping": { "*": ["main", "extra"] } }
            """), json["REPORTS"]);
        Assert.Equal(["description", "repos", "brandMapping"], Keys(json["REPORTS"]));
        Assert.Equal("REPORTS", Keys(json)[^1]);
        Assert.Equal(["PORTAL", "WEB", "ADMIN", "BATCH", "REPORTS"], config.Categories());
        Assert.Equal("monthly reports", config.Description("REPORTS"));
        Assert.Empty(config.Brands("REPORTS"));
        Assert.Equal([@"C:\work\reports", @"C:\work\reports\extra"], config.CwdCandidates("REPORTS", "ACM", Exists));
        Assert.Equal(["main", "extra"], Cat(again, "REPORTS").Folders.Select(f => f.Key));
        json.Remove("REPORTS");
        AssertJson(Json.Obj(TestRules.RulesFile), json);                    // nothing else changed, categoryOrder included

        // A brand row of its own; "*" keeps following the folders until it is mapped by hand.
        cat = Cat(doc, "REPORTS");
        doc.SetMapped(cat, "ACM", "extra", true);
        doc.AddFolder(cat, "archive", @"C:\work\archive");
        (json, config, _) = SaveAndReload(doc, root);
        Assert.Equal(["main", "extra", "archive"], Row(json, "REPORTS", "*"));
        Assert.Equal(["extra"], Row(json, "REPORTS", "ACM"));
        Assert.Equal(["ACM"], config.Brands("REPORTS"));
        Assert.Equal([@"C:\work\reports\extra"], config.CwdCandidates("REPORTS", "ACM", Exists));
        doc.SetMapped(cat, "*", "main", false);
        doc.AddFolder(cat, "late", @"C:\work\late");
        (json, _, _) = SaveAndReload(doc, root);
        Assert.Equal(["extra", "archive"], Row(json, "REPORTS", "*"));
    }

    [Fact]
    public void Renaming_a_category_keeps_its_place_and_updates_categoryOrder()
    {
        var original = Json.Obj(TestRules.RulesFile);
        using var root = RootWith(TestRules.RulesFile);
        var doc = RulesDocument.Load(root.Path);
        doc.RenameCategory(Cat(doc, "WEB"), " SITE ");
        var (json, config, again) = SaveAndReload(doc, root);
        Assert.Equal(Keys(original).Select(k => k == "WEB" ? "SITE" : k), Keys(json));
        AssertJson(original["WEB"], json["SITE"]);
        Assert.Equal(["PORTAL", "SITE", "ADMIN", "BATCH"], PmJson.Strings(json["categoryOrder"]));
        Assert.Equal(["PORTAL", "SITE", "ADMIN", "BATCH"], config.Categories());
        Assert.Equal(["GLX", "ACM"], config.Brands("SITE"));
        Assert.Equal([@"C:\work\web"], config.CwdCandidates("SITE", config.ResolveBrand("Acme Corp"), Exists));
        Assert.Equal("the public website", config.Description("SITE"));
        Assert.Equal(["PORTAL", "SITE", "ADMIN", "BATCH"], again.Categories.Select(c => c.Name));

        // Without a categoryOrder none is added; a change of case only is a rename too.
        using var root2 = RootWith(NoBrands);
        var plain = RulesDocument.Load(root2.Path);
        plain.RenameCategory(Cat(plain, "SHOP"), "STORE");
        plain.RenameCategory(Cat(plain, "DOCS"), "Docs");
        (json, config, _) = SaveAndReload(plain, root2);
        Assert.Equal(["STORE", "Docs"], Keys(json));
        Assert.Equal(["STORE", "Docs"], config.Categories());
        AssertJson(Json.Obj(NoBrands)["SHOP"], json["STORE"]);

        // Two categories that swap names each keep their place and their value.
        using var root3 = RootWith(TestRules.RulesFile);
        var swap = RulesDocument.Load(root3.Path);
        var (web, admin) = (Cat(swap, "WEB"), Cat(swap, "ADMIN"));
        swap.RenameCategory(web, "ADMIN");
        swap.RenameCategory(admin, "WEB");
        (json, config, _) = SaveAndReload(swap, root3);
        Assert.Equal(["categoryOrder", "brandAlias", "brands", "BATCH", "ADMIN", "WEB", "PORTAL"], Keys(json));
        AssertJson(original["WEB"], json["ADMIN"]);
        AssertJson(original["ADMIN"], json["WEB"]);
        Assert.Equal(["PORTAL", "ADMIN", "WEB", "BATCH"], PmJson.Strings(json["categoryOrder"]));
        Assert.Equal(["PORTAL", "ADMIN", "WEB", "BATCH"], config.Categories());
        Assert.Equal(["GLX", "ACM"], config.Brands("ADMIN"));
    }

    [Fact]
    public void Removing_a_category_deletes_its_key_only()
    {
        var original = Json.Obj(TestRules.RulesFile);
        using var root = RootWith(TestRules.RulesFile);
        var doc = RulesDocument.Load(root.Path);
        doc.RemoveCategory(Cat(doc, "ADMIN"));
        var (json, config, _) = SaveAndReload(doc, root);
        Assert.False(json.ContainsKey("ADMIN"));
        Assert.Equal(["PORTAL", "WEB", "BATCH"], config.Categories());
        original.Remove("ADMIN");
        AssertJson(original, json);                                         // categoryOrder as it was
        Assert.Equal(Keys(original), Keys(json));
    }

    [Fact]
    public void Moving_categories_writes_categoryOrder_and_never_reorders_the_keys()
    {
        var original = Json.Obj(TestRules.RulesFile);
        using var root = RootWith(TestRules.RulesFile);
        var doc = RulesDocument.Load(root.Path);
        doc.MoveCategory(3, 0);
        var (json, config, again) = SaveAndReload(doc, root);
        Assert.Equal(["BATCH", "PORTAL", "WEB", "ADMIN"], PmJson.Strings(json["categoryOrder"]));
        Assert.Equal(["BATCH", "PORTAL", "WEB", "ADMIN"], config.Categories());
        Assert.Equal(Keys(original), Keys(json));
        Assert.Equal(["BATCH", "PORTAL", "WEB", "ADMIN"], again.Categories.Select(c => c.Name));

        // No categoryOrder before: it is appended only while the order differs from the file's.
        using var root2 = RootWith(NoBrands);
        var plain = RulesDocument.Load(root2.Path);
        plain.MoveCategory(1, 0);
        (json, config, _) = SaveAndReload(plain, root2);
        Assert.Equal(["SHOP", "DOCS", "categoryOrder"], Keys(json));
        Assert.Equal(["DOCS", "SHOP"], PmJson.Strings(json["categoryOrder"]));
        Assert.Equal(["DOCS", "SHOP"], config.Categories());
        plain.MoveCategory(0, 1);
        (json, _, _) = SaveAndReload(plain, root2);
        AssertJson(Json.Obj(NoBrands), json);
    }

    [Fact]
    public void Descriptions_are_set_inserted_removed_or_left_alone()
    {
        var original = Json.Obj(TestRules.RulesFile);
        using var root = RootWith(TestRules.RulesFile);
        var doc = RulesDocument.Load(root.Path);
        Cat(doc, "ADMIN").Description = "staff tools";                     // absent before: inserted first
        Cat(doc, "WEB").Description = " ";                                  // cleared: removed
        Cat(doc, "BATCH").Description = "nightly jobs";                     // changed: set in place
        Cat(doc, "PORTAL").Description = "";                                // absent and empty: untouched
        var (json, config, _) = SaveAndReload(doc, root);
        Assert.Equal(["description", "repos", "brandMapping"], Keys(json["ADMIN"]));
        Assert.Equal("staff tools", config.Description("ADMIN"));
        Assert.Equal(["repos", "brandMapping"], Keys(json["WEB"]));
        Assert.Equal(["description", "repos", "brandMapping"], Keys(json["BATCH"]));
        Assert.Equal("nightly jobs", config.Description("BATCH"));
        AssertJson(original["PORTAL"], json["PORTAL"]);

        // A category that only has a description stays a category when it is cleared.
        using var root2 = RootWith(Odd);
        var odd = RulesDocument.Load(root2.Path);
        Cat(odd, "Notes").Description = "";
        (json, config, _) = SaveAndReload(odd, root2);
        AssertJson(Json.Obj("""{ "repos": {} }"""), json["Notes"]);
        Assert.Equal(["Web", "Batch", "Admin", "Notes"], config.Categories());
    }

    [Fact]
    public void Renaming_a_folder_renames_it_in_every_mapping_row()
    {
        using var root = RootWith(Sample);
        var doc = RulesDocument.Load(root.Path);
        var web = Cat(doc, "WEB");
        doc.RenameFolder(web, Folder(web, "ROOT"), "BASE");
        var (json, config, again) = SaveAndReload(doc, root);
        Assert.Equal(["BASE", "ACM", "GLX"], Keys(json["WEB"]!["repos"]));
        Assert.Equal(@"C:\Work\web", PmJson.Str(json["WEB"]!["repos"]!["BASE"]));
        Assert.Equal(["BASE", "ACM"], Row(json, "WEB", "ACM"));
        Assert.Equal(["BASE", "GLX"], Row(json, "WEB", "GLX"));
        Assert.Equal(["BASE"], Row(json, "WEB", "*"));
        Assert.Equal([@"C:\Work\web", @"C:\Work\web\acme"], config.CwdCandidates("WEB", config.ResolveBrand("Acme Corp"), Exists));
        Assert.Equal([@"C:\Work\web"], config.CwdCandidates("WEB", "INI", Exists));
        Assert.Equal(["ACM", "GLX"], config.Brands("WEB"));
        Assert.Equal(["ACM", "GLX", "*"], Cat(again, "WEB").Mapping.Select(r => r.Code));
        AssertJson(Json.Obj(Sample)["ADMIN"], json["ADMIN"]);
    }

    [Fact]
    public void Removing_a_folder_prunes_the_mapping_rows()
    {
        using var root = RootWith(Sample);
        var doc = RulesDocument.Load(root.Path);
        var web = Cat(doc, "WEB");
        doc.RemoveFolder(web, Folder(web, "GLX"));
        var (json, config, _) = SaveAndReload(doc, root);
        Assert.Equal(["ROOT", "ACM"], Keys(json["WEB"]!["repos"]));
        Assert.Equal(["ROOT"], Row(json, "WEB", "GLX"));
        Assert.Equal(["ACM", "GLX"], config.Brands("WEB"));
        Assert.Equal([@"C:\Work\web"], config.CwdCandidates("WEB", "GLX", Exists));

        // Rows left empty are dropped, except "*" when it was there.
        using var root2 = RootWith(TestRules.RulesFile);
        var rules = RulesDocument.Load(root2.Path);
        var site = Cat(rules, "WEB");
        rules.RemoveFolder(site, Folder(site, "ROOT"));
        (json, config, _) = SaveAndReload(rules, root2);
        AssertJson(Json.Obj("""{ "description": "the public website", "repos": {}, "brandMapping": { "*": [] } }"""), json["WEB"]);
        Assert.Empty(config.Brands("WEB"));
        Assert.Empty(config.CwdCandidates("WEB", "ACM", Exists));
    }

    [Fact]
    public void With_brands_moving_or_adding_a_folder_leaves_the_mapping_alone()
    {
        var original = Json.Obj(Sample);
        using var root = RootWith(Sample);
        var doc = RulesDocument.Load(root.Path);
        var web = Cat(doc, "WEB");
        Assert.False(doc.IsSimpleMode(web));
        doc.MoveFolder(web, 2, 0);
        doc.AddFolder(Cat(doc, "ADMIN"), "tools", @"C:\Work\tools");
        var (json, config, _) = SaveAndReload(doc, root);
        Assert.Equal(["GLX", "ROOT", "ACM"], Keys(json["WEB"]!["repos"]));
        AssertJson(original["WEB"]!["brandMapping"], json["WEB"]!["brandMapping"]);
        Assert.Equal(["default", "tools"], Keys(json["ADMIN"]!["repos"]));
        AssertJson(original["ADMIN"]!["brandMapping"], json["ADMIN"]!["brandMapping"]);
        Assert.Equal([@"C:\Work\web", @"C:\Work\web\acme"], config.CwdCandidates("WEB", "ACM", Exists));
        Assert.Equal([@"C:\Work\admin"], config.CwdCandidates("ADMIN", "", Exists));
    }

    [Fact]
    public void In_simple_mode_star_follows_the_folder_list()
    {
        using var root = RootWith(NoBrands);
        var doc = RulesDocument.Load(root.Path);
        var shop = Cat(doc, "SHOP");
        Assert.True(doc.IsSimpleMode(shop));

        void Check(string[] star, string[] paths)
        {
            var (json, config, _) = SaveAndReload(doc, root);
            Assert.Equal(star, Row(json, "SHOP", "*"));
            Assert.Equal(star, Keys(json["SHOP"]!["repos"]));
            Assert.Equal(["*"], Keys(json["SHOP"]!["brandMapping"]));
            Assert.Equal(paths, config.CwdCandidates("SHOP", config.ResolveBrand("anyone"), Exists));
        }

        doc.AddFolder(shop, "two", @"C:\two");
        Check(["one", "two"], [@"C:\one", @"C:\two"]);
        doc.MoveFolder(shop, 1, 0);
        Check(["two", "one"], [@"C:\two", @"C:\one"]);
        doc.RenameFolder(shop, Folder(shop, "one"), "uno");
        Check(["two", "uno"], [@"C:\two", @"C:\one"]);
        doc.RemoveFolder(shop, Folder(shop, "two"));
        Check(["uno"], [@"C:\one"]);

        // A category with repos only gets its "*" row.
        var docs = Cat(doc, "DOCS");
        doc.AddFolder(docs, "old", @"C:\old");
        var (json, config, _) = SaveAndReload(doc, root);
        AssertJson(Json.Obj("""{ "repos": { "main": "C:\\docs", "old": "C:\\old" }, "brandMapping": { "*": ["main", "old"] } }"""), json["DOCS"]);
        Assert.Equal([@"C:\docs", @"C:\old"], config.CwdCandidates("DOCS", "", Exists));

        // Once there is a brand, folder edits no longer touch "*".
        doc.AddBrand("ACM");
        Assert.False(doc.IsSimpleMode(shop));
        doc.AddFolder(shop, "three", @"C:\three");
        (json, _, _) = SaveAndReload(doc, root);
        Assert.Equal(["uno"], Row(json, "SHOP", "*"));
        Assert.Equal(["uno", "three"], Keys(json["SHOP"]!["repos"]));
    }

    [Fact]
    public void Mapping_a_folder_keeps_the_folder_order()
    {
        using var root = RootWith(Sample);
        var doc = RulesDocument.Load(root.Path);
        var web = Cat(doc, "WEB");
        List<string> RowKeys(string code) => web.Mapping.Single(r => r.Code == code).Keys;
        doc.SetMapped(web, "*", "GLX", true);
        Assert.Equal(["ROOT", "GLX"], RowKeys("*"));
        doc.SetMapped(web, "*", "acm", true);                               // any case; written as the folder's key
        Assert.Equal(["ROOT", "ACM", "GLX"], RowKeys("*"));
        doc.SetMapped(web, "*", "ACM", true);                               // already there
        Assert.Equal(["ROOT", "ACM", "GLX"], RowKeys("*"));
        doc.SetMapped(web, "ACM", "ROOT", false);
        Assert.Equal(["ACM"], RowKeys("ACM"));
        doc.SetMapped(web, "ACM", "ROOT", true);
        Assert.Equal(["ROOT", "ACM"], RowKeys("ACM"));
        doc.SetMapped(web, "INI", "GLX", true);                             // a new row
        doc.SetMapped(web, "GLX", "ROOT", false);
        doc.SetMapped(web, "GLX", "GLX", false);                            // emptied: dropped on save
        Assert.Throws<ArgumentException>(() => doc.SetMapped(web, "ACM", "NOPE", true));

        var (json, config, _) = SaveAndReload(doc, root);
        Assert.Equal(["ACM", "*", "INI"], Keys(json["WEB"]!["brandMapping"]));
        Assert.Equal(["ROOT", "ACM", "GLX"], Row(json, "WEB", "*"));
        Assert.Equal(["ROOT", "ACM"], Row(json, "WEB", "ACM"));
        Assert.Equal(["GLX"], Row(json, "WEB", "INI"));
        Assert.Equal(["ACM", "INI"], config.Brands("WEB"));
        Assert.Equal([@"C:\Work\web\globex"], config.CwdCandidates("WEB", "INI", Exists));
        Assert.Equal([@"C:\Work\web", @"C:\Work\web\acme", @"C:\Work\web\globex"], config.CwdCandidates("WEB", config.ResolveBrand("Globex Inc"), Exists));

        // A row out of folder order keeps its order: the new key goes before the first key that comes after it.
        var odd = Doc("""{ "brands": [ { "code": "ACM" } ], "WEB": { "repos": { "A": "C:\\a", "B": "C:\\b", "C": "C:\\c" }, "brandMapping": { "*": ["C", "A"] } } }""");
        odd.SetMapped(Cat(odd, "WEB"), "*", "B", true);
        Assert.Equal(["B", "C", "A"], Cat(odd, "WEB").Mapping[0].Keys);
    }

    [Fact]
    public void Adding_a_brand_writes_its_entry_and_its_aliases()
    {
        var original = Json.Obj(Sample);
        using var root = RootWith(Sample);
        var doc = RulesDocument.Load(root.Path);
        var umb = doc.AddBrand("UMB", " Umbrella ", ["Umbrella Corp", "UC", "umbrella", ""], "the third shop");
        Assert.True(umb.IsNew);
        Assert.Equal(["Umbrella Corp", "UC"], umb.Aliases);
        var (json, config, again) = SaveAndReload(doc, root);
        AssertJson(Json.Obj("""{ "code": "UMB", "name": "Umbrella", "aliases": ["Umbrella Corp", "UC"], "description": "the third shop" }"""), json["brands"]![3]);
        Assert.Equal(["_comment", "Acme Corp", "Globex Inc", "Umbrella", "Umbrella Corp", "UC"], Keys(json["brandAlias"]));
        Assert.Equal("UMB", config.ResolveBrand("umbrella corp"));
        Assert.Equal("UMB", config.ResolveBrand("Umbrella"));
        Assert.Equal("ACM", config.ResolveBrand("Acme Corp"));
        var def = config.BrandDefinitions()[^1];
        Assert.Equal(("UMB", "Umbrella", "the third shop"), (def.Code, def.Name, def.Description));
        Assert.Equal(["Umbrella Corp", "UC"], def.Aliases);
        Assert.Equal([@"C:\Work\web"], config.CwdCandidates("WEB", "UMB", Exists));
        Assert.Equal(["Umbrella Corp", "UC"], Brand(again, "UMB").Aliases);
        for (var i = 0; i < 3; i++) AssertJson(original["brands"]![i], json["brands"]![i]);

        // No "brands" or "brandAlias" before: they are added only when there is something to write.
        using var root2 = RootWith(NoBrands);
        var plain = RulesDocument.Load(root2.Path);
        var zed = plain.AddBrand("ZED");
        (json, config, _) = SaveAndReload(plain, root2);
        Assert.Equal(["SHOP", "DOCS", "brands"], Keys(json));
        Assert.Equal(["ZED"], config.BrandDefinitions().Select(b => b.Code));
        plain.SetBrandFields(zed, "Zed Co", [], "");
        (json, config, _) = SaveAndReload(plain, root2);
        Assert.Equal(["SHOP", "DOCS", "brands", "brandAlias"], Keys(json));
        Assert.Equal("ZED", config.ResolveBrand("zed co"));

        // Without aliases a new brand starts with the brandAlias keys that already map to its code.
        using var root3 = RootWith(Odd);
        var odd = RulesDocument.Load(root3.Path);
        Assert.Equal(["Foo Inc"], odd.AddBrand("FOO", "Foo").Aliases);
        (json, config, _) = SaveAndReload(odd, root3);
        Assert.Equal(["_note", "Acme Shop", "Foo Inc"], Keys(json["BrandAlias"]));   // no "Foo": the name is the code (ignoring case)
        Assert.Equal("FOO", PmJson.Str(json["BrandAlias"]!["Foo Inc"]));
        Assert.Equal(["ACM", "FOO"], config.BrandDefinitions().Select(b => b.Code));
        Assert.Equal(["acm", "FOO"], config.Brands("Web"));
        Assert.Equal("FOO", config.ResolveBrand("foo inc"));
        Assert.Equal("FOO", config.ResolveBrand("Foo"));
        Assert.Equal([@"C:\w"], config.CwdCandidates("Web", config.ResolveBrand("Foo"), Exists));
    }

    [Fact]
    public void Editing_a_brand_updates_its_entry_and_its_aliases_only()
    {
        var original = Json.Obj(Sample);
        using var root = RootWith(Sample);
        var doc = RulesDocument.Load(root.Path);
        doc.SetBrandFields(Brand(doc, "GLX"), "Globex Group", ["GX", "Globex Inc", "Acme Corp", "INI"], "the second shop");
        var (json, config, again) = SaveAndReload(doc, root);
        AssertJson(Json.Obj("""
            { "code": "GLX", "name": "Globex Group", "aliases": ["GX", "Globex Inc", "Acme Corp", "INI"], "description": "the second shop" }
            """), json["brands"]![1]);
        AssertJson(original["brands"]![0], json["brands"]![0]);
        AssertJson(original["brands"]![2], json["brands"]![2]);
        // Another code's entry ("Acme Corp") and another brand's own code ("INI") are never taken over.
        AssertJson(Json.Obj("""
            { "_comment": "Names the mail classifier may answer, mapped to a brand code.", "Acme Corp": "ACM", "Globex Group": "GLX", "GX": "GLX", "Globex Inc": "GLX" }
            """), json["brandAlias"]);
        Assert.Equal("GLX", config.ResolveBrand("gx"));
        Assert.Equal("GLX", config.ResolveBrand("globex group"));
        Assert.Equal("GLX", config.ResolveBrand("Globex Inc"));
        Assert.Equal("ACM", config.ResolveBrand("Acme Corp"));
        Assert.Equal("INI", config.ResolveBrand("ini"));
        Assert.Equal("GLOBEX", config.ResolveBrand("Globex"));
        var glx = config.BrandDefinitions()[1];
        Assert.Equal(("GLX", "Globex Group", "the second shop"), (glx.Code, glx.Name, glx.Description));
        Assert.Equal(["GX", "Globex Inc", "Acme Corp", "INI"], glx.Aliases);
        Assert.Equal(["GX", "Globex Inc", "Acme Corp", "INI"], Brand(again, "GLX").Aliases);
        Assert.Equal([@"C:\Work\web", @"C:\Work\web\globex"], config.CwdCandidates("WEB", config.ResolveBrand("GX"), Exists));
        AssertJson(original["WEB"], json["WEB"]);

        // Only the description: brandAlias stays exactly as it was (the brand's own list may be passed back in).
        using var root2 = RootWith(Sample);
        var other = RulesDocument.Load(root2.Path);
        var acm = Brand(other, "ACM");
        other.SetBrandFields(acm, acm.Name, acm.Aliases, "the consumer shop");
        Assert.Equal(["Acme Corp"], acm.Aliases);
        (json, config, _) = SaveAndReload(other, root2);
        Assert.Equal(PmJson.Serialize(original["brandAlias"]), PmJson.Serialize(json["brandAlias"]));
        Assert.Equal(["code", "name", "aliases", "description"], Keys(json["brands"]![0]));
        Assert.Equal("the consumer shop", config.BrandDefinitions()[0].Description);
        AssertJson(original["brands"]![0]!["aliases"], json["brands"]![0]!["aliases"]);
    }

    [Fact]
    public void Removing_a_brand_cleans_brands_brandAlias_and_the_mapping_rows()
    {
        var original = Json.Obj(Sample);
        using var root = RootWith(Sample);
        var doc = RulesDocument.Load(root.Path);
        doc.RemoveBrand(Brand(doc, "ACM"));
        Assert.Equal(["GLX", "*"], Cat(doc, "WEB").Mapping.Select(r => r.Code));
        var (json, config, _) = SaveAndReload(doc, root);
        Assert.Equal(["GLX", "INI"], config.BrandDefinitions().Select(b => b.Code));
        AssertJson(original["brands"]![1], json["brands"]![0]);
        AssertJson(original["brands"]![2], json["brands"]![1]);
        Assert.Equal(["_comment", "Globex Inc"], Keys(json["brandAlias"]));
        Assert.Equal(["GLX", "*"], Keys(json["WEB"]!["brandMapping"]));
        Assert.Equal(["ROOT", "ACM", "GLX"], Keys(json["WEB"]!["repos"]));      // the folder itself stays
        Assert.Equal("ACME CORP", config.ResolveBrand("Acme Corp"));
        Assert.Equal(["GLX"], config.Brands("WEB"));
        Assert.Equal([@"C:\Work\web"], config.CwdCandidates("WEB", "ACM", Exists));
        Assert.Equal([@"C:\Work\web", @"C:\Work\web\globex"], config.CwdCandidates("WEB", config.ResolveBrand("Globex Inc"), Exists));

        // Its duplicate "brands" entry goes too (it would take its place), and its brandAlias entry in any case.
        using var root2 = RootWith(Odd);
        var odd = RulesDocument.Load(root2.Path);
        odd.RemoveBrand(Brand(odd, "ACM"));
        (json, config, _) = SaveAndReload(odd, root2);
        AssertJson(Json.Obj("""{ "a": [ { "name": "no code", "x": 1 } ] }""")["a"], json["Brands"]);
        Assert.Empty(config.BrandDefinitions());
        AssertJson(Json.Obj("""{ "_note": "not a code", "Foo Inc": "FOO" }"""), json["BrandAlias"]);
        AssertJson(Json.Obj("""{ "FOO": ["Root"], "*": "Root" }"""), json["Web"]!["BrandMapping"]);
        Assert.Equal(["FOO"], config.Brands("Web"));
        Assert.Equal([@"C:\w"], config.CwdCandidates("Web", config.ResolveBrand("Acme Shop"), Exists));
    }

    [Fact]
    public void Unknown_fields_and_key_spellings_survive_edits()
    {
        var original = Json.Obj(Odd);
        using var root = RootWith(Odd);
        var doc = RulesDocument.Load(root.Path);
        var web = Cat(doc, "Web");
        doc.RenameCategory(web, "Site");
        doc.AddFolder(web, "extra", @"C:\w\x");
        web.Description = "the whole site";
        doc.SetBrandFields(Brand(doc, "ACM"), "Acme", ["Acme Corp", "Acme Shop", "AC"], "the shop");
        doc.RemoveCategory(Cat(doc, "Notes"));
        doc.AddCategory("Reports");
        var (json, config, _) = SaveAndReload(doc, root);

        Assert.Equal(["_comment", "x-extra", "CategoryOrder", "BrandAlias", "Brands", "brandHint", "Site", "Batch", "Admin", "OTHER", "notACategory", "list", "Reports"], Keys(json));
        foreach (var key in new[] { "_comment", "x-extra", "brandHint", "Batch", "Admin", "OTHER", "notACategory", "list" })
            Assert.Equal(PmJson.Serialize(original[key]), PmJson.Serialize(json[key]));
        Assert.Equal(["Missing", "Site", "Batch"], PmJson.Strings(json["CategoryOrder"]));
        Assert.Equal(["Description", "Repos", "BrandMapping", "owner"], Keys(json["Site"]));
        Assert.Equal("the whole site", PmJson.Str(json["Site"]!["Description"]));
        Assert.Equal(["Root", "acm", "extra"], Keys(json["Site"]!["Repos"]));
        Assert.Equal(PmJson.Serialize(original["Web"]!["BrandMapping"]), PmJson.Serialize(json["Site"]!["BrandMapping"]));
        AssertJson(original["Web"]!["owner"], json["Site"]!["owner"]);
        Assert.Equal(["code", "name", "aliases", "description", "color"], Keys(json["Brands"]![0]));
        Assert.Equal("red", PmJson.Str(json["Brands"]![0]!["color"]));
        AssertJson(original["Brands"]![1], json["Brands"]![1]);
        AssertJson(original["Brands"]![2], json["Brands"]![2]);
        Assert.Equal(["_note", "Foo Inc", "Acme", "Acme Corp", "Acme Shop", "AC"], Keys(json["BrandAlias"]));

        Assert.Equal(["Site", "Batch", "Admin", "Reports"], config.Categories());
        Assert.Equal("the whole site", config.Description("Site"));
        Assert.Equal(["acm", "FOO"], config.Brands("Site"));
        Assert.Equal("ACM", config.ResolveBrand("ac"));
        Assert.Equal([@"C:\w", @"C:\w\acm"], config.CwdCandidates("Site", config.ResolveBrand("AC"), Exists));
        Assert.Equal([@"C:\w"], config.CwdCandidates("Site", "", Exists));
        Assert.Equal(["Acme Corp", "Acme Shop", "AC"], config.BrandDefinitions()[0].Aliases);
        Assert.Equal("use the English name", config.BrandHint);
    }

    [Fact]
    public void Saving_keeps_one_rolling_backup_writes_no_bom_and_replaces_the_file_atomically()
    {
        using var root = new TempRoot();
        var path = root.File(RepoConfig.FileName, TestRules.RulesFile);
        var backup = path + RulesDocument.BackupSuffix;
        var first = File.ReadAllBytes(path);
        var doc = RulesDocument.Load(root.Path);
        doc.AddCategory("NEW");
        doc.Save(root.Path);
        Assert.Equal(first, File.ReadAllBytes(backup));
        Assert.False(Json.HasBom(path));
        Assert.EndsWith(Environment.NewLine, File.ReadAllText(path));
        var second = File.ReadAllBytes(path);
        Assert.NotEqual(first, second);

        doc = RulesDocument.Load(root.Path);
        doc.RemoveCategory(Cat(doc, "NEW"));
        doc.Save(root.Path);
        Assert.Equal(second, File.ReadAllBytes(backup));
        Assert.Equal([RepoConfig.FileName, RepoConfig.FileName + RulesDocument.BackupSuffix],
            Directory.GetFiles(root.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        AssertJson(Json.Obj(TestRules.RulesFile), PmJson.ReadFile(path));

        // The new text goes to a temp file first: when that cannot be written the file stays as it was.
        var third = File.ReadAllBytes(path);
        Directory.CreateDirectory(path + ".tmp");
        doc.AddCategory("LATER");
        Assert.NotNull(Record.Exception(() => doc.Save(root.Path)));
        Assert.Equal(third, File.ReadAllBytes(path));
    }

    [Fact]
    public void Removing_or_renaming_a_category_never_touches_the_tasks()
    {
        using var root = new TempRoot();
        root.File(RepoConfig.FileName, TestRules.RulesFile);
        var store = new TaskStore(root.Path);
        foreach (var (id, category) in new[] { ("AB00000001", "WEB"), ("AB00000002", "ADMIN") })
        {
            var task = PmTask.Create(id, "mail", PmStatus.Pending);
            task.Category = category;
            store.Save(task);
        }
        root.File(@"records\note.txt", "kept as it is");
        Dictionary<string, byte[]> Snapshot() => Directory.GetFiles(root.Path, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).StartsWith(RepoConfig.FileName, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => Path.GetRelativePath(root.Path, f), File.ReadAllBytes);
        var before = Snapshot();
        Assert.Equal(2, before.Keys.Count(k => k.StartsWith(@"tasks\", StringComparison.OrdinalIgnoreCase)));

        var doc = RulesDocument.Load(root.Path);
        doc.RemoveCategory(Cat(doc, "ADMIN"));
        doc.RenameCategory(Cat(doc, "WEB"), "SITE");
        doc.Save(root.Path);
        Assert.Equal(["PORTAL", "SITE", "BATCH"], RepoConfig.Load(root.Path).Categories());
        var after = Snapshot();
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), after.Keys.Order(StringComparer.Ordinal));
        foreach (var (file, bytes) in before) Assert.Equal(bytes, after[file]);
    }

    [Theory]
    [InlineData("", "category-name")]
    [InlineData("   ", "category-name")]
    [InlineData("other", "category-name")]
    [InlineData("Brands", "category-name")]
    [InlineData("categoryorder", "category-name")]
    [InlineData("brandHint", "category-name")]
    [InlineData("web", "category-duplicate")]
    public void A_bad_category_name_is_a_problem_and_nothing_is_written(string name, string problem)
    {
        using var root = new TempRoot();
        var path = root.File(RepoConfig.FileName, TestRules.RulesFile);
        var doc = RulesDocument.Load(root.Path);
        doc.AddCategory(name);
        Assert.Equal([problem], doc.Problems());
        Assert.Throws<InvalidOperationException>(() => doc.Save(root.Path));
        Assert.Throws<InvalidOperationException>(() => doc.ToJson());
        Assert.Equal(TestRules.RulesFile, File.ReadAllText(path));
        Assert.False(File.Exists(path + RulesDocument.BackupSuffix));
    }

    [Fact]
    public void Problems_name_bad_and_duplicate_names_codes_and_keys()
    {
        static IReadOnlyList<string> After(Action<RulesDocument> edit)
        {
            var doc = Doc(Sample);
            edit(doc);
            return doc.Problems();
        }

        Assert.Empty(After(_ => { }));
        Assert.Equal(["category-duplicate"], After(d => d.AddCategory("_COMMENT")));          // a top-level key of the file
        Assert.Equal(["category-duplicate"], After(d => d.RenameCategory(Cat(d, "WEB"), "admin")));
        Assert.Equal(["category-name"], After(d => Cat(d, "WEB").Name = "two  spaces"));
        Assert.Equal(["brand-code"], After(d => d.AddBrand("AC-M")));
        Assert.Equal(["brand-code"], After(d => d.AddBrand(new string('A', 21))));
        Assert.Equal(["brand-code"], After(d => d.AddBrand("")));
        Assert.Empty(After(d => d.AddBrand(new string('A', 20))));
        Assert.Equal(["brand-duplicate"], After(d => d.AddBrand("acm")));
        Assert.Equal(["folder-key"], After(d => d.AddFolder(Cat(d, "WEB"), " ", @"C:\x")));
        Assert.Equal(["folder-duplicate"], After(d => d.AddFolder(Cat(d, "WEB"), "root", @"C:\x")));
        Assert.Equal(["folder-duplicate"], After(d => d.RenameFolder(Cat(d, "WEB"), Folder(Cat(d, "WEB"), "ACM"), "Glx")));
        Assert.Equal(["mapping-duplicate"], After(d => Cat(d, "WEB").Mapping.Add(Cat(d, "WEB").Mapping[0])));
        Assert.Equal(["category-name", "brand-code"], After(d => { d.AddCategory("OTHER"); d.AddBrand("A B"); }));
        // A rename that swaps two names is fine.
        Assert.Empty(After(d => { d.RenameCategory(Cat(d, "WEB"), "ADMIN2"); d.RenameCategory(Cat(d, "ADMIN"), "WEB"); d.RenameCategory(Cat(d, "ADMIN2"), "ADMIN"); }));
    }
}
