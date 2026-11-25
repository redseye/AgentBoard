using System.Text;
using System.Text.RegularExpressions;
using AgentBoard.Core;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>"Move to another group": the folder, the task record, INFO.TXT and the old group, on temp folders only.</summary>
public class MissionMoveTests
{
    static readonly PromptFiles Prompts = new(TestPrompts.Dir());
    static readonly string[] Layouts = [Path.Combine(TestPrompts.Dir("zh-TW"), "mission-info.json"), Path.Combine(TestPrompts.Dir("en"), "mission-info.json")];

    sealed class Fixture : IDisposable
    {
        public readonly TempRoot Root = new();
        public readonly TaskStore Store;

        public Fixture() => Store = new TaskStore(Root.Path);

        /// <summary>A task whose Mission folder is <paramref name="mission"/> (made, with INFO.TXT as the builder writes it).</summary>
        public PmTask Task(string id, string mission, string cwd = "", string? session = null)
        {
            var site = mission.Split('\\')[1];
            var dir = Root.Dir(mission.Split('\\'));
            var header = new Dictionary<string, string>
            {
                ["ticket"] = id, ["subject"] = "主旨", ["from"] = "a@example.com", ["date"] = "2026-11-20", ["threadId"] = "th-" + id, ["site"] = site,
                ["createdAt"] = "2026-11-20 10:00:00",
            };
            MissionInfo.Write(Path.Combine(dir, MissionFolders.InfoFileName), MissionInfo.Build(MissionInfoTests.Layout(), header, "# 規格",
                [new ThreadMessage("m1", "a@example.com", "2026-11-20", "主旨", "第一行\n第二行", [])], [], 0, []));
            File.WriteAllText(Path.Combine(dir, "a.txt"), "attachment");
            var t = PmTask.Create(id, "mail", "active");
            t.Ticket = id;
            t.Title = "任務 " + id;
            t.Site = site;
            t.Mission = mission;
            t.Cwd = cwd;
            if (session is not null) t.Session = TaskSession.Create(session, "n", "2026-11-20 10:00", "idle", "", ToolIds.Claude);
            Store.Save(t);
            return t;
        }

        public string Full(string relative) => Path.Combine(Root.Path, relative);

        public MissionMover.Outcome Move(string id, string? group, bool dryRun = false) =>
            MissionMover.Move(Store, Store.Load(id)!, group, TestRules.Tickets, Prompts, dryRun);

        public void Dispose() => Root.Dispose();
    }

