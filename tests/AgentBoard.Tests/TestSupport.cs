using System.Text;
using System.Text.Json.Nodes;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>A throw-away folder under AGENTBOARD_TEST_TEMP (or the system temp folder), deleted afterwards.</summary>
public sealed class TempRoot : IDisposable
{
    public TempRoot()
    {
        var baseDir = Environment.GetEnvironmentVariable("AGENTBOARD_TEST_TEMP") is { Length: > 0 } t ? t : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AgentBoard.Tests");
        Path = System.IO.Path.Combine(baseDir, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Dir(params string[] parts)
    {
        var p = System.IO.Path.Combine([Path, .. parts]);
        Directory.CreateDirectory(p);
        return p;
    }

    public string File(string relative, string content)
    {
        var p = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllText(p, content, new UTF8Encoding(false));
        return p;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (Exception) { }
    }
}

/// <summary>A [Fact] that only runs when an environment variable is set (live checks).</summary>
public sealed class GatedFactAttribute : FactAttribute
{
    public GatedFactAttribute(string variable)
    {
        if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 })
            Skip = $"Set {variable} to run this test.";
    }
}

/// <summary>
/// A [Fact] that runs the PowerShell session-manager scripts (parity and round-trip checks). They are not part of this
/// repository: the test runs only when AGENTBOARD_SCRIPTS_DIR names the folder that holds them (and pwsh is on PATH).
/// </summary>
public sealed class ScriptsFactAttribute : FactAttribute
{
    public const string Variable = "AGENTBOARD_SCRIPTS_DIR";

    public static string Dir => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } d ? Path.GetFullPath(d) : "";

    public ScriptsFactAttribute()
    {
        var dir = Dir;
        if (dir.Length == 0) Skip = $"Set {Variable} to the session-manager scripts folder to run this test.";
        else if (!File.Exists(Path.Combine(dir, "tasks.ps1")) || !File.Exists(Path.Combine(dir, "start-task.ps1")))
            Skip = $"{Variable} does not point at the scripts (no tasks.ps1 / start-task.ps1 in {dir}).";
        else if (ExecutableLocator.FindOnPath("pwsh") is null) Skip = "pwsh is not on PATH.";
    }
}

/// <summary>
/// Whether a folder may be used as the data root of the live tests (which write tasks, records and Mission folders).
/// It must be an explicit opt-in that a data root in use never has, and the check fails closed: the folder must exist
/// under the system temp folder, hold the marker file with its exact text, not look like a checkout or installation
/// (no src, publish, .sln or .lnk), and not be the data folder named in the per-user app-config.json.
/// </summary>
public static class LiveRootGuard
{
    public const string MarkerFile = ".agentboard-live-test-root";
    public const string MarkerText = "scratch copy: live tests may write here";

    /// <summary>Puts the marker into a scratch folder (only ever called on folders the caller made for the purpose).</summary>
    public static void Mark(string root) => System.IO.File.WriteAllText(System.IO.Path.Combine(root, MarkerFile), MarkerText, new UTF8Encoding(false));

    /// <summary>Why <paramref name="root"/> is refused, or null when it may be used.</summary>
    public static string? Refusal(string root, string? tempBase = null, string? configuredRoot = null)
    {
        try
        {
            var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
            if (!Directory.Exists(full)) return "the folder does not exist";
            var temp = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(tempBase ?? System.IO.Path.GetTempPath())) + System.IO.Path.DirectorySeparatorChar;
            if (!(full + System.IO.Path.DirectorySeparatorChar).StartsWith(temp, StringComparison.OrdinalIgnoreCase)) return "it is not under the temp folder";
            var marker = System.IO.Path.Combine(full, MarkerFile);
            if (!System.IO.File.Exists(marker) || System.IO.File.ReadAllText(marker).Trim() != MarkerText) return $"it has no {MarkerFile} marker";
            if (Directory.Exists(System.IO.Path.Combine(full, "src")) || Directory.Exists(System.IO.Path.Combine(full, "publish"))
                || Directory.EnumerateFiles(full, "*.sln").Any() || Directory.EnumerateFiles(full, "*.lnk").Any())
                return "it looks like a checkout or an installation";
            var configured = configuredRoot ?? AppConfig.Load(AppConfig.ProfileDirectory()).Config.DataRoot;
            if (configured.Length > 0 && string.Equals(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(configured)), full, StringComparison.OrdinalIgnoreCase))
                return "it is the data folder in app-config.json";
            return null;
        }
        catch (Exception ex) { return "it could not be checked: " + ex.Message; }
    }
}

