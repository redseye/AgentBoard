using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;

namespace AgentBoard.Core.Platform;

/// <summary>
/// "Is that session's process still there?" checks whose mechanics are OS-specific: a recorded pid plus start time
/// (Claude Code on Windows writes a FILETIME) and a lock file held open by a live process (agy). Only Windows is
/// implemented.
/// </summary>
public interface IProcessIdentity
{
    bool IsSupported { get; }

    /// <summary>
    /// True when <paramref name="pid"/> is a live process and, if <paramref name="recordedStart"/> parses, its start
    /// time matches it. An unparseable recorded start or an unreadable start time counts as a match.
    /// </summary>
    bool IsAlive(int pid, string recordedStart);

    /// <summary>
    /// True when another process holds the file open (the probe's exclusive open is refused); false when the file can
    /// be opened exclusively (it is closed again at once) or does not exist. The file is never written.
    /// </summary>
    bool IsLockHeld(string path);
}

/// <summary>Get-Process -Id plus the procStart check against pid reuse, and the exclusive-open lock probe.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsProcessIdentity : IProcessIdentity
{
    // Two seconds in FILETIME ticks (100 ns): how far procStart may be from the live process's start time.
    const long StartTimeTolerance = 20_000_000;
    const int ErrorSharingViolation = 32;
    const int ErrorLockViolation = 33;

    public bool IsSupported => true;

    public bool IsAlive(int pid, string recordedStart)
    {
        Process process;
        try { process = Process.GetProcessById(pid); }
        catch (Exception) { return false; }
        using (process)
        {
            // Guard against pid reuse: procStart is the process start time as FILETIME (100 ns ticks, UTC).
            if (!long.TryParse(recordedStart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expected)) return true;
            long start;
            try { start = process.StartTime.ToFileTimeUtc(); }
            catch (Exception) { return true; }
            return Math.Abs(start - expected) <= StartTimeTolerance;
        }
    }

    public bool IsLockHeld(string path)
    {
        try
        {
            // Read access, no sharing: refused while any other handle is open. Closed immediately on success.
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 1, FileOptions.None);
            return false;
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is ErrorSharingViolation or ErrorLockViolation)
        {
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>Placeholder for operating systems without an implementation yet.</summary>
public sealed class UnsupportedProcessIdentity : IProcessIdentity
{
    public bool IsSupported => false;

    public bool IsAlive(int pid, string recordedStart) =>
        throw new PlatformNotSupportedException("Checking recorded processes is not supported on this OS yet.");

    public bool IsLockHeld(string path) =>
        throw new PlatformNotSupportedException("Probing lock files is not supported on this OS yet.");
}
