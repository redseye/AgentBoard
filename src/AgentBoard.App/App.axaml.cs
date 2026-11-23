using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using AgentBoard.App.ViewModels;
using AgentBoard.App.Views;
using AgentBoard.Core;
using AgentBoard.Core.Platform;
using AgentBoard.Core.Providers;

namespace AgentBoard.App;

public partial class App : Application
{
    public static AppOptions Options { get; set; } = AppOptions.Parse([]);

    /// <summary>Non-zero when the app exits because of bad arguments or a missing root.</summary>
    public static int ExitCode { get; set; }

    public override void Initialize()
    {
        // The UI language must be known before any XAML ({l:Tr key}) is loaded; App.axaml has no texts itself.
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The per-user file is only read here; it is written only when the user changes a setting it holds.
            var profileDir = AppConfig.ProfileDirectory();
            var (config, _) = AppConfig.Load(profileDir);
            var language = UiLanguage.Resolve(config.Language, CultureInfo.CurrentUICulture);
            var strings = Strings.Load(language);
            Strings.Current = strings;

            var options = Options;
            if (options.Theme is { } theme) RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
            var resolution = options.Error is null ? RootLocator.Locate(options.Root, config.DataRoot, AppContext.BaseDirectory) : null;
            // First run (no data folder anywhere), or the folder in app-config.json is gone: the setup wizard instead of an
            // error. A bad --root and the self-tests keep the error window; --screenshot takes a picture of the wizard and exits.
            if (resolution is { Root: null, Source: RootSource.None or RootSource.UserConfig } && options.SelfTest is null)
            {
                StartSetup(desktop, profileDir, new SetupChoices { Language = config.Language, DataRoot = resolution.MissingFolder ?? "" }, options);
                base.OnFrameworkInitializationCompleted();
                return;
            }
            string? error = options.Error is not null ? strings.Format("badArgs", strings.Format("args." + options.Error, options.ErrorDetail))
                : resolution!.Root is not null ? null
                : resolution.Source == RootSource.CommandLine ? strings.Format("badRootArg", options.Root)
                : resolution.Source == RootSource.UserConfig ? strings.Format("configRootMissing", resolution.MissingFolder, AppConfig.PathIn(profileDir))
                : strings.Get("noRoot");
            if (error is not null)
            {
                ExitCode = 2;
                Console.Error.WriteLine(error);
                desktop.MainWindow = new MessageWindow(strings.Get("title"), error, strings.Get("ok"));
            }
            else
            {
                var services = MainViewModel.Services.Create(resolution!.Root!, options.DryRun, AppContext.BaseDirectory, language, profileDir);
                // Screenshots: a canned connector state (and the sign-in it implies) instead of the real checks.
                if (options.MailState is { } canned) services = Canned(services, canned);
                // An unreadable app-config.json is shown by the board's file banner (with the profile folder button).
                var vm = new MainViewModel(services, strings);
                desktop.MainWindow = new MainWindow(vm, options);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The setup wizard as the first window. Cancel (or closing it) exits; Finish opens the board on the chosen data folder in
    /// the chosen language. The app shuts down only explicitly meanwhile, so closing the wizard does not end it before the board opens.
    /// </summary>
    static void StartSetup(IClassicDesktopStyleApplicationLifetime desktop, string profileDir, SetupChoices prefill, AppOptions options)
    {
        var providers = ProviderRegistry.CreateDefault(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), PlatformServices.CreateProcessIdentity(),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var setupServices = SetupViewModel.Services.Create(profileDir, providers);
        if (options.MailState is { } canned)
        {
            var mail = CannedMailState(canned);
            setupServices = setupServices with
            {
                CheckClaude = _ => Task.FromResult(SetupViewModel.Services.SignInOf(mail)),
                CheckConnector = (_, _, _) => Task.FromResult(mail),
            };
        }
        var vm = new SetupViewModel(setupServices, Strings.Current, prefill);
        var shutdownMode = desktop.ShutdownMode;
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new SetupWindow(vm);
        if (options.Screenshot is { } png)
        {
            // Test run: laid out off-screen like the board's screenshots, pictured, then cancelled (nothing is written).
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(-20000, -20000);
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.Opened += async (_, _) =>
            {
                await Task.Delay(800);
                try
                {
                    MainWindow.SaveScreenshot(window, png);
                    MainWindow.WriteOut("SCREENSHOT " + png);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Test hook failed: " + ex.Message);
                    ExitCode = 1;
                }
                vm.Cancel();
                window.Close();
            };
        }
        desktop.MainWindow = window;
        _ = OpenBoardAfterSetupAsync(desktop, vm, profileDir, options, shutdownMode);
    }

    static MainViewModel.Services Canned(MainViewModel.Services services, string state)
    {
        var mail = CannedMailState(state);
        return services with
        {
            MailCheck = (_, _, _) => Task.FromResult(mail),
            ClaudeCheck = (_, _) => Task.FromResult(SetupViewModel.Services.SignInOf(mail)),
        };
    }

    /// <summary>The connector state --mail-state names (screenshots only; nothing is run).</summary>
    internal static ConnectorStatus CannedMailState(string state) => new(state switch
    {
        "connected" => ConnectorState.Connected,
        "needs-auth" => ConnectorState.NeedsAuthorization,
        "not-found" => ConnectorState.ServerNotFound,
        "signed-out" => ConnectorState.NotSignedIn,
        "no-claude" => ConnectorState.ClaudeNotFound,
        _ => ConnectorState.Unknown,
    }, "claude.ai", "2.1.0", new DateTime(2026, 11, 23, 9, 30, 0), state == "unknown" ? "mcp: timeout" : null);

    static async Task OpenBoardAfterSetupAsync(IClassicDesktopStyleApplicationLifetime desktop, SetupViewModel vm, string profileDir, AppOptions options,
        ShutdownMode shutdownMode)
    {
        try
        {
            if (await vm.Result is not { } outcome)
            {
                desktop.Shutdown(ExitCode);
                return;
            }
            var language = UiLanguage.Resolve(outcome.Language, CultureInfo.CurrentUICulture);
            var strings = Strings.Load(language);
            Strings.Current = strings;   // before the board's XAML ({l:Tr key}) is loaded
            var services = MainViewModel.Services.Create(outcome.DataRoot, options.DryRun, AppContext.BaseDirectory, language, profileDir);
            var main = new MainWindow(new MainViewModel(services, strings), options);
            desktop.MainWindow = main;
            main.Show();
            desktop.ShutdownMode = shutdownMode;
        }
        catch (Exception ex)
        {
            ExitCode = 1;
            Console.Error.WriteLine(ex.Message);
            desktop.Shutdown(1);
        }
    }
}
