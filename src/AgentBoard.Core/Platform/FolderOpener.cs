using System.Diagnostics;
using System.Runtime.Versioning;

namespace AgentBoard.Core.Platform;

/// <summary>Shows a folder in the system's file manager.</summary>
public interface IFolderOpener
{
    bool IsSupported { get; }

    /// <summary>Opens <paramref name="folder"/>, which must be an existing directory (a file is refused, never opened).</summary>
    void Open(string folder);

    /// <summary>
    /// The full path of <paramref name="folder"/> when it is an existing directory; null for an empty or invalid path,
    /// a missing folder or a file. Never throws; only such a path is ever handed to a file manager.
    /// </summary>
    static string? ExistingDirectory(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        try
        {
            var full = Path.GetFullPath(folder);
            return Directory.Exists(full) && !File.Exists(full) ? full : null;
        }
        catch (Exception) { return null; }
    }
}

/// <summary>Explorer, through ShellExecute of the folder itself.</summary>
[SupportedOSPlatform("windows")]
public sealed class ExplorerFolderOpener : IFolderOpener
{
    public bool IsSupported => true;

    public void Open(string folder)
    {
        // ShellExecute of a file would open (or run) it: only an existing directory is passed on, as the thing to open, with no arguments.
        var full = IFolderOpener.ExistingDirectory(folder) ?? throw new DirectoryNotFoundException(folder);
        using var _ = Process.Start(new ProcessStartInfo(Path.TrimEndingDirectorySeparator(full) + Path.DirectorySeparatorChar) { UseShellExecute = true });
    }
}

/// <summary>Placeholder for operating systems without a file-manager implementation yet.</summary>
public sealed class UnsupportedFolderOpener : IFolderOpener
{
    public bool IsSupported => false;

    public void Open(string folder) => throw new PlatformNotSupportedException("Opening folders is not supported on this OS yet.");
}
