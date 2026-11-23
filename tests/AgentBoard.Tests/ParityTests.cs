using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;
using Xunit.Abstractions;

namespace AgentBoard.Tests;

/// <summary>
/// Compares the C# port with the PowerShell session-manager scripts on a throw-away root (AGENTBOARD_SCRIPTS_DIR = their folder; needs pwsh).
/// restore.ps1 and start-task.ps1 only ever run with -DryRun: they print the command and launch nothing. The real
/// ~\.claude is only read (running sessions, transcripts).
/// </summary>
public class ParityTests(ITestOutputHelper output)
{
    static readonly string UserHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string Scripts => ScriptsFactAttribute.Dir;
    static readonly Regex Guid = new("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}");

    static List<string> Pwsh(params string[] args)
    {
        var psi = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var lines = new List<string>();
        while (p.StandardOutput.ReadLine() is { } line) lines.Add(line);
        p.WaitForExit();
        var stderr = err.Result.Trim();
        if (stderr.Length > 0) throw new Exception("pwsh stderr: " + stderr);
        return lines;
    }

    /// <summary>Runs one of the scripts. restore.ps1 and start-task.ps1 are refused without -DryRun.</summary>
    static List<string> Script(string name, params string[] args)
    {
        if (name is "restore.ps1" or "start-task.ps1" && !args.Contains("-DryRun"))
            throw new InvalidOperationException($"{name} may only run with -DryRun here");
        return Pwsh(["-File", Path.Combine(Scripts, name), .. args]);
    }

    sealed class Board : IDisposable
    {
        public readonly TempRoot Temp = new();
        public readonly string Root;
        public readonly TaskStore Store;
        public readonly ProviderRegistry Providers = ProviderRegistry.CreateDefault(UserHome, PlatformServices.CreateProcessIdentity());
        public readonly List<string> Closed = [];
        public string? RunningId;

        public Board()
        {
            Root = Temp.Dir("root");
            Store = new TaskStore(Root);
            var running = RunningSessions.Collect(Providers.All);
            RunningId = running.Sessions.FirstOrDefault()?.SessionId;
            // Real transcripts of sessions that are not running, so restore.ps1 and the port both find them.
            var projects = Path.Combine(UserHome, ".claude", "projects");
            foreach (var file in Directory.EnumerateDirectories(projects).SelectMany(d => Directory.EnumerateFiles(d, "*.jsonl")))
            {
                var sid = Path.GetFileNameWithoutExtension(file);
                if (Regex.IsMatch(sid, @"^[\w-]+$") && !running.Contains(ToolIds.Claude, sid) && !Closed.Contains(sid)) Closed.Add(sid);
                if (Closed.Count == 6) break;
            }
        }

        public string Work(string name) => Temp.Dir("root", "work", name);

        public void Task(string id, string status, string createdAt, string? sid, string cwd, string name = "pane")
        {
            var t = PmTask.Create(id, "session", status);
            t.CreatedAt = createdAt;
            t.Cwd = cwd;
            if (sid is not null)
            {
                // Written without "tool", as the scripts write sessions.
                t.Session = TaskSession.Create(sid, name, "", "", "", "");
                t.Session.Json.Remove("tool");
            }
            Store.Save(t);
        }

        public RestorePlan Restore(string? ids, PaneLayout layout) => RestorePlanner.Plan(Store, ids is null ? null : [ids], layout, Providers,
            AppSettings.CreateDefault(), RunningSessions.Collect(Providers.All), new WindowsTerminalDescriber());

        public void Dispose() => Temp.Dispose();
    }

