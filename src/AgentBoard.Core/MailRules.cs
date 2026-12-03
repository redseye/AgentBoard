using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>
/// The "mail" object of settings.json: which mail the fetch searches and how the prompts name it. An empty query means the
/// mail rules are not set up, and the fetch does nothing. Unknown fields stay in the file (a later "enabled" switch can sit
/// next to these).
/// </summary>
public sealed class MailSettings
{
    public const string DefaultServer = "claude.ai Gmail";
    public const int DefaultDays = 14;
    public const int MaxDays = 365;

    /// <summary>A Gmail search expression without the date part (the fetch adds newer_than:&lt;days&gt;d).</summary>
    public string Query { get; set; } = "";

    /// <summary>How many days back the fetch looks (1..365).</summary>
    public int Days { get; set; } = DefaultDays;

    /// <summary>The name of the MCP server that provides Gmail; the tool names are derived from it (<see cref="GmailTools"/>).</summary>
    public string Server { get; set; } = DefaultServer;

    /// <summary>Who the mail comes from as the prompts name it (a domain or an address); empty: the prompts quote the query.</summary>
    public string Sender { get; set; } = "";

    /// <summary>
    /// "ownSenders": the user's own addresses (a@example.com) and domains (example.com, also its subdomains), whose new mail in
    /// a task's thread is not a reply to flag; empty: every sender counts. Replaced as a whole, never changed in place.
    /// </summary>
    public IReadOnlyList<string> OwnSenders { get; set; } = [];

