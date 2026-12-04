using System.Globalization;
using System.Text.Json;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Core;

/// <summary>The mail step of the setup wizard: the switch (written as an explicit true/false), the query, the days and the connector it checks.</summary>
public sealed record SetupMail(bool Enabled, string Query, int Days, string Server = MailSettings.DefaultServer);

/// <summary>The ticket step: the ticketPattern regular expression and an example ticket.</summary>
public sealed record SetupTicket(string Pattern, string Example);

/// <summary>The first category of a new rules file: name, description and one folder (the label is its key in "repos"; both may be empty).</summary>
public sealed record SetupCategory(string Name, string Description, string FolderLabel, string FolderPath);

/// <summary>
/// Everything the setup wizard chose. A null <see cref="Mail"/>, <see cref="Ticket"/> or <see cref="Category"/> means that
/// optional step was skipped: its keys (or the rules file) are left out.
/// </summary>
public sealed record SetupChoices
{
    public string DataRoot { get; init; } = "";

    /// <summary>"system", "zh-TW" or "en" (<see cref="UiLanguage"/>).</summary>
    public string Language { get; init; } = UiLanguage.System;

    /// <summary>Tool id -> enabled; tools not listed keep the AppSettings defaults.</summary>
    public IReadOnlyDictionary<string, bool> Tools { get; init; } = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

    public string DefaultTool { get; init; } = ToolIds.Claude;

    /// <summary>auto, pwsh or powershell (<see cref="TerminalShell"/>).</summary>
    public string Shell { get; init; } = TerminalShell.Auto;

    public SetupMail? Mail { get; init; }
    public SetupTicket? Ticket { get; init; }
    public SetupCategory? Category { get; init; }
}

/// <summary>
/// What Finish creates, rewrites (only what changed) or keeps as it is. Update is the per-user file, and on a run-again
/// the files of the same data folder (settings.json gets the changed fields, the rules file a new first category).
/// </summary>
public enum SetupAction { Create, Update, Keep }

public enum SetupItemKind { DataFolder, Settings, Rules, TasksFolder, RecordsFolder, Guide, UserConfig }

/// <summary>One path of the plan, in the order Finish handles them.</summary>
public sealed record SetupItem(SetupItemKind Kind, string Path, SetupAction Action);

/// <summary>The paths Finish wrote or created, and the ones it found and kept untouched.</summary>
public sealed record SetupResult(IReadOnlyList<string> Written, IReadOnlyList<string> Kept);

/// <summary>
/// The texts Finish puts into what it creates, in the chosen language: the "_about" note of each file it creates
/// fresh, and the guide it writes into a new data folder (none when the name or the text is empty).
/// </summary>
public sealed record SetupNotes(string SettingsAbout, string RulesAbout, string UserConfigAbout, string GuideName = "", string GuideText = "");

/// <summary>
/// The setup wizard without UI: checks a data folder, plans what Finish writes, and writes it. On a first run, files
/// that already exist in the data folder (settings.json, the rules file) are never touched and the per-user
/// app-config.json is always written. A run-again (with the choices it started from) changes only what the user
/// changed. <see cref="Plan"/> only reads; <see cref="Apply"/> writes. Nothing is ever moved or deleted.
/// </summary>
public static class SetupWriter
{
    public const string TasksFolder = "tasks";
    public const string RecordsFolder = "records";

    // What a run-again changes in an existing settings.json (SettingsChanges).
    public const string ChangeTools = "tools";
    public const string ChangeDefaultTool = "default-tool";
    public const string ChangeShell = "shell";
    public const string ChangeMail = "mail";
    public const string ChangeTicket = "ticket";

    // Data folder problems (RootProblem).
    public const string RootEmpty = "empty";
    public const string RootRelative = "relative";
    public const string RootInvalid = "invalid";
    public const string RootIsFile = "file";
    public const string RootNeedsQuoting = "quoting";

    // First category problems (CategoryProblems).
    public const string CategoryName = "category-name";
    public const string FolderLabel = "folder-label";
    public const string FolderPath = "folder-path";
    public const string FolderMissing = "folder-missing";

    /// <summary>Documents\AgentBoard.</summary>
    public static string DefaultRoot(string documentsFolder) => Path.Combine(documentsFolder, AppIdentity.ProfileFolderName);

