using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AgentBoard.Core;
using AgentBoard.Core.Platform;

namespace AgentBoard.App.ViewModels;

// The parts the setup wizard and the settings page share: one view model and one control each (Views\*View.axaml),
// so a step and its settings section always show the same texts and apply the same checks.

/// <summary>The state of the ticket test box.</summary>
public enum TicketTestState { NoPattern, Invalid, NoText, Match, NoMatch, TimedOut }

/// <summary>Claude Code found and signed in: "claude --version" and "claude auth status" (no model call), with "check again".</summary>
public sealed partial class ClaudeStatusViewModel(Strings strings, Func<CancellationToken, Task<ClaudeCheck>>? check, CancellationToken cancel = default)
    : ObservableObject
{
    readonly Strings _s = strings;

    [ObservableProperty] private ClaudeCheck? _result;
    [ObservableProperty] private bool _isChecking;

    public bool Ok => !IsChecking && Result?.State == ClaudeSignIn.SignedIn;
    public bool Problem => !IsChecking && Result is { State: not ClaudeSignIn.SignedIn };

    public string StateText => IsChecking ? _s.Get("setup.claude.checking") : Result is null ? _s.Get("ui.settings.mail.notChecked") : Result.State switch
    {
        ClaudeSignIn.SignedIn => _s.Format("setup.claude.signedIn", Result.Version),
        ClaudeSignIn.SignedOut => _s.Format("setup.claude.signedOut", Result.Version),
        ClaudeSignIn.NotFound => _s.Get("setup.claude.notFound"),
        _ => _s.Format("setup.claude.unknown", Result.Detail),
    };

    public string Hint => IsChecking || Result is null ? "" : _s.Get(Result.State switch
    {
        ClaudeSignIn.SignedIn => "setup.claude.hintSignedIn",
        ClaudeSignIn.SignedOut => "setup.claude.hintSignedOut",
        ClaudeSignIn.NotFound => "setup.claude.hintNotFound",
        _ => "setup.claude.hintUnknown",
    });

    public bool HasHint => Hint.Length > 0;

    partial void OnResultChanged(ClaudeCheck? value) => Raise();
    partial void OnIsCheckingChanged(bool value) => Raise();

    void Raise()
    {
        foreach (var name in new[] { nameof(Ok), nameof(Problem), nameof(StateText), nameof(Hint), nameof(HasHint) }) OnPropertyChanged(name);
    }

    [RelayCommand]
    public async Task CheckAsync()
    {
        if (check is null || IsChecking) return;
        IsChecking = true;
        try { Result = await check(cancel); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Result = new ClaudeCheck(ClaudeSignIn.Unknown, null, null, PmJson.ShortReason(ex)); }
        finally { IsChecking = false; }
    }
}

/// <summary>
/// Windows Terminal and PowerShell on PATH (only looked up; nothing is started), the "shell" choice and which PowerShell
/// it gives, with "check again".
/// </summary>
public sealed partial class TerminalStatusViewModel : ObservableObject
{
    const string WindowsTerminal = "wt";
    readonly Strings _s;
    readonly Func<string, bool> _onPath;
    readonly Action? _changed;

    public TerminalStatusViewModel(Strings strings, Func<string, bool> onPath, Action? changed = null)
    {
        _s = strings;
        _onPath = onPath;
        _changed = changed;
        Look();
    }

    /// <summary>Called after "check again" looked the programs up again.</summary>
    public Action? Rechecked { get; set; }

    [ObservableProperty] private string _shell = TerminalShell.Auto;

    public bool ShellAuto { get => Shell == TerminalShell.Auto; set { if (value) Shell = TerminalShell.Auto; } }
    public bool ShellPwsh { get => Shell == TerminalShell.Pwsh; set { if (value) Shell = TerminalShell.Pwsh; } }
    public bool ShellPowerShell { get => Shell == TerminalShell.WindowsPowerShell; set { if (value) Shell = TerminalShell.WindowsPowerShell; } }

