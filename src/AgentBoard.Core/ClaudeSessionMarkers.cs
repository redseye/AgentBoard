using System.Collections;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>
/// The environment variables a Claude Code session sets for the processes it runs (CLAUDECODE, CLAUDE_PID,
/// CLAUDE_CODE_ENTRYPOINT, CLAUDE_CODE_SESSION_*, CLAUDE_CODE_CHILD_*, CLAUDE_CODE_MESSAGING_*). A claude started with
/// them inherited treats itself as that session's child: a headless call attaches to it, and an interactive session
/// saves no transcript and no session entry, so it can be neither resumed nor recorded. Settings such as
/// CLAUDE_CODE_EXPERIMENTAL_AGENT_TEAMS or CLAUDE_CONFIG_DIR are not markers and stay.
/// The same pattern is in summarize.ps1, fetch-mail.ps1, restore.ps1 and start-task.ps1; keep them in step.
/// </summary>
public static class ClaudeSessionMarkers
{
    static readonly Regex Pattern = new(@"^(CLAUDECODE|CLAUDE_PID|CLAUDE_CODE_(ENTRYPOINT|SESSION_\w+|CHILD_\w+|MESSAGING_\w+))$", RegexOptions.IgnoreCase);

    public static bool IsMarker(string name) => Pattern.IsMatch(name);

    /// <summary>
    /// Removes every marker from this process's own environment, so that every child it starts afterwards (Windows
    /// Terminal through ShellExecute included) starts clean. Returns the names removed.
    /// </summary>
    public static IReadOnlyList<string> RemoveFromProcess()
    {
        var removed = new List<string>();
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<object>().Select(k => k.ToString() ?? "").Where(IsMarker).ToList())
        {
            Environment.SetEnvironmentVariable(name, null);
            removed.Add(name);
        }
        return removed;
    }
}
