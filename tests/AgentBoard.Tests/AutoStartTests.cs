using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using AgentBoard.App;
using AgentBoard.App.ViewModels;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.Tests;

/// <summary>settings.json "autoStartBrief": whether a started session gets the brief as its first prompt (off by default).</summary>
public class AutoStartSettingTests
{
    [Fact]
    public void Missing_file_or_field_means_off()
    {
        using var root = new TempRoot();
        Assert.False(AppSettings.Load(root.Path).Settings.AutoStartBrief);
        Assert.False(AppSettings.CreateDefault().AutoStartBrief);
        root.File(AppSettings.FileName, """{ "defaultTool": "claude" }""");
        Assert.False(AppSettings.Load(root.Path).Settings.AutoStartBrief);
        root.File(AppSettings.FileName, """{ "autoStartBrief": "true" }""");            // only a JSON true counts
        Assert.False(AppSettings.Load(root.Path).Settings.AutoStartBrief);
        root.File(AppSettings.FileName, "{ broken");
        var (broken, error) = AppSettings.Load(root.Path);
        Assert.NotNull(error);
        Assert.False(broken.AutoStartBrief);
    }

    [Fact]
    public void Save_and_load_round_trip_and_unknown_fields_survive()
    {
        using var root = new TempRoot();
        root.File(AppSettings.FileName, """
            { "futureTop": { "x": [1, 2] }, "defaultTool": "codex",
              "tools": { "claude": { "enabled": true, "executable": "", "extraArgs": "", "futureTool": "keep" }, "custom": { "enabled": false } } }
            """);
        var (s, error) = AppSettings.Load(root.Path);
        Assert.Null(error);
        Assert.False(s.AutoStartBrief);
        s.AutoStartBrief = true;
        s.For(ToolIds.Claude).ExtraArguments = "--model opus";
        s.Save(root.Path);

        var path = AppSettings.PathIn(root.Path);
        Assert.False(Json.HasBom(path));
        Assert.False(File.Exists(path + ".tmp"));
        var json = Json.Obj(File.ReadAllText(path));
        Assert.True((bool)json["autoStartBrief"]!);
        Assert.Equal(2, (int)json["futureTop"]!["x"]![1]!);
        Assert.Equal("keep", (string)json["tools"]!["claude"]!["futureTool"]!);
        Assert.Equal("--model opus", (string)json["tools"]!["claude"]!["extraArgs"]!);
        Assert.NotNull(json["tools"]!["custom"]);
        var (again, _) = AppSettings.Load(root.Path);
        Assert.True(again.AutoStartBrief);
        Assert.Equal(ToolIds.Codex, again.DefaultTool);

        again.AutoStartBrief = false;
        again.Save(root.Path);
        Assert.False((bool)Json.Obj(File.ReadAllText(path))["autoStartBrief"]!);
        Assert.Equal("keep", (string)Json.Obj(File.ReadAllText(path))["tools"]!["claude"]!["futureTool"]!);
    }

    [Fact]
    public void Invalid_tool_values_still_refuse_the_whole_save()
    {
        using var root = new TempRoot();
        var s = new AppSettings { AutoStartBrief = true };
        s.For(ToolIds.Codex).ExtraArguments = "a;b";
        Assert.Throws<InvalidOperationException>(() => s.Save(root.Path));
        Assert.False(File.Exists(AppSettings.PathIn(root.Path)));
    }
}

/// <summary>The start command in both modes, for each tool that can start a session.</summary>
public class AutoStartCommandTests
{
    const string Prompt = @"Read the task brief at D:\R\tasks\X.brief.md and follow it.";