    public bool HasWindowsTerminal { get; private set; }
    public bool HasPwsh { get; private set; }
    public bool HasWindowsPowerShell { get; private set; }

    /// <summary>The PowerShell the panes would run with the chosen setting, or null when it is not on PATH.</summary>
    public PaneShell? ResolvedShell => TerminalShell.Resolve(Shell, name => name == TerminalShell.Pwsh ? HasPwsh : name == TerminalShell.WindowsPowerShell && HasWindowsPowerShell);

    public bool Ready => HasWindowsTerminal && ResolvedShell is not null;

    public string ShellText => ResolvedShell switch
    {
        PaneShell.Pwsh => _s.Format("setup.terminal.uses", _s.Get("setup.terminal.pwsh")),
        PaneShell.WindowsPowerShell => _s.Format("setup.terminal.uses", _s.Get("setup.terminal.powershell")),
        _ => "",
    };

    public bool HasShellText => ShellText.Length > 0;

    /// <summary>Why the chosen shell cannot run sessions and what to install, or "".</summary>
    public string ShellProblem => ResolvedShell is not null ? "" : _s.Get(TerminalShell.Normalize(Shell) switch
    {
        TerminalShell.Pwsh => "setup.terminal.pwshMissing",
        TerminalShell.WindowsPowerShell => "setup.terminal.powershellMissing",
        _ => "setup.terminal.noShell",
    });

    /// <summary>What is missing and what to install (one line each), or "" when sessions can be opened.</summary>
    public string Problem => string.Join("\n", new[] { HasWindowsTerminal ? "" : _s.Get("setup.terminal.wtMissing"), ShellProblem }.Where(l => l.Length > 0));

    public bool HasProblem => Problem.Length > 0;

    partial void OnShellChanged(string value)
    {
        Raise();
        _changed?.Invoke();
    }

    /// <summary>"Check again": looks the programs up on PATH again.</summary>
    [RelayCommand]
    public void Check()
    {
        Look();
        Rechecked?.Invoke();
    }

    void Look()
    {
        HasWindowsTerminal = _onPath(WindowsTerminal);
        HasPwsh = _onPath(TerminalShell.Pwsh);
        HasWindowsPowerShell = _onPath(TerminalShell.WindowsPowerShell);
        Raise();
    }

    void Raise()
    {
        foreach (var name in new[] { nameof(ShellAuto), nameof(ShellPwsh), nameof(ShellPowerShell), nameof(HasWindowsTerminal), nameof(HasPwsh),
            nameof(HasWindowsPowerShell), nameof(ResolvedShell), nameof(Ready), nameof(ShellText), nameof(HasShellText), nameof(ShellProblem),
            nameof(Problem), nameof(HasProblem) })
            OnPropertyChanged(name);
    }
}

/// <summary>
/// Mail: the switch, the Gmail search and the days (plus the sender, the own senders and the connector name where <see cref="ShowAdvanced"/>
/// is set), their validation, and the token-free connector check with its state and what to do.
/// </summary>
public sealed partial class MailFormViewModel : ObservableObject
{
    readonly Strings _s;
    readonly Func<string, CancellationToken, Task<ConnectorStatus>>? _check;
    readonly Action? _changed;
    readonly Func<DateTime> _clock;
    readonly CancellationToken _cancel;

    /// <summary><paramref name="check"/> gets the connector name; <paramref name="changed"/> is called on every edit of a field.</summary>
    public MailFormViewModel(Strings strings, Func<string, CancellationToken, Task<ConnectorStatus>>? check, Action? changed = null,
        Func<DateTime>? clock = null, CancellationToken cancel = default)
    {
        _s = strings;
        _check = check;
        _changed = changed;
        _clock = clock ?? (() => DateTime.Now);
        _cancel = cancel;
    }

