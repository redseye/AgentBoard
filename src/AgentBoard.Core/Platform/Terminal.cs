using System.Diagnostics;
using System.Runtime.Versioning;

namespace AgentBoard.Core.Platform;

/// <summary>The PowerShell that runs a pane: PowerShell 7 (pwsh) or Windows PowerShell (powershell). Only the executable differs.</summary>
public enum PaneShell { Pwsh, WindowsPowerShell }

/// <summary>
/// One terminal pane: its title, its working folder, the command line the pane's shell runs, and which PowerShell runs
/// it. The shell wrapper that keeps the pane open is added by the terminal launcher, never by the caller.
/// </summary>
public sealed record PaneSpec(string Title, string Directory, string Command, PaneShell Shell = PaneShell.Pwsh);

/// <summary>
/// The "shell" setting: auto (pwsh when it is on PATH, otherwise powershell), pwsh or powershell. Resolve gives the
/// shell to use, or null when the chosen one (any, for auto) is not found; then nothing can be opened.
/// </summary>
public static class TerminalShell
{
    public const string Auto = "auto";
    public const string Pwsh = "pwsh";
    public const string WindowsPowerShell = "powershell";
    public static readonly IReadOnlyList<string> Choices = [Auto, Pwsh, WindowsPowerShell];

    public static string Normalize(string? setting) =>
        Choices.FirstOrDefault(c => string.Equals(c, (setting ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) ?? Auto;

    public static PaneShell? Resolve(string? setting, Func<string, bool>? onPath = null)
    {
        onPath ??= name => ExecutableLocator.FindOnPath(name) is not null;
        return Normalize(setting) switch
        {
            Pwsh => onPath(Pwsh) ? PaneShell.Pwsh : null,
            WindowsPowerShell => onPath(WindowsPowerShell) ? PaneShell.WindowsPowerShell : null,
            _ => onPath(Pwsh) ? PaneShell.Pwsh : onPath(WindowsPowerShell) ? PaneShell.WindowsPowerShell : null,
        };
    }
}

/// <summary>grid: up to 4 panes per tab (2x2); tabs: one tab per pane.</summary>
public enum PaneLayout { Grid, Tabs }

/// <summary>Opens terminal panes. Only Windows Terminal is implemented.</summary>
public interface ITerminalLauncher
{
    bool IsSupported { get; }

    /// <summary>The full command line that <see cref="Launch"/> starts, for display and dry runs (e.g. "wt nt ...").</summary>
    string Describe(IReadOnlyList<PaneSpec> panes, PaneLayout layout);

    void Launch(IReadOnlyList<PaneSpec> panes, PaneLayout layout);
}

/// <summary>The Windows Terminal (wt) command line for restoring and starting tasks, as pure string building.</summary>
public static class WindowsTerminalCommand
{
    /// <summary>
    /// One pane: --title "&lt;title&gt;" -d "&lt;dir&gt;" pwsh -NoLogo -NoExit -Command "&lt;command&gt;" (powershell instead
    /// of pwsh for Windows PowerShell; nothing else about the wrapper can change).
    /// </summary>
    public static string Pane(PaneSpec pane)
    {
        var title = pane.Title.Replace('"', '_').Replace(';', '_');
        // A trailing backslash would escape the closing quote of -d.
        var dir = pane.Directory.EndsWith('\\') ? pane.Directory + "." : pane.Directory;
        // Every pane must stay open (-NoExit). Windows Terminal is one process for all windows, and a pane
        // that exits while the remaining splits are still being applied crashed it on 2026-11-20, taking
        // every open session with it. Never make the pane command configurable or self-closing.
        var shell = pane.Shell == PaneShell.WindowsPowerShell ? "powershell" : "pwsh";
        return $"--title \"{title}\" -d \"{dir}\" {shell} -NoLogo -NoExit -Command \"{pane.Command}\"";
    }

    /// <summary>
    /// The single argument string handed to wt: segments joined by ' ; '. grid: new tab, vertical split, horizontal
    /// split, focus left and horizontal split, then a new tab every 4 panes. tabs: a new tab per pane.
    /// </summary>
    public static string Arguments(IReadOnlyList<PaneSpec> panes, PaneLayout layout)
    {
        var segments = new List<string>();
        for (var i = 0; i < panes.Count; i++)
        {
            var pane = Pane(panes[i]);
            if (layout == PaneLayout.Tabs || i % 4 == 0) segments.Add("nt " + pane);
            else if (i % 4 == 1) segments.Add("sp -V " + pane);
            else if (i % 4 == 2) segments.Add("sp -H " + pane);
            else
            {
                segments.Add("mf left");
                segments.Add("sp -H " + pane);
            }
        }
        return string.Join(" ; ", segments);
    }
}

/// <summary>
/// Starts wt the way "Start-Process wt -ArgumentList $string" does: ShellExecute with one argument string.
/// This path launches real Terminal windows; it is never exercised by the tests (dry runs use <see cref="DryRunTerminalLauncher"/>).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsTerminalLauncher : ITerminalLauncher
{
    public bool IsSupported => true;

    public string Describe(IReadOnlyList<PaneSpec> panes, PaneLayout layout) => "wt " + WindowsTerminalCommand.Arguments(panes, layout);

    public void Launch(IReadOnlyList<PaneSpec> panes, PaneLayout layout)
    {
        if (panes.Count == 0) return;
        var psi = new ProcessStartInfo("wt") { Arguments = WindowsTerminalCommand.Arguments(panes, layout), UseShellExecute = true };
        using var _ = Process.Start(psi);
    }
}

/// <summary>Describes like the real launcher but never starts anything; used for --dry-run and in tests.</summary>
public sealed class DryRunTerminalLauncher(ITerminalLauncher describer) : ITerminalLauncher
{
    public bool IsSupported => describer.IsSupported;

    public List<string> Described { get; } = [];

    public string Describe(IReadOnlyList<PaneSpec> panes, PaneLayout layout) => describer.Describe(panes, layout);

    public void Launch(IReadOnlyList<PaneSpec> panes, PaneLayout layout) => Described.Add(Describe(panes, layout));
}

/// <summary>Builds the Windows Terminal command without launching it; usable on any OS (tests, dry runs).</summary>
public sealed class WindowsTerminalDescriber : ITerminalLauncher
{
    public bool IsSupported => true;

    public string Describe(IReadOnlyList<PaneSpec> panes, PaneLayout layout) => "wt " + WindowsTerminalCommand.Arguments(panes, layout);

    public void Launch(IReadOnlyList<PaneSpec> panes, PaneLayout layout) =>
        throw new InvalidOperationException("This launcher only describes commands.");
}

/// <summary>Placeholder for operating systems without a terminal implementation yet.</summary>
public sealed class UnsupportedTerminalLauncher : ITerminalLauncher
{
    public bool IsSupported => false;

    public string Describe(IReadOnlyList<PaneSpec> panes, PaneLayout layout) => "";

    public void Launch(IReadOnlyList<PaneSpec> panes, PaneLayout layout) =>
        throw new PlatformNotSupportedException("Opening terminal panes is not supported on this OS yet.");
}

/// <summary>Picks the implementations for the current OS.</summary>
public static class PlatformServices
{
    public static IProcessIdentity CreateProcessIdentity() =>
        OperatingSystem.IsWindows() ? new WindowsProcessIdentity() : new UnsupportedProcessIdentity();

    public static IFolderOpener CreateFolderOpener() =>
        OperatingSystem.IsWindows() ? new ExplorerFolderOpener() : new UnsupportedFolderOpener();

    /// <summary>The real launcher, or a dry-run wrapper that only describes the command.</summary>
    public static ITerminalLauncher CreateTerminalLauncher(bool dryRun)
    {
        if (!OperatingSystem.IsWindows()) return new UnsupportedTerminalLauncher();
        return dryRun ? new DryRunTerminalLauncher(new WindowsTerminalDescriber()) : new WindowsTerminalLauncher();
    }
}
