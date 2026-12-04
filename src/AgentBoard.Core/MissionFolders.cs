using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>
/// Root\Mission\&lt;site&gt;\PRO&lt;n&gt;: one folder per site or system, numbered task folders inside. Site names and file
/// names here come from mail and from a model, so everything is validated before it touches the disk.
/// </summary>
public static class MissionFolders
{
    public const string DirName = "Mission";
    public const string InfoFileName = "INFO.TXT";
    public const string Fallback = "OTHER";
    public const int MaxFileNameLength = 120;

    static readonly Regex SitePattern = new("^[A-Za-z0-9_-]{1,40}$");
    static readonly Regex BrandPattern = new("^[A-Za-z0-9]{1,20}$");
    static readonly Regex ProPattern = new("^pro([0-9]{1,6})$", RegexOptions.IgnoreCase);
    static readonly Regex DeviceName = new(@"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\..*)?$", RegexOptions.IgnoreCase);

    /// <summary>The only shape a task's "mission" field may have (it ends up in a command line): Mission\site\PRO&lt;n&gt;.</summary>
    static readonly Regex RelativePattern = new(@"^Mission\\[A-Za-z0-9_-]{1,40}\\PRO[0-9]{1,6}$", RegexOptions.IgnoreCase);

    // Characters Windows forbids in names, plus the bidi controls that can disguise an extension ("txt.exe" shown as "exe.txt").
    static readonly char[] Forbidden = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];
    static readonly Regex BidiControls = new("[\u200E\u200F\u202A-\u202E\u2066-\u2069]");

    // Files that coding agents read as instructions when they find them in a folder (Claude Code, Codex, Gemini CLI).
    static readonly HashSet<string> AgentInstructionFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "CLAUDE.md", "CLAUDE.local.md", "AGENTS.md", "AGENTS.override.md", "GEMINI.md",
    };

    public static string MissionRoot(string root) => Path.Combine(root, DirName);

    public static bool IsValidSiteName(string? name) => name is not null && SitePattern.IsMatch(name) && !DeviceName.IsMatch(name);

    public static bool IsValidRelative(string? relative) => relative is not null && RelativePattern.IsMatch(relative);

    public static string Relative(string site, int number) => Path.Combine(DirName, site, "PRO" + number.ToString(CultureInfo.InvariantCulture));

    /// <summary>The site folders that exist now (valid names only), sorted.</summary>
    public static List<string> ExistingSites(string root)
    {
        var dir = MissionRoot(root);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateDirectories(dir).Select(d => Path.GetFileName(d)!).Where(IsValidSiteName)
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The next PRO number in a site folder: the highest PRO&lt;n&gt; (any case) plus one; 1 for an empty or missing folder.</summary>
    public static int NextProNumber(string siteDir)
    {
        if (!Directory.Exists(siteDir)) return 1;
        var max = 0;
        foreach (var d in Directory.EnumerateDirectories(siteDir))
        {
            var m = ProPattern.Match(Path.GetFileName(d)!);
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) max = Math.Max(max, n);
        }
        return max + 1;
    }

    /// <summary>
    /// The rule for a site name without a model: a category of the rules file (<paramref name="categories"/>), plus _brand
    /// when the brand is a plain code; else OTHER (also when the category cannot be a folder name).
    /// </summary>
    public static string FallbackSite(string? category, string? brand, IReadOnlyList<string> categories)
    {
        var cat = categories.FirstOrDefault(c => string.Equals(c, (category ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        if (cat is null || !IsValidSiteName(cat)) return Fallback;
        var b = (brand ?? "").Trim();
        return BrandPattern.IsMatch(b) && IsValidSiteName(cat + "_" + b) ? cat + "_" + b : cat;
    }

    /// <summary>
    /// The site folder to use: the proposed name when it is valid (never one that holds a ticket number), else the fallback
    /// rule; an existing folder with the same name in another case is reused under its own spelling.
    /// </summary>
    public static string ResolveSite(string? proposed, IReadOnlyList<string> existing, string? category, string? brand,
        IReadOnlyList<string> categories, TicketMatcher tickets)
    {
        var p = (proposed ?? "").Trim();
        var name = IsValidSiteName(p) && !tickets.IsMatch(p) ? p : FallbackSite(category, brand, categories);
        return existing.FirstOrDefault(e => string.Equals(e, name, StringComparison.OrdinalIgnoreCase)) ?? name;
    }

    /// <summary>The full path of the task's Mission folder when its "mission" field is valid and the folder exists; else null.</summary>
    public static string? FolderOf(string root, PmTask task)
    {
        if (!IsValidRelative(task.Mission)) return null;
        var full = Path.GetFullPath(Path.Combine(root, task.Mission));
        return Directory.Exists(full) ? full : null;
    }

    /// <summary>
    /// A file name that is safe to create in a Mission folder: no path separators or reserved characters, no control or
    /// bidi characters, no leading dots, no trailing dots or spaces, no device names, no name of an agent instruction file
    /// (CLAUDE.md and the like, in any case, get a leading _), at most 120 characters, and not one of
    /// <paramref name="taken"/> (compared ignoring case; INFO.TXT should be in it). The extension is kept as it was.
    /// The chosen name is added to <paramref name="taken"/>.
    /// </summary>
    public static string SafeFileName(string? name, string? mimeType, ISet<string> taken)
    {
        var sb = new StringBuilder();
        foreach (var ch in BidiControls.Replace(name ?? "", ""))
            sb.Append(char.IsControl(ch) || Array.IndexOf(Forbidden, ch) >= 0 ? '_' : ch);
        var n = sb.ToString().Trim().TrimStart('.', ' ').TrimEnd('.', ' ');
        if (n.Length == 0 || n.All(c => c == '_')) n = "attachment" + ExtensionFor(mimeType);
        var ext = Path.GetExtension(n);
        var stem = n[..^ext.Length];
        if (ext.Length > 20) { stem = n; ext = ""; }
        if (stem.Length == 0) stem = "attachment";
        if (DeviceName.IsMatch(stem) || AgentInstructionFiles.Contains(stem + ext)) stem = "_" + stem;
        if (stem.Length + ext.Length > MaxFileNameLength) stem = stem[..(MaxFileNameLength - ext.Length)].TrimEnd('.', ' ');
        var candidate = stem + ext;
        for (var i = 2; taken.Contains(candidate); i++) candidate = stem + "-" + i.ToString(CultureInfo.InvariantCulture) + ext;
        taken.Add(candidate);
        return candidate;
    }

    /// <summary>The Mark of the Web an attachment gets: the Internet zone, from Gmail.</summary>
    public const string ZoneIdentifier = "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://mail.google.com/\r\n";

    /// <summary>
    /// Marks a saved attachment as downloaded from the Internet (its Zone.Identifier stream), so that Windows and Office
    /// treat it as they treat a mail attachment saved from a browser. Where the stream cannot be written (not Windows, a
    /// FAT or exFAT drive, no access) the file stays unmarked and nothing fails. True when the mark was written.
    /// </summary>
    public static bool MarkFromInternet(string path)
    {
        if (!OperatingSystem.IsWindows()) return false;   // elsewhere "name:Zone.Identifier" would be a new file
        try
        {
            File.WriteAllBytes(path + ":Zone.Identifier", Encoding.ASCII.GetBytes(ZoneIdentifier));
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>An extension for a nameless part, from its media type.</summary>
    public static string ExtensionFor(string? mimeType) => (mimeType ?? "").ToLowerInvariant() switch
    {
        "image/png" => ".png", "image/jpeg" or "image/jpg" => ".jpg", "image/gif" => ".gif", "image/bmp" => ".bmp", "image/webp" => ".webp",
        "application/pdf" => ".pdf", "text/plain" => ".txt", "text/html" => ".html", "message/rfc822" => ".eml",
        _ => ".bin",
    };
}