    [ScriptsFact]
    public void Restore_output_matches_restore_ps1_dry_run()
    {
        using var b = new Board();
        Assert.True(b.Closed.Count >= 6, "needs 6 closed transcripts under ~/.claude/projects");
        var dirs = new[] { b.Work("w1"), b.Work("w2") + "\\", b.Work("w3;semi"), b.Work("w4"), b.Work("w5"), b.Work("w6") };
        var names = new[] { "plain-1", "quote\"and;semi", "中文名稱", "n4", "n5", "n6" };
        for (var i = 0; i < 6; i++) b.Task($"G{i + 1}", "active", $"2026-11-1{i} 09:00", b.Closed[i], dirs[i], names[i]);
        b.Task("X-NOCWD", "active", "2026-11-01 09:00", "fake-nocwd", Path.Combine(b.Root, "missing"));
        b.Task("X-NOLOG", "active", "2026-11-02 09:00", "00000000-dead-beef-0000-000000000000", dirs[0]);
        b.Task("X-BAD", "active", "2026-11-03 09:00", "bad id", dirs[0]);
        b.Task("X-PEND", "pending", "2026-11-04 09:00", null, dirs[0]);
        b.Task("X-DONE", "done", "2026-11-05 09:00", b.Closed[0], dirs[0]);
        if (b.RunningId is not null) b.Task("X-RUN", "active", "2026-11-06 09:00", b.RunningId, dirs[0]);

        var cases = new (string? Ids, PaneLayout Layout)[]
        {
            (null, PaneLayout.Grid),
            (null, PaneLayout.Tabs),
            ("G1", PaneLayout.Grid),
            ("G1,G2", PaneLayout.Grid),
            ("G1,G2,G3", PaneLayout.Grid),
            ("G1,G2,G3,G4", PaneLayout.Grid),
            ("G1,G2,G3,G4,G5", PaneLayout.Grid),
            ("G5, G4 ,X-PEND,NOPE,X-BAD,X-RUN,X-NOLOG,X-NOCWD,G6", PaneLayout.Tabs),
            ("NOPE", PaneLayout.Grid),
        };
        foreach (var (ids, layout) in cases)
        {
            var args = new List<string> { "-Root", b.Root, "-Layout", layout == PaneLayout.Tabs ? "tabs" : "grid", "-DryRun" };
            if (ids is not null) args.AddRange(["-Id", ids]);
            var expected = Script("restore.ps1", [.. args]);
            var actual = b.Restore(ids, layout).ScriptLines().ToList();
            output.WriteLine($"--- ids={ids ?? "(default)"} layout={layout}");
            foreach (var line in expected) output.WriteLine("PS  " + line);
            foreach (var line in actual) output.WriteLine("C#  " + line);
            Assert.Equal(expected, actual);
        }
    }

    [ScriptsFact]
    public void Start_task_output_matches_start_task_ps1_dry_run_except_the_guid()
    {
        using var b = new Board();
        var work = b.Work("start");
        var t = PmTask.Create("XY99999901", "mail", "pending");
        t.Ticket = "XY99999901";
        t.Title = "測試主旨";
        t.Mail = MailInfo.Create("abc123", "XY99999901 測試主旨", "x@example.com", "2026-11-20", "摘要");
        t.CwdCandidates = [work];
        b.Store.Save(t);
        var noCwd = PmTask.Create("XY99999902", "mail", "pending");
        b.Store.Save(noCwd);
        b.Task("G1", "active", "2026-11-10 09:00", "some-session", work);
        // Active without a session (started on the board) gets a new one too; done does not.
        b.Task("XY99999909", "active", "2026-11-11 09:00", null, work);
        b.Task("XY99999910", "done", "2026-11-11 09:00", null, work);
        // Mission folders: a valid one that exists, one in another case, one whose folder is missing, and
        // fields of other shapes, which both sides must ignore.
        b.Temp.Dir("root", "Mission", "WEB_ACM", "PRO3");
        b.Temp.Dir("root", "Mission", "batch", "pro1");
        foreach (var (id, mission) in new[] { ("XY99999903", @"Mission\WEB_ACM\PRO3"), ("XY99999904", @"mission\batch\pro1"), ("XY99999905", @"Mission\WEB_ACM\PRO9"),
            ("XY99999906", @"Mission\..\PRO3"), ("XY99999907", @"Mission\A B\PRO3"), ("XY99999908", @"Mission\WEB_ACM\PRO3;x") })
        {
            var m = PmTask.Create(id, "mail", "pending");
            m.Ticket = id;
            m.Mail = MailInfo.Create("th" + id, id, "x@example.com", "2026-11-21", "");
            m.Cwd = work;
            m.Mission = mission;
            b.Store.Save(m);
        }
        var template = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Prompts", "zh-TW", "brief-template.md"));
        var claude = b.Providers.Get(ToolIds.Claude);

        var cases = new (string Id, string? Cwd)[]
        {
            ("XY99999901", work), ("XY99999901", work + "\\"), ("XY99999901", null), ("XY99999901", Path.Combine(work, "gone")),
            ("XY99999902", null), ("G1", work), ("NOPE", work), ("XY99999909", null), ("XY99999909", work), ("XY99999910", null),
            ("XY99999903", null), ("XY99999904", null), ("XY99999905", null), ("XY99999906", null), ("XY99999907", null), ("XY99999908", null),
        };
        // Both modes: without settings.json (the session only opens) and with "autoStartBrief": true (it gets the brief as its prompt).
        foreach (var autoStart in new[] { false, true })
        {
            var settings = new AppSettings { AutoStartBrief = autoStart };
            if (autoStart) settings.Save(b.Root);
            foreach (var (id, cwd) in cases)
            {
                var args = new List<string> { "-Root", b.Root, "-Id", id, "-DryRun" };
                if (cwd is not null) args.AddRange(["-Cwd", cwd]);
                var expected = Script("start-task.ps1", [.. args]).Select(l => Guid.Replace(l, "<guid>")).ToList();
                var plan = StartTaskPlanner.Plan(b.Store, id, cwd, claude, settings, template, new WindowsTerminalDescriber());
                var actual = plan.ScriptLines().Select(l => Guid.Replace(l, "<guid>")).ToList();
                output.WriteLine($"--- autoStartBrief={autoStart} id={id} cwd={cwd ?? "(none)"}");
                foreach (var line in expected) output.WriteLine("PS  " + line);
                foreach (var line in actual) output.WriteLine("C#  " + line);
                Assert.Equal(expected, actual);
                if (plan.Error is null) Assert.Equal(autoStart, plan.Command.Contains("Read the task brief", StringComparison.Ordinal));
                Assert.Equal(id is "XY99999903" or "XY99999904", plan.MissionDir is not null);
            }
        }
        Assert.False(File.Exists(Path.Combine(b.Root, "tasks", "XY99999901.brief.md")));
        Assert.Equal("pending", b.Store.Load("XY99999901")!.Status);
        Assert.Null(b.Store.Load("XY99999909")!.Session);
    }