    [Fact]
    public void Each_tool_starts_with_the_prompt_or_without_one()
    {
        using var home = new TempRoot();
        var providers = ProviderRegistry.CreateDefault(home.Path, new FakeProcessIdentity());
        var codexExe = new ToolSettings { Executable = @"C:\t\codex.exe", ExtraArguments = "-m o3" };
        var agyExe = new ToolSettings { Executable = @"C:\agy\agy.exe" };
        string Start(string tool, ToolSettings settings, string prompt, string id = "g-1") =>
            providers.Get(tool)!.BuildStartCommand(new NewSessionRequest(id, @"D:\R\tasks", prompt), settings).Value!;

        Assert.Equal($@"claude --add-dir D:\R\tasks --session-id g-1 '{Prompt}'", Start(ToolIds.Claude, new ToolSettings(), Prompt));
        Assert.Equal(@"claude --add-dir D:\R\tasks --session-id g-1", Start(ToolIds.Claude, new ToolSettings(), ""));
        Assert.Equal(@"claude --model opus --add-dir D:\R\tasks --session-id g-1", Start(ToolIds.Claude, new ToolSettings { ExtraArguments = "--model opus" }, ""));
        Assert.Equal($@"& 'C:\t\codex.exe' -m o3 '{Prompt}'", Start(ToolIds.Codex, codexExe, Prompt, ""));
        Assert.Equal(@"& 'C:\t\codex.exe' -m o3", Start(ToolIds.Codex, codexExe, "", ""));
        Assert.Equal(@"& 'C:\t\codex.exe'", Start(ToolIds.Codex, new ToolSettings { Executable = @"C:\t\codex.exe" }, "", ""));
        Assert.Equal($@"& 'C:\agy\agy.exe' -i '{Prompt}'", Start(ToolIds.Antigravity, agyExe, Prompt, ""));
        Assert.Equal(@"& 'C:\agy\agy.exe'", Start(ToolIds.Antigravity, agyExe, "", ""));
        Assert.Equal(@"& 'C:\agy\agy.exe' --flag", Start(ToolIds.Antigravity, new ToolSettings { Executable = @"C:\agy\agy.exe", ExtraArguments = "--flag" }, "", ""));
    }

    [Theory]
    [InlineData(ToolIds.Claude, true)]
    [InlineData(ToolIds.Claude, false)]
    [InlineData(ToolIds.Codex, true)]
    [InlineData(ToolIds.Codex, false)]
    [InlineData(ToolIds.Antigravity, true)]
    [InlineData(ToolIds.Antigravity, false)]
    public void The_planner_follows_the_setting(string tool, bool autoStart)
    {
        using var root = new TempRoot();
        var store = new TaskStore(root.Path);
        var work = root.Dir("work");
        var t = PmTask.Create("QA00000699", "mail", "pending");
        t.Cwd = work;
        store.Save(t);
        var settings = new AppSettings { AutoStartBrief = autoStart };
        settings.For(ToolIds.Codex).Executable = @"C:\t\codex.exe";
        settings.For(ToolIds.Antigravity).Executable = @"C:\agy\agy.exe";
        var provider = ProviderRegistry.CreateDefault(root.Path, new FakeProcessIdentity()).Get(tool)!;

        var plan = StartTaskPlanner.Plan(store, t.Id, null, provider, settings, "brief {{ticket}}", new WindowsTerminalDescriber(), "g-9");

        Assert.Null(plan.Error);
        Assert.Equal(autoStart, plan.AutoStart);
        var tasks = Path.Combine(root.Path, "tasks");
        var prompt = $"'Read the task brief at {tasks}\\QA00000699.brief.md and follow it.'";
        var tail = autoStart ? " " + (tool == ToolIds.Antigravity ? "-i " : "") + prompt : "";
        var command = tool switch
        {
            ToolIds.Claude => $"claude --add-dir {tasks} --session-id g-9{tail}",
            ToolIds.Codex => $@"& 'C:\t\codex.exe'{tail}",
            _ => $@"& 'C:\agy\agy.exe'{tail}",
        };
        Assert.Equal($"wt nt --title \"QA00000699\" -d \"{work}\" pwsh -NoLogo -NoExit -Command \"{command}\"", plan.Command);
        Assert.Equal(tool == ToolIds.Claude ? "g-9" : "", plan.SessionId);       // only Claude takes a preset id, in both modes
        Assert.Equal("brief ", plan.Brief);
    }
}

