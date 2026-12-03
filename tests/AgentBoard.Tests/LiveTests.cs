using System.Text;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;
using Xunit.Abstractions;

namespace AgentBoard.Tests;

/// <summary>
/// Real headless Claude calls (they use the subscription quota): run each at most once, on purpose, with
/// AGENTBOARD_LIVE_ROOT pointing at a scratch copy of the data root that carries the opt-in marker (see <see cref="LiveRootGuard"/>).
/// AGENTBOARD_LIVE_SAVE=1 records the running sessions and summarises them; AGENTBOARD_LIVE_MAIL=1 searches Gmail read-only.
/// Results are also written to &lt;root&gt;\live-*.txt.
/// </summary>
public class LiveTests(ITestOutputHelper output)
{
    static readonly string UserHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    static string ScratchRoot()
    {
        var root = Environment.GetEnvironmentVariable("AGENTBOARD_LIVE_ROOT") ?? throw new InvalidOperationException("AGENTBOARD_LIVE_ROOT is not set");
        // Never a data root in use: only a marked scratch copy under the temp folder passes (fails closed).
        if (LiveRootGuard.Refusal(root) is { } why) throw new InvalidOperationException($"AGENTBOARD_LIVE_ROOT refused: {why}");
        return Path.GetFullPath(root);
    }

    static PromptFiles Prompts => new(Path.Combine(AppContext.BaseDirectory, "Prompts", "zh-TW"));

    void Report(string root, string file, StringBuilder text)
    {
        File.WriteAllText(Path.Combine(root, file), text.ToString(), new UTF8Encoding(false));
        output.WriteLine(text.ToString());
    }

    [GatedFact("AGENTBOARD_LIVE_SAVE")]
    public async Task Live_save_records_and_summarises_the_running_sessions()
    {
        var root = ScratchRoot();
        var providers = ProviderRegistry.CreateDefault(UserHome, PlatformServices.CreateProcessIdentity());
        var steps = new List<string>();
        var started = DateTime.Now;
        var result = await new SavePipeline(new HeadlessClaudeRunner())
            .RunAsync(root, [providers.Get(ToolIds.Claude)!], Prompts, ClaudeProvider.DefaultExecutable, new ListProgress(steps), CancellationToken.None);

        var text = new StringBuilder();
        text.AppendLine($"STEPS {string.Join(",", steps)} in {(DateTime.Now - started).TotalSeconds:F0} s");
        text.AppendLine($"RECORD {result.RecordPath}");
        text.AppendLine(result.SummaryFailure is null ? "SUMMARY ok" : $"SUMMARY failed | {result.SummaryFailure}");
        foreach (var t in result.Tasks) text.AppendLine($"TASK {t.TaskId} | {t.Action} | {t.Title}");
        text.AppendLine($"DONE {result.Tasks.Count} sessions");
        Report(root, "live-save.txt", text);
        Assert.True(File.Exists(result.RecordPath));
    }

    [GatedFact("AGENTBOARD_LIVE_MAIL")]
    public async Task Live_mail_fetch_searches_and_classifies()
    {
        var root = ScratchRoot();
        var started = DateTime.Now;
        var progress = new List<string>();
        var result = await new MailFetcher(new HeadlessClaudeRunner())
            .RunAsync(root, Prompts, ClaudeProvider.DefaultExecutable, new ListProgress<MailFetcher.Progress>(progress, p => p.Found is int n ? $"FOUND {n}" : p.Step), CancellationToken.None);

        var text = new StringBuilder();
        text.AppendLine($"STEPS {string.Join(",", progress)} in {(DateTime.Now - started).TotalSeconds:F0} s");
        if (result.SearchFailed) text.AppendLine($"MAIL-FAILED {result.FailReason}");
        text.AppendLine($"FOUND {result.Found} threads");
        if (result.ClassifyFailure is not null) text.AppendLine($"CLASSIFY failed | {result.ClassifyFailure}");
        if (result.RepliesFailure is not null) text.AppendLine($"REPLIES failed | {result.RepliesFailure}");
        foreach (var l in result.Lines) text.AppendLine($"MAIL {l.TaskId} | {l.Action} | {l.Text}");
        text.AppendLine($"DONE {result.Created} new");
        Report(root, "live-mail.txt", text);
        Assert.False(result.SearchFailed, result.FailReason);
    }

    /// <summary>
    /// Read-only (AGENTBOARD_LIVE_LIST=1): how many sessions Codex and agy list on this machine and how many agy conversations
    /// probe as running. Counts only. agy's database is read from a private copy; its file must be unchanged afterwards.
    /// </summary>
    [GatedFact("AGENTBOARD_LIVE_LIST")]
    public void Live_listing_counts()
    {
        var temp = Environment.GetEnvironmentVariable("AGENTBOARD_TEST_TEMP") is { Length: > 0 } t ? t : Path.GetTempPath();
        var registry = ProviderRegistry.CreateDefault(UserHome, PlatformServices.CreateProcessIdentity(),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), temp);
        var agy = (AntigravityProvider)registry.Get(ToolIds.Antigravity)!;
        var codex = registry.Get(ToolIds.Codex)!;
        var agyDir = Path.GetDirectoryName(agy.DatabasePath)!;
        string Snapshot() => string.Join(",", Directory.EnumerateFiles(agyDir, "conversation_summaries*").Select(f =>
        {
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Path.GetFileName(f) + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s));
        }));
        var before = Snapshot();

        var now = DateTime.Now;
        var codexAll = codex.ListSessionsSince(DateTime.MinValue);
        var codexRecent = codex.ListSessionsToRecord(now);
        var agyAll = agy.ListSessionsSince(DateTime.MinValue);
        var agyRunning = agy.ListRunningSessions();
        var after = Snapshot();

        var text = new StringBuilder();
        text.AppendLine($"CODEX cli sessions (all time): {codexAll.Value?.Count} warning={codexAll.Warning ?? "none"}");
        text.AppendLine($"CODEX cli sessions active in past 24 h (what a save records): {codexRecent.Value?.Count}");
        text.AppendLine($"CODEX executable found: {codex.Detect(null).FoundExecutable is not null}");
        text.AppendLine($"AGY top-level conversations: {agyAll.Value?.Count} warning={agyAll.Warning ?? "none"}");
        text.AppendLine($"AGY conversations probing as running: {agyRunning.Value?.Count} warning={agyRunning.Warning ?? "none"}");
        text.AppendLine($"AGY database files unchanged: {before == after}");
        File.WriteAllText(Path.Combine(temp, "live-list.txt"), text.ToString(), new UTF8Encoding(false));
        output.WriteLine(text.ToString());
        Assert.Equal(before, after);
        Assert.Null(agyAll.Warning);
    }

    sealed class ListProgress(List<string> list) : IProgress<string>
    {
        public void Report(string value) { lock (list) list.Add(value); }
    }

    sealed class ListProgress<T>(List<string> list, Func<T, string> format) : IProgress<T>
    {
        public void Report(T value) { lock (list) list.Add(format(value)); }
    }
}
