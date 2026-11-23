using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>Whether mail fetching can run: claude is installed, signed in, and the mail MCP server is connected.</summary>
public enum ConnectorState { Connected, NeedsAuthorization, ServerNotFound, NotSignedIn, ClaudeNotFound, Unknown }

/// <summary>
/// One finished command. Started is false when the executable could not be started at all; ExitCode is null then and
/// on timeout.
/// </summary>
public sealed record CommandResult(bool Started, int? ExitCode, string StdOut, string StdErr, bool TimedOut);

/// <summary>Runs one command to its end, within a time limit.</summary>
public interface ICommandRunner
{
    /// <summary>Start failures and timeouts are reported in the result; OperationCanceledException only when cancelled.</summary>
    Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>
/// The real runner, with the process conventions of <see cref="HeadlessClaudeRunner"/>: no window, UTF-8 without BOM,
/// the Claude Code session variables removed, and the whole process tree killed on timeout or cancellation.
/// </summary>
public sealed class ProcessCommandRunner : ICommandRunner
{
    // How long the output pipes may take to close after the process is gone.
    static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(1);

    static readonly CommandResult NotStarted = new(false, null, "", "", false);

    public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = PmJson.Utf8NoBom,
            StandardOutputEncoding = PmJson.Utf8NoBom,
            StandardErrorEncoding = PmJson.Utf8NoBom,
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        foreach (var key in psi.Environment.Keys.ToList())
            if (ClaudeSessionMarkers.IsMarker(key)) psi.Environment.Remove(key);

        Process? started;
        try { started = Process.Start(psi); }
        catch (Exception) { return NotStarted; }   // Win32Exception: not found, not executable
        if (started is null) return NotStarted;

        using var proc = started;
        // Nothing is sent; a closed stdin keeps a command that reads it from waiting.
        try { proc.StandardInput.Close(); }
        catch (IOException) { }
        var outTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var errTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
        using var limit = new CancellationTokenSource(Limit(timeout));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        using var killOnCancel = linked.Token.Register(() => KillTree(proc));
        var timedOut = false;
        try
        {
            await proc.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            // A child that inherited the pipes can hold them open after the exit: the limit covers the reads too.
            // WhenAny never faults, so a broken read does not throw here.
            await Task.WhenAny(Task.WhenAll(outTask, errTask)).WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillTree(proc);
            cancellationToken.ThrowIfCancellationRequested();
            timedOut = true;
        }

        var stdout = await Drain(outTask).ConfigureAwait(false);
        var stderr = await Drain(errTask).ConfigureAwait(false);
        return timedOut ? new CommandResult(true, null, stdout, stderr, true) : new CommandResult(true, proc.ExitCode, stdout, stderr, false);
    }

    // CancellationTokenSource accepts 0..int.MaxValue ms, or infinite.
    static TimeSpan Limit(TimeSpan timeout) =>
        timeout == Timeout.InfiniteTimeSpan ? timeout : TimeSpan.FromMilliseconds(Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue - 1));

    // The text a read gave, or "" when it failed or did not end in time.
    static async Task<string> Drain(Task<string> read)
    {
        try { return await read.WaitAsync(DrainGrace).ConfigureAwait(false); }
        catch (Exception) { return ""; }
    }

    static void KillTree(Process proc)
    {
        try { proc.Kill(entireProcessTree: true); }
        catch (Exception) { }
    }
}

/// <summary>
/// The result of one check. Detail is a short English reason when the state is Unknown, else null; it never holds
/// command output (the auth status output names the account).
/// </summary>
public sealed record ConnectorStatus(ConnectorState State, string? AuthMethod, string? Version, DateTime CheckedAt, string? Detail);

/// <summary>Reads the output of "claude --version", "claude auth status" and "claude mcp get". Nothing else is kept.</summary>
public static class ConnectorParser
{
    // "2.1.330": two to four dot-separated numbers, not part of a longer dotted run.
    static readonly Regex VersionToken = new(@"(?<![0-9.])[0-9]+(?:\.[0-9]+){1,3}(?!\.?[0-9])", RegexOptions.CultureInvariant);

    /// <summary>"2.1.330" from "2.1.330 (Claude Code)"; null unless the command started, exited 0 and printed a version.</summary>
    public static string? Version(CommandResult r)
    {
        if (!r.Started || r.TimedOut || r.ExitCode != 0) return null;
        var m = VersionToken.Match(r.StdOut);
        return m.Success ? m.Value : null;
    }

