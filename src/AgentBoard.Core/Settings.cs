using System.Text.Json;
using System.Text.Json.Nodes;
using AgentBoard.Core.Providers;

namespace AgentBoard.Core;

/// <summary>
/// Per-tool settings: whether it may be used, an optional executable path that replaces the default lookup, and extra
/// arguments for interactive launches (never added to the headless Claude calls). Both strings end up inside the
/// Windows Terminal command line, so they are validated on save and again when a command is built.
/// </summary>
public sealed class ToolSettings
{
    public bool Enabled { get; set; }
    public string Executable { get; set; } = "";
    public string ExtraArguments { get; set; } = "";

    /// <summary>The override path, or null to use the tool's default executable.</summary>
    public string? ExecutableOverride => string.IsNullOrWhiteSpace(Executable) ? null : Executable.Trim();

    /// <summary>The reason codes of the invalid fields (bad-executable, bad-arguments); empty when both are fine.</summary>
    public List<string> Problems()
    {
        var problems = new List<string>();
        if (!LaunchValidation.IsValidExecutablePath(Executable)) problems.Add(ProviderReasons.BadExecutable);
        if (!LaunchValidation.IsValidExtraArguments(ExtraArguments)) problems.Add(ProviderReasons.BadArguments);
        return problems;
    }
}

/// <summary>
/// &lt;Root&gt;\settings.json. A missing file means Claude Code enabled and default; a tool missing from the file has
/// the same defaults (enabled only for Claude Code). Fields this version does not know are kept when it saves. A file
/// that could not be read is never overwritten: <see cref="Save"/> refuses while it is there.
/// </summary>
public sealed class AppSettings
{
    public const string FileName = "settings.json";

    // The file as it was read, so that a save keeps the fields (top-level and per tool) this version does not know.
    JsonObject? _file;

    /// <summary>Why the file could not be read when it was loaded (these are the defaults then), or null.</summary>
    public string? LoadError { get; private set; }

    public string DefaultTool { get; set; } = ToolIds.Claude;

    /// <summary>
    /// "autoStartBrief": true hands every new session opened for a task the brief as its first prompt, so it starts
    /// working at once. Missing or false (the default): the session only opens and waits for the user; the brief file
    /// is written either way.
    /// </summary>
    public bool AutoStartBrief { get; set; }