/// <summary>The prompt and template files the app ships, per language, as copied next to the tests.</summary>
public static class TestPrompts
{
    public static string Dir(string language = "zh-TW") => System.IO.Path.Combine(AppContext.BaseDirectory, "Prompts", language);
}

/// <summary>Process checks decided by the test: pid -> alive, lock file name -> held; records what it was asked.</summary>
public sealed class FakeProcessIdentity(params int[] alive) : IProcessIdentity
{
    public bool IsSupported => true;
    public List<(int Pid, string Start)> Calls { get; } = [];
    public HashSet<string> HeldLocks { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsAlive(int pid, string recordedStart)
    {
        Calls.Add((pid, recordedStart));
        return alive.Contains(pid);
    }

    public bool IsLockHeld(string path) => HeldLocks.Contains(Path.GetFileName(path));
}

/// <summary>Returns canned answers in order and records the requests.</summary>
public sealed class FakeRunner : IHeadlessRunner
{
    readonly Queue<Func<HeadlessRequest, JsonNode?>> _answers = new();

    public List<HeadlessRequest> Requests { get; } = [];

    public FakeRunner Answer(string json) { _answers.Enqueue(_ => PmJson.Parse(json)); return this; }

    public FakeRunner Fail(string reason) { _answers.Enqueue(_ => throw new HeadlessException(reason)); return this; }

    public Task<JsonNode?> RunAsync(HeadlessRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (_answers.Count == 0) throw new HeadlessException("no canned answer");
        return Task.FromResult(_answers.Dequeue()(request));
    }
}

/// <summary>A provider whose sessions, material and capabilities are set by the test.</summary>
public sealed class FakeProvider(string id, List<AgentSession> running, Dictionary<string, SessionMaterial>? material = null) : IAgentProvider
{
    public string Id => id;
    public string DisplayName => id;
    public ToolCapabilities Capabilities { get; set; } = new(true, true, true, true, true);

    /// <summary>What ListSessionsSince returns (the test adds to it, e.g. when a launch happens).</summary>
    public List<AgentSession> Known { get; } = [];

    public ToolDetection Detect(string? executableOverride) => new(id, true, "", null, null, false);

    public bool IsValidSessionId(string sessionId) => sessionId.Length > 0;

    public ProviderResult<IReadOnlyList<AgentSession>> ListRunningSessions() => ProviderResult<IReadOnlyList<AgentSession>>.Ok(running);

    public ProviderResult<IReadOnlyList<AgentSession>> ListSessionsToRecord(DateTime now) => ProviderResult<IReadOnlyList<AgentSession>>.Ok(running);

    public ProviderResult<IReadOnlyList<AgentSession>> ListSessionsSince(DateTime since)
    {
        lock (Known) return ProviderResult<IReadOnlyList<AgentSession>>.Ok(Known.ToList());
    }

    public ProviderResult<string?> FindSessionLog(string sessionId) =>
        ProviderResult<string?>.Ok(material is not null && material.TryGetValue(sessionId, out var m) ? m.LogPath : null);

    public ProviderResult<SessionMaterial?> ReadSessionMaterial(string sessionId) =>
        ProviderResult<SessionMaterial?>.Ok(material is not null && material.TryGetValue(sessionId, out var m) ? m : null);

    public ProviderResult<string> BuildResumeCommand(string sessionId, ToolSettings settings) => ProviderResult<string>.Ok("fake --resume " + sessionId);

    public ProviderResult<string> BuildStartCommand(NewSessionRequest request, ToolSettings settings) => ProviderResult<string>.Ok("fake new");
}

/// <summary>A folder opener that starts nothing: it records each folder it is asked to open, or throws <paramref name="fail"/>.</summary>
public sealed class RecordingOpener(bool supported = true, Exception? fail = null) : IFolderOpener
{
    public List<string> Opened { get; } = [];
    public bool IsSupported => supported;