    const string LoadPrelude = "$ErrorActionPreference='Stop'; . (Join-Path $env:AGENTBOARD_SCRIPTS 'common.ps1'); . (Join-Path $env:AGENTBOARD_SCRIPTS 'tasks.ps1'); ";

    [ScriptsFact]
    public void Task_files_cross_read_in_both_directions()
    {
        using var b = new Board();
        Environment.SetEnvironmentVariable("AGENTBOARD_SCRIPTS", Scripts);

        // C# -> Get-PmTask
        var t = PmTask.Create("XR-CS", "mail", "active");
        t.Title = "中文主題 \"quoted\"";
        t.Mail = MailInfo.Create("th1", "主旨", "a@example.com", "2026-11-20", "摘要\n第二行");
        t.Session = TaskSession.Create("s-xr", "name", "2026-11-20 10:00", "idle", @"C:\t\s-xr.jsonl", ToolIds.Codex);
        t.CwdCandidates = [@"D:\a", @"D:\b"];
        t.Json["futureField"] = new JsonObject { ["a"] = new JsonArray(1, 2) };
        b.Store.Save(t);
        Assert.False(Json.HasBom(b.Store.PathOf("XR-CS")));
        var fromPs = Json.Obj(string.Join("\n", Pwsh("-Command", LoadPrelude +
            $"Get-PmTask -Root '{b.Root}' -Id XR-CS | ConvertTo-Json -Depth 5 -Compress")));
        Assert.Equal("XR-CS", (string)fromPs["id"]!);
        Assert.Equal(t.Title, (string)fromPs["title"]!);
        Assert.Equal("摘要\n第二行", (string)fromPs["mail"]!["summary"]!);
        Assert.Equal("codex", (string)fromPs["session"]!["tool"]!);
        Assert.Equal(t.UpdatedAt, (string)fromPs["updatedAt"]!);
        Assert.Equal(2, fromPs["cwdCandidates"]!.AsArray().Count);
        Assert.Equal(2, (int)fromPs["futureField"]!["a"]![1]!);

        // Save-PmTask -> C#, and back through C# to Get-PmTask with the unknown field intact
        Pwsh("-Command", LoadPrelude +
            "$t = New-PmTask -Id XR-PS -Source mail -Status pending; $t.title = '腳本寫的'; $t.ticket = 'XY99999903'; " +
            "$t.mail = [pscustomobject][ordered]@{ threadId = 'th2'; subject = '主旨'; from = 'b@example.com'; date = '2026-11-21'; summary = '' }; " +
            "$t | Add-Member -NotePropertyName cwdCandidates -NotePropertyValue @('D:\\only'); " +
            "$t | Add-Member -NotePropertyName extraField -NotePropertyValue 'keep me'; " +
            $"Save-PmTask -Root '{b.Root}' -Task $t");
        Assert.False(Json.HasBom(b.Store.PathOf("XR-PS")));
        var cs = b.Store.Load("XR-PS")!;
        Assert.Equal(("pending", "mail", "腳本寫的", "XY99999903", "th2"), (cs.Status, cs.Source, cs.Title, cs.Ticket, cs.Mail!.ThreadId));
        Assert.Equal([@"D:\only"], cs.CwdCandidates);   // a one-element array stays an array
        Assert.Null(cs.Session);
        cs.Status = "active";
        b.Store.Save(cs);
        var again = Json.Obj(string.Join("\n", Pwsh("-Command", LoadPrelude +
            $"Get-PmTask -Root '{b.Root}' -Id XR-PS | ConvertTo-Json -Depth 5 -Compress")));
        Assert.Equal("keep me", (string)again["extraField"]!);
        Assert.Equal("active", (string)again["status"]!);
        Assert.Equal(["D:\\only"], again["cwdCandidates"]!.AsArray().Select(n => (string)n!).ToArray());
    }
}
