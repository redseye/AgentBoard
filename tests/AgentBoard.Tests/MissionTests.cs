using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>Mission\&lt;site&gt;\PRO&lt;n&gt;: numbering, site names, file names.</summary>
public class MissionFolderTests
{
    [Fact]
    public void Pro_numbers_follow_the_highest_existing_one()
    {
        using var root = new TempRoot();
        var site = root.Dir("Mission", "BATCH");
        Assert.Equal(1, MissionFolders.NextProNumber(Path.Combine(root.Path, "Mission", "NOPE")));
        Assert.Equal(1, MissionFolders.NextProNumber(site));
        root.Dir("Mission", "BATCH", "PRO1");
        root.Dir("Mission", "BATCH", "Pro3");                      // a gap, mixed case
        root.Dir("Mission", "BATCH", "pro7");
        foreach (var other in new[] { "PRO", "PROX", "PRO2a", "Mission1", "xPRO9" }) root.Dir("Mission", "BATCH", other);
        root.File(@"Mission\BATCH\PRO99", "a file, not a folder");
        Assert.Equal(8, MissionFolders.NextProNumber(site));
    }

    [Theory]
    [InlineData("WEB_ACM", true)]
    [InlineData("JOB-RUNNER", true)]
    [InlineData("A2B", true)]
    [InlineData("1234567890123456789012345678901234567890", true)]
    [InlineData("12345678901234567890123456789012345678901", false)]
    [InlineData("", false)]
    [InlineData("WEB SITE", false)]
    [InlineData("..", false)]
    [InlineData("a\\b", false)]
    [InlineData("會員", false)]
    [InlineData("CON", false)]
    [InlineData("nul", false)]
    public void Site_names_are_ascii_words(string name, bool valid) => Assert.Equal(valid, MissionFolders.IsValidSiteName(name));

    [Fact]
    public void Sites_reuse_existing_folders_ignoring_case_and_fall_back_by_category()
    {
        string[] existing = ["BATCH", "WEB_ACM", "other"];
        var cats = TestRules.Categories;
        var tickets = TestRules.Tickets;
        Assert.Equal("BATCH", MissionFolders.ResolveSite("batch", existing, "BATCH", "", cats, tickets));
        Assert.Equal("WEB_ACM", MissionFolders.ResolveSite("web_acm", existing, "", "", cats, tickets));
        Assert.Equal("NIGHTLY", MissionFolders.ResolveSite(" NIGHTLY ", existing, "OTHER", "", cats, tickets));
        Assert.Equal("ADMIN_GLX", MissionFolders.ResolveSite("Back Office", existing, "admin", "GLX", cats, tickets));    // invalid -> rule
        Assert.Equal("WEB_ACM", MissionFolders.ResolveSite("QA00000301", existing, "WEB", "ACM", cats, tickets));    // a ticket is never a site
        Assert.Equal("WEB_ACM", MissionFolders.ResolveSite("X_QA00000301", existing, "WEB", "ACM", cats, tickets));  // nor holds one
        Assert.Equal("PORTAL", MissionFolders.ResolveSite(null, existing, "PORTAL", "", cats, tickets));
        Assert.Equal("PORTAL", MissionFolders.ResolveSite("", existing, "PORTAL", "Acme Widgets", cats, tickets));        // not a brand code
        Assert.Equal("other", MissionFolders.ResolveSite("", existing, "OTHER", "ACM", cats, tickets));                      // OTHER, reusing "other"
        Assert.Equal("OTHER", MissionFolders.ResolveSite("", [], "", "", cats, tickets));
        // Without categories (no rules file) every fallback is OTHER; without a ticket pattern a ticket-like name is just a name.
        Assert.Equal("other", MissionFolders.ResolveSite("", existing, "WEB", "ACM", [], tickets));
        Assert.Equal("QA00000301", MissionFolders.ResolveSite("QA00000301", existing, "WEB", "ACM", cats, TicketMatcher.None));
    }

    [Fact]
    public void Attachment_names_are_made_safe_unique_and_keep_their_extension()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { MissionFolders.InfoFileName };
        string Safe(string? n, string? mime = null) => MissionFolders.SafeFileName(n, mime, taken);
        Assert.Equal("image.png", Safe("image.png"));
        Assert.Equal("IMAGE-2.png", Safe("IMAGE.png"));                          // duplicates ignore case
        Assert.Equal("image-3.png", Safe("image.png"));
        Assert.Equal("info-2.txt", Safe("info.txt"));                            // never over INFO.TXT
        Assert.Equal("_evil.sh", Safe("../evil.sh"));                            // separators replaced, leading dots dropped
        Assert.Equal("a_b_c.pdf", Safe("a/b\\c.pdf"));
        Assert.Equal("hidden", Safe("...hidden"));
        Assert.Equal("_CON.txt", Safe("CON.txt"));
        Assert.Equal("_lpt1", Safe("lpt1"));
        Assert.Equal("trail", Safe("trail. . "));
        Assert.Equal("invoicefdp.exe", Safe("invoice\u202Efdp.exe"));            // bidi override removed, extension kept as it is
        Assert.Equal("attachment.png", Safe("", "image/png"));
        Assert.Equal("attachment.bin", Safe(null, "application/x-unknown"));
        Assert.Equal("a_b.txt", Safe("a\tb.txt"));
        var longName = Safe(new string('x', 300) + ".xlsx");
        Assert.Equal(MissionFolders.MaxFileNameLength, longName.Length);
        Assert.EndsWith(".xlsx", longName);
    }

    [Fact]
    public void Leading_dots_are_dropped_after_separators_are_replaced()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Assert.Equal("_.._evil.sh".TrimStart('.'), MissionFolders.SafeFileName("/../evil.sh", null, taken));
        Assert.DoesNotContain(taken, n => n.Contains('/') || n.Contains('\\') || n.StartsWith('.'));
    }

    [Fact]
    public void Only_the_mission_field_shape_is_accepted()
    {
        Assert.True(MissionFolders.IsValidRelative(@"Mission\WEB_ACM\PRO3"));
        Assert.True(MissionFolders.IsValidRelative(@"mission\batch\pro12"));
        Assert.False(MissionFolders.IsValidRelative(@"Mission\..\PRO3"));
        Assert.False(MissionFolders.IsValidRelative(@"Mission\A B\PRO3"));
        Assert.False(MissionFolders.IsValidRelative(@"C:\Mission\A\PRO3"));
        Assert.False(MissionFolders.IsValidRelative(@"Mission\A\PRO3\x"));
        Assert.False(MissionFolders.IsValidRelative(@"Mission/A/PRO3"));
        Assert.False(MissionFolders.IsValidRelative(""));
    }
}