    /// <summary>The sender, the own senders and the connector name are shown (the settings page; the wizard leaves them at their defaults).</summary>
    public bool ShowAdvanced { get; init; }

    /// <summary>Turning the switch on checks the connector at once.</summary>
    public bool CheckOnSwitch { get; set; }

    /// <summary>Called when the connector state changes.</summary>
    public Action? StatusChanged { get; set; }

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private decimal? _days = MailSettings.DefaultDays;
    [ObservableProperty] private string _sender = "";

    /// <summary>The own senders as typed (<see cref="MailSettings.SplitSenders"/> makes the list).</summary>
    [ObservableProperty] private string _ownSenders = "";
    [ObservableProperty] private string _server = MailSettings.DefaultServer;
    [ObservableProperty] private ConnectorStatus? _status;
    [ObservableProperty] private bool _isChecking;

    /// <summary>The connector that is checked and used: the name entered, else the default.</summary>
    public string CheckedServer => Server.Trim().Length > 0 ? Server.Trim() : MailSettings.DefaultServer;

    bool IsClaudeAiServer => CheckedServer.StartsWith("claude.ai ", StringComparison.OrdinalIgnoreCase);

    public string ConnectorLabel => _s.Format("setup.mail.connector", CheckedServer);

    /// <summary>The days as a whole number, or null when they are not 1..365.</summary>
    public int? DaysValue => Days is { } d && d == decimal.Truncate(d) && d >= 1 && d <= MailSettings.MaxDays ? (int)d : null;

    /// <summary>What blocks saving these fields (days, connector name, a query when mail is on), or "".</summary>
    public string Error => DaysValue is null ? _s.Get("ui.settings.mail.badDays")
        : Server.Trim().Length > 0 && GmailTools.For(Server) is null ? _s.Format("mailServerInvalid", Server.Trim())
        : Enabled && Query.Trim().Length == 0 ? _s.Get("setup.mail.queryRequired")
        : "";

    public bool HasError => Error.Length > 0;

    /// <summary>The chip: connected / needs authorisation / server not found / not signed in / Claude Code not found / could not check.</summary>
    public string StateText => IsChecking ? _s.Get("setup.mail.checking")
        : Status is null ? _s.Get("ui.settings.mail.notChecked")
        : _s.Get("ui.settings.mail.state." + Status.State);

    public bool StateGood => !IsChecking && Status?.State == ConnectorState.Connected;
    public bool StateBad => !IsChecking && Status is { State: not ConnectorState.Connected and not ConnectorState.Unknown };
    public bool StateNeutral => !StateGood && !StateBad;

    /// <summary>What to do in the current state (one or two lines).</summary>
    public string Hint => IsChecking || Status is null ? "" : Status.State switch
    {
        ConnectorState.Connected => _s.Format("ui.settings.mail.hint.connected", CheckedServer),
        ConnectorState.NeedsAuthorization => _s.Format(IsClaudeAiServer ? "ui.settings.mail.hint.authClaudeAi" : "ui.settings.mail.hint.authOther", CheckedServer),
        ConnectorState.ServerNotFound => _s.Format(IsClaudeAiServer ? "ui.settings.mail.hint.notFoundClaudeAi" : "ui.settings.mail.hint.notFoundOther", CheckedServer),
        ConnectorState.NotSignedIn => _s.Get("ui.settings.mail.hint.signIn"),
        ConnectorState.ClaudeNotFound => _s.Get("ui.settings.mail.hint.install"),
        _ => _s.Format("ui.settings.mail.hint.unknown", Status.Detail ?? "-"),
    };

    public bool HasHint => Hint.Length > 0;