    [Fact]
    public void The_folder_takes_the_next_free_number_of_the_group_in_its_spelling_and_the_task_follows()
    {
        using var f = new Fixture();
        f.Task("QA00000901", @"Mission\WEB_ACM\PRO1");
        f.Root.File(@"Mission\BATCH\PRO1\keep.txt", "one");
        f.Root.File(@"Mission\BATCH\pro4\keep.txt", "four");                    // any case counts for the numbering
        var info = File.ReadAllBytes(f.Full(@"Mission\WEB_ACM\PRO1\INFO.TXT"));

        var outcome = f.Move("QA00000901", " batch ");

        Assert.Equal(new MissionMover.Outcome(null, "BATCH", @"Mission\BATCH\PRO5"), outcome);
        Assert.Equal(["INFO.TXT", "a.txt"], Directory.GetFiles(f.Full(@"Mission\BATCH\PRO5")).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal).ToArray());
        Assert.False(Directory.Exists(f.Full(@"Mission\WEB_ACM")));             // empty after the move: removed
        Assert.Equal("one", File.ReadAllText(f.Full(@"Mission\BATCH\PRO1\keep.txt")));
        Assert.Equal("four", File.ReadAllText(f.Full(@"Mission\BATCH\pro4\keep.txt")));
        var t = f.Store.Load("QA00000901")!;
        Assert.Equal(("BATCH", @"Mission\BATCH\PRO5", f.Full(@"Mission\BATCH\PRO5")), (t.Site, t.Mission, MissionFolders.FolderOf(f.Root.Path, t)));
        // INFO.TXT: only the site line changed; the BOM and the CRLF line ends are as they were.
        var expected = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(info).Replace("\r\n站台：WEB_ACM\r\n", "\r\n站台：BATCH\r\n"));
        Assert.Equal(expected, File.ReadAllBytes(f.Full(@"Mission\BATCH\PRO5\INFO.TXT")));
        Assert.True(Json.HasBom(f.Full(@"Mission\BATCH\PRO5\INFO.TXT")));
    }

    [Theory]
    [InlineData("", MissionMover.BadGroup)]
    [InlineData("   ", MissionMover.BadGroup)]
    [InlineData("WEB ACM", MissionMover.BadGroup)]
    [InlineData(@"..\BATCH", MissionMover.BadGroup)]
    [InlineData("WEB/ACM", MissionMover.BadGroup)]
    [InlineData("CON", MissionMover.BadGroup)]
    [InlineData("站台", MissionMover.BadGroup)]
    [InlineData("A12345678901234567890123456789012345678901", MissionMover.BadGroup)]   // 42 characters
    [InlineData("WEB_AB00000001", MissionMover.BadGroup)]                              // holds a ticket number
    [InlineData("web_acm", MissionMover.SameGroup)]
    [InlineData(null, MissionMover.BadGroup)]
    public void Invalid_names_and_the_current_group_are_refused_and_nothing_changes(string? group, string failure)
    {
        using var f = new Fixture();
        f.Task("QA00000902", @"Mission\WEB_ACM\PRO1");
        var file = File.ReadAllBytes(f.Store.PathOf("QA00000902"));

        Assert.Equal(failure, f.Move("QA00000902", group).Failure);

        Assert.Equal(file, File.ReadAllBytes(f.Store.PathOf("QA00000902")));
        Assert.Equal(["WEB_ACM"], Directory.GetDirectories(f.Full("Mission")).Select(d => Path.GetFileName(d)!).ToArray());
        Assert.True(File.Exists(f.Full(@"Mission\WEB_ACM\PRO1\INFO.TXT")));
    }

    [Fact]
    public void A_task_without_an_existing_folder_has_nothing_to_move()
    {
        using var f = new Fixture();
        f.Task("QA00000903", @"Mission\WEB_ACM\PRO1");
        Directory.Delete(f.Full(@"Mission\WEB_ACM\PRO1"), recursive: true);
        Assert.Equal(MissionMover.NoFolder, f.Move("QA00000903", "BATCH").Failure);
        Assert.False(Directory.Exists(f.Full(@"Mission\BATCH")));
    }

    [Fact]
    public void A_new_group_is_made_and_an_old_group_that_still_holds_folders_stays()
    {
        using var f = new Fixture();
        f.Task("QA00000904", @"Mission\WEB_ACM\PRO2");
        f.Root.File(@"Mission\WEB_ACM\PRO1\keep.txt", "other task");

        Assert.Equal(new MissionMover.Outcome(null, "PORTAL_GLX", @"Mission\PORTAL_GLX\PRO1"), f.Move("QA00000904", "PORTAL_GLX"));

        Assert.True(File.Exists(f.Full(@"Mission\PORTAL_GLX\PRO1\INFO.TXT")));
        Assert.Equal(["PRO1"], Directory.GetDirectories(f.Full(@"Mission\WEB_ACM")).Select(d => Path.GetFileName(d)!).ToArray());
    }

    [Fact]
    public void A_folder_that_cannot_be_moved_leaves_the_task_as_it_was()
    {
        using var f = new Fixture();
        f.Task("QA00000905", @"Mission\WEB_ACM\PRO1");
        var file = File.ReadAllBytes(f.Store.PathOf("QA00000905"));
        MissionMover.Outcome outcome;
        // A file open in the folder (an editor, a viewer): Windows refuses to move the folder.
        using (File.Open(f.Full(@"Mission\WEB_ACM\PRO1\a.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            outcome = f.Move("QA00000905", "PORTAL");

        Assert.NotNull(outcome.Failure);
        Assert.Equal(file, File.ReadAllBytes(f.Store.PathOf("QA00000905")));
        Assert.True(File.Exists(f.Full(@"Mission\WEB_ACM\PRO1\INFO.TXT")));
        Assert.False(Directory.Exists(f.Full(@"Mission\PORTAL")));             // the new group it made is gone again
    }

    [Fact]
    public void A_task_that_cannot_be_saved_gets_its_folder_back()
    {
        using var f = new Fixture();
        f.Task("QA00000906", @"Mission\WEB_ACM\PRO1");
        var file = File.ReadAllBytes(f.Store.PathOf("QA00000906"));
        // The store writes a temp file next to the task file first: a folder in its way makes the save fail.
        Directory.CreateDirectory(f.Store.PathOf("QA00000906") + ".tmp");

        var outcome = f.Move("QA00000906", "PORTAL");

        Assert.NotNull(outcome.Failure);
        Assert.Equal(file, File.ReadAllBytes(f.Store.PathOf("QA00000906")));
        Assert.True(File.Exists(f.Full(@"Mission\WEB_ACM\PRO1\INFO.TXT")));
        Assert.Equal(["WEB_ACM"], Directory.GetDirectories(f.Full("Mission")).Select(d => Path.GetFileName(d)!).ToArray());
    }

    [Fact]
    public void A_working_folder_in_the_mission_folder_follows_it_when_the_task_has_no_session()
    {
        using var f = new Fixture();
        f.Task("QA00000907", @"Mission\WEB_ACM\PRO1");
        var src = f.Root.Dir("Mission", "WEB_ACM", "PRO1", "src");
        var t = f.Store.Load("QA00000907")!;
        t.Cwd = src;
        f.Store.Save(t);
        f.Task("QA00000908", @"Mission\WEB_ACM\PRO2", cwd: f.Full(@"Mission\WEB_ACM\PRO2\"));   // the folder itself

        Assert.Equal(f.Full(@"Mission\BATCH\PRO1\src"), f.Move("QA00000907", "BATCH").Cwd);
        Assert.Equal(f.Full(@"Mission\BATCH\PRO2"), f.Move("QA00000908", "BATCH").Cwd);

        Assert.Equal(f.Full(@"Mission\BATCH\PRO1\src"), f.Store.Load("QA00000907")!.Cwd);
        Assert.Equal(f.Full(@"Mission\BATCH\PRO2"), f.Store.Load("QA00000908")!.Cwd);
        Assert.True(Directory.Exists(f.Full(@"Mission\BATCH\PRO1\src")));
    }

    [Fact]
    public void A_session_working_in_the_mission_folder_refuses_the_move_and_one_working_elsewhere_does_not()
    {
        using var f = new Fixture();
        var work = f.Root.Dir("work");
        f.Task("QA00000909", @"Mission\WEB_ACM\PRO1", cwd: f.Full(@"Mission\WEB_ACM\PRO1"), session: "s-909");
        f.Task("QA00000910", @"Mission\WEB_ACM\PRO2", cwd: work, session: "s-910");
        var file = File.ReadAllBytes(f.Store.PathOf("QA00000909"));

        Assert.Equal(MissionMover.SessionInside, f.Move("QA00000909", "BATCH").Failure);
        Assert.Equal(file, File.ReadAllBytes(f.Store.PathOf("QA00000909")));
        Assert.True(Directory.Exists(f.Full(@"Mission\WEB_ACM\PRO1")));

        Assert.Equal(new MissionMover.Outcome(null, "BATCH", @"Mission\BATCH\PRO1"), f.Move("QA00000910", "BATCH"));
        Assert.Equal((work, "s-910"), (f.Store.Load("QA00000910")!.Cwd, f.Store.Load("QA00000910")!.Session!.SessionId));
        Assert.True(Directory.Exists(f.Full(@"Mission\WEB_ACM")));             // PRO1 is still there
    }

    [Fact]
    public void A_dry_run_names_the_move_and_touches_nothing()
    {
        using var f = new Fixture();
        f.Task("QA00000911", @"Mission\WEB_ACM\PRO1", cwd: "");
        var t = f.Store.Load("QA00000911")!;
        t.Cwd = f.Root.Dir("Mission", "WEB_ACM", "PRO1", "src");
        f.Store.Save(t);
        var file = File.ReadAllBytes(f.Store.PathOf("QA00000911"));
        var info = File.ReadAllBytes(f.Full(@"Mission\WEB_ACM\PRO1\INFO.TXT"));

        Assert.Equal(new MissionMover.Outcome(null, "PORTAL", @"Mission\PORTAL\PRO1", f.Full(@"Mission\PORTAL\PRO1\src")), f.Move("QA00000911", "PORTAL", dryRun: true));

        Assert.Equal(file, File.ReadAllBytes(f.Store.PathOf("QA00000911")));
        Assert.Equal(info, File.ReadAllBytes(f.Full(@"Mission\WEB_ACM\PRO1\INFO.TXT")));
        Assert.Equal(["WEB_ACM"], Directory.GetDirectories(f.Full("Mission")).Select(d => Path.GetFileName(d)!).ToArray());
    }

    [Fact]
    public void The_site_line_of_info_changes_only_when_it_is_found_once_as_written()
    {
        using var root = new TempRoot();
        string Write(string name, byte[] bytes)
        {
            var p = Path.Combine(root.Path, name);
            File.WriteAllBytes(p, bytes);
            return p;
        }
        static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

        // No BOM and LF line ends (someone saved it again): kept that way.
        var plain = Write("plain.txt", Utf8("單號：QA00000912\n站台：WEB_ACM\n本文\n"));
        Assert.True(MissionInfo.RewriteSite(plain, "WEB_ACM", "BATCH", Layouts));
        Assert.Equal(Utf8("單號：QA00000912\n站台：BATCH\n本文\n"), File.ReadAllBytes(plain));

        // Written in English (the other language's layout): found too; the BOM stays.
        var english = Write("english.txt", [0xEF, 0xBB, 0xBF, .. Utf8("Ticket: QA00000912\r\nSite: WEB_ACM\r\n")]);
        Assert.True(MissionInfo.RewriteSite(english, "WEB_ACM", "BATCH", Layouts));
        Assert.Equal([0xEF, 0xBB, 0xBF, .. Utf8("Ticket: QA00000912\r\nSite: BATCH\r\n")], File.ReadAllBytes(english));

        // Left alone: the line twice, no such line, another old value, text that is not UTF-8.
        foreach (var bytes in new[]
        {
            Utf8("站台：WEB_ACM\r\n站台：WEB_ACM\r\n"),
            Utf8("站台 WEB_ACM\r\n"),
            Utf8("站台：BATCH\r\n"),
            [0xAF, 0xB8, 0xA5, 0x78, 0x0D, 0x0A, 0xFF],
        })
        {
            var p = Write("alone.txt", bytes);
            Assert.False(MissionInfo.RewriteSite(p, "WEB_ACM", "BATCH", Layouts));
            Assert.Equal(bytes, File.ReadAllBytes(p));
        }
        Assert.False(File.Exists(Path.Combine(root.Path, "alone.txt.tmp")));
        Assert.False(MissionInfo.RewriteSite(Path.Combine(root.Path, "missing.txt"), "WEB_ACM", "BATCH", Layouts));
    }

    [Fact]
    public void The_mission_box_offers_the_move_with_a_group_box_move_and_cancel()
    {
        var box = File.ReadAllText(Path.Combine(Repo.App, "Views", "MissionBoxView.axaml"));
        var start = Regex.Match(box, @"<Button\b[^>]*StartMoveMissionCommand[^>]*>").Value;
        Assert.Contains("CommandParameter=\"{Binding}\"", start);
        Assert.Contains("IsVisible=\"{Binding ShowMoveButton}\"", start);
        Assert.Contains("CanMoveMission}\"", start);
        var editor = Regex.Match(box, @"<Grid\b[^>]*IsVisible=""\{Binding IsMoving, FallbackValue=False\}"">.*?</Grid>", RegexOptions.Singleline).Value;
        Assert.Contains("ItemsSource=\"{Binding $parent[Window].((vm:MainViewModel)DataContext).MoveGroupChoices}\"", editor);
        Assert.Contains("Text=\"{Binding $parent[Window].((vm:MainViewModel)DataContext).MoveGroupText, Mode=TwoWay}\"", editor);
        Assert.Contains("MoveMissionCommand}\"", editor);
        Assert.Contains("CancelMoveMissionCommand}\"", editor);
    }
}