/// <summary>Saved tool results are read only from where Claude Code keeps them for this run's folder.</summary>
public class HarnessTranscriptTests
{
    const string RunId = "d50f9cbe-ab21-4806-8883-a50319cdab5d";

    static string SavedFile(TempRoot home, string workDir, string content, string? slug = null, string runId = RunId, string name = "mcp-claude_ai_Gmail-get_message-1-abc.txt") =>
        home.File(Path.Combine("projects", slug ?? HarnessPaths.ProjectSlug(workDir), runId, "tool-results", name), content);

    [Fact]
    public void Only_a_result_file_of_this_runs_folder_is_allowed()
    {
        using var home = new TempRoot();
        using var work = new TempRoot();
        var ok = SavedFile(home, work.Path, "x");
        Assert.True(HarnessPaths.IsSavedResult(ok, home.Path, work.Path));
        Assert.False(HarnessPaths.IsSavedResult(SavedFile(home, work.Path, "x", slug: "C--other-folder"), home.Path, work.Path));
        Assert.False(HarnessPaths.IsSavedResult(SavedFile(home, work.Path, "x", runId: "not-a-run-id"), home.Path, work.Path));
        Assert.False(HarnessPaths.IsSavedResult(SavedFile(home, work.Path, "x", name: "secrets.txt"), home.Path, work.Path));
        Assert.False(HarnessPaths.IsSavedResult(home.File("elsewhere.txt", "x"), home.Path, work.Path));
        var traversal = Path.Combine(Path.GetDirectoryName(ok)!, "..", "..", "..", "..", "elsewhere.txt");
        Assert.False(HarnessPaths.IsSavedResult(traversal, home.Path, work.Path));
        Assert.False(HarnessPaths.IsSavedResult(ok.Replace("abc.txt", "missing.txt"), home.Path, work.Path));
        Assert.Equal("C--Project-AgentBoard-records", HarnessPaths.ProjectSlug(@"C:\Project\AgentBoard\records\"));
    }

    static string Line(object o) => System.Text.Json.JsonSerializer.Serialize(o);

    static string ToolUse(string id, string name, object input) =>
        Line(new { type = "assistant", message = new { content = new object[] { new { type = "tool_use", id, name, input } } } });

    static string ToolResult(string id, string text) =>
        Line(new { type = "user", message = new { content = new object[] { new { type = "tool_result", tool_use_id = id, content = text } } } });

    [Fact]
    public void A_saved_result_is_read_at_once_and_a_foreign_path_is_refused()
    {
        using var home = new TempRoot();
        using var work = new TempRoot();
        var saved = SavedFile(home, work.Path, """{"id":"m1","raw":"QUJD"}""");
        var foreign = home.File("not-allowed.txt", """{"id":"m2","raw":"WFla"}""");
        var reader = new TranscriptReader(home.Path, work.Path);
        reader.Feed("""{"type":"system","subtype":"init","session_id":"s"}""");
        reader.Feed(ToolUse("t1", GmailTools.Default.Read, new { threadId = "th" }));
        reader.Feed(ToolResult("t1", """{"id":"th","messages":[]}"""));
        reader.Feed(ToolUse("t2", GmailTools.Default.Message, new { messageId = "m1", messageFormat = "RAW" }));
        reader.Feed(ToolResult("t2", $"Error: result (9 characters) exceeds maximum allowed tokens. Output has been saved to {saved}.\nFormat: JSON"));
        reader.Feed(ToolUse("t3", GmailTools.Default.Message, new { messageId = "m2", messageFormat = "RAW" }));
        reader.Feed(ToolResult("t3", $"Error: result exceeds maximum allowed tokens. Output has been saved to {foreign}.\nFormat: JSON"));
        reader.Feed(ToolUse("t4", GmailTools.Default.Read, new { threadId = "x" }));
        reader.Feed(ToolResult("t4", new string('a', 20001) + $" Output has been saved to {foreign}.\n"));   // a long text is a result, not a notice
        reader.Feed("not json at all");
        reader.Feed("""{"type":"result","subtype":"success","is_error":false,"result":"","structured_output":{"site":"BATCH","spec":"S"}}""");

        var t = reader.Finish();
        Assert.Equal("BATCH", (string)t.Answer!["site"]!);
        Assert.Equal(4, t.Calls.Count);
        Assert.Equal((GmailTools.Default.Read, """{"id":"th","messages":[]}"""), (t.Calls[0].Name, t.Calls[0].Result));
        Assert.Equal(("""{"id":"m1","raw":"QUJD"}""", saved), (t.Calls[1].Result, t.Calls[1].SavedFrom));
        Assert.Equal("outside-allowed-folder", t.Calls[2].Refused);
        Assert.DoesNotContain("WFla", t.Calls[2].Result);
        Assert.Null(t.Calls[3].Refused);
        Assert.Null(t.Calls[3].SavedFrom);
    }

    [Fact]
    public void An_error_or_missing_result_fails_the_run()
    {
        var reader = new TranscriptReader("C:\\h", "C:\\w");
        Assert.Throws<HeadlessException>(reader.Finish);
        reader.Feed("""{"type":"result","is_error":true,"result":"boom"}""");
        Assert.Equal("claude error: boom", Assert.Throws<HeadlessException>(reader.Finish).Message);
    }

    [Fact]
    public void The_mission_call_keeps_the_denied_list_and_reads_only()
    {
        var args = HeadlessArgs.Mission(MissionBuilder.Schema, GmailTools.Default);
        Assert.Equal(GmailTools.Default.Read + "," + GmailTools.Default.Message, args[args.ToList().IndexOf("--allowedTools") + 1]);
        Assert.Equal(GmailTools.Default.DeniedArgument, args[args.ToList().IndexOf("--disallowedTools") + 1]);
        Assert.Contains("mcp__claude_ai_Gmail__download_gmail_attachment", GmailTools.Default.DeniedArgument);   // still denied
        Assert.Equal(25, GmailTools.Default.Denied.Count);
        Assert.Equal("", args[args.ToList().IndexOf("--tools") + 1]);
        Assert.Contains("--no-session-persistence", args);
        Assert.Equal("stream-json", args[args.ToList().IndexOf("--output-format") + 1]);
    }
}

/// <summary>Attachments and inline pictures out of a raw message, byte for byte.</summary>
public class MimeTests
{
    internal static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 250, 251, 252];
    internal static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4 binary \u00ff part").Concat(new byte[] { 0, 1, 2, 255 }).ToArray();

    static string B64(byte[] b) => Convert.ToBase64String(b, Base64FormattingOptions.InsertLineBreaks);

    internal static string Message(string body = "第一行\r\n第二行")
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var big5Name = Convert.ToBase64String(Encoding.GetEncoding("big5").GetBytes("說明"));
        return string.Join("\r\n",
            "From: a@example.com", "Subject: test", "MIME-Version: 1.0", "Content-Type: multipart/mixed;", "\tboundary=\"mixed\"", "",
            "preamble", "--mixed", "Content-Type: multipart/related; boundary=rel", "",
            "--rel", "Content-Type: multipart/alternative; boundary=\"alt\"", "",
            "--alt", "Content-Type: text/plain; charset=utf-8", "Content-Transfer-Encoding: base64", "", B64(Encoding.UTF8.GetBytes(body)),
            "--alt", "Content-Type: text/html; charset=utf-8", "", "<p>hi</p>", "--alt--", "",
            "--rel", "Content-Type: image/png; name=\"image001.png\"", "Content-Transfer-Encoding: base64", "Content-ID: <image001.png@01>",
            "Content-Disposition: inline; filename=\"image001.png\"", "", B64(Png), "--rel--", "",
            "--mixed", "Content-Type: application/pdf", "Content-Disposition: attachment; filename*=UTF-8''%E8%A6%8F%E6%A0%BC.pdf",
            "Content-Transfer-Encoding: base64", "", B64(Pdf),
            "--mixed", $"Content-Type: text/plain; name=\"=?big5?B?{big5Name}?=.txt\"", "Content-Disposition: attachment", "Content-Transfer-Encoding: quoted-printable", "",
            "line one=0D=0Aline two=", " continued",
            "--mixed", "Content-Type: application/vnd.ms-excel", "Content-Disposition: attachment;", " filename*0*=UTF-8''%E5%A0%B1;", " filename*1*=%E5%91%8A.xlsx",
            "Content-Transfer-Encoding: base64", "", B64([1, 2, 3]),
            "--mixed", "Content-Type: image/png", "Content-ID: <noname@01>", "Content-Transfer-Encoding: base64", "", B64(Png),
            "--mixed--", "epilogue", "");
    }

