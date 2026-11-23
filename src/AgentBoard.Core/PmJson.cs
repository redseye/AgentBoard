using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>
/// JSON conventions that match PowerShell's ConvertFrom-Json, ConvertTo-Json and Set-Content -Encoding utf8NoBOM:
/// property names match case-insensitively; files are UTF-8 without BOM, indented by two spaces, with a final newline.
/// </summary>
public static class PmJson
{
    public static readonly UTF8Encoding Utf8NoBom = new(false);

    public static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The top-level note a file gets when the app creates it: what it is for. Every reader ignores it; saves keep it.</summary>
    public const string AboutKey = "_about";

    static readonly JsonDocumentOptions DocumentOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        NewLine = Environment.NewLine,
        // Chinese text stays readable in the files, as ConvertTo-Json writes it.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static JsonNode? Parse(string text) => JsonNode.Parse(text, NodeOptions, DocumentOptions);

    /// <summary>Get-Content -Raw -Encoding utf8 | ConvertFrom-Json; a BOM, if any, is skipped.</summary>
    public static JsonNode? ReadFile(string path) => Parse(File.ReadAllText(path, Encoding.UTF8));

    public static string Serialize(JsonNode? node) => node?.ToJsonString(WriteOptions) ?? "null";

    /// <summary>Set-Content -Value (ConvertTo-Json ...) -Encoding utf8NoBOM: the JSON text and a newline, no BOM.</summary>
    public static void WriteFile(string path, JsonNode node) => File.WriteAllText(path, Serialize(node) + Environment.NewLine, Utf8NoBom);

    /// <summary>Writes a temp file next to the target, then replaces the target.</summary>
    public static void WriteFileAtomic(string path, JsonNode node)
    {
        var temp = path + ".tmp";
        WriteFile(temp, node);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>PowerShell's [string]$value: null is '', strings stay as they are, numbers and booleans become text.</summary>
    public static string Str(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return "";
            case JsonValue v:
                if (v.TryGetValue(out string? s)) return s;
                if (v.TryGetValue(out bool b)) return b ? "True" : "False";
                if (v.TryGetValue(out long l)) return l.ToString(CultureInfo.InvariantCulture);
                if (v.TryGetValue(out double d)) return d.ToString(CultureInfo.InvariantCulture);
                return v.ToJsonString();
            default:
                return node.ToJsonString();
        }
    }

    /// <summary>PowerShell truthiness of a JSON value, as in "if ($value)".</summary>
    public static bool IsTrue(JsonNode? node) => node switch
    {
        null => false,
        JsonObject => true,
        JsonArray a => a.Count > 0,
        JsonValue v when v.TryGetValue(out string? s) => s.Length > 0,
        JsonValue v when v.TryGetValue(out bool b) => b,
        JsonValue v when v.TryGetValue(out double d) => d != 0,
        _ => true,
    };

    /// <summary>@($value | Where-Object { $_ }): the truthy elements of an array, or the value itself when it is not an array.</summary>
    public static List<JsonNode> Items(JsonNode? node)
    {
        if (node is JsonArray array) return array.Where(IsTrue).Select(n => n!).ToList();
        return IsTrue(node) ? [node!] : [];
    }

    /// <summary>The truthy elements as strings ([string] of each).</summary>
    public static List<string> Strings(JsonNode? node) => Items(node).Select(Str).ToList();

    /// <summary>A JSON array of strings.</summary>
    public static JsonArray Array(IEnumerable<string> values) => new(NodeOptions, values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    /// <summary>The answer may come wrapped in a ```json fence or after some text: parses the outermost {...}, or returns null.</summary>
    public static JsonObject? ParseLoose(string? text)
    {
        if (text is null) return null;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try { return Parse(text.Substring(start, end - start + 1)) as JsonObject; }
        catch (JsonException) { return null; }
    }

    /// <summary>"-replace '\s+', ' '" followed by Trim().</summary>
    public static string OneLine(string? text) => Regex.Replace(text ?? "", @"\s+", " ").Trim();

    /// <summary>An exception's message as a single-line failure reason (whitespace runs collapsed).</summary>
    public static string ShortReason(Exception ex) => OneLine(ex.Message);
}
