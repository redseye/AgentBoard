using System.Text;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>One attachment or inline picture of a mail, with its original bytes.</summary>
public sealed record MimeAttachment(string FileName, string MediaType, byte[] Content);

/// <summary>
/// Just enough RFC 2045-2047 / 2231 to take the attachments and inline pictures out of a raw message (Gmail's RAW
/// format): multiparts (nested), base64 / quoted-printable / 7bit / 8bit bodies, file names in RFC 2231 or encoded
/// words, in any charset .NET knows (big5 and the other code pages included). Bodies of text parts without a file
/// name are not attachments and are skipped. The message is handled as Latin-1 text, which maps every byte to one char.
/// </summary>
public static class Mime
{
    static Mime() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    static readonly Encoding Latin1 = Encoding.Latin1;
    static readonly Regex EncodedWord = new(@"=\?([^?\s]+)\?([BbQq])\?([^?\s]*)\?=");
    static readonly Regex BetweenEncodedWords = new(@"(?<==\?[^?\s]+\?[BbQq]\?[^?\s]*\?=)\s+(?==\?)");
    const int MaxDepth = 20;

    /// <summary>Gmail's base64url (also plain base64), padding optional.</summary>
    public static byte[] DecodeBase64Url(string text)
    {
        var s = new StringBuilder(text.Length + 3);
        foreach (var ch in text)
        {
            if (ch == '-') s.Append('+');
            else if (ch == '_') s.Append('/');
            else if (char.IsAsciiLetterOrDigit(ch) || ch is '+' or '/') s.Append(ch);
        }
        while (s.Length % 4 != 0) s.Append('=');
        return Convert.FromBase64String(s.ToString());
    }

    /// <summary>The attachments and inline pictures of a raw message, in the order they appear.</summary>
    public static List<MimeAttachment> Attachments(byte[] message)
    {
        var list = new List<MimeAttachment>();
        Walk(Latin1.GetString(message), list, 0);
        return list;
    }

    static void Walk(string entity, List<MimeAttachment> list, int depth)
    {
        if (depth > MaxDepth) return;
        var (headers, body) = SplitHeaders(entity);
        var (mediaType, typeParams) = ParseValue(Header(headers, "Content-Type") ?? "text/plain");
        if (mediaType.StartsWith("multipart/", StringComparison.Ordinal))
        {
            if (typeParams.TryGetValue("boundary", out var boundary) && boundary.Length > 0)
                foreach (var part in SplitMultipart(body, boundary)) Walk(part, list, depth + 1);
            return;
        }
        var disposition = Header(headers, "Content-Disposition");
        var (dispositionType, dispositionParams) = disposition is null ? ("", new Dictionary<string, string>()) : ParseValue(disposition);
        var fileName = dispositionParams.GetValueOrDefault("filename") ?? typeParams.GetValueOrDefault("name");
        var contentId = Header(headers, "Content-ID");
        var isAttachment = dispositionType == "attachment" || fileName is not null || mediaType == "message/rfc822"
            || (contentId is not null && !mediaType.StartsWith("text/", StringComparison.Ordinal));
        if (!isAttachment) return;
        var encoding = (Header(headers, "Content-Transfer-Encoding") ?? "7bit").Trim().ToLowerInvariant();
        var content = encoding switch
        {
            "base64" => DecodeBase64Lenient(body),
            "quoted-printable" => DecodeQuotedPrintable(body),
            _ => Latin1.GetBytes(body),
        };
        list.Add(new MimeAttachment(DecodeText(fileName ?? ""), mediaType, content));
    }

