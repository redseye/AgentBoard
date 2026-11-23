using AgentBoard.Core;

namespace AgentBoard.App;

/// <summary>
/// What the app writes to explain its three files to someone who opens them: the "_about" note of a file it creates
/// fresh, and the guide in a new data folder (Prompts\&lt;language&gt;\folder-guide.txt). Texts come from the string files.
/// </summary>
public static class ConfigFiles
{
    /// <summary>The guide's file name in a language (ABOUT-THIS-FOLDER.txt, or its zh-TW name).</summary>
    public static string GuideName(Strings s) => s.Get("files.guideName");

    /// <summary>The guide a data folder holds, in either language, or null.</summary>
    public static string? GuideIn(string root) =>
        UiLanguage.Supported.Select(l => GuideName(Strings.Load(l))).Distinct(StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(name => File.Exists(Path.Combine(root, name)));

    public static string SettingsAbout(Strings s, string? guide) => About(s, "files.about.settings", guide);
    public static string RulesAbout(Strings s, string? guide) => About(s, "files.about.rules", guide);
    public static string UserConfigAbout(Strings s, string? guide) => About(s, "files.about.userConfig", guide);

    // The guide is named only when the data folder has one.
    static string About(Strings s, string key, string? guide) => guide is null ? s.Get(key) : s.Get(key) + " " + s.Format("files.about.guide", guide);

    /// <summary>
    /// The notes Finish writes, in <paramref name="language"/>: the "_about" texts, and the guide rendered from
    /// &lt;promptsRoot&gt;\&lt;language&gt;\folder-guide.txt (no guide when the template is missing).
    /// </summary>
    public static SetupNotes Notes(string language, string? promptsRoot, string profileDirectory, string dataRoot)
    {
        var s = Strings.Load(language);
        var name = GuideName(s);
        var template = promptsRoot is null ? null : new PromptFiles(Path.Combine(promptsRoot, s.Language)).FolderGuide;
        var root = SetupWriter.RootProblem(dataRoot) is null ? SetupWriter.Normalize(dataRoot) : null;
        var text = template is not null && File.Exists(template) && root is not null
            ? TemplateText.Fill(File.ReadAllText(template, System.Text.Encoding.UTF8), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["rulesFile"] = RulesFile.NameIn(root),
                ["settingsFile"] = AppSettings.FileName,
                ["userConfig"] = AppConfig.PathIn(profileDirectory),
                ["guideName"] = name,
            })
            : "";
        // The notes name the guide when Finish writes one, or when the folder already has one.
        var guide = root is null ? null : text.Length > 0 && SetupWriter.IsNewFolder(root) ? name : GuideIn(root);
        return new SetupNotes(SettingsAbout(s, guide), RulesAbout(s, guide), UserConfigAbout(s, guide), name, text);
    }
}
