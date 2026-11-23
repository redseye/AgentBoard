using System.Diagnostics;
using AgentBoard.Core;
using AgentBoard.Core.Platform;

namespace AgentBoard.Tests;

/// <summary>
/// The token-free mail readiness check: the parsers on outputs in the format of claude 2.1.330 (personal fields
/// removed), the checker's step order with a fake runner, and the real process runner with pwsh standing in.
/// </summary>
public class ConnectorCheckTests
{
    // claude --version
    const string VersionOut = """
        2.1.330 (Claude Code)

        """;

    // claude auth status (signed in; the account and organisation keys are left out)
    const string AuthSignedIn = """
        {
          "loggedIn": true,
          "authMethod": "claude.ai",
          "apiProvider": "firstParty",
          "loginExpiresAt": "2027-01-01T00:00:00.000Z",
          "subscriptionType": "pro",
          "storedClaudeAiLogin": true
        }

        """;

    // A signed-out output, written by hand.
    const string AuthSignedOut = """
        {
          "loggedIn": false,
          "authMethod": "none"
        }

        """;

    // claude mcp get "claude.ai Gmail"
    const string McpConnected = """
        claude.ai Gmail:
          Scope: claude.ai config
          Status: ✔ Connected

        """;

    // claude mcp get "claude.ai Example"
    const string McpNeedsAuth = """
        claude.ai Example:
          Scope: claude.ai config
          Status: ! Needs authentication

        """;

    // claude mcp get "no-such-server-pm-check" (stderr, exit 1)
    const string McpNotFound = """No MCP server named "no-such-server-pm-check". Configured servers: claude.ai Gmail, example-one, example-two (and 2 more — run `claude mcp list` to see all)""";

    // Same shape as the samples, with the failed state.
    const string McpFailed = """
        claude.ai Gmail:
          Scope: claude.ai config
          Status: ✘ Failed to connect

        """;

    const string Gmail = "claude.ai Gmail";
    static readonly DateTime Now = new(2026, 11, 23, 9, 30, 0, DateTimeKind.Local);

    static CommandResult Ok(string stdout, string stderr = "", int exit = 0) => new(true, exit, stdout, stderr, false);
    static readonly CommandResult NotStarted = new(false, null, "", "", false);
    static readonly CommandResult TimedOut = new(true, null, "", "", true);

    /// <summary>Canned results keyed by the first argument ("--version", "auth", "mcp"); records every call.</summary>
    sealed class FakeCommandRunner : ICommandRunner
    {
        readonly Dictionary<string, CommandResult> _results = new(StringComparer.Ordinal);

        public List<(string Executable, List<string> Arguments, TimeSpan Timeout)> Calls { get; } = [];

        public FakeCommandRunner On(string firstArgument, CommandResult result) { _results[firstArgument] = result; return this; }