    /// <summary>Headers (unfolded, in order) and the body after the first empty line.</summary>
    static (List<(string Name, string Value)> Headers, string Body) SplitHeaders(string entity)
    {
        int split, skip;
        var crlf = entity.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var lf = entity.IndexOf("\n\n", StringComparison.Ordinal);
        if (crlf >= 0 && (lf < 0 || crlf <= lf)) { split = crlf; skip = 4; }
        else if (lf >= 0) { split = lf; skip = 2; }
        else if (entity.StartsWith("\r\n", StringComparison.Ordinal) || entity.StartsWith('\n')) { split = 0; skip = entity.StartsWith('\n') ? 1 : 2; }
        else { split = entity.Length; skip = 0; }
        var headers = new List<(string, string)>();
        foreach (var raw in entity[..split].Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.Length == 0) continue;
            if ((raw[0] == ' ' || raw[0] == '\t') && headers.Count > 0)
            {
                var last = headers[^1];
                headers[^1] = (last.Item1, last.Item2 + " " + raw.Trim());
                continue;
            }
            var colon = raw.IndexOf(':');
            if (colon > 0) headers.Add((raw[..colon].Trim(), raw[(colon + 1)..].Trim()));
        }
        return (headers, entity[Math.Min(entity.Length, split + skip)..]);
    }

    static string? Header(List<(string Name, string Value)> headers, string name) =>
        headers.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The parts between "--boundary" lines; the preamble and what follows "--boundary--" are dropped.</summary>
    static IEnumerable<string> SplitMultipart(string body, string boundary)
    {
        var delimiter = "--" + boundary;
        var pos = LineStartingWith(body, delimiter, 0);
        while (pos >= 0)
        {
            var after = pos + delimiter.Length;
            if (string.CompareOrdinal(body, after, "--", 0, 2) == 0) yield break;
            var lineEnd = body.IndexOf('\n', after);
            if (lineEnd < 0) yield break;
            var start = lineEnd + 1;
            var next = LineStartingWith(body, delimiter, start);
            var end = next < 0 ? body.Length : next;
            var part = body[start..end];
            if (part.EndsWith("\r\n", StringComparison.Ordinal)) part = part[..^2];
            else if (part.EndsWith('\n')) part = part[..^1];
            yield return part;
            pos = next;
        }
    }

    static int LineStartingWith(string text, string prefix, int from)
    {
        for (var i = text.IndexOf(prefix, from, StringComparison.Ordinal); i >= 0; i = text.IndexOf(prefix, i + 1, StringComparison.Ordinal))
            if (i == 0 || text[i - 1] == '\n') return i;
        return -1;
    }

    /// <summary>"type/subtype; a=b; c*=utf-8''%E4..." -&gt; lower-case value and decoded parameters (RFC 2231 continuations joined).</summary>
    static (string Value, Dictionary<string, string> Params) ParseValue(string header)
    {
        var parts = SplitParams(header);
        var value = parts.Count > 0 ? parts[0].Trim().ToLowerInvariant() : "";
        var plain = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pieces = new Dictionary<string, SortedDictionary<int, (string Text, bool Encoded)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in parts.Skip(1))
        {
            var eq = p.IndexOf('=');
            if (eq <= 0) continue;
            var key = p[..eq].Trim();
            var val = Unquote(p[(eq + 1)..].Trim());
            var m = Regex.Match(key, @"^(.+?)\*(?:(\d+)\*?|)$");
            if (m.Success)
            {
                var name = m.Groups[1].Value;
                var index = m.Groups[2].Success && m.Groups[2].Value.Length > 0 ? int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
                if (!pieces.TryGetValue(name, out var list)) pieces[name] = list = new SortedDictionary<int, (string, bool)>();
                list[index] = (val, key.EndsWith('*'));
            }
            else plain[key] = val;
        }
        foreach (var (name, list) in pieces)
        {
            Encoding charset = Encoding.UTF8;
            var bytes = new List<byte>();
            var first = true;
            foreach (var (_, (text, encoded)) in list)
            {
                var t = text;
                if (first && encoded)
                {
                    var q1 = t.IndexOf('\'');
                    var q2 = q1 < 0 ? -1 : t.IndexOf('\'', q1 + 1);
                    if (q2 > q1)
                    {
                        charset = EncodingOrUtf8(t[..q1]);
                        t = t[(q2 + 1)..];
                    }
                }
                first = false;
                if (encoded) bytes.AddRange(PercentDecode(t));
                else bytes.AddRange(Latin1.GetBytes(t));
            }
            plain[name] = charset.GetString(bytes.ToArray());
        }
        return (value, plain);
    }

    static List<string> SplitParams(string header)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < header.Length; i++)
        {
            var ch = header[i];
            if (ch == '"') quoted = !quoted;
            if (ch == '\\' && quoted && i + 1 < header.Length) { sb.Append(ch).Append(header[++i]); continue; }
            if (ch == ';' && !quoted) { list.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(ch);
        }
        list.Add(sb.ToString());
        return list;
    }

    static string Unquote(string v)
    {
        if (v.Length >= 2 && v[0] == '"' && v[^1] == '"') v = Regex.Replace(v[1..^1], @"\\(.)", "$1");
        return v;
    }

    static IEnumerable<byte> PercentDecode(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '%' && i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2]))
            {
                yield return Convert.ToByte(s.Substring(i + 1, 2), 16);
                i += 2;
            }
            else yield return (byte)s[i];
        }
    }

    /// <summary>A header text: encoded words decoded; raw 8-bit text read as UTF-8 when it is valid UTF-8, else Big5.</summary>
    public static string DecodeText(string text)
    {
        if (!EncodedWord.IsMatch(text))
        {
            // Some mailers put raw UTF-8 (or Big5) bytes into headers; as Latin-1 text they are chars 0x80-0xFF.
            if (!text.Any(c => c > 0x7F) || text.Any(c => c > 0xFF)) return text;
            var raw = Latin1.GetBytes(text);
            try { return new UTF8Encoding(false, true).GetString(raw); }
            catch (DecoderFallbackException) { return EncodingOrUtf8("big5").GetString(raw); }
        }
        var t = BetweenEncodedWords.Replace(text, "");
        return EncodedWord.Replace(t, m =>
        {
            var charset = EncodingOrUtf8(m.Groups[1].Value);
            var data = m.Groups[3].Value;
            try
            {
                var bytes = char.ToUpperInvariant(m.Groups[2].Value[0]) == 'B' ? DecodeBase64Url(data) : DecodeQuotedPrintable(data.Replace('_', ' '));
                return charset.GetString(bytes);
            }
            catch (FormatException) { return m.Value; }
        });
    }

    static Encoding EncodingOrUtf8(string name)
    {
        try { return Encoding.GetEncoding(name.Trim()); }
        catch (ArgumentException) { return Encoding.UTF8; }
    }

    static byte[] DecodeBase64Lenient(string body)
    {
        try { return DecodeBase64Url(body); }
        catch (FormatException) { return []; }
    }

    /// <summary>Quoted-printable: "=XX" bytes, soft line breaks removed, everything else as its byte.</summary>
    public static byte[] DecodeQuotedPrintable(string text)
    {
        var bytes = new List<byte>(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '=')
            {
                if (i + 2 < text.Length && Uri.IsHexDigit(text[i + 1]) && Uri.IsHexDigit(text[i + 2]))
                {
                    bytes.Add(Convert.ToByte(text.Substring(i + 1, 2), 16));
                    i += 2;
                    continue;
                }
                if (i + 1 < text.Length && text[i + 1] == '\n') { i += 1; continue; }
                if (i + 2 < text.Length && text[i + 1] == '\r' && text[i + 2] == '\n') { i += 2; continue; }
                if (i + 1 == text.Length) continue;
            }
            bytes.Add((byte)ch);
        }
        return bytes.ToArray();
    }
}
