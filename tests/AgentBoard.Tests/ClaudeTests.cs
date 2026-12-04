using System.Diagnostics;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

public class TranscriptTests
{
    const string Lines = """
        {"type":"ai-title","aiTitle":"first title"}
        {"type":"last-prompt","lastPrompt":"hello"}
        {"type":"last-prompt","lastPrompt":"hello"}
        {"type":"last-prompt","lastPrompt":"Another Claude session sent a message: teammate report"}
        {"type":"last-prompt","lastPrompt":"second"}
        {"parentUuid":"a","isSidechain":false,"type":"assistant","message":{"content":[{"type":"text","text":"answer one"}]}}
        {"parentUuid":"b","isSidechain":true,"type":"assistant","message":{"content":[{"type":"text","text":"side chain"}]}}
        {"type":"ai-title","aiTitle":"final title"}
        {"parentUuid":"d","isSidechain":false,"type":"assistant","message":{"content":[{"type":"text","text":"line A"},{"type":"thinking","thinking":"x"},{"type":"text","text":"line B"}]}}
        {"parentUuid":"c","isSidechain":false,"type":"assistant","message":{"content":[{"type":"tool_use","name":"Read"}]}}
        {"parentUuid":"e","isSidechain":false,"type":"user","message":{"content":"plain"}}
        not json at all
        {"type":"last-prompt","lastPrompt":"hello"}
        """;

    [Fact]
    public void Reads_title_prompts_and_last_assistant_text()
    {
        using var root = new TempRoot();
        var path = root.File("t.jsonl", Lines);
        var info = Transcript.Read(path);
        Assert.Equal("final title", info.Title);
        Assert.Equal(["hello", "second", "hello"], info.Prompts);
        Assert.Equal("line A\nline B", info.LastAssistant);
    }

    [Fact]
    public void Reads_a_file_that_another_process_is_writing()
    {
        using var root = new TempRoot();
        var path = root.File("t.jsonl", Lines);
        using var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        Assert.Equal("final title", Transcript.Read(path).Title);
    }

    [Fact]
    public void Finds_the_transcript_one_level_below_projects()
    {
        using var root = new TempRoot();
        root.File(@"projects\D--a\11-22.jsonl", "");
        root.File(@"projects\D--b\deep\33-44.jsonl", "");
        Assert.EndsWith(@"D--a\11-22.jsonl", Transcript.Find(root.Path, "11-22"));
        Assert.Null(Transcript.Find(root.Path, "33-44"));
        Assert.Null(Transcript.Find(root.Path, "..\\x"));
    }

    [Theory]
    [InlineData("a  b\t\tc", 100, "a b c")]
    [InlineData("a\r\n\r\n \n\nb", 100, "a\nb")]
    [InlineData("  padded  ", 100, "padded")]
    [InlineData("abcdefghij", 6, "ab [...] ghij")]
    [InlineData("", 10, "")]
    public void Compress_collapses_whitespace_and_keeps_head_and_tail(string text, int limit, string expected) =>
        Assert.Equal(expected, Transcript.Compress(text, limit));
}

public class ClaudeProviderTests
{
    [Fact]
    public void Lists_live_interactive_sessions_only()
    {
        using var home = new TempRoot();
        home.File(@"sessions\1.json", """{"pid":100,"sessionId":"aaa-1","cwd":"D:\\x","kind":"interactive","name":"x-1","status":"idle","startedAt":1795000000000,"procStart":"134390000000000000"}""");
        home.File(@"sessions\2.json", """{"pid":101,"sessionId":"bbb-2","kind":"sdk"}""");
        home.File(@"sessions\3.json", """{"pid":200,"sessionId":"ccc-3"}""");
        home.File(@"sessions\4.json", """{"pid":100}""");
        home.File(@"sessions\5.json", "{ broken");
        home.File(@"sessions\6.json", """{"pid":"300","sessionId":"ddd-4","startedAt":"5"}""");
        var processes = new FakeProcessIdentity(100, 101, 300);
        var provider = new ClaudeProvider(home.Path, processes);

        var result = provider.ListRunningSessions();
        Assert.True(result.IsOk);
        var sessions = result.Value!.OrderBy(s => s.SessionId).ToList();
        Assert.Equal(["aaa-1", "ddd-4"], sessions.Select(s => s.SessionId).ToArray());
        Assert.Equal(new AgentSession("claude", "aaa-1", "D:\\x", "x-1", "idle", 1795000000000), sessions[0]);
        Assert.Equal(5, sessions[1].StartedAtMs);
        Assert.Contains((100, "134390000000000000"), processes.Calls);
        Assert.DoesNotContain(processes.Calls, c => c.Pid == 101);   // kind filtered before the process check
    }