    /// <summary>
    /// The data folder the setup wizard suggests: Documents\AgentBoard when that path needs no quoting and is not in a
    /// cloud-synced folder (the data folder holds mail text and attachments), else %LOCALAPPDATA%\AgentBoard on the same
    /// terms, else AgentBoard at <paramref name="systemDriveRoot"/> (the root of the system drive, such as C:\).
    /// </summary>
    public static string SuggestedRoot(string documentsFolder, string localAppData, string systemDriveRoot, IEnumerable<string> cloudFolders)
    {
        var clouds = cloudFolders.ToList();
        foreach (var parent in new[] { documentsFolder, localAppData })
        {
            if (string.IsNullOrWhiteSpace(parent) || !Path.IsPathFullyQualified(parent)) continue;
            var candidate = DefaultRoot(parent);
            if (RootProblem(candidate) is null && !NeedsQuoting(candidate) && !IsInCloudFolder(candidate, clouds)) return candidate;
        }
        return Path.Combine(systemDriveRoot, AppIdentity.ProfileFolderName);
    }

    /// <summary>The OneDrive folders this user's environment names (OneDrive, OneDriveCommercial, OneDriveConsumer).</summary>
    public static IReadOnlyList<string> CloudFolders() =>
        new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" }.Select(Environment.GetEnvironmentVariable).OfType<string>().Where(v => v.Trim().Length > 0).ToList();

