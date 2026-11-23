using AgentBoard.Core.Platform;

namespace AgentBoard.Core.Providers;

/// <summary>The registered agent tools, in display order.</summary>
public sealed class ProviderRegistry
{
    readonly List<IAgentProvider> _providers;

    public ProviderRegistry(IEnumerable<IAgentProvider> providers) => _providers = providers.ToList();

    public IReadOnlyList<IAgentProvider> All => _providers;

    public IAgentProvider? Get(string id) => _providers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The four tools with their real locations under the user profile (and %LOCALAPPDATA% for Codex's own install).</summary>
    public static ProviderRegistry CreateDefault(string userHome, IProcessIdentity processes, string? localAppData = null, string? tempRoot = null) => new(
    [
        new ClaudeProvider(ClaudeProvider.DefaultHome(userHome), processes),
        new CodexProvider(Path.Combine(userHome, ".codex"), localAppData),
        new AntigravityProvider(Path.Combine(userHome, ".gemini", "antigravity-cli"), processes, tempRoot),
        new OpenCodeProvider([Path.Combine(userHome, ".local", "share", "opencode"), Path.Combine(userHome, ".config", "opencode")]),
    ]);
}

/// <summary>The live sessions of every provider that can detect them, per tool, plus any read warnings.</summary>
public sealed class RunningSessions
{
    readonly Dictionary<string, HashSet<string>> _byTool = new(StringComparer.OrdinalIgnoreCase);

    public RunningSessions(IEnumerable<AgentSession> sessions, IEnumerable<(string Tool, string Warning)>? warnings = null)
    {
        Sessions = sessions.ToList();
        Warnings = (warnings ?? []).ToList();
        foreach (var s in Sessions)
        {
            if (!_byTool.TryGetValue(s.Tool, out var set)) _byTool[s.Tool] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(s.SessionId);
        }
        Key = string.Join(",", Sessions.Select(s => s.Tool + ":" + s.SessionId).Order(StringComparer.OrdinalIgnoreCase));
    }

    public static RunningSessions Empty { get; } = new([]);

    public IReadOnlyList<AgentSession> Sessions { get; }

    /// <summary>Tools whose sessions could not be read (shown to the user; they count as having no running sessions).</summary>
    public IReadOnlyList<(string Tool, string Warning)> Warnings { get; }

    /// <summary>A stable text form; equal keys mean the same running set.</summary>
    public string Key { get; }

    public bool Contains(string tool, string sessionId) => _byTool.TryGetValue(tool, out var set) && set.Contains(sessionId);

    /// <summary>Asks every provider that can detect running sessions; the others contribute none.</summary>
    public static RunningSessions Collect(IEnumerable<IAgentProvider> providers)
    {
        var all = new List<AgentSession>();
        var warnings = new List<(string, string)>();
        foreach (var p in providers.Where(p => p.Capabilities.DetectRunning))
        {
            ProviderResult<IReadOnlyList<AgentSession>> result;
            try { result = p.ListRunningSessions(); }
            catch (Exception ex) { warnings.Add((p.Id, ProviderReasons.ReadFailed + ": " + PmJson.ShortReason(ex))); continue; }
            if (result.IsOk && result.Value is not null) all.AddRange(result.Value);
            if (result.Warning is not null) warnings.Add((p.Id, result.Warning));
        }
        return new RunningSessions(all, warnings);
    }
}
