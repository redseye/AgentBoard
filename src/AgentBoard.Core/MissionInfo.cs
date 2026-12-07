using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>One message of a thread as get_thread gives it; the body is the plain text, verbatim.</summary>
public sealed record ThreadMessage(string Id, string From, string Date, string Subject, string Body, IReadOnlyList<string> AttachmentNames);

public sealed record SavedFile(string Name, long Size);

public sealed record NotSavedFile(string Name, string Reason);

/// <summary>The words and layout of INFO.TXT (Prompts\mission-info.json), so that no text lives in code.</summary>
public sealed class MissionInfoLayout(JsonObject json)
{
    public static MissionInfoLayout Load(string path) =>
        new(PmJson.ReadFile(path) as JsonObject ?? throw new InvalidOperationException("mission-info.json is not a JSON object"));

    public string Get(string key) => PmJson.Str(json[key]);

    public string Reason(string code)
    {
        var name = code.Split(':')[0].Trim();
        return json["reasons"] is JsonObject r && PmJson.Str(r[name]) is { Length: > 0 } text ? text : code;
    }
}

/// <summary>
/// INFO.TXT: a header (ticket, subject, sender, date, thread, site), the task spec the model wrote, the original
/// messages copied verbatim (a reply's quote of earlier messages may be cut, with a marker), and the attachment list;
/// later, a section per "Got it" on a new reply with the messages it did not hold yet (<see cref="BuildAdded"/>).
/// UTF-8 with BOM and CRLF line ends, as Notepad on Windows expects.
/// </summary>
public static class MissionInfo
{
    static readonly Regex Placeholder = new(@"\{\{(\w+)\}\}");

    // Where a reply starts quoting earlier mail: an Outlook header block (From then Sent/Date, in English or in the
    // Chinese Outlook words, written as \u escapes), an "Original Message" rule (English or Chinese), or "On ... wrote:"
    // and its Chinese form.
    static readonly Regex FromLine = new(@"^\s*\**\s*(From|\u5BC4\u4EF6\u8005|\u5BC4\u4EF6\u4EBA)\s*\**\s*[:\uFF1A]", RegexOptions.IgnoreCase);
    static readonly Regex SentLine = new(@"^\s*\**\s*(Sent|Date|\u5BC4\u4EF6\u65E5\u671F|\u50B3\u9001\u6642\u9593|\u65E5\u671F)\s*\**\s*[:\uFF1A]", RegexOptions.IgnoreCase);
    static readonly Regex RuleLine = new(@"^\s*-{2,}\s*(Original Message|\u539F\u59CB\u90F5\u4EF6)\s*-{2,}", RegexOptions.IgnoreCase);
    static readonly Regex WroteLine = new(@"^(On .{5,200} wrote:|.{2,200}\u65BC.{2,200}\u5BEB\u9053[:\uFF1A])\s*$");

    /// <summary>The messages of a get_thread result (JSON), in order; null when it is not one.</summary>
    public static List<ThreadMessage>? ReadThread(string json)
    {
        JsonObject? thread;
        try { thread = PmJson.Parse(json) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
        if (thread?["messages"] is not JsonArray messages) return null;
        var list = new List<ThreadMessage>();
        foreach (var m in messages.OfType<JsonObject>())
        {
            var sender = PmJson.Str(m["sender"]);
            var display = PmJson.Items(m["addressDisplayNames"])
                .FirstOrDefault(a => string.Equals(PmJson.Str(a["emailAddress"]), sender, StringComparison.OrdinalIgnoreCase));
            var name = PmJson.Str(display?["displayName"]).Trim('\'', '"', ' ');
            var names = PmJson.Items(m["attachments"]).Select(a => PmJson.Str(a["filename"])).Where(n => n.Length > 0).ToList();
            list.Add(new ThreadMessage(PmJson.Str(m["id"]), name.Length > 0 && sender.Length > 0 ? $"{name} <{sender}>" : sender,
                PmJson.Str(m["date"]), PmJson.Str(m["subject"]), PmJson.Str(m["plaintextBody"]), names));
        }
        return list;
    }

    /// <summary>The body up to where it starts quoting earlier mail; <paramref name="cut"/> says whether anything was dropped.</summary>
    public static string WithoutQuote(string body, out bool cut)
    {
        var lines = body.ReplaceLineEndings("\n").Split('\n');
        for (var i = 1; i < lines.Length; i++)
        {
            var starts = RuleLine.IsMatch(lines[i]) || WroteLine.IsMatch(lines[i])
                || (FromLine.IsMatch(lines[i]) && lines.Skip(i + 1).Take(5).Any(SentLine.IsMatch));
            if (!starts) continue;
            cut = true;
            return string.Join("\n", lines.Take(i)).TrimEnd();
        }
        cut = false;
        return body.ReplaceLineEndings("\n").TrimEnd();
    }

    public static string Build(MissionInfoLayout layout, IReadOnlyDictionary<string, string> header, string spec, IReadOnlyList<ThreadMessage> messages,
        IReadOnlyList<SavedFile> saved, int duplicates, IReadOnlyList<NotSavedFile> notSaved)
    {
        var original = new StringBuilder();
        for (var i = 0; i < messages.Count; i++) original.Append(Block(layout, messages[i], i == 0, (i + 1).ToString(CultureInfo.InvariantCulture)));

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in header) values[k] = v.Length > 0 ? v : layout.Get("empty");
        values["spec"] = spec.ReplaceLineEndings("\n").Trim();
        values["original"] = original.ToString().TrimEnd();
        values["attachments"] = Files(layout, saved, duplicates, notSaved, "none", "duplicates");
        return Render(layout.Get("layout"), values).ReplaceLineEndings("\r\n");
    }