        public Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add((executable, arguments.ToList(), timeout));
            if (!_results.TryGetValue(arguments[0], out var result)) throw new InvalidOperationException("no canned result for " + arguments[0]);
            return Task.FromResult(result);
        }
    }

    static FakeCommandRunner Ready(CommandResult mcp) =>
        new FakeCommandRunner().On("--version", Ok(VersionOut)).On("auth", Ok(AuthSignedIn)).On("mcp", mcp);

    static Task<ConnectorStatus> Check(FakeCommandRunner runner, string server = Gmail) =>
        new ConnectorChecker(runner).CheckAsync("claude", server, Now, CancellationToken.None);

    // ---- parsers ----

    [Fact]
    public void Version_is_read_from_the_output()
    {
        Assert.Equal("2.1.330", ConnectorParser.Version(Ok(VersionOut)));
        Assert.Equal("2.1.330", ConnectorParser.Version(Ok("claude v2.1.330\r\n")));
    }

    [Fact]
    public void Version_needs_a_start_exit_zero_and_a_version()
    {
        Assert.Null(ConnectorParser.Version(NotStarted));
        Assert.Null(ConnectorParser.Version(TimedOut));
        Assert.Null(ConnectorParser.Version(Ok(VersionOut, exit: 1)));
        Assert.Null(ConnectorParser.Version(Ok("")));
        Assert.Null(ConnectorParser.Version(Ok("Claude Code\n")));
        Assert.Null(ConnectorParser.Version(Ok("10.0.0.1.5\n")));
    }

    [Fact]
    public void Auth_reads_logged_in_and_the_method()
    {
        Assert.Equal((true, "claude.ai"), ConnectorParser.Auth(Ok(AuthSignedIn)));
        Assert.Equal((false, "none"), ConnectorParser.Auth(Ok(AuthSignedOut)));
        // The exit code is not used (a signed-out status may exit non-zero).
        Assert.Equal((false, "none"), ConnectorParser.Auth(Ok(AuthSignedOut, exit: 1)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("{ \"loggedIn\": tru")]
    [InlineData("{ \"authMethod\": \"claude.ai\" }")]
    [InlineData("{ \"loggedIn\": \"yes\", \"authMethod\": \"claude.ai\" }")]
    [InlineData("[true]")]
    public void Auth_is_unknown_when_unparsable_or_without_a_boolean_loggedIn(string stdout) =>
        Assert.Null(ConnectorParser.Auth(Ok(stdout)).LoggedIn);

    [Fact]
    public void Auth_is_unknown_when_not_run()
    {
        Assert.Equal((null, null), ConnectorParser.Auth(NotStarted));
        Assert.Equal((null, null), ConnectorParser.Auth(TimedOut));
    }

    [Fact]
    public void Mcp_states_from_the_samples()
    {
        Assert.Equal(ConnectorState.Connected, ConnectorParser.Mcp(Ok(McpConnected)));
        Assert.Equal(ConnectorState.NeedsAuthorization, ConnectorParser.Mcp(Ok(McpNeedsAuth)));
        Assert.Equal(ConnectorState.ServerNotFound, ConnectorParser.Mcp(Ok("", McpNotFound, exit: 1)));
    }

    [Fact]
    public void Mcp_ignores_the_exit_code()
    {
        Assert.Equal(ConnectorState.Connected, ConnectorParser.Mcp(Ok(McpConnected, exit: 1)));
        Assert.Equal(ConnectorState.ServerNotFound, ConnectorParser.Mcp(Ok("", McpNotFound, exit: 0)));
        Assert.Equal(ConnectorState.ServerNotFound, ConnectorParser.Mcp(Ok(McpNotFound, exit: 0)));
    }

    [Fact]
    public void Mcp_failed_to_connect_is_unknown() =>
        Assert.Equal(ConnectorState.Unknown, ConnectorParser.Mcp(Ok(McpFailed)));

    [Theory]
    [InlineData("", "")]
    [InlineData("garbage\nmore garbage", "")]
    [InlineData("", "something went wrong")]
    [InlineData("x:\n  Scope: claude.ai config\n", "")]
    [InlineData("x:\n  Status: disconnected\n", "")]
    [InlineData("x:\n  Status: not connected\n", "")]
    [InlineData("x:\n  Status:\n", "")]
    [InlineData("x:\n  Status: \u2718 Failed to connect\nNo MCP server named \"x\"", "")]   // a Status line decides
    public void Mcp_anything_else_is_unknown(string stdout, string stderr) =>
        Assert.Equal(ConnectorState.Unknown, ConnectorParser.Mcp(Ok(stdout, stderr)));

    [Theory]
    [InlineData("x:\r\n\tstatus: connected\r\n", ConnectorState.Connected)]
    [InlineData("x:\n  STATUS: ! needs auth\n", ConnectorState.NeedsAuthorization)]
    [InlineData("x:\n  Status: \u2714 Connected\n", ConnectorState.Connected)]
    [InlineData("error: no mcp server named \"x\"\n", ConnectorState.ServerNotFound)]
    public void Mcp_keywords_are_case_insensitive(string stdout, ConnectorState expected) =>
        Assert.Equal(expected, ConnectorParser.Mcp(Ok(stdout)));

    [Fact]
    public void Mcp_is_unknown_when_not_run()
    {
        Assert.Equal(ConnectorState.Unknown, ConnectorParser.Mcp(NotStarted));
        Assert.Equal(ConnectorState.Unknown, ConnectorParser.Mcp(TimedOut with { StdOut = McpConnected }));
    }

    // ---- checker ----

    [Fact]
    public async Task Connected_end_to_end()
    {
        var runner = Ready(Ok(McpConnected));
        var status = await Check(runner);
        Assert.Equal(new ConnectorStatus(ConnectorState.Connected, "claude.ai", "2.1.330", Now, null), status);
        Assert.Equal(["--version", "auth status", "mcp get claude.ai Gmail"], runner.Calls.Select(c => string.Join(" ", c.Arguments)));
        Assert.All(runner.Calls, c => Assert.Equal(("claude", ConnectorChecker.DefaultStepTimeout), (c.Executable, c.Timeout)));
        Assert.Equal(TimeSpan.FromSeconds(15), ConnectorChecker.DefaultStepTimeout);
    }

    [Fact]
    public async Task NeedsAuthorization_end_to_end()
    {
        var status = await Check(Ready(Ok(McpNeedsAuth)), "claude.ai Example");
        Assert.Equal(new ConnectorStatus(ConnectorState.NeedsAuthorization, "claude.ai", "2.1.330", Now, null), status);
    }

    [Fact]
    public async Task ServerNotFound_end_to_end()
    {
        var status = await Check(Ready(Ok("", McpNotFound, exit: 1)), "no-such-server-pm-check");
        Assert.Equal(new ConnectorStatus(ConnectorState.ServerNotFound, "claude.ai", "2.1.330", Now, null), status);
    }

    [Theory]
    [InlineData("claude.ai Gmail")]
    [InlineData("my \"odd\" server")]
    public async Task The_server_name_reaches_the_runner_as_one_argument(string server)
    {
        var runner = Ready(Ok(McpConnected));
        await Check(runner, server);
        Assert.Equal(["mcp", "get", server], runner.Calls[2].Arguments);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("--help")]
    public async Task An_option_like_or_empty_server_name_is_never_passed(string server)
    {
        var runner = Ready(Ok(McpConnected));
        var status = await Check(runner, server);
        Assert.Equal((ConnectorState.Unknown, "mcp: invalid server name"), (status.State, status.Detail));
        Assert.Equal(2, runner.Calls.Count);
    }

    [Fact]
    public async Task ClaudeNotFound_when_claude_cannot_start()
    {
        var runner = new FakeCommandRunner().On("--version", NotStarted);
        var status = await Check(runner);
        Assert.Equal(new ConnectorStatus(ConnectorState.ClaudeNotFound, null, null, Now, null), status);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task NotSignedIn_stops_before_the_mcp_step()
    {
        var runner = new FakeCommandRunner().On("--version", Ok(VersionOut)).On("auth", Ok(AuthSignedOut, exit: 1));
        var status = await Check(runner);
        Assert.Equal(new ConnectorStatus(ConnectorState.NotSignedIn, "none", "2.1.330", Now, null), status);
        Assert.Equal(2, runner.Calls.Count);
    }

    [Fact]
    public async Task A_timeout_at_any_step_is_unknown()
    {
        var atVersion = new FakeCommandRunner().On("--version", TimedOut);
        Assert.Equal(new ConnectorStatus(ConnectorState.Unknown, null, null, Now, "version: timeout"), await Check(atVersion));
        Assert.Single(atVersion.Calls);

        var atAuth = new FakeCommandRunner().On("--version", Ok(VersionOut)).On("auth", TimedOut);
        Assert.Equal(new ConnectorStatus(ConnectorState.Unknown, null, "2.1.330", Now, "auth: timeout"), await Check(atAuth));
        Assert.Equal(2, atAuth.Calls.Count);

        var atMcp = Ready(TimedOut);
        Assert.Equal(new ConnectorStatus(ConnectorState.Unknown, "claude.ai", "2.1.330", Now, "mcp: timeout"), await Check(atMcp));
        Assert.Equal(3, atMcp.Calls.Count);
    }

    [Fact]
    public async Task A_failed_version_step_is_unknown()
    {
        var exit = new FakeCommandRunner().On("--version", Ok(VersionOut, "boom", exit: 2));
        Assert.Equal((ConnectorState.Unknown, "version: exit 2"), Brief(await Check(exit)));
        var noVersion = new FakeCommandRunner().On("--version", Ok("Claude Code\n"));
        Assert.Equal((ConnectorState.Unknown, "version: unreadable"), Brief(await Check(noVersion)));
        Assert.Single(noVersion.Calls);
    }

    [Fact]
    public async Task Unparsable_auth_is_unknown()
    {
        var runner = new FakeCommandRunner().On("--version", Ok(VersionOut)).On("auth", Ok("not json at all"));
        Assert.Equal(new ConnectorStatus(ConnectorState.Unknown, null, "2.1.330", Now, "auth: unreadable"), await Check(runner));
        Assert.Equal(2, runner.Calls.Count);
    }

    [Fact]
    public async Task An_unrecognised_mcp_status_is_unknown()
    {
        var status = await Check(Ready(Ok(McpFailed)));
        Assert.Equal(new ConnectorStatus(ConnectorState.Unknown, "claude.ai", "2.1.330", Now, "mcp: unrecognised status"), status);
    }

    [Fact]
    public async Task The_status_never_carries_command_output()
    {
        const string Address = "someone@example.invalid";
        const string WithAddress = """
            {
              "loggedIn": true,
              "authMethod": "claude.ai",
              "email": "someone@example.invalid"
            }

            """;
        const string Unparsable = """
            {
              "email": "someone@example.invalid",
              "loggedIn":
            """;
        const string SignedOut = """
            { "loggedIn": false, "authMethod": "none", "email": "someone@example.invalid" }
            """;
        var runs = new[]
        {
            new FakeCommandRunner().On("--version", Ok(VersionOut)).On("auth", Ok(WithAddress)).On("mcp", Ok("Status: ??? " + Address, Address)),
            new FakeCommandRunner().On("--version", Ok(VersionOut)).On("auth", Ok(Unparsable, Address)),
            new FakeCommandRunner().On("--version", Ok(VersionOut)).On("auth", Ok(SignedOut)),
            new FakeCommandRunner().On("--version", Ok(VersionOut + Address, Address, exit: 1)),
        };
        var states = new List<ConnectorState>();
        foreach (var runner in runs)
        {
            var status = await Check(runner);
            states.Add(status.State);
            Assert.DoesNotContain(Address, status.ToString());
            Assert.DoesNotContain("example.invalid", status.ToString());
        }
        Assert.Equal([ConnectorState.Unknown, ConnectorState.Unknown, ConnectorState.NotSignedIn, ConnectorState.Unknown], states);
    }

    [Fact]
    public async Task Cancellation_is_passed_on()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ConnectorChecker(Ready(Ok(McpConnected))).CheckAsync("claude", Gmail, Now, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ProcessCommandRunner().RunAsync("pm-no-such-exe-xyz", [], TimeSpan.FromSeconds(5), cts.Token));
    }

    static (ConnectorState, string?) Brief(ConnectorStatus s) => (s.State, s.Detail);

    // ---- process runner ----

    static readonly string? Pwsh = ExecutableLocator.FindOnPath("pwsh");

    [Fact]
    public async Task A_missing_executable_is_reported_not_thrown()
    {
        var r = await new ProcessCommandRunner().RunAsync("pm-no-such-exe-xyz", ["--version"], TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(new CommandResult(false, null, "", "", false), r);
    }

    [Fact]
    public async Task The_exit_code_and_both_streams_come_back()
    {
        if (Pwsh is null) return;
        var r = await new ProcessCommandRunner().RunAsync(Pwsh, ["-NoProfile", "-NonInteractive", "-Command",
            "[Console]::Out.Write('out'); [Console]::Error.Write('err'); exit 3"], TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.Equal(new CommandResult(true, 3, "out", "err", false), r);
    }

    [Fact]
    public async Task A_timeout_is_reported_and_returns_quickly()
    {
        if (Pwsh is null) return;
        var clock = Stopwatch.StartNew();
        var r = await new ProcessCommandRunner().RunAsync(Pwsh, ["-NoProfile", "-Command", "Start-Sleep", "120"], TimeSpan.FromMilliseconds(300), CancellationToken.None);
        clock.Stop();
        Assert.True(r.Started);
        Assert.True(r.TimedOut);
        Assert.Null(r.ExitCode);
        // The child would sleep 120 s: returning well before that proves the timeout killed it, however slow the machine.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"took {clock.Elapsed}");
    }
}
