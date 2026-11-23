namespace AgentBoard.Core.Platform;

/// <summary>Finds an executable on PATH (with PATHEXT on Windows), as a shell would.</summary>
public static class ExecutableLocator
{
    public static string? FindOnPath(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries)
            : [];
        foreach (var dir in path.Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var folder = dir.Trim().Trim('"');
            if (folder.Length == 0) continue;
            foreach (var ext in extensions)
            {
                var candidate = System.IO.Path.Combine(folder, name + ext.ToLowerInvariant());
                if (File.Exists(candidate)) return candidate;
            }
            if (!OperatingSystem.IsWindows())
            {
                var plain = System.IO.Path.Combine(folder, name);
                if (File.Exists(plain)) return plain;
            }
        }
        return null;
    }
}
