namespace AgentBoard.Core;

/// <summary>
/// "Move to another group": a task's Mission folder Root\Mission\&lt;site&gt;\PRO&lt;n&gt; goes to another site folder (one that
/// exists, or a new one) under that folder's next free PRO number, and the task's site and mission follow. Nothing is left
/// half done: a folder that cannot be moved leaves the task as it was, and a task that cannot be saved gets its folder back.
/// Then the site line of INFO.TXT follows (when it is found as it was written), and the old site folder goes when it is empty.
/// </summary>
public static class MissionMover
{
    // Failure codes (the UI turns them into text); a file system failure is reported with its own one-line reason.
    public const string NoFolder = "mission-move-no-folder";
    public const string BadGroup = "mission-move-bad-group";
    public const string SameGroup = "mission-move-same-group";
    public const string SessionInside = "mission-move-session";

    /// <summary>
    /// The move that was made (in a dry run: that would be made): the site, the new mission and, for a working folder in the
    /// Mission folder, its new path (else null); or the <see cref="Failure"/>, and then nothing changed.
    /// </summary>
    public sealed record Outcome(string? Failure, string Site = "", string Mission = "", string? Cwd = null);

    public static Outcome Move(TaskStore store, PmTask task, string? group, TicketMatcher tickets, PromptFiles prompts, bool dryRun = false)
    {
        var root = store.Root;
        if (MissionFolders.FolderOf(root, task) is not { } from) return new(NoFolder);
        // The rule ResolveSite applies to a proposed name; a name it would not take is refused here instead of replaced.
        var name = (group ?? "").Trim();
        if (!MissionFolders.IsValidSiteName(name) || tickets.IsMatch(name)) return new(BadGroup);
        var oldSiteDir = Path.GetDirectoryName(from)!;
        var oldSite = Path.GetFileName(oldSiteDir);
        var site = MissionFolders.ExistingSites(root).FirstOrDefault(e => string.Equals(e, name, StringComparison.OrdinalIgnoreCase)) ?? name;
        if (string.Equals(site, oldSite, StringComparison.OrdinalIgnoreCase)) return new(SameGroup);
        // A working folder in the Mission folder moves with it; a recorded session there could not be resumed afterwards.
        var below = Below(task.Cwd, from);
        if (below is not null && task.HasSession) return new(SessionInside);

        // The numbering of a new folder: after the highest PRO<n>, never onto a folder that exists.
        var siteDir = Path.GetFullPath(Path.Combine(MissionFolders.MissionRoot(root), site));
        var number = MissionFolders.NextProNumber(siteDir);
        string to;
        while (Directory.Exists(to = Path.Combine(siteDir, "PRO" + number))) number++;
        var mission = MissionFolders.Relative(site, number);
        var cwd = below is null ? null : to + below;
        if (dryRun) return new(null, site, mission, cwd);

        var siteIsNew = !Directory.Exists(siteDir);
        try
        {
            Directory.CreateDirectory(siteDir);
            Directory.Move(from, to);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (siteIsNew) try { Directory.Delete(siteDir); } catch (Exception) { }
            return new(PmJson.ShortReason(ex));
        }
        try
        {
            var fresh = store.Load(task.Id) ?? throw new InvalidOperationException(LaunchReasons.UnknownTask);
            fresh.Site = site;
            fresh.Mission = mission;
            if (cwd is not null) fresh.Cwd = cwd;
            store.Save(fresh);
        }
        catch (Exception ex)
        {
            // The task still names the old place: the folder goes back there.
            try
            {
                Directory.Move(to, from);
                if (siteIsNew) Directory.Delete(siteDir);
            }
            catch (Exception) { }
            return new(ex.Message == LaunchReasons.UnknownTask ? LaunchReasons.UnknownTask : PmJson.ShortReason(ex));
        }
        task.Site = site;
        task.Mission = mission;
        if (cwd is not null) task.Cwd = cwd;

        MissionInfo.RewriteSite(Path.Combine(to, MissionFolders.InfoFileName), oldSite, site, LayoutFiles(prompts));
        try
        {
            if (!Directory.EnumerateFileSystemEntries(oldSiteDir).Any()) Directory.Delete(oldSiteDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new(null, site, mission, cwd);
    }

    /// <summary>Where <paramref name="cwd"/> is in <paramref name="folder"/>: "" for the folder itself, "\sub\dir" below it; null when outside.</summary>
    static string? Below(string cwd, string folder)
    {
        if (cwd.Trim().Length == 0) return null;
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwd)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (string.Equals(full, folder, StringComparison.OrdinalIgnoreCase)) return "";
        return full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full[folder.Length..] : null;
    }

    /// <summary>The INFO.TXT layouts a file may have been written with (to look for its site line or its messages): this run's, then every language's next to it.</summary>
    internal static IEnumerable<string> LayoutFiles(PromptFiles prompts) =>
        UiLanguage.Supported.Select(l => Path.Combine(Path.GetDirectoryName(prompts.Directory) ?? "", l, Path.GetFileName(prompts.MissionInfo)))
            .Prepend(prompts.MissionInfo).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists);
}