    /// <summary>Whether an address is one of <see cref="OwnSenders"/> (ignoring case): an address entry exactly, a domain entry that domain or a subdomain of it.</summary>
    public bool IsOwnSender(string address)
    {
        var a = address.Trim();
        var at = a.LastIndexOf('@');
        var domain = at >= 0 ? a[(at + 1)..] : "";
        return OwnSenders.Any(e => e.Contains('@')
            ? string.Equals(e, a, StringComparison.OrdinalIgnoreCase)
            : domain.Length > 0 && (string.Equals(domain, e, StringComparison.OrdinalIgnoreCase) || domain.EndsWith("." + e, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The own-sender entries of a text (separated by commas, semicolons or white space; "@example.com" is the domain), without repeats.</summary>
    public static List<string> SplitSenders(string? text) =>
        Regex.Split(text ?? "", @"[,;\s]+").Select(e => e.TrimStart('@')).Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public bool IsConfigured => Query.Trim().Length > 0;

    /// <summary>"enabled": the user's switch; null when the file does not say (then <see cref="IsEnabled"/> follows the query).</summary>
    public bool? Enabled { get; set; }

    /// <summary>The switch; without an "enabled" key mail counts as on when a query is set (files from before the switch).</summary>
    public bool IsEnabled => Enabled ?? IsConfigured;

    public MailSettings Copy() => (MailSettings)MemberwiseClone();

    /// <summary>The settings in a "mail" object; missing or invalid fields keep their defaults.</summary>
    public static MailSettings From(JsonNode? node)
    {
        var m = new MailSettings();
        if (node is not JsonObject o) return m;
        m.Query = PmJson.OneLine(PmJson.Str(o["query"])).Trim();
        m.Sender = PmJson.OneLine(PmJson.Str(o["sender"])).Trim();
        m.OwnSenders = SplitSenders(string.Join(",", PmJson.Strings(o["ownSenders"])));
        if (PmJson.Str(o["server"]).Trim() is { Length: > 0 } server) m.Server = server;
        if (o["days"] is JsonValue d && d.TryGetValue(out int days) && days is >= 1 and <= MaxDays) m.Days = days;
        if (o["enabled"] is JsonValue e && e.TryGetValue(out bool enabled)) m.Enabled = enabled;
        return m;
    }
}

/// <summary>
/// Whether the mail fetch may run, and if not the first condition that is not met (in this order): the switch, the query,
/// a usable server name, Claude Code installed, and the last connector check. A check that could not run (Unknown) or
/// none at all does not block: the fetch then tries and reports its own error.
/// </summary>
public static class MailReadiness
{
    public const string Off = "mail-off";
    public const string NoQuery = "mail-no-query";
    public const string BadServer = "mail-bad-server";
    public const string ClaudeMissing = "mail-claude-missing";
    public const string SignedOut = "mail-signed-out";
    public const string NeedsAuthorization = "mail-needs-auth";
    public const string NoServer = "mail-no-server";

    /// <summary>A check older than this is run again before a fetch.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);

    public static string? Blocker(MailSettings mail, bool serverUsable, bool claudeInstalled, ConnectorStatus? last)
    {
        if (!mail.IsEnabled) return Off;
        if (!mail.IsConfigured) return NoQuery;
        if (!serverUsable) return BadServer;
        if (!claudeInstalled) return ClaudeMissing;
        return last?.State switch
        {
            ConnectorState.ClaudeNotFound => ClaudeMissing,
            ConnectorState.NotSignedIn => SignedOut,
            ConnectorState.NeedsAuthorization => NeedsAuthorization,
            ConnectorState.ServerNotFound => NoServer,
            _ => null,
        };
    }

    public static bool IsStale(ConnectorStatus? last, DateTime now) => last is null || now - last.CheckedAt > Fresh;
}

/// <summary>
/// The Gmail tool names of one MCP server: "mcp__" + the server name with every character that is not an ASCII letter or
/// digit replaced by '_' + "__" + the tool. The allowed tools, the denied list and the tool names in the prompts all come
/// from here. A name that gives no letter or digit, or a server part with "__" inside or "_" at either end (which would make
/// the tool names and the deny rules ambiguous), is refused: then no mail call is made at all.
/// </summary>
public sealed class GmailTools
{
    public const int MaxServerLength = 64;

    /// <summary>
    /// The mailbox is read-only. dontAsk already denies every tool that is not allowed explicitly; these deny rules still
    /// hold if a settings file ever allows the whole Gmail connector. Do not shorten this list.
    /// </summary>
    public static readonly IReadOnlyList<string> DeniedNames =
    [
        "send_message", "reply", "forward", "create_draft", "update_draft", "delete_draft", "create_label",
        "update_label", "delete_label", "label_message", "label_thread", "unlabel_message", "unlabel_thread",
        "update_message_labels", "apply_sensitive_message_label", "apply_sensitive_thread_label", "mark_message_spam",
        "mark_thread_spam", "unmark_message_spam", "unmark_thread_spam", "trash_message", "trash_thread", "untrash_message",
        "untrash_thread", "download_gmail_attachment",
    ];

    GmailTools(string prefix) => Prefix = prefix;

    public string Prefix { get; }
    public string Search => Prefix + "search_threads";
    public string Read => Prefix + "get_thread";
    public string Message => Prefix + "get_message";
    public IReadOnlyList<string> Denied => DeniedNames.Select(n => Prefix + n).ToList();
    public string DeniedArgument => string.Join(",", Denied);

    /// <summary>The tools of the default server ("claude.ai Gmail").</summary>
    public static GmailTools Default { get; } = For(MailSettings.DefaultServer)!;

    /// <summary>The tools of a server, or null when its name cannot give a safe prefix.</summary>
    public static GmailTools? For(string? server)
    {
        var name = (server ?? "").Trim();
        if (name.Length == 0 || name.Length > MaxServerLength) return null;
        var core = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());
        // "__" separates server and tool in a tool name: a core with "__" inside or "_" at either end would blur that line.
        if (!core.Any(char.IsAsciiLetterOrDigit) || core.Contains("__", StringComparison.Ordinal) || core[0] == '_' || core[^1] == '_') return null;
        return new GmailTools("mcp__" + core + "__");
    }
}

/// <summary>
/// Ticket numbers, from the "ticketPattern" regular expression of settings.json. Empty: no ticket is ever detected. An
/// invalid pattern counts as empty (<see cref="Error"/> says why); every match runs with a time limit, and a match that
/// runs out counts as "no ticket" (<see cref="TimedOut"/> stays set so the UI can say so). A match is only a ticket when
/// it can also be a task id (letters, digits, '_' and '-', at most 40 characters, not a device name).
/// </summary>
public sealed class TicketMatcher
{
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    // The subject prefix MailTitle removes: an optional bracket, the ticket, an optional closing bracket and separators.
    const string TitleBefore = @"^[\[(\u3010\uFF08]?\s*(?:";
    const string TitleAfter = @")\s*[\])\u3011\uFF09]?[\s\-_:\uFF1A.,\uFF0C\u3001|/]*";

    readonly Regex? _regex;
    readonly Regex? _title;
    volatile bool _timedOut;

    TicketMatcher(string pattern, string? error, Regex? regex = null, Regex? title = null)
    {
        Pattern = pattern;
        Error = error;
        _regex = regex;
        _title = title;
    }

    public static TicketMatcher None { get; } = new("", null);

    public string Pattern { get; }

    /// <summary>Why the pattern was not usable, or null.</summary>
    public string? Error { get; }

    public bool IsActive => _regex is not null;

    /// <summary>Set once any match ran out of time (that text counted as having no ticket).</summary>
    public bool TimedOut => _timedOut;

    public static TicketMatcher Create(string? pattern)
    {
        var p = pattern ?? "";
        if (p.Trim().Length == 0) return None;
        try
        {
            var regex = new Regex(p, RegexOptions.CultureInvariant, MatchTimeout);
            Regex? title = null;
            try { title = new Regex(TitleBefore + p + TitleAfter, RegexOptions.CultureInvariant, MatchTimeout); }
            catch (ArgumentException) { }
            return new TicketMatcher(p, null, regex, title);
        }
        catch (ArgumentException ex) { return new TicketMatcher(p, PmJson.OneLine(ex.Message)); }
    }

    /// <summary>The first ticket found in the texts, in order; '' if none.</summary>
    public string Find(IEnumerable<string?> texts)
    {
        if (_regex is null) return "";
        try
        {
            foreach (var text in texts)
                for (var m = _regex.Match(text ?? ""); m.Success; m = m.NextMatch())
                    if (ManualTasks.IsValidTicket(m.Value)) return m.Value;
        }
        catch (RegexMatchTimeoutException) { _timedOut = true; }
        return "";
    }

    public string Find(params string?[] texts) => Find((IEnumerable<string?>)texts);

    /// <summary>Whether the text contains a ticket.</summary>
    public bool IsMatch(string? text) => Find(text).Length > 0;

    /// <summary>The text without a leading ticket and the brackets and separators around it; unchanged when there is none.</summary>
    public string StripLeading(string text)
    {
        if (_title is null) return text;
        try
        {
            var m = _title.Match(text);
            return m.Success && m.Length > 0 && Find(m.Value).Length > 0 ? text[m.Length..] : text;
        }
        catch (RegexMatchTimeoutException)
        {
            _timedOut = true;
            return text;
        }
    }
}

/// <summary>
/// What a data root says about mail, tickets and categories: settings.json ("mail", "ticketPattern", "ticketExample") and
/// the rules file (categories, brands; <see cref="RulesFile"/>). Read fresh for every mail fetch, day-end record and dialog.
/// </summary>
public sealed class RootRules
{
    public required RepoConfig Config { get; init; }
    public required MailSettings Mail { get; init; }
    public required TicketMatcher Tickets { get; init; }

    /// <summary>An example ticket the prompts and the add-task dialog may show; empty: none is shown.</summary>
    public string TicketExample { get; init; } = "";

    /// <summary>The Gmail tools of the configured server, or null when its name was refused.</summary>
    public GmailTools? Tools { get; init; }

    /// <summary>Why settings.json could not be read (the defaults are used then), or null.</summary>
    public string? SettingsError { get; init; }

    /// <summary>Why the rules file could not be read (no categories then), or null.</summary>
    public string? RulesError => Config.LoadError;

    /// <summary>The categories of the rules file, in order (never OTHER).</summary>
    public List<string> Categories => Config.Categories();

    public static RootRules Load(string root)
    {
        var (settings, error) = AppSettings.Load(root);
        return From(settings, RepoConfig.Load(root), error);
    }

    public static RootRules From(AppSettings settings, RepoConfig config, string? settingsError = null) => new()
    {
        Config = config,
        Mail = settings.Mail,
        Tickets = TicketMatcher.Create(settings.TicketPattern),
        TicketExample = settings.TicketExample,
        Tools = GmailTools.For(settings.Mail.Server),
        SettingsError = settingsError,
    };

    /// <summary>No settings and no rules file: no categories, no brands, no query, no ticket pattern, the default server.</summary>
    public static RootRules Neutral => From(AppSettings.CreateDefault(), new RepoConfig(null));
}

/// <summary>
/// The language-dependent pieces the prompt templates are filled with (Prompts\&lt;language&gt;\prompt-format.json): list
/// separators, number words and the shape of one category or brand. Missing keys fall back to plain English punctuation.
/// </summary>
public sealed class PromptFormat
{
    public const string FileName = "prompt-format.json";

    public string ListSeparator { get; init; } = ", ";
    public string LastSeparator { get; init; } = " and ";
    public IReadOnlyList<string> Numbers { get; init; } = [];
    public string Category { get; init; } = "  - `{name}`: {description}";
    public string CategoryBare { get; init; } = "  - `{name}`";
    public string Brand { get; init; } = "`{code}` ({details})";
    public string BrandBare { get; init; } = "`{code}`";
    public string DetailSeparator { get; init; } = "; ";

    public static PromptFormat Load(string path)
    {
        if (!File.Exists(path) || PmJson.ReadFile(path) is not JsonObject o) return new PromptFormat();
        var d = new PromptFormat();
        string S(string key, string fallback) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : fallback;
        return new PromptFormat
        {
            ListSeparator = S("listSeparator", d.ListSeparator), LastSeparator = S("lastSeparator", d.LastSeparator),
            Numbers = PmJson.Strings(o["numbers"]), Category = S("category", d.Category), CategoryBare = S("categoryBare", d.CategoryBare),
            Brand = S("brand", d.Brand), BrandBare = S("brandBare", d.BrandBare), DetailSeparator = S("detailSeparator", d.DetailSeparator),
        };
    }

    public string Number(int n) => n >= 0 && n < Numbers.Count && Numbers[n].Length > 0 ? Numbers[n] : n.ToString(CultureInfo.InvariantCulture);

    public string List(IEnumerable<string> items) => string.Join(ListSeparator, items);

    /// <summary>"a, b and c" (with this language's separators).</summary>
    public string Prose(IReadOnlyList<string> items) => items.Count <= 1 ? string.Join("", items)
        : string.Join(ListSeparator, items.Take(items.Count - 1)) + LastSeparator + items[^1];
}

/// <summary>
/// Fills the prompt templates (Prompts\&lt;language&gt;\*-prompt.md) from a data root's rules, with the {{name}} and
/// {{#name}}/{{^name}} syntax of the brief template. Nothing about a particular client lives in the templates: senders,
/// categories, brands, tool names and the ticket hint all come from settings.json and the rules file.
/// </summary>
public static class PromptTemplates
{
    const string On = "yes";

    public static string Render(string templatePath, RootRules rules)
    {
        var format = PromptFormat.Load(Path.Combine(Path.GetDirectoryName(templatePath) ?? "", PromptFormat.FileName));
        return TemplateText.Fill(File.ReadAllText(templatePath, System.Text.Encoding.UTF8), Values(rules, format));
    }

    public static Dictionary<string, string> Values(RootRules rules, PromptFormat format)
    {
        var tools = rules.Tools ?? GmailTools.Default;
        var config = rules.Config;
        var categories = config.Categories();
        var brands = config.BrandDefinitions();
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["mailSender"] = rules.Mail.Sender,
            ["mailQuery"] = rules.Mail.Query,
            ["mailDays"] = rules.Mail.Days.ToString(CultureInfo.InvariantCulture),
            ["searchTool"] = tools.Search,
            ["readTool"] = tools.Read,
            ["messageTool"] = tools.Message,
            ["categories"] = categories.Count > 0 ? On : "",
            ["categoryCount"] = format.Number(categories.Count + 1),
            ["categoryBlock"] = string.Join("\n", categories.Select(c => config.Description(c) is { Length: > 0 } d
                ? format.Category.Replace("{name}", c).Replace("{description}", d)
                : format.CategoryBare.Replace("{name}", c))),
            ["categoryNames"] = format.Prose(categories),
            ["siteExamples"] = format.List(SiteExamples(config).Select(s => "`" + s + "`")),
            ["brands"] = brands.Count > 0 ? On : "",
            ["brandList"] = format.List(brands.Select(b => BrandText(b, format))),
            ["brandHint"] = config.BrandHint,
            ["ticketPattern"] = rules.Tickets.IsActive ? On : "",
            ["ticketExample"] = rules.TicketExample,
        };
    }

    static string BrandText(BrandDefinition b, PromptFormat format)
    {
        var details = format.List(new[] { b.Name }.Concat(b.Aliases).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal));
        if (b.Description.Length > 0) details = details.Length > 0 ? details + format.DetailSeparator + b.Description : b.Description;
        return details.Length > 0 ? format.Brand.Replace("{code}", b.Code).Replace("{details}", details) : format.BrandBare.Replace("{code}", b.Code);
    }

    /// <summary>
    /// Example site names for the Mission prompt: per category, the category plus "_" and a brand it maps (the first one
    /// in the brand list, else the first mapped), else the category alone; branded examples first, at most four.
    /// </summary>
    public static List<string> SiteExamples(RepoConfig config)
    {
        var defined = config.BrandDefinitions().Select(b => b.Code).ToList();
        var branded = new List<string>();
        var plain = new List<string>();
        foreach (var c in config.Categories())
        {
            var mapped = config.Brands(c);
            var brand = defined.FirstOrDefault(b => mapped.Contains(b, StringComparer.OrdinalIgnoreCase)) ?? mapped.FirstOrDefault();
            var site = MissionFolders.FallbackSite(c, brand, [c]);
            if (site == MissionFolders.Fallback) continue;
            (site.Length > c.Length ? branded : plain).Add(site);
        }
        return branded.Concat(plain).Take(4).ToList();
    }
}

/// <summary>
/// {{name}} placeholders and sections: {{#name}}...{{/name}} is kept only when the value is not empty, {{^name}}...{{/name}}
/// only when it is; a section whose tags stand on their own lines takes those lines with it, and sections may nest.
/// Unknown names stay as they are; inserted values are never expanded again.
/// </summary>
public static class TemplateText
{
    static readonly Regex Placeholder = new(@"\{\{(\w+)\}\}");
    static readonly Regex BlockSection = new(@"^\{\{([#^])(\w+)\}\}[ \t]*\r?\n(.*?)^\{\{/\2\}\}[ \t]*(\r?\n|\z)", RegexOptions.Singleline | RegexOptions.Multiline);
    static readonly Regex InlineSection = new(@"\{\{([#^])(\w+)\}\}(.*?)\{\{/\2\}\}", RegexOptions.Singleline);

    public static string Fill(string template, IReadOnlyDictionary<string, string> values)
    {
        string Section(Match m)
        {
            var on = values.TryGetValue(m.Groups[2].Value, out var v) && v.Length > 0;
            return (m.Groups[1].Value == "#") == on ? m.Groups[3].Value : "";
        }
        var text = BlockSection.Replace(template, Section);
        for (var i = 0; i < 8; i++)
        {
            var next = InlineSection.Replace(text, Section);
            if (next == text) break;
            text = next;
        }
        return Placeholder.Replace(text, m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
    }
}