    /// <summary>
    /// The section "Got it" on a new reply appends to INFO.TXT (the layout's "added"): when, the messages INFO.TXT did not hold
    /// yet, each as <see cref="Build"/> writes one and numbered on from <paramref name="first"/>, and the attachments of those
    /// messages. A message that opens its thread (<c>Opens</c>) is never cut, as the first one of <see cref="Build"/>. CRLF.
    /// </summary>
    public static string BuildAdded(MissionInfoLayout layout, string addedAt, IReadOnlyList<(ThreadMessage Message, bool Opens)> messages, int first,
        IReadOnlyList<SavedFile> saved, int duplicates, IReadOnlyList<NotSavedFile> notSaved)
    {
        var blocks = new StringBuilder();
        for (var i = 0; i < messages.Count; i++)
            blocks.Append(Block(layout, messages[i].Message, messages[i].Opens, (first + i).ToString(CultureInfo.InvariantCulture)));
        return Render(layout.Get("added"), new Dictionary<string, string>
        {
            ["addedAt"] = addedAt, ["messages"] = blocks.ToString().TrimEnd(),
            ["attachments"] = Files(layout, saved, duplicates, notSaved, "addedNone", "addedDuplicates"),
        }).ReplaceLineEndings("\r\n");
    }

    /// <summary>
    /// Whether INFO.TXT (its text, any line ends) already shows a message exactly as <see cref="Build"/> writes it in one of
    /// <paramref name="layouts"/>, whatever its number: for a Mission folder made before its task recorded which messages
    /// INFO.TXT holds.
    /// </summary>
    public static bool Holds(string info, ThreadMessage message, bool opens, IEnumerable<MissionInfoLayout> layouts)
    {
        const string Mark = "\u0001";
        var text = info.ReplaceLineEndings("\n");
        foreach (var layout in layouts)
        {
            var block = Block(layout, message, opens, Mark).ReplaceLineEndings("\n");
            var at = block.IndexOf(Mark, StringComparison.Ordinal);
            if (text.Contains((at < 0 ? block : block[(at + Mark.Length)..]).TrimEnd(), StringComparison.Ordinal)) return true;
        }
        return false;
    }

    /// <summary>One message as INFO.TXT shows it, numbered <paramref name="n"/>; unless it opens its thread, a quote of earlier mail is cut, with the marker.</summary>
    static string Block(MissionInfoLayout layout, ThreadMessage m, bool opens, string n)
    {
        var cut = false;
        var body = opens ? m.Body.ReplaceLineEndings("\n").TrimEnd() : WithoutQuote(m.Body, out cut);
        if (cut) body += "\n\n" + layout.Get("quoted");
        return Render(layout.Get("message"), new Dictionary<string, string>
        {
            ["n"] = n, ["from"] = m.From, ["date"] = m.Date, ["subject"] = m.Subject, ["body"] = body,
        });
    }