    [Fact]
    public void No_sessions_folder_means_no_sessions()
    {
        using var home = new TempRoot();
        var result = new ClaudeProvider(home.Path, new FakeProcessIdentity()).ListRunningSessions();
        Assert.True(result.IsOk);
        Assert.Empty(result.Value!);
    }

    [Fact]
    public void Unsupported_process_check_is_reported_not_guessed()
    {
        using var home = new TempRoot();
        var result = new ClaudeProvider(home.Path, new UnsupportedProcessIdentity()).ListRunningSessions();
        Assert.Equal(ProviderState.NotSupported, result.State);
    }

    [Fact]
    public void Windows_process_identity_compares_the_start_time()
    {
        if (!OperatingSystem.IsWindows()) return;
        var identity = new WindowsProcessIdentity();
        using var me = Process.GetCurrentProcess();
        var start = me.StartTime.ToFileTimeUtc();
        Assert.True(identity.IsAlive(me.Id, start.ToString()));
        Assert.True(identity.IsAlive(me.Id, (start + 15_000_000).ToString()));    // within 2 s
        Assert.False(identity.IsAlive(me.Id, (start + 30_000_000).ToString()));   // pid reused by another process
        Assert.True(identity.IsAlive(me.Id, "not a number"));
        Assert.False(identity.IsAlive(int.MaxValue - 7, start.ToString()));
    }

    [Fact]
    public void Material_comes_from_the_transcript()
    {
        using var home = new TempRoot();
        home.File(@"projects\D--x\s-1.jsonl", """{"type":"ai-title","aiTitle":"T"}""");
        var provider = new ClaudeProvider(home.Path, new FakeProcessIdentity());
        var m = provider.ReadSessionMaterial("s-1").Value!;
        Assert.Equal("T", m.Content!.Title);
        Assert.EndsWith("s-1.jsonl", m.LogPath);
        Assert.Null(provider.ReadSessionMaterial("s-2").Value);
    }

    [Fact]
    public void Commands_resume_and_start()
    {
        var p = new ClaudeProvider("x", new FakeProcessIdentity());
        var none = new ToolSettings();
        Assert.Equal("claude --resume abc-1", p.BuildResumeCommand("abc-1", none).Value);
        Assert.Equal("& 'C:\\t\\claude.exe' --resume abc-1", p.BuildResumeCommand("abc-1", new ToolSettings { Executable = @"C:\t\claude.exe" }).Value);
        Assert.Equal("claude --model opus --resume abc-1", p.BuildResumeCommand("abc-1", new ToolSettings { ExtraArguments = " --model opus " }).Value);
        Assert.Equal(ProviderReasons.BadExecutable, p.BuildResumeCommand("abc-1", new ToolSettings { Executable = "C:\\t;x" }).Reason);
        Assert.Equal(ProviderReasons.BadArguments, p.BuildResumeCommand("abc-1", new ToolSettings { ExtraArguments = "--x;exit" }).Reason);
        Assert.Equal(ProviderReasons.BadSessionId, p.BuildResumeCommand("abc 1", none).Reason);
        Assert.Equal("claude --add-dir D:\\R\\tasks --session-id g-1 'Read it, it''s here.'",
            p.BuildStartCommand(new NewSessionRequest("g-1", @"D:\R\tasks", "Read it, it's here."), none).Value);
    }

    [Fact]
    public void Registry_has_the_four_tools_with_their_capabilities()
    {
        using var home = new TempRoot();
        var registry = ProviderRegistry.CreateDefault(home.Path, new FakeProcessIdentity());
        Assert.Equal(ToolIds.All, registry.All.Select(p => p.Id).ToArray());
        Assert.Equal(new ToolCapabilities(true, true, true, true, true), registry.Get(ToolIds.Claude)!.Capabilities);
        Assert.Equal(new ToolCapabilities(true, false, true, true, false), registry.Get(ToolIds.Codex)!.Capabilities);
        Assert.Equal(new ToolCapabilities(true, true, true, true, false), registry.Get(ToolIds.Antigravity)!.Capabilities);
        Assert.Equal(ToolCapabilities.None, registry.Get(ToolIds.OpenCode)!.Capabilities);
        Assert.All(registry.All.Where(p => p.Id != ToolIds.OpenCode), p => Assert.False(p.Detect(null).Detected));

        home.Dir(".codex");
        home.Dir(".gemini", "antigravity-cli");
        home.Dir(".config", "opencode");
        Assert.True(registry.Get("CODEX")!.Detect(null).Detected);
        Assert.True(registry.Get(ToolIds.Antigravity)!.Detect(null).Detected);
        Assert.True(registry.Get(ToolIds.OpenCode)!.Detect(null).Detected);
        Assert.False(registry.Get(ToolIds.Claude)!.Detect(null).Detected);
    }

