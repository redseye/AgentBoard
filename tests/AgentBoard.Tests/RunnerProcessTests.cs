using System.Diagnostics;
using AgentBoard.Core;
using AgentBoard.Core.Platform;

namespace AgentBoard.Tests;

/// <summary>
/// The headless runner's process handling, with pwsh standing in for claude (skipped when pwsh is not on PATH):
/// stdin is delivered, the envelope parsed, a non-zero exit reported, and on timeout or cancellation the child is killed.
/// </summary>
public class RunnerProcessTests
{
    static readonly string? Pwsh = ExecutableLocator.FindOnPath("pwsh");

    static HeadlessRequest Request(TempRoot root, string script, int timeout = 60) =>
        new(Pwsh!, ["-NoProfile", "-NonInteractive", "-Command", script], root.Dir("records"), "{\"from\":\"stdin 中文\"}", timeout);

    [Fact]
    public async Task Stdin_goes_in_and_the_envelope_comes_out()
    {
        if (Pwsh is null) return;
        using var root = new TempRoot();
        // Echo the raw stdin bytes (decoded as UTF-8) and the first byte back inside the envelope's result text.
        var answer = await new HeadlessClaudeRunner().RunAsync(Request(root,
            "$ms = [IO.MemoryStream]::new(); [Console]::OpenStandardInput().CopyTo($ms); $bytes = $ms.ToArray(); " +
            "$inner = @{ echo = [Text.Encoding]::UTF8.GetString($bytes); first = [int]$bytes[0] } | ConvertTo-Json -Compress; " +
            "$envelope = @{ is_error = $false; result = $inner } | ConvertTo-Json -Compress; " +
            "$b = [Text.UTF8Encoding]::new($false).GetBytes($envelope); $o = [Console]::OpenStandardOutput(); $o.Write($b, 0, $b.Length); $o.Flush()"),
            CancellationToken.None);
        Assert.Equal("{\"from\":\"stdin 中文\"}", (string)answer!["echo"]!);
        Assert.Equal('{', (int)answer["first"]!);   // no BOM in front
    }

    [Fact]
    public async Task A_non_zero_exit_is_reported_with_stderr()
    {
        if (Pwsh is null) return;
        using var root = new TempRoot();
        var ex = await Assert.ThrowsAsync<HeadlessException>(() => new HeadlessClaudeRunner().RunAsync(Request(root,
            "[Console]::Error.Write('not logged in'); exit 3"), CancellationToken.None));
        Assert.Equal("claude exit 3: not logged in", ex.Message);
    }

    [Fact]
    public async Task Timeout_kills_the_child()
    {
        if (Pwsh is null) return;
        using var root = new TempRoot();
        var pidFile = Path.Combine(root.Path, "pid.txt");
        var ex = await Assert.ThrowsAsync<HeadlessException>(() => new HeadlessClaudeRunner().RunAsync(
            Request(root, $"$PID | Set-Content -LiteralPath '{pidFile}'; Start-Sleep -Seconds 120", timeout: 15), CancellationToken.None));
        // 15 s leaves a cold pwsh ample time to write its pid on a slow machine; the child would sleep 120 s.
        Assert.Equal("timeout after 15 s", ex.Message);
        AssertGone(pidFile);
    }

    [Fact]
    public async Task Cancellation_kills_the_child()
    {
        if (Pwsh is null) return;
        using var root = new TempRoot();
        var pidFile = Path.Combine(root.Path, "pid.txt");
        using var cts = new CancellationTokenSource();
        var run = new HeadlessClaudeRunner().RunAsync(Request(root, $"$PID | Set-Content -LiteralPath '{pidFile}'; Start-Sleep -Seconds 60"), cts.Token);
        for (var i = 0; i < 600 && !File.Exists(pidFile); i++) await Task.Delay(100);     // up to 60 s for a cold start
        Assert.True(File.Exists(pidFile), "the child never started");
        await Task.Delay(200);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        AssertGone(pidFile);
    }

    static void AssertGone(string pidFile)
    {
        Assert.True(File.Exists(pidFile), "the child never started");
        var pid = int.Parse(File.ReadAllText(pidFile).Trim());
        for (var i = 0; i < 300; i++)                                                      // up to 30 s for the kill to land
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.HasExited) return;
            }
            catch (ArgumentException) { return; }
            Thread.Sleep(100);
        }
        Assert.Fail($"process {pid} is still running");
    }
}
