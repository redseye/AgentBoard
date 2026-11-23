using AgentBoard.Core.Platform;

namespace AgentBoard.Core.Providers;

/// <summary>
/// OpenCode: detection only. It is not installed on the development machine and its documented flags disagree between
/// versions, so listing, resuming and starting are reported as not supported until they can be verified.
/// </summary>
public sealed class OpenCodeProvider(IReadOnlyList<string> profileCandidates) : IAgentProvider
{
    public const string ExecutableName = "opencode";

    public string Id => ToolIds.OpenCode;
    public string DisplayName => "OpenCode";
    public ToolCapabilities Capabilities => ToolCapabilities.None;

    /// <summary>Any of the profile folders, or opencode on PATH.</summary>
    public ToolDetection Detect(string? executableOverride) =>
        ToolDetector.Detect(Id, profileCandidates, ExecutableLocator.FindOnPath(ExecutableName), executableOverride, executableCountsAsDetected: true);

    public bool IsValidSessionId(string sessionId) => false;

    public ProviderResult<IReadOnlyList<AgentSession>> ListRunningSessions() => ProviderResult<IReadOnlyList<AgentSession>>.NotSupported();

    public ProviderResult<IReadOnlyList<AgentSession>> ListSessionsToRecord(DateTime now) => ProviderResult<IReadOnlyList<AgentSession>>.NotSupported();

    public ProviderResult<IReadOnlyList<AgentSession>> ListSessionsSince(DateTime since) => ProviderResult<IReadOnlyList<AgentSession>>.NotSupported();

    public ProviderResult<string?> FindSessionLog(string sessionId) => ProviderResult<string?>.NotSupported();

    public ProviderResult<SessionMaterial?> ReadSessionMaterial(string sessionId) => ProviderResult<SessionMaterial?>.NotSupported();

    public ProviderResult<string> BuildResumeCommand(string sessionId, ToolSettings settings) => ProviderResult<string>.NotSupported();

    public ProviderResult<string> BuildStartCommand(NewSessionRequest request, ToolSettings settings) => ProviderResult<string>.NotSupported();
}