    /// <summary>The attachment list: saved, the same bytes again, not saved (with why); the layout's <paramref name="none"/> text when there are none.</summary>
    static string Files(MissionInfoLayout layout, IReadOnlyList<SavedFile> saved, int duplicates, IReadOnlyList<NotSavedFile> notSaved, string none, string same)
    {
        var files = new StringBuilder();
        if (saved.Count == 0 && notSaved.Count == 0) files.Append(layout.Get(none)).Append('\n');
        if (saved.Count > 0)
        {
            files.Append(layout.Get("saved")).Append('\n');
            foreach (var f in saved)
                files.Append(Render(layout.Get("savedLine"), new Dictionary<string, string> { ["name"] = f.Name, ["size"] = f.Size.ToString("N0", CultureInfo.InvariantCulture) })).Append('\n');
        }
        if (duplicates > 0)
            files.Append(Render(layout.Get(same), new Dictionary<string, string> { ["count"] = duplicates.ToString(CultureInfo.InvariantCulture) })).Append('\n');
        if (notSaved.Count > 0)
        {
            files.Append(layout.Get("notSaved")).Append('\n');
            foreach (var f in notSaved)
                files.Append(Render(layout.Get("notSavedLine"), new Dictionary<string, string> { ["name"] = f.Name, ["reason"] = layout.Reason(f.Reason) })).Append('\n');
        }
        return files.ToString().TrimEnd();
    }

    /// <summary>Every {{name}} replaced in one pass, so text inserted from mail is never scanned for placeholders again.</summary>
    static string Render(string template, IReadOnlyDictionary<string, string> values) =>
        Placeholder.Replace(template, m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);

    /// <summary>Writes INFO.TXT as a new file: UTF-8 with BOM.</summary>
    public static void Write(string path, string text)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(true));
        writer.Write(text);
    }

    static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>The text of an existing INFO.TXT (without its BOM); null when it is missing, cannot be read or is not UTF-8.</summary>
    public static string? ReadExisting(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var bom = bytes.AsSpan().StartsWith(Utf8Bom);
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>
    /// Adds <paramref name="text"/> at the end of an existing INFO.TXT as UTF-8; the BOM and everything before stay byte for
    /// byte. <paramref name="length"/> gets the length it had before anything is written, so the caller can
    /// <see cref="CutBack"/> after a write that fails part way as well as after a later step that fails.
    /// </summary>
    public static void Append(string path, string text, out long length)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read, bufferSize: 0);
        length = stream.Seek(0, SeekOrigin.End);
        stream.Write(PmJson.Utf8NoBom.GetBytes(text));
    }

    /// <summary>Cuts INFO.TXT back to the length <see cref="Append"/> gave; false when it could not.</summary>
    public static bool CutBack(string path, long length)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read, bufferSize: 0);
            stream.SetLength(length);
        }
        catch (Exception) { return false; }
        return true;
    }

    /// <summary>
    /// After the folder moved to another site: the one line of INFO.TXT that shows the old site the way <see cref="Build"/>
    /// writes it (the line of a layout's "layout" that holds {{site}}; each of <paramref name="layoutFiles"/> is tried, so a
    /// file written in the other language is found too) gets the new site. Everything else stays byte for byte: the BOM or
    /// none, the line ends, the rest of the text. No such line, more than one, a file that is not UTF-8 or cannot be read or
    /// written: it is left alone. True when it was rewritten.
    /// </summary>
    public static bool RewriteSite(string path, string oldSite, string site, IEnumerable<string> layoutFiles)
    {
        var temp = path + ".tmp";
        var wrote = false;
        try
        {
            var forms = new List<string>();
            foreach (var file in layoutFiles)
            {
                var line = MissionInfoLayout.Load(file).Get("layout").Split('\n').FirstOrDefault(l => l.Contains("{{site}}"));
                if (line is not null && Placeholder.Matches(line).Count == 1 && !forms.Contains(line)) forms.Add(line);
            }
            var bytes = File.ReadAllBytes(path);
            var bom = bytes.AsSpan().StartsWith(Utf8Bom);
            var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
            var lines = utf8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)).Split('\n');
            string Content(string line) => line.EndsWith('\r') ? line[..^1] : line;
            var hits = Enumerable.Range(0, lines.Length).SelectMany(i => forms.Where(f => Content(lines[i]) == f.Replace("{{site}}", oldSite)).Select(f => (Index: i, Form: f))).ToList();
            if (hits.Count != 1) return false;
            var (index, form) = hits[0];
            lines[index] = form.Replace("{{site}}", site) + lines[index][Content(lines[index]).Length..];
            File.WriteAllBytes(temp, [.. (bom ? Utf8Bom : []), .. utf8.GetBytes(string.Join('\n', lines))]);
            wrote = true;
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception)
        {
            if (wrote) try { File.Delete(temp); } catch (Exception) { }
            return false;
        }
    }
}