    [Fact]
    public void Every_attachment_and_inline_picture_comes_out_with_its_name_and_bytes()
    {
        var parts = Mime.Attachments(Encoding.Latin1.GetBytes(Message()));
        Assert.Equal(["image001.png", "規格.pdf", "說明.txt", "報告.xlsx", ""], parts.Select(p => p.FileName).ToArray());
        Assert.Equal(Png, parts[0].Content);
        Assert.Equal("image/png", parts[0].MediaType);
        Assert.Equal(Pdf, parts[1].Content);
        Assert.Equal("line one\r\nline two continued", Encoding.ASCII.GetString(parts[2].Content));
        Assert.Equal(new byte[] { 1, 2, 3 }, parts[3].Content);
        Assert.Equal(Png, parts[4].Content);
    }

    [Fact]
    public void Base64url_and_header_words_decode()
    {
        Assert.Equal(new byte[] { 0xFB, 0xFF, 0xBF }, Mime.DecodeBase64Url("-_-_"));
        Assert.Equal(new byte[] { 0xFB, 0xFF }, Mime.DecodeBase64Url("-_8"));
        Assert.Equal("中文 file.txt", Mime.DecodeText("=?UTF-8?B?5Lit?= =?UTF-8?B?5paH?= file.txt"));
        Assert.Equal("a b.txt", Mime.DecodeText("=?iso-8859-1?Q?a_b?=.txt"));
        Assert.Equal("中文.txt", Mime.DecodeText(Encoding.Latin1.GetString(Encoding.UTF8.GetBytes("中文.txt"))));   // raw UTF-8 in a header
        Assert.Equal("plain.txt", Mime.DecodeText("plain.txt"));
    }