/// <summary>The settings switch and the status after a start, at view-model level (the launcher only records; nothing opens).</summary>
public class AutoStartViewModelTests
{
    static MainViewModel Create(TempRoot root, bool dryRun, ITerminalLauncher terminal)
    {
        foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Prompts", "zh-TW"), "*.md"))
            root.File(Path.Combine("Prompts", Path.GetFileName(f)), File.ReadAllText(f, Encoding.UTF8));
        var home = root.Dir("home", ".claude");
        var providers = ProviderRegistry.CreateDefault(Path.GetDirectoryName(home)!, new FakeProcessIdentity());
        // pwsh is the shell found, whatever this machine's PATH holds.
        return new MainViewModel(new MainViewModel.Services(root.Path, dryRun, new TaskStore(root.Path), providers, terminal, new FakeRunner(),
            new PromptFiles(Path.Combine(root.Path, "Prompts")), ShellExists: name => name == "pwsh"), Strings.Load());
    }

    static void PendingTask(TempRoot root, string work)
    {
        var t = PmTask.Create("QA00000698", "mail", "pending");
        t.Ticket = "QA00000698";
        t.Title = "任務";
        t.Cwd = work;
        new TaskStore(root.Path).Save(t);
    }

    [Fact]
    public void The_switch_is_off_by_default_and_saved_with_the_settings()
    {
        using var root = new TempRoot();
        var vm = Create(root, true, new DryRunTerminalLauncher(new WindowsTerminalDescriber()));
        Assert.False(vm.AutoStartBrief);
        vm.AutoStartBrief = true;
        Assert.False(File.Exists(AppSettings.PathIn(root.Path)));              // nothing is written until 儲存設定
        vm.SaveSettingsCommand.Execute(null);
        Assert.True((bool)Json.Obj(File.ReadAllText(AppSettings.PathIn(root.Path)))["autoStartBrief"]!);
        Assert.True(Create(root, true, new DryRunTerminalLauncher(new WindowsTerminalDescriber())).AutoStartBrief);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Start_and_open_says_whether_the_session_waits_and_writes_the_brief_either_way(bool autoStart)
    {
        using var root = new TempRoot();
        var work = root.Dir("work");
        PendingTask(root, work);
        if (autoStart) new AppSettings { AutoStartBrief = true }.Save(root.Path);
        // Not a dry run, but this launcher only records the command: nothing is started.
        var terminal = new DryRunTerminalLauncher(new WindowsTerminalDescriber());
        var vm = Create(root, false, terminal);
        vm.SelectedTab = 1;
        vm.SelectById("pending", "QA00000698");

        await vm.StartAndOpenCommand.ExecuteAsync(null);

        var described = Assert.Single(terminal.Described);
        Assert.Equal(autoStart, described.Contains("Read the task brief", StringComparison.Ordinal));
        Assert.Matches(new Regex(@"--session-id [0-9a-f-]{36}" + (autoStart ? " '" : "\"$")), described);
        Assert.True(File.Exists(Path.Combine(root.Path, "tasks", "QA00000698.brief.md")));
        var task = new TaskStore(root.Path).Load("QA00000698")!;
        Assert.Equal("active", task.Status);                                       // the preset id makes it active in both modes
        Assert.Equal(autoStart ? "已開啟 1 個新的工作階段" : @"已開啟 1 個新的工作階段；新的工作階段會等您下指令，任務說明在 tasks\<任務編號>.brief.md", vm.StatusText);
    }

    [Fact]
    public async Task A_dry_run_of_start_and_open_shows_the_command_without_the_brief_prompt_and_changes_nothing()
    {
        using var root = new TempRoot();
        var work = root.Dir("work");
        PendingTask(root, work);
        var before = File.ReadAllText(new TaskStore(root.Path).PathOf("QA00000698"));
        var vm = Create(root, true, new DryRunTerminalLauncher(new WindowsTerminalDescriber()));
        vm.SelectById("pending", "QA00000698");
        await vm.StartAndOpenCommand.ExecuteAsync(null);
        Assert.Equal("試跑完成：會重新開啟 0 個、開啟 1 個新的工作階段（沒有真的開啟，任務也沒有變更）", vm.StatusText);
        Assert.EndsWith("\"", vm.PendingCommand);
        Assert.DoesNotContain("Read the task brief", vm.PendingCommand);
        Assert.Equal(before, File.ReadAllText(new TaskStore(root.Path).PathOf("QA00000698")));
        Assert.False(File.Exists(Path.Combine(root.Path, "tasks", "QA00000698.brief.md")));
    }
}
