using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Markup.Xaml;
using AgentBoard.Core;

namespace AgentBoard.App;

/// <summary>
/// The UI texts of one language: Assets\strings.&lt;language&gt;.json (embedded; zh-TW and en carry the same keys).
/// Keys may walk into nested objects ('step.search'); an unknown key comes back as itself.
/// <see cref="Current"/> is the language of this run (chosen at start; a change applies on the next start).
/// </summary>
public sealed class Strings(JsonObject json, string language)
{
    static readonly System.Text.RegularExpressions.Regex ReasonSeparator = new(@"[\s:]+");
    static Strings? _current;

    /// <summary>The texts the XAML ({l:Tr key}) and the windows use in this run; zh-TW until the app sets it.</summary>
    public static Strings Current
    {
        get => _current ??= Load(UiLanguage.Chinese);
        set => _current = value;
    }

    public string Language { get; } = language;

    /// <summary>The zh-TW texts (the tests' default).</summary>
    public static Strings Load() => Load(UiLanguage.Chinese);

    /// <summary>The texts of a supported language; any other value gives zh-TW.</summary>
    public static Strings Load(string language)
    {
        var lang = UiLanguage.Supported.FirstOrDefault(l => string.Equals(l, language, StringComparison.OrdinalIgnoreCase)) ?? UiLanguage.Chinese;
        using var stream = typeof(Strings).Assembly.GetManifestResourceStream(ResourceName(lang))
            ?? throw new InvalidOperationException($"strings.{lang}.json is not embedded");
        using var reader = new StreamReader(stream, PmJson.Utf8NoBom);
        return new Strings(PmJson.Parse(reader.ReadToEnd()) as JsonObject ?? new JsonObject(), lang);
    }

    public static string ResourceName(string language) => $"AgentBoard.strings.{language}.json";

    /// <summary>Every key that has a text (nested keys joined with '.').</summary>
    public IEnumerable<string> Keys() => Walk(json, "");

    static IEnumerable<string> Walk(JsonObject node, string prefix)
    {
        foreach (var (name, value) in node)
        {
            var key = prefix.Length == 0 ? name : prefix + "." + name;
            if (value is JsonObject o) foreach (var k in Walk(o, key)) yield return k;
            else yield return key;
        }
    }

    /// <summary>The text of a key, or null when the key does not exist.</summary>
    public string? Find(string key)
    {
        JsonNode? value = json;
        foreach (var part in key.Split('.')) value = (value as JsonObject)?[part];
        return value is JsonValue ? PmJson.Str(value) : null;
    }

    public string Get(string key) => Find(key) ?? key;

    public string Format(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>A text whose {0} is a count: "&lt;key&gt;_one" when the count is 1 and the language has that form (English does, zh-TW does not).</summary>
    public string Count(string key, int count, params object?[] rest) =>
        Format(count == 1 && Find(key + SingularSuffix) is not null ? key + SingularSuffix : key, [count, .. rest]);

    /// <summary>The suffix of the singular form of a count text; such keys exist only in the languages that need them.</summary>
    public const string SingularSuffix = "_one";

    /// <summary>Text for a reason code; "code rest" becomes the reasonDetail format of text and rest; unknown codes come back unchanged.</summary>
    public string Reason(string? reason)
    {
        var r = (reason ?? "").Trim();
        if (r.Length == 0) return "";
        var parts = ReasonSeparator.Split(r, 2);
        var code = parts[0];
        var rest = parts.Length > 1 ? parts[1] : "";
        if (Find("reasons." + code) is not { Length: > 0 } text) return r;
        return rest.Length > 0 ? Format("reasonDetail", text, rest) : text;
    }
}

/// <summary>{l:Tr key} in XAML: the text of a key in this run's language, resolved when the XAML is loaded.</summary>
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) => Strings.Current.Get(Key);
}
