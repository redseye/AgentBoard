namespace AgentBoard.App;

/// <summary>
/// Command line: --root &lt;dir&gt;, --dry-run, --screenshot &lt;png&gt;, --tab active|pending|done|deleted|settings|records, --select &lt;taskId&gt;
/// (with --tab records: a record's file name),
/// --theme light|dark, --size &lt;W&gt;x&lt;H&gt; and --scroll-end (the page scrolled to its end; all three for screenshots), --dialog add-task|add-task-sample|confirm (only with
/// --screenshot: the screenshot is of that dialog instead of the main window; nothing is saved), --section general|start|tools|mail|categories
/// (the settings section shown), --mail-state connected|needs-auth|not-found|signed-out|no-claude|unknown (a canned connector check
/// instead of the real one, for screenshots; it also sets the Claude Code sign-in it implies, on the settings page, in the first-run
/// wizard and in the --dialog setup-&lt;step&gt; screenshots), --edit progress|next (only with --screenshot: the note editor of that
/// field is opened on the task selected on an active, done or deleted page, showing its current text; nothing is saved),
/// and the test hook --self-test open|start|activate|mail (only with --dry-run): runs that action through the same code as its button,
/// prints STATUS / COMMAND lines to stdout, takes the screenshot if asked, and exits. "open" is "Open selected" on the rows "Select
/// all closed" ticks; "start" is "Start and open" on the first two tasks to start (only the command is shown); "activate" is the
/// plain "Start" on them, which writes their new status even in a dry run, then shows them on Active: use "activate" on a scratch root
/// only. "mail" is "Fetch mail", which a dry run refuses: it only shows that nothing was fetched (no Claude call, nothing written).
/// </summary>
public sealed class AppOptions
{
    // The index of a tab is MainViewModel.SelectedTab ("records" and "deleted" came later, so they are last here but not in the rail).
    public static readonly string[] Tabs = ["active", "pending", "done", "settings", "records", "deleted"];
    public static readonly string[] Dialogs = ["add-task", "add-task-sample", "confirm", "unsaved", "setup-language", "setup-data", "setup-claude", "setup-tools",
        "setup-terminal", "setup-mail", "setup-ticket", "setup-categories", "setup-summary"];

    public string? Root { get; private set; }
    public bool DryRun { get; private set; }
    public string? Screenshot { get; private set; }
    public string Tab { get; private set; } = "active";
    public string? Select { get; private set; }
    public string? SelfTest { get; private set; }
    public string? Theme { get; private set; }
    public (int Width, int Height)? Size { get; private set; }
    public string? Dialog { get; private set; }
    public string? Section { get; private set; }
    public string? MailState { get; private set; }
    public static readonly string[] MailStates = ["connected", "needs-auth", "not-found", "signed-out", "no-claude", "unknown"];
    public bool ScrollEnd { get; private set; }
    public string? Edit { get; private set; }

    /// <summary>Set when the arguments are invalid: the key of the message (strings "args.&lt;key&gt;"); the app shows it and exits.</summary>
    public string? Error { get; private set; }

    /// <summary>The argument the error is about, when the message names one.</summary>
    public string? ErrorDetail { get; private set; }

    public bool IsTestRun => Screenshot is not null || SelfTest is not null;

    public static AppOptions Parse(IReadOnlyList<string> args)
    {
        var o = new AppOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            string? Value() => i + 1 < args.Count ? args[++i] : null;
            switch (a.ToLowerInvariant())
            {
                case "--root": o.Root = Value() ?? o.Fail("rootNeedsFolder"); break;
                case "--dry-run": o.DryRun = true; break;
                case "--scroll-end": o.ScrollEnd = true; break;
                case "--screenshot":
                    var png = Value();
                    o.Screenshot = png is null ? o.Fail("screenshotNeedsFile") : Path.GetFullPath(png);
                    break;
                case "--tab":
                    var tab = Value()?.ToLowerInvariant();
                    if (tab is not null && Tabs.Contains(tab)) o.Tab = tab;
                    else o.Fail("badTab");
                    break;
                case "--dialog":
                    var dialog = Value()?.ToLowerInvariant();
                    if (dialog is not null && Dialogs.Contains(dialog)) o.Dialog = dialog;
                    else o.Fail("badDialog");
                    break;
                case "--select": o.Select = Value() ?? o.Fail("selectNeedsId"); break;
                case "--section":
                    var section = Value()?.ToLowerInvariant();
                    if (section is not null && ViewModels.MainViewModel.SettingsSections.Contains(section)) o.Section = section;
                    else o.Fail("badSection");
                    break;
                case "--mail-state":
                    var state = Value()?.ToLowerInvariant();
                    if (state is not null && MailStates.Contains(state)) o.MailState = state;
                    else o.Fail("badMailState");
                    break;
                case "--edit":
                    var field = Value()?.ToLowerInvariant();
                    if (field is "progress" or "next") o.Edit = field;
                    else o.Fail("badEdit");
                    break;
                case "--self-test":
                    var test = Value()?.ToLowerInvariant();
                    if (test is "open" or "start" or "activate" or "mail") o.SelfTest = test;
                    else o.Fail("badSelfTest");
                    break;
                case "--theme":
                    var th = Value()?.ToLowerInvariant();
                    if (th is "light" or "dark") o.Theme = th;
                    else o.Fail("badTheme");
                    break;
                case "--size":
                    var parts = (Value() ?? "").ToLowerInvariant().Split('x');
                    if (parts.Length == 2 && int.TryParse(parts[0], out var w) && int.TryParse(parts[1], out var h) && w >= 400 && h >= 300) o.Size = (w, h);
                    else o.Fail("badSize");
                    break;
                default: o.Fail("unknown", a); break;
            }
        }
        if (o.SelfTest is not null && !o.DryRun) o.Fail("selfTestNeedsDryRun");
        if (o.Dialog is not null && o.Screenshot is null) o.Fail("dialogNeedsScreenshot");
        if (o.Edit is not null && o.Screenshot is null) o.Fail("editNeedsScreenshot");
        return o;
    }

    string? Fail(string key, string? detail = null)
    {
        if (Error is null)
        {
            Error = key;
            ErrorDetail = detail;
        }
        return null;
    }
}
