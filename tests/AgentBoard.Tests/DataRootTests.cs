using AgentBoard.Core;

namespace AgentBoard.Tests;

/// <summary>The data root: --root, then the per-user app-config.json, then the legacy walk-up; nothing is written.</summary>
public class RootResolutionTests
{
    [Fact]
    public void Precedence_is_command_line_then_user_config_then_legacy()
    {
        using var t = new TempRoot();
        var legacy = t.Dir("legacy");
        t.File(@"legacy\repo-config.json", "{}");
        var exe = t.Dir("legacy", "publish");
        var configured = t.Dir("configured");
        var explicitRoot = t.Dir("explicit");

        Assert.Equal(new RootResolution(explicitRoot, RootSource.CommandLine), RootLocator.Locate(explicitRoot, configured, exe));
        Assert.Equal(new RootResolution(configured, RootSource.UserConfig), RootLocator.Locate(null, configured, exe));
        Assert.Equal(new RootResolution(legacy, RootSource.Legacy), RootLocator.Locate(null, "", exe));
        Assert.Equal(new RootResolution(null, RootSource.None), RootLocator.Locate(null, null, t.Dir("elsewhere")));

        // A named folder that does not exist is an error of its own step, never a reason to use another root.
        var gone = Path.Combine(t.Path, "gone");
        Assert.Equal(new RootResolution(null, RootSource.CommandLine, gone), RootLocator.Locate(gone, configured, exe));
        Assert.Equal(new RootResolution(null, RootSource.UserConfig, gone), RootLocator.Locate(null, gone, exe));
        Assert.Equal(legacy, RootLocator.Resolve(null, exe));                 // the old entry point still walks up
        Assert.Equal(new[] { "configured", "explicit", "legacy", "elsewhere" }.Order(), Directory.GetDirectories(t.Path).Select(d => Path.GetFileName(d)!).Order());
    }

    [Fact]
    public void The_user_config_is_read_without_creating_it_and_keeps_unknown_fields_when_saved()
    {
        using var t = new TempRoot();
        var profile = Path.Combine(t.Path, "profile");
        var (fresh, error) = AppConfig.Load(profile);
        Assert.Null(error);
        Assert.Equal(("", UiLanguage.System), (fresh.DataRoot, fresh.Language));
        Assert.False(Directory.Exists(profile));                              // reading never creates anything

        t.File(@"profile\app-config.json", """{ "dataRoot": " D:\\data ", "language": "EN", "future": [1, 2] }""");
        var (cfg, _) = AppConfig.Load(profile);
        Assert.Equal((@"D:\data", UiLanguage.English), (cfg.DataRoot, cfg.Language));
        cfg.Language = "zh-tw";
        cfg.Save(profile);
        var json = Json.Obj(File.ReadAllText(AppConfig.PathIn(profile)));
        Assert.Equal(("zh-TW", @"D:\data", 2), ((string)json["language"]!, (string)json["dataRoot"]!, (int)json["future"]![1]!));
        Assert.False(Json.HasBom(AppConfig.PathIn(profile)));

        t.File(@"profile\app-config.json", "{ broken");
        var (broken, why) = AppConfig.Load(profile);
        Assert.NotNull(why);
        Assert.Equal(UiLanguage.System, broken.Language);
    }
}

/// <summary>AGENTBOARD_PROFILE_DIR moves the per-user folder (tests and screenshots never touch the real profile).</summary>
[Collection(nameof(ProcessEnvironment))]
public class ProfileDirectoryTests
{
    [Fact]
    public void The_override_variable_wins_over_appdata()
    {
        var saved = Environment.GetEnvironmentVariable(AppIdentity.ProfileDirVariable);
        try
        {
            Environment.SetEnvironmentVariable(AppIdentity.ProfileDirVariable, null);
            Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AgentBoard"), AppConfig.ProfileDirectory());
            Environment.SetEnvironmentVariable(AppIdentity.ProfileDirVariable, @"C:\scratch\profile");
            Assert.Equal(@"C:\scratch\profile", AppConfig.ProfileDirectory());
        }
        finally { Environment.SetEnvironmentVariable(AppIdentity.ProfileDirVariable, saved); }
    }
}

/// <summary>The live tests refuse any data root that is not an explicitly marked scratch copy.</summary>
public class LiveRootGuardTests
{
    [Fact]
    public void Only_a_marked_scratch_copy_under_temp_is_accepted()
    {
        using var t = new TempRoot();
        // A copy that looks exactly like a root in use: config, tasks, records, settings, the shortcut.
        var copy = t.Dir("data-copy");
        t.File(@"data-copy\repo-config.json", "{}");
        t.File(@"data-copy\tasks\QA00000001.json", """{ "id": "QA00000001", "status": "pending" }""");
        t.File(@"data-copy\records\claude-sessions_20261120_1620.json", """{ "sessions": [] }""");
        t.File(@"data-copy\settings.json", "{}");
        Assert.Contains("marker", LiveRootGuard.Refusal(copy, configuredRoot: ""));
        t.File(@"data-copy\shortcut.lnk", "");
        LiveRootGuard.Mark(copy);
        Assert.Contains("checkout or an installation", LiveRootGuard.Refusal(copy, configuredRoot: ""));
        File.Delete(Path.Combine(copy, "shortcut.lnk"));
        Assert.Null(LiveRootGuard.Refusal(copy, configuredRoot: ""));

        var wrong = t.Dir("wrong-marker");
        t.File(@"wrong-marker\" + LiveRootGuard.MarkerFile, "yes");
        Assert.Contains("marker", LiveRootGuard.Refusal(wrong, configuredRoot: ""));

        var checkout = t.Dir("checkout");
        LiveRootGuard.Mark(checkout);
        t.Dir("checkout", "src");
        Assert.Contains("checkout", LiveRootGuard.Refusal(checkout, configuredRoot: ""));

        Assert.Contains("not under the temp folder", LiveRootGuard.Refusal(copy, tempBase: t.Dir("other-temp"), configuredRoot: ""));
        Assert.Contains("app-config.json", LiveRootGuard.Refusal(copy, configuredRoot: copy + "\\"));
        Assert.Contains("does not exist", LiveRootGuard.Refusal(Path.Combine(t.Path, "missing"), configuredRoot: ""));
        Assert.NotNull(LiveRootGuard.Refusal("\0bad", configuredRoot: ""));
        // The installation this repository lives in is never accepted (no marker, not under temp, a checkout).
        Assert.NotNull(LiveRootGuard.Refusal(Repo.Root));
    }
}