    /// <summary>
    /// Whether a path is in a folder a cloud service syncs: in one of <paramref name="cloudFolders"/>, or below a folder named
    /// OneDrive or "OneDrive - ..." (how OneDrive names its folders) when the environment does not name it.
    /// </summary>
    public static bool IsInCloudFolder(string path, IEnumerable<string> cloudFolders)
    {
        static string? Full(string p)
        {
            try { return Path.IsPathFullyQualified(p.Trim()) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(p.Trim())) : null; }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        }
        if (Full(path) is not { } full) return false;
        foreach (var folder in cloudFolders)
            if (Full(folder) is { } cloud && (string.Equals(full, cloud, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(cloud + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                return true;
        return full.Split(Path.DirectorySeparatorChar).Any(part =>
            string.Equals(part, "OneDrive", StringComparison.OrdinalIgnoreCase) || part.StartsWith("OneDrive - ", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Why the path cannot be the data folder (empty, relative, invalid, file), or null when it can.</summary>
    public static string? RootProblem(string? path)
    {
        var p = (path ?? "").Trim();
        if (p.Length == 0) return RootEmpty;
        if (!Path.IsPathFullyQualified(p)) return RootRelative;
        string full;
        try { full = Path.GetFullPath(p); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return RootInvalid; }
        var rest = full[(Path.GetPathRoot(full) ?? "").Length..];
        var bad = Path.GetInvalidFileNameChars();
        if (rest.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part.IndexOfAny(bad) >= 0)) return RootInvalid;
        return File.Exists(full) ? RootIsFile : null;
    }

    /// <summary>The data folder as it is stored: a full path without a trailing separator.</summary>
    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));

    /// <summary>Start refuses a data folder that would need quoting in the pane command (see StartTaskPlanner).</summary>
    public static bool NeedsQuoting(string path) => path.IndexOfAny([' ', '"', '\'', ';']) >= 0;

    /// <summary>
    /// Why a folder cannot be chosen as the data folder (in the setup wizard or on the settings page): a <see cref="RootProblem"/>,
    /// or "quoting" for a path with a space, a quote or a semicolon, from which no session could be started. Null when it can.
    /// </summary>
    public static string? ChoiceProblem(string? path) =>
        RootProblem(path) ?? (NeedsQuoting(Normalize(path!)) ? RootNeedsQuoting : null);

    /// <summary>A folder holds data when it has settings.json, a rules file (either name) or a tasks folder.</summary>
    public static bool HoldsData(string folder) =>
        Directory.Exists(folder) && (File.Exists(AppSettings.PathIn(folder)) || RulesFile.ExistsIn(folder)
            || Directory.Exists(Path.Combine(folder, TasksFolder)));

    /// <summary>A new data folder: one Finish creates, or an existing empty one. Only a new folder gets the guide.</summary>
    public static bool IsNewFolder(string folder)
    {
        try { return !Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// What is wrong with a first category, as codes: category-name (empty, OTHER or a reserved key), folder-label (a path
    /// without a label), folder-path (a label without a path, or a path that is not full) and folder-missing.
    /// </summary>
    public static IReadOnlyList<string> CategoryProblems(SetupCategory category)
    {
        var list = new List<string>();
        var doc = RulesDocument.FromJson(null);
        doc.AddCategory(category.Name.Trim(), category.Description);
        if (doc.Problems().Contains(CategoryName)) list.Add(CategoryName);
        var label = category.FolderLabel.Trim();
        var path = category.FolderPath.Trim();
        if (path.Length > 0 && label.Length == 0) list.Add(FolderLabel);
        if (label.Length > 0 && path.Length == 0) list.Add(FolderPath);
        else if (path.Length > 0 && !Path.IsPathFullyQualified(path)) list.Add(FolderPath);
        else if (path.Length > 0 && !Directory.Exists(path)) list.Add(FolderMissing);
        return list;
    }

    /// <summary>The settings.json Finish writes for a new data folder (values equal to the defaults are left out by AppSettings.Save).</summary>
    public static AppSettings BuildSettings(SetupChoices choices)
    {
        var settings = AppSettings.CreateDefault();
        foreach (var (tool, enabled) in choices.Tools) settings.For(tool).Enabled = enabled;
        settings.DefaultTool = choices.DefaultTool.Trim().Length > 0 ? choices.DefaultTool.Trim() : ToolIds.Claude;
        settings.Shell = TerminalShell.Normalize(choices.Shell);
        if (choices.Mail is { } mail)
            settings.Mail = new MailSettings
            {
                Enabled = mail.Enabled,
                Query = PmJson.OneLine(mail.Query),
                Days = Math.Clamp(mail.Days, 1, MailSettings.MaxDays),
                Server = ServerOf(mail),
            };
        if (choices.Ticket is { } ticket)
        {
            settings.TicketPattern = ticket.Pattern.Trim().Length > 0 ? ticket.Pattern : "";
            settings.TicketExample = PmJson.OneLine(ticket.Example);
        }
        return settings;
    }

    /// <summary>The rules file of the first category, or null when there is none.</summary>
    public static RulesDocument? BuildRules(SetupChoices choices)
    {
        if (choices.Category is not { } c) return null;
        var doc = RulesDocument.FromJson(null);
        AddCategory(doc, c);
        return doc;
    }

    static void AddCategory(RulesDocument doc, SetupCategory c)
    {
        var cat = doc.AddCategory(c.Name.Trim(), c.Description.Trim());
        if (c.FolderPath.Trim().Length > 0) doc.AddFolder(cat, c.FolderLabel, Path.GetFullPath(c.FolderPath.Trim()));
    }

    static string ServerOf(SetupMail mail) => mail.Server.Trim().Length > 0 ? mail.Server.Trim() : MailSettings.DefaultServer;

    /// <summary>
    /// What changed in the settings steps since a run-again started (codes: tools, default-tool, shell, mail, ticket). A
    /// skipped step (null) changes nothing.
    /// </summary>
    public static IReadOnlyList<string> SettingsChanges(SetupChoices choices, SetupChoices baseline)
    {
        var list = new List<string>();
        if (choices.Tools.Any(p => !baseline.Tools.TryGetValue(p.Key, out var was) || was != p.Value)) list.Add(ChangeTools);
        if (!string.Equals(choices.DefaultTool, baseline.DefaultTool, StringComparison.OrdinalIgnoreCase)) list.Add(ChangeDefaultTool);
        if (TerminalShell.Normalize(choices.Shell) != TerminalShell.Normalize(baseline.Shell)) list.Add(ChangeShell);
        if (choices.Mail is { } mail && mail != baseline.Mail) list.Add(ChangeMail);
        if (choices.Ticket is { } ticket && ticket != baseline.Ticket) list.Add(ChangeTicket);
        return list;
    }

    /// <summary>Puts only the fields that changed since <paramref name="baseline"/> into settings that were read from the file.</summary>
    static void ApplyChanges(AppSettings settings, SetupChoices choices, SetupChoices baseline)
    {
        foreach (var (tool, enabled) in choices.Tools)
            if (!baseline.Tools.TryGetValue(tool, out var was) || was != enabled) settings.For(tool).Enabled = enabled;
        if (!string.Equals(choices.DefaultTool, baseline.DefaultTool, StringComparison.OrdinalIgnoreCase) && choices.DefaultTool.Trim().Length > 0)
            settings.DefaultTool = choices.DefaultTool.Trim();
        if (TerminalShell.Normalize(choices.Shell) != TerminalShell.Normalize(baseline.Shell)) settings.Shell = TerminalShell.Normalize(choices.Shell);
        if (choices.Mail is { } m && m != baseline.Mail)
        {
            var b = baseline.Mail;
            if (b is null || m.Enabled != b.Enabled) settings.Mail.Enabled = m.Enabled;
            if (b is null || m.Query != b.Query) settings.Mail.Query = PmJson.OneLine(m.Query);
            if (b is null || m.Days != b.Days) settings.Mail.Days = Math.Clamp(m.Days, 1, MailSettings.MaxDays);
            if (b is null || m.Server != b.Server) settings.Mail.Server = ServerOf(m);
        }
        if (choices.Ticket is { } t && t != baseline.Ticket)
        {
            if (baseline.Ticket is null || t.Pattern != baseline.Ticket.Pattern) settings.TicketPattern = t.Pattern.Trim().Length > 0 ? t.Pattern : "";
            if (baseline.Ticket is null || t.Example != baseline.Ticket.Example) settings.TicketExample = PmJson.OneLine(t.Example);
        }
    }

    // A run-again that stays on the data folder it started from: existing files there get only the changes.
    static bool SameRoot(SetupChoices choices, SetupChoices? baseline) =>
        baseline is not null && RootProblem(baseline.DataRoot) is null
        && string.Equals(Normalize(choices.DataRoot), Normalize(baseline.DataRoot), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a run-again adds its first category to the rules file: one was entered, it changed, and the file (readable) has no category of that name.</summary>
    public static bool AddsCategory(string root, SetupChoices choices, SetupChoices baseline) =>
        choices.Category is { } c && c != baseline.Category && RepoConfig.Load(root) is { LoadError: null } config
        && !config.Categories().Any(n => string.Equals(n, c.Name.Trim(), StringComparison.OrdinalIgnoreCase));

    static bool UserConfigChanged(SetupChoices choices, SetupChoices baseline) =>
        !SameRoot(choices, baseline) || UiLanguage.Normalize(choices.Language) != UiLanguage.Normalize(baseline.Language);

    /// <summary>
    /// What Finish would do, path by path, in the order it does it. Reads only; throws ArgumentException for an unusable
    /// data folder. <paramref name="notes"/> with a guide adds the guide to a new data folder. <paramref name="baseline"/>
    /// is what a run-again started from: then, in the same data folder, an existing settings.json gets only the changed
    /// fields (one that cannot be read is kept), an existing rules file only a new first category, and app-config.json is
    /// written only when the language or the data folder changed.
    /// </summary>
    public static IReadOnlyList<SetupItem> Plan(SetupChoices choices, string profileDirectory, SetupNotes? notes = null, SetupChoices? baseline = null)
    {
        if (RootProblem(choices.DataRoot) is { } problem) throw new ArgumentException("The data folder cannot be used: " + problem, nameof(choices));
        var root = Normalize(choices.DataRoot);
        var sameRoot = SameRoot(choices, baseline);
        static SetupAction ForFolder(string path) => Directory.Exists(path) ? SetupAction.Keep : SetupAction.Create;
        var settings = AppSettings.PathIn(root);
        var settingsAction = !File.Exists(settings) ? SetupAction.Create
            : sameRoot && SettingsChanges(choices, baseline!).Count > 0 && AppSettings.Load(root).Error is null ? SetupAction.Update
            : SetupAction.Keep;
        var items = new List<SetupItem>
        {
            new(SetupItemKind.DataFolder, root, ForFolder(root)),
            new(SetupItemKind.Settings, settings, settingsAction),
        };
        var rules = RulesFile.PathIn(root);
        if (File.Exists(rules)) items.Add(new(SetupItemKind.Rules, rules, sameRoot && AddsCategory(root, choices, baseline!) ? SetupAction.Update : SetupAction.Keep));
        else if (choices.Category is not null) items.Add(new(SetupItemKind.Rules, rules, SetupAction.Create));
        var tasks = Path.Combine(root, TasksFolder);
        var records = Path.Combine(root, RecordsFolder);
        items.Add(new(SetupItemKind.TasksFolder, tasks, ForFolder(tasks)));
        items.Add(new(SetupItemKind.RecordsFolder, records, ForFolder(records)));
        if (notes is { GuideName.Length: > 0, GuideText.Length: > 0 } && IsNewFolder(root))
            items.Add(new(SetupItemKind.Guide, Path.Combine(root, notes.GuideName), SetupAction.Create));
        var config = AppConfig.PathIn(profileDirectory);
        if (baseline is null || UserConfigChanged(choices, baseline))
            items.Add(new(SetupItemKind.UserConfig, config, File.Exists(config) ? SetupAction.Update : SetupAction.Create));
        else if (File.Exists(config)) items.Add(new(SetupItemKind.UserConfig, config, SetupAction.Keep));
        return items;
    }

    /// <summary>
    /// Writes what <see cref="Plan"/> lists: the folders, settings.json and the rules file only where they do not exist
    /// (checked again right before each write) or, on a run-again, only what changed; the guide only into a new folder;
    /// and the per-user app-config.json last, so a failure leaves the app unset. A per-user file that cannot be read is
    /// never overwritten: then nothing is written at all.
    /// </summary>
    public static SetupResult Apply(SetupChoices choices, string profileDirectory, SetupNotes? notes = null, SetupChoices? baseline = null)
    {
        var items = Plan(choices, profileDirectory, notes, baseline);
        var writesRules = items.Any(i => i.Kind == SetupItemKind.Rules && i.Action != SetupAction.Keep);
        if (writesRules && CategoryProblems(choices.Category!) is { Count: > 0 } problems)
            throw new InvalidOperationException("The category cannot be written: " + string.Join(", ", problems));
        if (items.Any(i => i.Kind == SetupItemKind.UserConfig && i.Action != SetupAction.Keep) && AppConfig.Load(profileDirectory).Error is { } broken)
            throw new InvalidOperationException($"{AppConfig.FileName} could not be read ({broken}), so it is not overwritten");
        var root = items[0].Path;
        var written = new List<string>();
        var kept = new List<string>();
        foreach (var item in items)
        {
            switch (item.Kind)
            {
                case SetupItemKind.DataFolder or SetupItemKind.TasksFolder or SetupItemKind.RecordsFolder:
                    if (Directory.Exists(item.Path)) { kept.Add(item.Path); break; }
                    Directory.CreateDirectory(item.Path);
                    written.Add(item.Path);
                    break;
                case SetupItemKind.Settings when item.Action == SetupAction.Create && !File.Exists(item.Path):
                    BuildSettings(choices).Save(root, notes?.SettingsAbout);
                    written.Add(item.Path);
                    break;
                case SetupItemKind.Settings when item.Action == SetupAction.Update:
                    var (settings, error) = AppSettings.Load(root);
                    if (error is not null) { kept.Add(item.Path); break; }
                    ApplyChanges(settings, choices, baseline!);
                    settings.Save(root);
                    written.Add(item.Path);
                    break;
                case SetupItemKind.Rules when item.Action == SetupAction.Create && !File.Exists(item.Path):
                    if (BuildRules(choices) is not { } rules) break;
                    rules.Save(root, notes?.RulesAbout);
                    written.Add(item.Path);
                    break;
                case SetupItemKind.Rules when item.Action == SetupAction.Update:
                    var doc = RulesDocument.Load(root);
                    AddCategory(doc, choices.Category!);
                    doc.Save(root);
                    written.Add(item.Path);
                    break;
                case SetupItemKind.Guide when !File.Exists(item.Path):
                    File.WriteAllText(item.Path, notes!.GuideText, PmJson.Utf8NoBom);
                    written.Add(item.Path);
                    break;
                case SetupItemKind.UserConfig when item.Action != SetupAction.Keep:
                    var (config, _) = AppConfig.Load(profileDirectory);
                    // A run-again sets only what changed; a first run sets both.
                    if (baseline is null || !SameRoot(choices, baseline)) config.DataRoot = root;
                    if (baseline is null || UiLanguage.Normalize(choices.Language) != UiLanguage.Normalize(baseline.Language))
                        config.Language = UiLanguage.Normalize(choices.Language);
                    config.Save(profileDirectory, notes?.UserConfigAbout);
                    written.Add(item.Path);
                    break;
                default:
                    kept.Add(item.Path);
                    break;
            }
        }
        return new SetupResult(written, kept);
    }

    /// <summary>
    /// The choices a re-run starts from: the given language setting and data folder, plus that folder's settings.json
    /// (tools, default tool, shell, mail when the file has a "mail" object, ticket) and the first category of its rules file.
    /// </summary>
    public static SetupChoices Current(string language, string dataRoot)
    {
        var choices = new SetupChoices { DataRoot = dataRoot ?? "", Language = UiLanguage.Normalize(language) };
        if (RootProblem(dataRoot) is not null || !Directory.Exists(dataRoot)) return choices;
        var (settings, _) = AppSettings.Load(dataRoot);
        var tools = ToolIds.All.Concat(settings.Tools.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(t => t, t => settings.For(t).Enabled, StringComparer.OrdinalIgnoreCase);
        var hasMail = File.Exists(AppSettings.PathIn(dataRoot)) && HasMailObject(AppSettings.PathIn(dataRoot));
        SetupCategory? category = null;
        try
        {
            if (RulesDocument.Load(dataRoot).Categories.FirstOrDefault() is { } cat)
            {
                var folder = cat.Folders.FirstOrDefault();
                category = new SetupCategory(cat.Name, cat.Description, folder?.Key ?? "", folder?.Path ?? "");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { }
        return choices with
        {
            Tools = tools,
            DefaultTool = settings.DefaultTool,
            Shell = settings.Shell,
            Mail = hasMail ? new SetupMail(settings.Mail.IsEnabled, settings.Mail.Query, settings.Mail.Days, settings.Mail.Server) : null,
            Ticket = settings.TicketPattern.Length > 0 || settings.TicketExample.Length > 0 ? new SetupTicket(settings.TicketPattern, settings.TicketExample) : null,
            Category = category,
        };
    }

    static bool HasMailObject(string settingsPath)
    {
        try { return PmJson.ReadFile(settingsPath) is System.Text.Json.Nodes.JsonObject o && o["mail"] is System.Text.Json.Nodes.JsonObject; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }
}

/// <summary>Whether Claude Code runs and is signed in (the first two steps of <see cref="ConnectorChecker"/>).</summary>
public enum ClaudeSignIn { SignedIn, SignedOut, NotFound, Unknown }

/// <summary>The result of <see cref="ClaudeSignInChecker"/>. Detail is a short English reason for Unknown, else null; never command output.</summary>
public sealed record ClaudeCheck(ClaudeSignIn State, string? Version, string? AuthMethod, string? Detail);

/// <summary>
/// "claude --version" and "claude auth status", as <see cref="ConnectorChecker"/> runs them, without the MCP step: enough
/// for the setup wizard to say whether Claude Code is installed and signed in. No model is ever called.
/// </summary>
public sealed class ClaudeSignInChecker(ICommandRunner runner, TimeSpan? stepTimeout = null)
{
    readonly TimeSpan _timeout = stepTimeout ?? ConnectorChecker.DefaultStepTimeout;

    public async Task<ClaudeCheck> CheckAsync(string claudeExecutable, CancellationToken cancellationToken)
    {
        string? version = null;
        ClaudeCheck Unknown(string detail) => new(ClaudeSignIn.Unknown, version, null, detail);

        var v = await runner.RunAsync(claudeExecutable, ["--version"], _timeout, cancellationToken).ConfigureAwait(false);
        if (!v.Started) return new ClaudeCheck(ClaudeSignIn.NotFound, null, null, null);
        if (v.TimedOut) return Unknown("version: timeout");
        if (v.ExitCode != 0) return Unknown(string.Create(CultureInfo.InvariantCulture, $"version: exit {v.ExitCode}"));
        version = ConnectorParser.Version(v);
        if (version is null) return Unknown("version: unreadable");

        var a = await runner.RunAsync(claudeExecutable, ["auth", "status"], _timeout, cancellationToken).ConfigureAwait(false);
        if (!a.Started) return Unknown("auth: not started");
        if (a.TimedOut) return Unknown("auth: timeout");
        var (loggedIn, method) = ConnectorParser.Auth(a);
        if (loggedIn is null) return Unknown("auth: unreadable");
        return new ClaudeCheck(loggedIn.Value ? ClaudeSignIn.SignedIn : ClaudeSignIn.SignedOut, version, method, null);
    }
}