    [Fact]
    public void OpenCode_is_detection_only()
    {
        var p = new OpenCodeProvider([]);
        Assert.Equal(ProviderState.NotSupported, p.ListRunningSessions().State);
        Assert.Equal(ProviderState.NotSupported, p.ListSessionsToRecord(DateTime.Now).State);
        Assert.Equal(ProviderState.NotSupported, p.BuildResumeCommand("x", new ToolSettings()).State);
        Assert.Equal(ProviderState.NotSupported, p.BuildStartCommand(new NewSessionRequest("a", "b", "c"), new ToolSettings()).State);
        Assert.False(p.IsValidSessionId("00000000-0000-0000-0000-000000000000"));
    }
}

public class HeadlessTests
{
    [Fact]
    public void Mail_calls_carry_the_full_read_only_tool_lists()
    {
        var tools = GmailTools.Default;
        Assert.Equal(25, tools.Denied.Count);
        Assert.All(tools.Denied, t => Assert.StartsWith("mcp__claude_ai_Gmail__", t));
        Assert.Contains("mcp__claude_ai_Gmail__send_message", tools.Denied);
        Assert.Contains("mcp__claude_ai_Gmail__download_gmail_attachment", tools.Denied);
        Assert.Equal("mcp__claude_ai_Gmail__search_threads", MailFetcher.SearchAllowedTools(tools));
        Assert.Equal("mcp__claude_ai_Gmail__get_thread,mcp__claude_ai_Gmail__search_threads", MailFetcher.ClassifyAllowedTools(tools));

        var args = HeadlessArgs.Mail("A", "S", tools);
        Assert.Equal(["-p", "--model", "sonnet", "--tools", "", "--allowedTools", "A", "--disallowedTools", tools.DeniedArgument,
            "--permission-mode", "dontAsk", "--permission-prompts", "none", "--no-session-persistence", "--disable-slash-commands",
            "--output-format", "json", "--json-schema", "S"], args);
        // Each of these flags drops the claude.ai Gmail connector (the claude.ai connectors never connected with them).
        Assert.DoesNotContain("--strict-mcp-config", args);
        Assert.DoesNotContain("--setting-sources", args);
        Assert.DoesNotContain("--restricted", args);
        Assert.DoesNotContain("--safe-mode", args);
    }

    [Fact]
    public void Summary_calls_have_no_tools_and_no_mcp()
    {
        Assert.Equal(["-p", "--model", "sonnet", "--tools", "", "--no-session-persistence", "--strict-mcp-config", "--disable-slash-commands",
            "--output-format", "json", "--json-schema", "S"], HeadlessArgs.Summarize("S"));
    }

    [Theory]
    [InlineData("CLAUDECODE", true)]
    [InlineData("CLAUDE_PID", true)]
    [InlineData("claude_code_entrypoint", true)]
    [InlineData("CLAUDE_CODE_SESSION_ID", true)]
    [InlineData("CLAUDE_CODE_CHILD_X", true)]
    [InlineData("CLAUDE_CODE_MESSAGING_SOCKET", true)]
    [InlineData("CLAUDE_CONFIG_DIR", false)]
    [InlineData("CLAUDE_CODE_USE_BEDROCK", false)]
    [InlineData("PATH", false)]
    public void Session_variables_are_stripped(string name, bool stripped) => Assert.Equal(stripped, HeadlessClaudeRunner.IsStrippedVariable(name));

    [Fact]
    public void Envelope_answer_is_structured_output_else_the_json_in_result()
    {
        Assert.Equal(1, (int)HeadlessClaudeRunner.ParseEnvelope("""{"is_error":false,"structured_output":{"a":1},"result":"x"}""")!["a"]!);
        Assert.Equal(2, (int)HeadlessClaudeRunner.ParseEnvelope("noise {\"result\":\"```json\\n{\\\"a\\\":2}\\n```\"}")!["a"]!);
        Assert.Equal("claude error: boom", Assert.Throws<HeadlessException>(() => HeadlessClaudeRunner.ParseEnvelope("""{"is_error":true,"result":"boom"}""")).Message);
        Assert.Equal("unparseable claude output", Assert.Throws<HeadlessException>(() => HeadlessClaudeRunner.ParseEnvelope("nothing")).Message);
    }
}