    /// <summary>
    /// Only "loggedIn" (a boolean) and "authMethod" (a string) are read from the JSON; the exit code is not used.
    /// LoggedIn is null when the output cannot be parsed or has no boolean "loggedIn".
    /// </summary>
    public static (bool? LoggedIn, string? Method) Auth(CommandResult r)
    {
        if (!r.Started || r.TimedOut) return (null, null);
        try
        {
            if (PmJson.ParseLoose(r.StdOut) is not { } o) return (null, null);
            bool? loggedIn = o["loggedIn"] is JsonValue l && l.TryGetValue(out bool b) ? b : null;
            var method = o["authMethod"] is JsonValue m && m.TryGetValue(out string? s) ? s : null;
            return (loggedIn, method);
        }
        catch (Exception) { return (null, null); }   // e.g. duplicate keys
    }

    /// <summary>
    /// The server state, by keyword (the exit code is not used): the first "Status:" line decides; without one, the
    /// "No MCP server named" message means ServerNotFound. Anything else is Unknown.
    /// </summary>
    public static ConnectorState Mcp(CommandResult r)
    {
        if (!r.Started || r.TimedOut) return ConnectorState.Unknown;
        var text = r.StdOut + "\n" + r.StdErr;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("Status:", StringComparison.OrdinalIgnoreCase)) continue;
            var status = line["Status:".Length..].ToLowerInvariant();
            if (status.Contains("needs authentication") || status.Contains("needs auth")) return ConnectorState.NeedsAuthorization;
            if (status.Contains("connected") && !status.Contains("disconnected") && !status.Contains("not connected")) return ConnectorState.Connected;
            return ConnectorState.Unknown;
        }
        return text.Contains("No MCP server named", StringComparison.OrdinalIgnoreCase) ? ConnectorState.ServerNotFound : ConnectorState.Unknown;
    }
}

/// <summary>
/// Whether mail fetching is ready, from three commands that cost no tokens ("--version", "auth status",
/// "mcp get &lt;server&gt;"), run in that order up to the first decisive answer. No model is ever called.
/// </summary>
public sealed class ConnectorChecker(ICommandRunner runner, TimeSpan? stepTimeout = null)
{
    public static readonly TimeSpan DefaultStepTimeout = TimeSpan.FromSeconds(15);

    readonly TimeSpan _timeout = stepTimeout ?? DefaultStepTimeout;

    public async Task<ConnectorStatus> CheckAsync(string claudeExecutable, string server, DateTime now, CancellationToken cancellationToken)
    {
        string? version = null, method = null;
        ConnectorStatus Result(ConnectorState state, string? detail = null) => new(state, method, version, now, detail);
        ConnectorStatus Unknown(string detail) => Result(ConnectorState.Unknown, detail);

        var v = await runner.RunAsync(claudeExecutable, ["--version"], _timeout, cancellationToken).ConfigureAwait(false);
        if (!v.Started) return Result(ConnectorState.ClaudeNotFound);
        if (v.TimedOut) return Unknown("version: timeout");
        if (v.ExitCode != 0) return Unknown(string.Create(CultureInfo.InvariantCulture, $"version: exit {v.ExitCode}"));
        version = ConnectorParser.Version(v);
        if (version is null) return Unknown("version: unreadable");

        var a = await runner.RunAsync(claudeExecutable, ["auth", "status"], _timeout, cancellationToken).ConfigureAwait(false);
        if (!a.Started) return Unknown("auth: not started");
        if (a.TimedOut) return Unknown("auth: timeout");
        var (loggedIn, authMethod) = ConnectorParser.Auth(a);
        if (loggedIn is null) return Unknown("auth: unreadable");
        method = authMethod;
        if (loggedIn == false) return Result(ConnectorState.NotSignedIn);

        // A name that looks like an option would be read as one.
        if (string.IsNullOrWhiteSpace(server) || server.StartsWith('-')) return Unknown("mcp: invalid server name");
        var m = await runner.RunAsync(claudeExecutable, ["mcp", "get", server], _timeout, cancellationToken).ConfigureAwait(false);
        if (!m.Started) return Unknown("mcp: not started");
        if (m.TimedOut) return Unknown("mcp: timeout");
        var state = ConnectorParser.Mcp(m);
        return state == ConnectorState.Unknown ? Unknown("mcp: unrecognised status") : Result(state);
    }
}