    public Dictionary<string, ToolSettings> Tools { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>"mail": the query, days, MCP server, sender name and own senders of the mail fetch (no query: the fetch does nothing).</summary>
    public MailSettings Mail { get; set; } = new();

    /// <summary>"ticketPattern": the regular expression of a ticket number; empty: tickets are not detected.</summary>
    public string TicketPattern { get; set; } = "";

    /// <summary>"ticketExample": a ticket the prompts and the add-task dialog may show as an example; empty: none.</summary>
    public string TicketExample { get; set; } = "";

    /// <summary>"shell": auto, pwsh or powershell, the PowerShell that runs the terminal panes (<see cref="Platform.TerminalShell"/>).</summary>
    public string Shell { get; set; } = Platform.TerminalShell.Auto;

    /// <summary>"openIn": new, window or pane, where launches open (<see cref="Platform.TerminalOpenIn"/>); chosen next to the layout on the board.</summary>
    public string OpenIn { get; set; } = Platform.TerminalOpenIn.New;

    // The values as read: a save writes only what changed since, so fields the user never touched keep their spelling.
    MailSettings _loadedMail = new();
    string _loadedTicketPattern = "";
    string _loadedTicketExample = "";
    string _loadedShell = Platform.TerminalShell.Auto;
    string _loadedOpenIn = Platform.TerminalOpenIn.New;

    public static AppSettings CreateDefault() => new();

    /// <summary>The settings of a tool (created with the defaults when absent).</summary>
    public ToolSettings For(string tool)
    {
        if (!Tools.TryGetValue(tool, out var settings))
            Tools[tool] = settings = new ToolSettings { Enabled = string.Equals(tool, ToolIds.Claude, StringComparison.OrdinalIgnoreCase) };
        return settings;
    }

    /// <summary>A tool can be used when it is enabled here and was detected on this machine.</summary>
    public bool IsUsable(ToolDetection detection) => For(detection.Tool).Enabled && detection.Detected;

    /// <summary>The default tool for new tasks among the usable ones (DefaultTool, else the first usable one), or null.</summary>
    public string? EffectiveDefault(IReadOnlyList<ToolDetection> detections)
    {
        var usable = detections.Where(IsUsable).Select(d => d.Tool).ToList();
        return usable.FirstOrDefault(t => string.Equals(t, DefaultTool, StringComparison.OrdinalIgnoreCase)) ?? usable.FirstOrDefault();
    }

    public static string PathIn(string root) => Path.Combine(root, FileName);

    /// <summary>Loads &lt;Root&gt;\settings.json; a missing file gives the defaults, an unreadable one the defaults plus an error.</summary>
    public static (AppSettings Settings, string? Error) Load(string root)
    {
        var path = PathIn(root);
        if (!File.Exists(path)) return (CreateDefault(), null);
        try
        {
            if (PmJson.ReadFile(path) is not JsonObject json) return Unreadable("not a JSON object");
            var settings = new AppSettings { _file = json };
            if (PmJson.Str(json["defaultTool"]) is { Length: > 0 } defaultTool) settings.DefaultTool = defaultTool;
            if (json["autoStartBrief"] is JsonValue auto && auto.TryGetValue(out bool autoStart)) settings.AutoStartBrief = autoStart;
            // Read only: these are edited in the file (the settings page keeps them as they are when it saves).
            settings.Mail = MailSettings.From(json["mail"]);
            settings.TicketPattern = PmJson.Str(json["ticketPattern"]);
            settings.TicketExample = PmJson.OneLine(PmJson.Str(json["ticketExample"])).Trim();
            settings.Shell = Platform.TerminalShell.Normalize(PmJson.Str(json["shell"]));
            settings.OpenIn = Platform.TerminalOpenIn.Normalize(PmJson.Str(json["openIn"]));
            settings.KeepLoaded();
            if (json["tools"] is JsonObject tools)
            {
                foreach (var (tool, node) in tools)
                {
                    if (node is not JsonObject t) continue;
                    var ts = settings.For(tool);
                    if (t["enabled"] is JsonValue enabled && enabled.TryGetValue(out bool on)) ts.Enabled = on;
                    ts.Executable = PmJson.Str(t["executable"]);
                    ts.ExtraArguments = PmJson.Str(t["extraArgs"]);
                }
            }
            return (settings, null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return Unreadable(PmJson.ShortReason(ex));
        }

        static (AppSettings, string?) Unreadable(string reason) => (new AppSettings { LoadError = reason }, reason);
    }

    /// <summary>
    /// Writes &lt;Root&gt;\settings.json atomically, UTF-8 without BOM. Refuses values that could not go into a command line,
    /// and refuses to replace a file that could not be read when it was loaded. A file created here gets
    /// <paramref name="about"/> as its "_about" note.
    /// </summary>
    public void Save(string root, string? about = null)
    {
        var path = PathIn(root);
        if (LoadError is not null && File.Exists(path))
            throw new InvalidOperationException($"{FileName} could not be read ({LoadError}), so it is not overwritten");
        foreach (var (tool, ts) in Tools)
            if (ts.Problems() is { Count: > 0 } problems) throw new InvalidOperationException($"{tool}: {string.Join(", ", problems)}");
        // Start from a copy of the file as read: unknown fields stay, the known ones are set below.
        var json = (_file is null ? null : PmJson.Parse(PmJson.Serialize(_file)) as JsonObject) ?? new JsonObject(PmJson.NodeOptions);
        if (_file is null && about is { Length: > 0 } && !File.Exists(path)) json[PmJson.AboutKey] = about;
        json["defaultTool"] = DefaultTool;
        json["autoStartBrief"] = AutoStartBrief;
        if (json["tools"] is not JsonObject tools) json["tools"] = tools = new JsonObject(PmJson.NodeOptions);
        foreach (var tool in ToolIds.All.Concat(Tools.Keys.Where(k => !ToolIds.All.Contains(k, StringComparer.OrdinalIgnoreCase))))
        {
            var ts = For(tool);
            if (tools[tool] is not JsonObject t) tools[tool] = t = new JsonObject(PmJson.NodeOptions);
            t["enabled"] = ts.Enabled;
            t["executable"] = ts.Executable.Trim();
            t["extraArgs"] = ts.ExtraArguments.Trim();
        }
        // Mail, ticket, shell and openIn fields: only those that changed since the file was read.
        var mail = json["mail"] as JsonObject;
        void SetMail(string key, JsonNode? value)
        {
            if (mail is null) json["mail"] = mail = new JsonObject(PmJson.NodeOptions);
            mail[key] = value;
        }
        if (Mail.Query != _loadedMail.Query) SetMail("query", Mail.Query);
        if (Mail.Days != _loadedMail.Days) SetMail("days", Mail.Days);
        if (Mail.Server != _loadedMail.Server) SetMail("server", Mail.Server);
        if (Mail.Sender != _loadedMail.Sender) SetMail("sender", Mail.Sender);
        if (!Mail.OwnSenders.SequenceEqual(_loadedMail.OwnSenders, StringComparer.Ordinal)) SetMail("ownSenders", PmJson.Array(Mail.OwnSenders));
        if (Mail.Enabled != _loadedMail.Enabled && Mail.Enabled is bool enabled) SetMail("enabled", enabled);
        if (TicketPattern != _loadedTicketPattern) json["ticketPattern"] = TicketPattern;
        if (TicketExample != _loadedTicketExample) json["ticketExample"] = TicketExample;
        if (Shell != _loadedShell) json["shell"] = Shell;
        if (OpenIn != _loadedOpenIn) json["openIn"] = OpenIn;
        Directory.CreateDirectory(root);
        PmJson.WriteFileAtomic(path, json);
        _file = json;
        LoadError = null;
        KeepLoaded();
    }

    void KeepLoaded()
    {
        _loadedMail = Mail.Copy();
        _loadedTicketPattern = TicketPattern;
        _loadedTicketExample = TicketExample;
        _loadedShell = Shell;
        _loadedOpenIn = OpenIn;
    }
}
