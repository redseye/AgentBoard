using Avalonia;
using Avalonia.Media;
using AgentBoard.Core;

namespace AgentBoard.App;

static class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any SynchronizationContext-reliant code before
    // AppMain is called: things aren't initialized yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        // First, before anything can start a child: started from a Claude Code session, the app must not pass that
        // session's markers on (through wt) to the sessions it opens, or they would save no transcript.
        ClaudeSessionMarkers.RemoveFromProcess();
        App.Options = AppOptions.Parse(args);
        var code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return App.ExitCode != 0 ? App.ExitCode : code;
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
        if (OperatingSystem.IsWindows())
        {
            // Traditional Chinese text: the Windows UI font for it, also as the fallback for any other font.
            builder = builder.With(new FontManagerOptions
            {
                DefaultFamilyName = "Microsoft JhengHei UI",
                FontFallbacks = [new FontFallback { FontFamily = new FontFamily("Microsoft JhengHei UI") }],
            });
        }
        return builder;
    }
}
