using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>What a transcript says: the last ai-title, the user's prompts and the text of the last assistant reply.</summary>
public sealed record TranscriptInfo(string Title, IReadOnlyList<string> Prompts, string LastAssistant);

/// <summary>Claude Code transcripts (~\.claude\projects\&lt;folder&gt;\&lt;sessionId&gt;.jsonl).</summary>
public static class Transcript
{
    static readonly Regex SessionIdPattern = new(@"^[\w-]+$");

    // Messages relayed from other sessions (teammate reports, idle notifications) are not the user's prompts.
    const string RelayedMessagePrefix = "Another Claude session sent a message";

    /// <summary>Full path of &lt;sessionId&gt;.jsonl exactly one level below the projects folder, or null.</summary>
    public static string? Find(string claudeHome, string sessionId)
    {
        var projects = Path.Combine(claudeHome, "projects");
        if (!SessionIdPattern.IsMatch(sessionId) || !Directory.Exists(projects)) return null;
        foreach (var dir in Directory.EnumerateDirectories(projects))
        {
            var path = Path.Combine(dir, sessionId + ".jsonl");
            if (File.Exists(path)) return path;
        }
        return null;
    }

    /// <summary>
    /// Streams a transcript (they reach tens of MB) and returns the last ai-title, the distinct prompts in order (consecutive
    /// repeats collapsed) and the text of the last assistant line that has text. Lines are pre-filtered
    /// with ordinal string tests; only the small title/prompt lines and the final assistant candidate are parsed.
    /// </summary>
    public static TranscriptInfo Read(string path)
    {
        var title = "";
        var prompts = new List<string>();
        string? assistantLine = null;
        // Share read/write so that a transcript a running session is appending to can still be read.
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.StartsWith("{\"type\":\"ai-title\"", StringComparison.Ordinal))
                {
                    if (TryParse(line) is not { } node) continue;
                    var t = node["aiTitle"];
                    if (PmJson.IsTrue(t)) title = PmJson.Str(t);
                }
                else if (line.StartsWith("{\"type\":\"last-prompt\"", StringComparison.Ordinal))
                {
                    if (TryParse(line) is not { } node) continue;
                    var p = PmJson.Str(node["lastPrompt"]);
                    if (p.StartsWith(RelayedMessagePrefix, StringComparison.Ordinal)) continue;
                    if (p.Length > 0 && (prompts.Count == 0 || !string.Equals(prompts[^1], p, StringComparison.Ordinal))) prompts.Add(p);
                }
                else if (line.StartsWith("{\"parentUuid\"", StringComparison.Ordinal) && line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal) &&
                         line.Contains("\"isSidechain\":false", StringComparison.Ordinal) && line.Contains("\"type\":\"text\"", StringComparison.Ordinal))
                {
                    assistantLine = line;
                }
            }
        }

        var assistant = "";
        if (assistantLine is not null && TryParse(assistantLine) is { } msg &&
            PmJson.Str(msg["type"]).Equals("assistant", StringComparison.OrdinalIgnoreCase))
        {
            var content = (msg["message"] as JsonObject)?["content"];
            IEnumerable<JsonObject> parts = content switch
            {
                JsonArray a => a.OfType<JsonObject>(),
                JsonObject o => [o],
                _ => [],
            };
            assistant = string.Join("\n", parts
                .Where(p => PmJson.Str(p["type"]).Equals("text", StringComparison.OrdinalIgnoreCase))
                .Select(p => PmJson.Str(p["text"])));
        }
        return new TranscriptInfo(title, prompts, assistant);
    }

    /// <summary>
    /// Collapses whitespace and, when longer than limit, keeps the first third and the last two thirds around " [...] "
    /// (Compress-ClaudeText).
    /// </summary>
    public static string Compress(string? text, int limit)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var t = Regex.Replace(text, "\r\n?", "\n");
        t = Regex.Replace(t, "[ \t]+", " ");
        t = Regex.Replace(t, @"\n(?: ?\n)+", "\n");
        t = t.Trim();
        if (t.Length <= limit) return t;
        var head = limit / 3;
        var tail = limit - head;
        return t.Substring(0, head) + " [...] " + t.Substring(t.Length - tail);
    }

    static JsonObject? TryParse(string line)
    {
        try { return PmJson.Parse(line) as JsonObject; }
        catch (JsonException) { return null; }
    }
}
