using System.Globalization;
using System.Text.RegularExpressions;

namespace AgentBoard.Core;

/// <summary>
/// Tasks the user adds by hand (the add-task dialog): a pending task with source "manual", no mail and no session, and the
/// user's text in a top-level "description". The id is the ticket when one is given, otherwise T-yyyyMMddHHmmss.
/// An existing task is never overwritten.
/// </summary>
public static class ManualTasks
{
    public const string Source = "manual";
    public const string DefaultCategory = "OTHER";
    public const int MaxTicketLength = 40;

    // Error codes of Create (the UI turns them into text).
    public const string TitleRequired = "title-required";
    public const string BadTicket = "bad-ticket";
    public const string Exists = "task-exists";
    public const string CwdMissing = LaunchReasons.CwdMissing;

    // Any ticket format: letters, digits, '_' and '-'. The ticket becomes the file name, so Windows device names are
    // refused as well (a ticket found by the configured pattern must pass the same check).
    static readonly Regex TicketPattern = new("^[A-Za-z0-9_-]{1," + MaxTicketLength.ToString(CultureInfo.InvariantCulture) + "}$");
    static readonly Regex DeviceName = new("^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$", RegexOptions.IgnoreCase);

    public static bool IsValidTicket(string? ticket) => ticket is not null && TicketPattern.IsMatch(ticket) && !DeviceName.IsMatch(ticket);

    /// <summary>What the dialog collects; every field but the title may be empty.</summary>
    public sealed record Draft(string Title, string Ticket, string Category, string Brand, string Cwd, IReadOnlyList<string> CwdCandidates,
        string Description);

    /// <summary>The created task, or an error code; for <see cref="Exists"/> also the task that is in the way (null when its file does not parse).</summary>
    public sealed record Result(PmTask? Task, string? Error, PmTask? Existing = null, string? ExistingId = null);

    /// <summary>T- plus yyyyMMddHHmmss; -2, -3, ... appended while that file exists.</summary>
    public static string NewId(TaskStore store, DateTime now)
    {
        var id = "T-" + now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        if (!File.Exists(store.PathOf(id))) return id;
        for (var n = 2; ; n++)
        {
            var candidate = id + "-" + n.ToString(CultureInfo.InvariantCulture);
            if (!File.Exists(store.PathOf(candidate))) return candidate;
        }
    }

    /// <summary>The task a new ticket would clash with: one whose id is that ticket, else one that already carries it (case ignored).</summary>
    public static PmTask? FindConflict(IEnumerable<PmTask> tasks, string ticket)
    {
        if (ticket.Length == 0) return null;
        var list = tasks as IReadOnlyList<PmTask> ?? tasks.ToList();
        return list.FirstOrDefault(t => string.Equals(t.Id, ticket, StringComparison.OrdinalIgnoreCase))
            ?? list.FirstOrDefault(t => string.Equals(t.Ticket, ticket, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The category choices: those of the rules file, in its order, then OTHER (the only one without a file).</summary>
    public static List<string> CategoryChoices(RepoConfig config) => [.. config.Categories(), DefaultCategory];

    /// <summary>Validates the draft and writes the new pending task (never over an existing file).</summary>
    public static Result Create(TaskStore store, Draft draft, DateTime now)
    {
        var title = (draft.Title ?? "").Trim();
        var ticket = (draft.Ticket ?? "").Trim();
        var cwd = (draft.Cwd ?? "").Trim();
        if (title.Length == 0) return new Result(null, TitleRequired);
        if (ticket.Length > 0 && !IsValidTicket(ticket)) return new Result(null, BadTicket);
        if (cwd.Length > 0 && !Directory.Exists(cwd)) return new Result(null, CwdMissing);

        string id;
        if (ticket.Length > 0)
        {
            id = ticket;
            if (File.Exists(store.PathOf(id))) return new Result(null, Exists, store.Load(id), id);
            if (FindConflict(store.LoadAll(), ticket) is { } other) return new Result(null, Exists, other, other.Id);
        }
        else id = NewId(store, now);

        var task = PmTask.Create(id, Source, PmStatus.Pending);
        task.Ticket = ticket;
        task.Title = title;
        task.Category = (draft.Category ?? "").Trim() is { Length: > 0 } category ? category : DefaultCategory;
        task.Brand = (draft.Brand ?? "").Trim();
        task.Cwd = cwd;
        task.CreatedAt = PmTime.Format(now);
        task.CwdCandidates = draft.CwdCandidates.Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        task.Description = (draft.Description ?? "").ReplaceLineEndings("\n").Trim();
        try
        {
            store.SaveNew(task);
        }
        catch (IOException) when (File.Exists(store.PathOf(id)))
        {
            // Written by someone else between the check and the save: theirs stays.
            return new Result(null, Exists, store.Load(id), id);
        }
        return new Result(task, null);
    }
}