    public void Open(string folder)
    {
        if (fail is not null) throw fail;
        Opened.Add(folder);
    }
}

/// <summary>A launcher that starts nothing: it records the panes and target of each launch and runs a callback (to simulate the tool creating its session).</summary>
public sealed class CallbackLauncher(Action onLaunch) : ITerminalLauncher
{
    public List<IReadOnlyList<PaneSpec>> Launched { get; } = [];
    public List<PaneTarget> Targets { get; } = [];
    public bool IsSupported => true;
    public string Describe(IReadOnlyList<PaneSpec> panes, PaneLayout layout, PaneTarget target = PaneTarget.NewWindow) =>
        "wt " + WindowsTerminalCommand.Arguments(panes, layout, target);

    public void Launch(IReadOnlyList<PaneSpec> panes, PaneLayout layout, PaneTarget target = PaneTarget.NewWindow)
    {
        Launched.Add(panes);
        Targets.Add(target);
        onLaunch();
    }
}
public static class Json
{
    public static JsonObject Obj(string json) => (JsonObject)PmJson.Parse(json)!;

    public static bool HasBom(string path)
    {
        var b = System.IO.File.ReadAllBytes(path);
        return b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
    }
}

/// <summary>
/// Invented rules for the tests (nothing from a real client): mail from example.com, a ticket of two capital letters and
/// eight digits, the categories PORTAL, WEB, ADMIN and BATCH, and the brands ACM, GLX and INI.
/// </summary>
public static class TestRules
{
    public const string TicketPattern = @"(?<![A-Za-z0-9])[A-Z]{2}[0-9]{8}(?![0-9])";
    public const string TicketExample = "AB00000001";
    public static readonly string[] Categories = ["PORTAL", "WEB", "ADMIN", "BATCH"];

    public static TicketMatcher Tickets => TicketMatcher.Create(TicketPattern);

    public static AppSettings Settings(string query = "from:example.com") => new()
    {
        Mail = new MailSettings { Query = query, Sender = "example.com" },
        TicketPattern = TicketPattern,
        TicketExample = TicketExample,
    };

    /// <summary>The rules of <paramref name="root"/>'s rules file (if any) with the test settings.</summary>
    public static RootRules Rules(string? root = null) => RootRules.From(Settings(), root is null ? new RepoConfig(null) : RepoConfig.Load(root));

    /// <summary>Writes the test settings (mail query, ticket pattern) as the root's settings.json.</summary>
    public static void Write(TempRoot root) => root.File(AppSettings.FileName, SettingsJson);

    public static string SettingsJson => new JsonObject
    {
        ["mail"] = new JsonObject { ["query"] = "from:example.com", ["sender"] = "example.com" },
        ["ticketPattern"] = TicketPattern,
        ["ticketExample"] = TicketExample,
    }.ToJsonString();

    /// <summary>A rules file with all four categories (descriptions on two), brands and a fixed category order.</summary>
    public const string RulesFile = """
        {
          "categoryOrder": ["PORTAL", "WEB", "ADMIN", "BATCH"],
          "brandAlias": { "Acme Corp": "ACM" },
          "brands": [
            { "code": "ACM", "name": "Acme", "aliases": ["Acme Corp"], "description": "" },
            { "code": "GLX", "name": "Globex", "aliases": [], "description": "the second shop" },
            { "code": "INI", "name": "", "aliases": [], "description": "" }
          ],
          "BATCH": { "description": "scheduled jobs and reports", "repos": { "default": "C:\\work\\batch" }, "brandMapping": { "*": ["default"] } },
          "WEB": { "description": "the public website", "repos": { "ROOT": "C:\\work\\web" }, "brandMapping": { "GLX": ["ROOT"], "ACM": ["ROOT"], "*": ["ROOT"] } },
          "ADMIN": { "repos": { "ROOT": "C:\\work\\admin" }, "brandMapping": { "*": ["ROOT"] } },
          "PORTAL": { "repos": { "default": "C:\\work\\portal" }, "brandMapping": { "*": ["default"] } }
        }
        """;
}

/// <summary>The checked-out sources, for tests that read them (found by walking up to the .sln).</summary>
static class Repo
{
    public static string Root { get; } = Find();

    static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AgentBoard.sln"))) return dir.FullName;
        throw new InvalidOperationException("AgentBoard.sln not found above the test folder");
    }

    public static string App => Path.Combine(Root, "src", "AgentBoard.App");

    public static IEnumerable<string> Sources(string folder, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(Root, folder), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) && !f.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase));
}