    [Fact]
    public void A_message_without_attachments_has_none_and_junk_does_not_throw()
    {
        Assert.Empty(Mime.Attachments(Encoding.ASCII.GetBytes("Subject: x\r\nContent-Type: text/plain\r\n\r\nhello")));
        Assert.Empty(Mime.Attachments(Encoding.ASCII.GetBytes("Content-Type: multipart/mixed; boundary=b\r\n\r\nno parts at all")));
        Assert.Empty(Mime.Attachments([]));
    }
}

/// <summary>INFO.TXT: header, spec, the original mail verbatim, the attachment list; UTF-8 with BOM.</summary>
public class MissionInfoTests
{
    internal static MissionInfoLayout Layout() => MissionInfoLayout.Load(Path.Combine(AppContext.BaseDirectory, "Prompts", "zh-TW", "mission-info.json"));

    [Fact]
    public void Info_has_the_header_the_spec_the_original_and_the_files()
    {
        var header = new Dictionary<string, string>
        {
            ["ticket"] = "QA00000301", ["subject"] = "主旨", ["from"] = "a@example.com", ["date"] = "2026-11-20", ["threadId"] = "th1", ["site"] = "WEB_ACM",
            ["createdAt"] = "2026-11-22 17:00",
        };
        var messages = new[]
        {
            new ThreadMessage("m1", "Alex <a@example.com>", "11/03/2026 10:15:00", "主旨", "第一封內文 {{spec}}\r\n  縮排行\r\n", ["image001.png"]),
            new ThreadMessage("m2", "b@example.com", "11/05/2026 16:40:00", "RE: 主旨", "回覆內容\n\nFrom: Alex <a@example.com>\nSent: Friday\nTo: b\n第一封內文", []),
        };
        var text = MissionInfo.Build(Layout(), header, "# 任務規格說明書：X\n\n## 目標\n信件未提及", messages,
            [new SavedFile("image001.png", 1234567)], 3, [new NotSavedFile("big.zip", "raw-missing")]);

        Assert.DoesNotContain("\n", text.Replace("\r\n", ""));                   // CRLF only
        Assert.Contains("單號：QA00000301\r\n主旨：主旨\r\n寄件人：a@example.com\r\n日期：2026-11-20\r\nGmail 信件串 ID：th1\r\n站台：WEB_ACM", text);
        var spec = text.IndexOf("# 任務規格說明書：X\r\n\r\n## 目標\r\n信件未提及", StringComparison.Ordinal);
        var original = text.IndexOf("第一封內文 {{spec}}\r\n  縮排行", StringComparison.Ordinal);   // verbatim; no placeholder re-expanded
        var files = text.IndexOf("- image001.png（1,234,567 bytes）", StringComparison.Ordinal);
        Assert.True(spec > 0 && original > spec && files > original);
        Assert.Contains("寄件人：Alex <a@example.com>\r\n日期：11/03/2026 10:15:00", text);
        Assert.Contains("回覆內容\r\n\r\n（以下是先前信件的引用", text);              // the reply's quote is cut, with a marker
        Assert.DoesNotContain("Sent: Friday", text);
        Assert.Contains("另有 3 個附件", text);
        Assert.Contains("- big.zip：沒有取得這封信的原始內容（RAW）", text);

        using var root = new TempRoot();
        var path = Path.Combine(root.Path, MissionFolders.InfoFileName);
        MissionInfo.Write(path, text);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.Equal(text, new UTF8Encoding(false).GetString(bytes[3..]));
        Assert.Throws<IOException>(() => MissionInfo.Write(path, "again"));       // never over an existing file
    }

    [Fact]
    public void A_thread_without_attachments_says_so_and_the_first_message_is_never_cut()
    {
        var text = MissionInfo.Build(Layout(), new Dictionary<string, string> { ["ticket"] = "" }, "S",
            [new ThreadMessage("m1", "a", "d", "s", "Hi\nFrom: x\nSent: y\nquoted in the first message stays", [])], [], 0, []);
        Assert.Contains("單號：（無）", text);
        Assert.Contains("quoted in the first message stays", text);
        Assert.Contains("（這個信件串沒有附件或內嵌圖片）", text);
    }