    public string CheckedText => Status is null || IsChecking ? ""
        : _s.Format("ui.settings.mail.checkedAt", Status.CheckedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture));

    partial void OnEnabledChanged(bool value)
    {
        Edited();
        if (value && CheckOnSwitch) _ = CheckAsync();
    }

    partial void OnQueryChanged(string value) => Edited();
    partial void OnDaysChanged(decimal? value) => Edited();
    partial void OnSenderChanged(string value) => Edited();
    partial void OnOwnSendersChanged(string value) => Edited();

    partial void OnServerChanged(string value)
    {
        OnPropertyChanged(nameof(CheckedServer));
        OnPropertyChanged(nameof(ConnectorLabel));
        RaiseStatus();
        Edited();
    }

    partial void OnStatusChanged(ConnectorStatus? value)
    {
        RaiseStatus();
        StatusChanged?.Invoke();
    }

    partial void OnIsCheckingChanged(bool value) => RaiseStatus();

    void Edited()
    {
        OnPropertyChanged(nameof(DaysValue));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
        _changed?.Invoke();
    }

    void RaiseStatus()
    {
        foreach (var name in new[] { nameof(StateText), nameof(StateGood), nameof(StateBad), nameof(StateNeutral), nameof(Hint), nameof(HasHint), nameof(CheckedText) })
            OnPropertyChanged(name);
    }

    /// <summary>"check again", the page opening and the switch: the three token-free Claude Code commands (no model call).</summary>
    [RelayCommand]
    public async Task CheckAsync()
    {
        if (_check is null || IsChecking) return;
        IsChecking = true;
        try { Status = await _check(CheckedServer, _cancel); }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested) { }
        catch (Exception ex) { Status = new ConnectorStatus(ConnectorState.Unknown, null, null, _clock(), PmJson.ShortReason(ex)); }
        finally { IsChecking = false; }
    }
}

/// <summary>Ticket numbers: the pattern, an example, and a test box that shows the ticket the pattern finds, "no match", or why the pattern is invalid.</summary>
public sealed partial class TicketFormViewModel : ObservableObject
{
    readonly Strings _s;
    readonly Action? _changed;

    public TicketFormViewModel(Strings strings, Action? changed = null)
    {
        _s = strings;
        _changed = changed;
        Update();
    }

    [ObservableProperty] private string _pattern = "";
    [ObservableProperty] private string _example = "";
    [ObservableProperty] private string _test = "";

    public TicketTestState State { get; private set; }

    /// <summary>The test result, the hint, or (for an invalid pattern) why it is invalid.</summary>
    public string Text { get; private set; } = "";

    public bool Matched => State == TicketTestState.Match;
    public bool NoMatch => State is TicketTestState.NoMatch or TicketTestState.TimedOut;
    public bool Invalid => State == TicketTestState.Invalid;
    public bool ShowsHint => State is TicketTestState.NoPattern or TicketTestState.NoText;

    partial void OnPatternChanged(string value) => Changed();
    partial void OnExampleChanged(string value) => Changed();
    partial void OnTestChanged(string value) => Changed();

    void Changed()
    {
        Update();
        _changed?.Invoke();
    }

    void Update()
    {
        var matcher = TicketMatcher.Create(Pattern);
        (State, Text) = matcher.Error is { } error ? (TicketTestState.Invalid, _s.Format("setup.ticket.invalid", error))
            : !matcher.IsActive ? (TicketTestState.NoPattern, _s.Get("setup.ticket.noPattern"))
            : Test.Trim().Length == 0 ? (TicketTestState.NoText, _s.Get("setup.ticket.noText"))
            : matcher.Find(Test) is { Length: > 0 } found ? (TicketTestState.Match, _s.Format("setup.ticket.match", found))
            : matcher.TimedOut ? (TicketTestState.TimedOut, _s.Get("setup.ticket.timedOut"))
            : (TicketTestState.NoMatch, _s.Get("setup.ticket.noMatch"));
        foreach (var name in new[] { nameof(State), nameof(Text), nameof(Matched), nameof(NoMatch), nameof(Invalid), nameof(ShowsHint) }) OnPropertyChanged(name);
    }
}
