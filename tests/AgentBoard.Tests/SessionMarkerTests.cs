using System.Diagnostics;
using AgentBoard.Core;

namespace AgentBoard.Tests;

/// <summary>Tests that change this process's environment run on their own, so no other test sees the variables come and go.</summary>
[CollectionDefinition(nameof(ProcessEnvironment), DisableParallelization = true)]
public sealed class ProcessEnvironment;

/// <summary>Started from a Claude Code session, the app removes that session's markers from its own environment.</summary>
[Collection(nameof(ProcessEnvironment))]
public class SessionMarkerScrubTests
{
    // As seen in a Claude Code tool shell on 2026-11-22.
    static readonly string[] Markers =
    [
        "CLAUDECODE", "CLAUDE_PID", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_SESSION_ID", "CLAUDE_CODE_SESSION_ATTENDED", "CLAUDE_CODE_CHILD_SESSION",
        "CLAUDE_CODE_CHILD_NOTES_DIR", "CLAUDE_CODE_MESSAGING_SOCKET", "CLAUDE_CODE_MESSAGING_TOKEN",
    ];

    // A user setting and unrelated variables: never removed.
    static readonly string[] Kept = ["CLAUDE_CODE_EXPERIMENTAL_AGENT_TEAMS", "CLAUDE_CONFIG_DIR", "ANTHROPIC_API_KEY", "AGENTBOARD_SCRUB_TEST_UNRELATED"];

    [Theory]
    [InlineData("CLAUDECODE", true)]
    [InlineData("claudecode", true)]
    [InlineData("CLAUDE_PID", true)]
    [InlineData("CLAUDE_CODE_ENTRYPOINT", true)]
    [InlineData("CLAUDE_CODE_SESSION_ID", true)]
    [InlineData("CLAUDE_CODE_SESSION_ATTENDED", true)]
    [InlineData("CLAUDE_CODE_CHILD_SESSION", true)]
    [InlineData("CLAUDE_CODE_CHILD_NOTES_DIR", true)]
    [InlineData("CLAUDE_CODE_MESSAGING_SOCKET", true)]
    [InlineData("CLAUDE_CODE_MESSAGING_TOKEN", true)]
    [InlineData("CLAUDE_CODE_EXPERIMENTAL_AGENT_TEAMS", false)]
    [InlineData("CLAUDE_CONFIG_DIR", false)]
    [InlineData("ANTHROPIC_API_KEY", false)]
    [InlineData("PATH", false)]
    [InlineData("CLAUDE_CODE", false)]
    [InlineData("CLAUDE_PID_X", false)]
    [InlineData("XCLAUDECODE", false)]
    public void Markers_are_recognised_by_the_shared_pattern(string name, bool marker)
    {
        Assert.Equal(marker, ClaudeSessionMarkers.IsMarker(name));
        Assert.Equal(marker, HeadlessClaudeRunner.IsStrippedVariable(name));      // the headless runner uses the same definition
    }

    [Fact]
    public void The_scrub_removes_the_markers_keeps_everything_else_and_children_inherit_none()
    {
        // Saved first, including any marker already set (the test runner itself may run inside a Claude Code session).
        var present = Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(ClaudeSessionMarkers.IsMarker);
        var saved = Markers.Concat(Kept).Concat(present).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(n => n, n => Environment.GetEnvironmentVariable(n), StringComparer.OrdinalIgnoreCase);
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            foreach (var m in Markers) Environment.SetEnvironmentVariable(m, "marker-" + m);
            foreach (var k in Kept) Environment.SetEnvironmentVariable(k, "keep-" + k);

            var removed = ClaudeSessionMarkers.RemoveFromProcess();

            Assert.Superset(new HashSet<string>(Markers, StringComparer.OrdinalIgnoreCase), new HashSet<string>(removed, StringComparer.OrdinalIgnoreCase));
            Assert.All(removed, n => Assert.True(ClaudeSessionMarkers.IsMarker(n)));
            foreach (var m in Markers) Assert.Null(Environment.GetEnvironmentVariable(m));
            foreach (var k in Kept) Assert.Equal("keep-" + k, Environment.GetEnvironmentVariable(k));
            Assert.Equal(path, Environment.GetEnvironmentVariable("PATH"));
            Assert.DoesNotContain(Environment.GetEnvironmentVariables().Keys.Cast<string>(), ClaudeSessionMarkers.IsMarker);

            if (OperatingSystem.IsWindows())
            {
                // A child started afterwards gets the process environment as it is now: no markers, the setting still there.
                // (No window: CreateNoWindow, as the parity tests start pwsh.)
                var psi = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "/d", "/c", "set" }) psi.ArgumentList.Add(a);
                using var child = Process.Start(psi)!;
                var names = child.StandardOutput.ReadToEnd().Split('\n').Select(l => l.Split('=')[0].Trim()).Where(n => n.Length > 0).ToList();
                child.WaitForExit();
                Assert.DoesNotContain(names, ClaudeSessionMarkers.IsMarker);
                Assert.Contains("CLAUDE_CODE_EXPERIMENTAL_AGENT_TEAMS", names, StringComparer.OrdinalIgnoreCase);
                Assert.Contains("AGENTBOARD_SCRUB_TEST_UNRELATED", names, StringComparer.OrdinalIgnoreCase);
            }
        }
        finally
        {
            foreach (var (name, value) in saved) Environment.SetEnvironmentVariable(name, value);
        }
    }
}