    [Fact]
    public void Get_thread_json_becomes_messages()
    {
        var messages = MissionInfo.ReadThread("""
            {"id":"t","messages":[{"id":"m1","sender":"a@example.com","addressDisplayNames":[{"displayName":"'Alex'","emailAddress":"a@example.com"}],
              "date":"d1","subject":"s1","plaintextBody":"b1","attachments":[{"filename":"x.png","id":"i"}]},
              {"id":"m2","sender":"b@x","date":"d2","subject":"s2","plaintextBody":"b2"}]}
            """)!;
        Assert.Equal(2, messages.Count);
        Assert.Equal(("m1", "Alex <a@example.com>", "b1"), (messages[0].Id, messages[0].From, messages[0].Body));
        Assert.Equal(["x.png"], messages[0].AttachmentNames);
        Assert.Empty(messages[1].AttachmentNames);
        Assert.Null(MissionInfo.ReadThread("not json"));
        Assert.Null(MissionInfo.ReadThread("""{"no":"messages"}"""));
    }
}

/// <summary>A transcript runner that answers from the test; records the requests.</summary>
public sealed class FakeTranscriptRunner(Func<HeadlessRequest, HeadlessTranscript> answer) : IHeadlessTranscriptRunner
{
    public List<HeadlessRequest> Requests { get; } = [];

    public Task<HeadlessTranscript> RunAsync(HeadlessRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(answer(request));
    }
}

/// <summary>One task's Mission folder from one (fake) headless run.</summary>
public class MissionBuilderTests
{
    internal static string Thread(string threadId, params (string Id, string Body, string[] Files)[] messages) => new JsonObject
    {
        ["id"] = threadId,
        ["messages"] = new JsonArray(messages.Select(m => (JsonNode)new JsonObject
        {
            ["id"] = m.Id, ["sender"] = "a@example.com", ["date"] = "11/03/2026 10:15:00", ["subject"] = "主旨", ["plaintextBody"] = m.Body,
            ["attachments"] = new JsonArray(m.Files.Select(f => (JsonNode)new JsonObject { ["filename"] = f, ["mimeType"] = "x" }).ToArray()),
        }).ToArray()),
    }.ToJsonString();

    internal static string Raw(string id, string message) =>
        new JsonObject { ["id"] = id, ["raw"] = Convert.ToBase64String(Encoding.Latin1.GetBytes(message)).Replace('+', '-').Replace('/', '_').TrimEnd('=') }.ToJsonString();

    internal static HeadlessTranscript Run(string threadId, string? site, string? spec, params ToolCall[] more) =>
        new(new JsonObject { ["site"] = site, ["spec"] = spec },
            [new ToolCall(GmailTools.Default.Read, new JsonObject { ["threadId"] = threadId }, Thread(threadId, ("m1", "原文內容", ["image001.png", "規格.pdf"]), ("m2", "第二封", ["image001.png"])), false), .. more]);

    internal static ToolCall RawCall(string messageId, string message) =>
        new(GmailTools.Default.Message, new JsonObject { ["messageId"] = messageId, ["messageFormat"] = "RAW" }, Raw(messageId, message), false);

    /// <summary>A second message carrying the same inline picture as the first (a signature) and nothing else.</summary>
    internal static string SignatureOnly() => string.Join("\r\n",
        "Content-Type: multipart/related; boundary=r", "", "--r", "Content-Type: text/plain", "", "x",
        "--r", "Content-Type: image/png; name=\"image001.png\"", "Content-ID: <a>", "Content-Transfer-Encoding: base64", "", Convert.ToBase64String(MimeTests.Png), "--r--", "");

    internal static (TempRoot Root, TaskStore Store, PmTask Task, PromptFiles Prompts) Setup(string id = "QA00000301")
    {
        var root = new TempRoot();
        root.File(RepoConfig.FileName, TestRules.RulesFile);
        TestRules.Write(root);
        var store = new TaskStore(root.Path);
        var t = PmTask.Create(id, "mail", "pending");
        t.Ticket = id;
        t.Title = "任務";
        t.Category = "WEB";
        t.Brand = "ACM";
        t.Mail = MailInfo.Create("th1", "主旨", "a@example.com", "2026-11-20", "摘要");
        store.Save(t);
        return (root, store, store.Load(id)!, new PromptFiles(Path.Combine(AppContext.BaseDirectory, "Prompts", "zh-TW")));
    }

    static readonly DateTime Now = new(2026, 11, 22, 17, 0, 0);

    [Fact]
    public async Task The_folder_gets_info_and_every_distinct_file_and_the_task_records_it()
    {
        var (root, store, task, prompts) = Setup();
        using var _ = root;
        root.Dir("Mission", "WEB_ACM", "PRO1");
        root.Dir("Mission", "WEB_ACM", "pro2");
        var runner = new FakeTranscriptRunner(_ => Run("th1", "web_acm", "# 任務規格說明書：X", RawCall("m1", MimeTests.Message()), RawCall("m2", SignatureOnly())));

        var outcome = await new MissionBuilder(runner).BuildAsync(store, task, prompts, "claude", Now, CancellationToken.None);

        Assert.Null(outcome.Failure);
        Assert.Equal((@"Mission\WEB_ACM\PRO3", "WEB_ACM"), (outcome.Mission, outcome.Site));
        var dir = Path.Combine(root.Path, "Mission", "WEB_ACM", "PRO3");
        Assert.Equal(["INFO.TXT", "image001.png", "報告.xlsx", "規格.pdf", "說明.txt"],
            Directory.GetFiles(dir).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(MimeTests.Png, File.ReadAllBytes(Path.Combine(dir, "image001.png")));
        Assert.Equal(MimeTests.Pdf, File.ReadAllBytes(Path.Combine(dir, "規格.pdf")));
        var info = File.ReadAllText(Path.Combine(dir, "INFO.TXT"));
        Assert.Contains("站台：WEB_ACM", info);
        Assert.Contains("# 任務規格說明書：X", info);
        Assert.Contains("原文內容", info);
        Assert.Contains("- 規格.pdf（", info);
        Assert.Contains("另有 2 個附件", info);                                   // the nameless picture and the signature in m2 are the same bytes as image001
        var saved = store.Load("QA00000301")!;
        Assert.Equal(("WEB_ACM", @"Mission\WEB_ACM\PRO3"), (saved.Site, saved.Mission));
        Assert.Equal("摘要", saved.Mail!.Summary);

        // The request: the Mission call's flags, run in records, with the template and the existing sites in the prompt.
        var request = Assert.Single(runner.Requests);
        Assert.Equal(HeadlessArgs.Mission(MissionBuilder.Schema, GmailTools.Default), request.Arguments);
        Assert.Equal(Path.Combine(root.Path, "records"), request.WorkingDirectory);
        Assert.Contains("\"existingSites\": [\n    \"WEB_ACM\"\n  ]".ReplaceLineEndings(Environment.NewLine), request.Stdin);
        Assert.Contains("## 驗收條件", request.Stdin);

        // A task that has its folder never gets a second one; the model is not even asked.
        Assert.Equal(MissionBuilder.AlreadyHas, (await new MissionBuilder(runner).BuildAsync(store, saved, prompts, "claude", Now, CancellationToken.None)).Failure);
        Assert.Single(runner.Requests);
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("no-spec")]
    [InlineData("no-thread")]
    public async Task No_folder_is_left_when_there_is_no_content(string how)
    {
        var (root, store, task, prompts) = Setup();
        using var _ = root;
        var runner = new FakeTranscriptRunner(_ => how switch
        {
            "throws" => throw new HeadlessException("claude exit 1: boom"),
            "no-spec" => Run("th1", "BATCH", "  "),
            _ => new HeadlessTranscript(new JsonObject { ["site"] = "BATCH", ["spec"] = "S" }, []),
        });
        var outcome = await new MissionBuilder(runner).BuildAsync(store, task, prompts, "claude", Now, CancellationToken.None);
        Assert.Equal(how switch { "throws" => "claude exit 1: boom", "no-spec" => MissionBuilder.NoSpec, _ => MissionBuilder.NoThread }, outcome.Failure);
        Assert.False(Directory.Exists(Path.Combine(root.Path, "Mission")));
        Assert.Equal("", store.Load("QA00000301")!.Mission);
    }

    [Fact]
    public async Task Missing_or_refused_raw_messages_still_make_the_folder_and_are_listed()
    {
        var (root, store, task, prompts) = Setup();
        using var _ = root;
        var refused = RawCall("m2", "x") with { Result = "notice", Refused = "outside-allowed-folder" };
        var runner = new FakeTranscriptRunner(_ => Run("th1", "a b c", "S", refused));     // no RAW for m1; invalid site -> rule

        var outcome = await new MissionBuilder(runner).BuildAsync(store, task, prompts, "claude", Now, CancellationToken.None);

        Assert.Equal(@"Mission\WEB_ACM\PRO1", outcome.Mission);
        var info = File.ReadAllText(Path.Combine(root.Path, outcome.Mission!, "INFO.TXT"));
        Assert.Contains("- image001.png：沒有取得這封信的原始內容（RAW）", info);
        Assert.Contains("- 規格.pdf：沒有取得這封信的原始內容（RAW）", info);
        Assert.Contains("已拒絕讀取", info);
        Assert.Equal(["INFO.TXT"], Directory.GetFiles(Path.Combine(root.Path, outcome.Mission!)).Select(f => Path.GetFileName(f)!).ToArray());
    }

    [Fact]
    public async Task The_thread_must_be_the_tasks_own_and_the_template_comes_from_the_root_when_there_is_one()
    {
        var (root, store, task, prompts) = Setup();
        using var _ = root;
        root.File("TASK_SPEC_TEMPLATE.md", "# MY OWN TEMPLATE");
        var runner = new FakeTranscriptRunner(_ => Run("other-thread", "BATCH", "S"));
        var outcome = await new MissionBuilder(runner).BuildAsync(store, task, prompts, "claude", Now, CancellationToken.None);
        Assert.Equal(MissionBuilder.NoThread, outcome.Failure);
        Assert.Contains("# MY OWN TEMPLATE", runner.Requests[0].Stdin);
        Assert.DoesNotContain("## 驗收條件", runner.Requests[0].Stdin);
        Assert.Equal(prompts.SpecTemplate, prompts.SpecTemplateFor(Path.Combine(root.Path, "nope")));
    }

    [Fact]
    public void Due_tasks_are_pending_mail_tasks_without_a_folder()
    {
        using var root = new TempRoot();
        PmTask Mail(string id, string status = "pending", string source = "mail", string mission = "")
        {
            var t = PmTask.Create(id, source, status);
            t.Mail = MailInfo.Create("th-" + id, "s", "f", "2026-11-20");
            if (mission.Length > 0) t.Mission = mission;
            return t;
        }
        root.Dir("Mission", "BATCH", "PRO1");
        var tasks = new[]
        {
            Mail("A"), Mail("B", "active"), Mail("C", "done"), Mail("D", source: "manual"), PmTask.Create("E", "mail", "pending"),
            Mail("F", mission: @"Mission\BATCH\PRO1"), Mail("G", mission: @"Mission\BATCH\PRO9"), Mail("H", mission: @"..\..\evil"),
        };
        Assert.Equal(["A", "G", "H"], MissionBuilder.Due(root.Path, tasks).Select(t => t.Id).Order().ToArray());
    }
}

/// <summary>The Mission step inside the mail fetch.</summary>
public class MailMissionTests
{
    [Fact]
    public async Task New_and_waiting_tasks_get_folders_one_call_each_and_a_failure_is_reported_and_isolated()
    {
        using var root = new TempRoot();
        TestRules.Write(root);
        var prompts = new PromptFiles(Path.Combine(AppContext.BaseDirectory, "Prompts", "zh-TW"));
        root.File(@"tasks\OLD1.json", """{ "id": "OLD1", "status": "pending", "source": "mail", "title": "old", "mail": { "threadId": "thOld", "subject": "s", "from": "f", "date": "2026-11-01" } }""");
        var runner = new FakeRunner().Answer("""{ "threads": [ { "threadId": "thNew", "date": "2026-11-21", "from": "a@example.com", "subject": "QA00000501 new" } ] }""")
            .Answer("""{ "threads": [ { "threadId": "thNew", "category": "BATCH", "brand": "", "summary": "x" } ] }""");
        var missions = new FakeTranscriptRunner(r => r.Stdin.Contains("\"thOld\"")
            ? throw new HeadlessException("timeout after 600 s")
            : MissionBuilderTests.Run("thNew", "BATCH", "S"));
        var steps = new List<MailFetcher.Progress>();

        var result = await new MailFetcher(runner, missions).RunAsync(root.Path, prompts, "claude", new ListProgress(steps), CancellationToken.None);

        Assert.Equal(1, result.Created);
        Assert.Equal(1, result.MissionsCreated);
        Assert.Equal([new MailFetcher.MissionFailure("OLD1", "timeout after 600 s")], result.MissionFailures);
        Assert.Equal(2, missions.Requests.Count);
        Assert.Equal(@"Mission\BATCH\PRO1", new TaskStore(root.Path).Load("QA00000501")!.Mission);
        Assert.Equal("", new TaskStore(root.Path).Load("OLD1")!.Mission);
        var missionSteps = steps.Where(s => s.Step == MailFetcher.StepMission).ToList();
        Assert.Equal([(1, 2), (2, 2)], missionSteps.Select(s => (s.Index!.Value, s.Total!.Value)).ToArray());
        Assert.All(missionSteps, s => Assert.False(string.IsNullOrEmpty(s.Label)));
    }

    sealed class ListProgress(List<MailFetcher.Progress> list) : IProgress<MailFetcher.Progress>
    {
        public void Report(MailFetcher.Progress value) => list.Add(value);
    }
}

/// <summary>開工 with a Mission folder: the extra --add-dir, the brief and the status text.</summary>
public class MissionStartTests
{
    static string Template(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Prompts", "zh-TW", name), Encoding.UTF8);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_mission_folder_is_a_second_add_dir_before_the_session_id(bool autoStart)
    {
        var (root, store, task, _) = MissionBuilderTests.Setup();
        using var _r = root;
        var work = root.Dir("work");
        var mission = root.Dir("Mission", "WEB_ACM", "PRO3");
        task.Cwd = work;
        task.Mission = @"Mission\WEB_ACM\PRO3";
        store.Save(task);
        var claude = ProviderRegistry.CreateDefault(root.Path, new FakeProcessIdentity()).Get(ToolIds.Claude);
        var plan = StartTaskPlanner.Plan(store, task.Id, null, claude, new AppSettings { AutoStartBrief = autoStart }, Template("brief-template.md"), new WindowsTerminalDescriber(), "g-1");
        var tasks = Path.Combine(root.Path, "tasks");
        var prompt = autoStart ? $" 'Read the task brief at {tasks}\\QA00000301.brief.md and follow it.'" : "";
        Assert.Equal($"wt nt --title \"QA00000301\" -d \"{work}\" pwsh -NoLogo -NoExit -Command \"claude --add-dir {tasks} {mission} --session-id g-1{prompt}\"", plan.Command);
        Assert.Equal(mission, plan.MissionDir);
        Assert.Contains("## Mission 資料夾\n\n" + mission + "\n", plan.Brief.ReplaceLineEndings("\n"));
        Assert.Contains("1. 先讀 Mission 資料夾裡的 INFO.TXT", plan.Brief);
        Assert.DoesNotContain("1. 這份摘要是背景程式", plan.Brief);
        Assert.Contains("產出（SQL 腳本、部署包、說明文件等）請存到這個資料夾", plan.Brief);
        Assert.DoesNotContain("{{", plan.Brief);

        // Missing folder or a field of another shape: today's command and brief.
        foreach (var bad in new[] { @"Mission\WEB_ACM\PRO4", @"Mission\..\PRO3", @"Mission\A B\PRO1" })
        {
            task.Mission = bad;
            store.Save(task);
            var plain = StartTaskPlanner.Plan(store, task.Id, null, claude, new AppSettings { AutoStartBrief = autoStart }, Template("brief-template.md"), new WindowsTerminalDescriber(), "g-1");
            Assert.Equal($"wt nt --title \"QA00000301\" -d \"{work}\" pwsh -NoLogo -NoExit -Command \"claude --add-dir {tasks} --session-id g-1{prompt}\"", plain.Command);
            Assert.Null(plain.MissionDir);
        }
    }

    // The brief without its Mission section, to show that a task without a Mission folder still gets exactly that brief.
    const string PlainTemplate = "# 任務：{{subject}}\n\n- 單號：{{ticket}}\n- 寄件人：{{from}}\n- 信件日期：{{date}}\n- 類別／品牌：{{category}}／{{brand}}\n- Gmail 信件串 ID：{{threadId}}\n\n## 信件摘要\n\n{{summary}}\n\n## 開始前請照這個順序做\n\n1. 這份摘要是背景程式從信件自動整理的，可能不完整。需要信件全文或附件說明時，用 Gmail 工具讀取上面那個信件串 ID（只讀取，不要修改或回覆信件）。\n2. 先向使用者複述你對這個任務的理解、你的假設、以及你打算怎麼確認完成，等使用者確認之後再動手改任何東西。\n3. 這個任務的單號是 {{ticket}}。之後 commit 時使用這個單號；如果上面的單號是空的，commit 前照常詢問使用者。\n";

    [Fact]
    public void Without_a_mission_the_brief_is_unchanged_and_sections_work_inline_too()
    {
        var (root, _, task, _) = MissionBuilderTests.Setup();
        using var _r = root;
        Assert.Equal(BriefTemplate.Render(task, PlainTemplate), BriefTemplate.Render(task, Template("brief-template.md")).ReplaceLineEndings("\n"));
        Assert.Equal("A[yes]B", BriefTemplate.Render(task, "A{{#ticket}}[yes]{{/ticket}}{{^ticket}}[no]{{/ticket}}B"));
        Assert.Equal("A[no]B", BriefTemplate.Render(task, "A{{#mission}}[yes]{{/mission}}{{^mission}}[no]{{/mission}}B"));
        Assert.Equal("x\nM:D:\\m\ny\n", BriefTemplate.Render(task, "x\n{{#mission}}\nM:{{mission}}\n{{/mission}}\ny\n", @"D:\m"));
        Assert.Equal("x\ny\n", BriefTemplate.Render(task, "x\n{{#mission}}\nM:{{mission}}\n{{/mission}}\ny\n"));
    }
}

/// <summary>The Mission folder in the detail panels and the status after 開工.</summary>
public class MissionViewModelTests
{
    [Fact]
    public async Task The_pending_panel_lists_the_folder_and_opening_is_limited_to_mission_folders()
    {
        var (root, store, task, _) = MissionBuilderTests.Setup();
        using var _r = root;
        foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Prompts", "zh-TW")))
            root.File(Path.Combine("Prompts", Path.GetFileName(f)), File.ReadAllText(f, Encoding.UTF8));
        var mission = root.Dir("Mission", "WEB_ACM", "PRO1");
        root.File(@"Mission\WEB_ACM\PRO1\INFO.TXT", "info");
        File.WriteAllBytes(Path.Combine(mission, "b.png"), new byte[2048]);
        root.Dir("Mission", "WEB_ACM", "PRO1", "deliverables");
        var work = root.Dir("work");
        task.Mission = @"Mission\WEB_ACM\PRO1";
        task.Cwd = work;
        store.Save(task);
        var home = root.Dir("home", ".claude");
        var opener = new RecordingOpener();
        var terminal = new DryRunTerminalLauncher(new WindowsTerminalDescriber());
        var vm = new MainViewModel(new MainViewModel.Services(root.Path, false, store, ProviderRegistry.CreateDefault(Path.GetDirectoryName(home)!, new FakeProcessIdentity()),
            terminal, new FakeRunner(), new PromptFiles(Path.Combine(root.Path, "Prompts")), null, opener, ShellExists: name => name == "pwsh"), Strings.Load());

        var row = Assert.Single(vm.PendingRows);
        Assert.Equal(mission, row.Mission.Folder);
        Assert.Equal([("deliverables\\", ""), ("INFO.TXT", "4 B"), ("b.png", "2 KB")], row.Mission.Files.Select(f => (f.Name, f.Size)).ToArray());

        vm.OpenMissionFolderCommand.Execute(mission);
        vm.OpenMissionFolderCommand.Execute(work);                                  // not a Mission folder: refused
        Assert.Equal([mission], opener.Opened);
        Assert.True(vm.StatusIsError);

        // 開工 in waiting mode (not a dry run; the launcher only records) names the Mission folder.
        vm.SelectById("pending", task.Id);
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Contains($" {mission} --session-id ", Assert.Single(terminal.Described));
        Assert.Equal(@"已開啟「任務」的工作階段，等您下指令；任務說明在 tasks\QA00000301.brief.md，Mission 資料夾在 Mission\WEB_ACM\PRO1", vm.StatusText);
        Assert.Contains(mission, File.ReadAllText(Path.Combine(root.Path, "tasks", "QA00000301.brief.md")));
        Assert.True(new ActiveRow(store.Load(task.Id)!, "Claude Code", Strings.Load(), () => { }, mission).Mission.HasMission);
    }

    [Fact]
    public void Options_know_the_mail_self_test()
    {
        Assert.Null(AppOptions.Parse(["--dry-run", "--self-test", "mail"]).Error);
        Assert.NotNull(AppOptions.Parse(["--self-test", "mail"]).Error);
    }
}
