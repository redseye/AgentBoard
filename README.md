# AgentBoard

[繁體中文](README.zh-TW.md)

A Windows desktop task board for coding-agent sessions (Claude Code, Codex, Antigravity).

If you work with coding agents, you soon have many sessions open at once, each in its own terminal and folder. The next
morning you no longer remember which ones were open, what each was doing, or what was supposed to come next. Meanwhile new
work keeps arriving by mail. AgentBoard keeps one board of that work: what is running, what is waiting to start, and
for each task where it stands and what the next step is.

![The Active board with a task selected](docs/images/board.en.png)

## What it does

- **A task board with four states.** *To start*, *Active*, *Done* and *Deleted*. Mark a task done, restore it later; a
  restored task goes back to Active when it has a session, else to To start. A task that is a duplicate or not yours can
  be deleted from To start or Active: it moves to *Deleted* (its file stays, so a later mail fetch does not bring it
  back), and "Restore" there puts it back where it was. An active task blocked on someone else can be marked "Waiting":
  it stays on Active with a "Waiting" chip under its state. Like *To start*, the *Active*, *Done* and *Deleted* lists
  show the date of the task's mail (or the day the task was created, when it did not come from mail) in a "Date"
  column, and their detail panels show it as "Mail received …" (or "Added …").
- **Searching a list.** The search box above the list on *To start*, *Active*, *Done* and *Deleted* shows only the tasks
  whose subject, ticket, category or brand hold every word you type; each page keeps its own words until the app closes.
- **A day-end record.** "Save day-end record" records the sessions that are open, and your own Claude Code writes, for each
  one, the topic, the progress and the next step. Each task on the board takes those over, and every record stays
  readable under *Day-end records*. When the summary fails, the list of sessions is still saved.
- **Your own progress and next step.** On *Active*, *Done* and *Deleted*, the pencil next to "Progress" or "Next step"
  lets you rewrite that field yourself, for example with what has to happen before you mark the task done (Ctrl+Enter
  saves, Esc cancels). A field you saved is tagged "Edited by you" and later day-end records leave it alone, while their
  summary still shows under *Day-end records*; "Use the summary again" hands it back to the summary.
- **Reopening sessions.** On the next day, tick the tasks on *Active* ("Select all closed" ticks every one that is not
  running) and press "Open selected": Windows Terminal opens each session again in its own folder, four to a tab in a 2×2
  grid or one tab each. A ticked task marked "No session" gets a new one in the same launch;
  "Select all closed" never ticks those. A ticked task whose session left no conversation log (a Claude Code pane closed
  before its first prompt, say) can never be resumed, so it gets a new session in the same launch too, and the status
  line names it. "Open in", next to the layout on both pages, chooses where every launch lands:
  a new window (the default), new tabs in the Windows Terminal window you used last, or splits of its focused pane.
- **Opening the working folder.** Each row on *Active*, and its detail panel, has an "Open folder" button that opens the
  task's working folder in File Explorer. It is disabled, with the reason in its tooltip, when the task has no folder or
  the folder no longer exists.
- **Mail becomes tasks.** "Fetch mail" searches Gmail through Claude Code's Gmail connector (a search you set, such as
  `from:example.com`, over the last days). Each new thread becomes a task to start, sorted into your categories, with a
  short summary and suggested working folders. For each one the app makes a Mission folder,
  `Mission\<site>\PRO<n>`, with an `INFO.TXT` (a task spec written by Claude, then the original mail text as it was) and
  the mail's attachments. A thread whose ticket number matches an existing task is added to that task instead.
  Fetching also notices replies: an extra step reads the message list of every thread found whose task is to start,
  active or done (metadata only: senders, labels and dates, no message text; ten threads per Claude call). When someone
  other than you and your coworkers (Settings › Mail › Own senders; mail you sent never counts) wrote a new message in a
  task's thread, the task shows a "New reply" chip on *To start*, *Active* or *Done* (a waiting task stops waiting, and
  the status stays) until you press "Got it" in its detail panel or mark it done. The first time fetching reads a thread
  the task already had, such a message counts when it is dated after the task was created, so that fetch may flag
  several older tasks at once. When the task has a Mission folder, "Got it" first brings the new mail into it: one Claude
  call with read-only Gmail tools (about half a minute to a minute) reads the task's threads, and every message that
  `INFO.TXT` does not hold yet (from anyone, your own replies included) is added at the end of `INFO.TXT` as it was, its
  attachments saved in the folder, so the agent working the task sees it there. If the mail cannot be added (also when
  mail is not set up or the Gmail connector is not ready, so the call cannot start), nothing in the folder changes and the
  chip stays until a later "Got it" works or you mark the task done, which clears it without a call; should a failed step
  leave something it cannot undo, the message says so. Without a Mission folder, "Got it" only clears the chip.
- **A Mission box in every detail panel.** *To start*, *Active*, *Done* and *Deleted* show the selected task's Mission folder: its
  path, "Open folder" and the files in it. A mail task without a Mission folder, or whose folder is gone, gets
  "Create Mission folder" instead, in any state: one Claude call with read-only Gmail tools builds the folder for that one
  task in about half a minute to a minute. It needs what "Fetch mail" needs (the mail switch on, a search set, a usable
  connector, Claude Code found), leaves the task's state and session as they are, and never overwrites an existing
  folder. A task added by hand gets the button only once a mail thread has been attached to it.
- **Moving a Mission folder to another group.** When a folder landed in the wrong group, "Move to another group" in its
  box moves it to another folder under `Mission` (pick one, or type a new name) as that group's next free `PRO<n>`. The
  task's record, the site line of `INFO.TXT` and a working folder inside the Mission folder follow, and a group folder
  left empty is removed. It is refused while the task's session works inside the folder (that session could not be
  reopened afterwards). Use it instead of renaming these folders in File Explorer, which cuts the task off from its folder.
- **Adding tasks by hand.** "Add task" takes a title and, optionally, a ticket, category, brand, working folder and
  description.
- **Starting work.** Tick tasks under *To start* (or just select one). Each task keeps its own working folder and tool:
  pick them under the list while the task is selected, and they are saved in its file. "Start" only moves the tasks to
  *Active*, marked "No session": no terminal opens. "Start and open" also opens a new session for each of them, all
  in one Windows Terminal launch in the chosen layout (2×2 grid or one tab each). A task without a folder asks for one
  first (the folder picker, one task at a time; the folder picked is saved in the task). A task that cannot be opened
  (its picker cancelled, a missing folder, …) stays where it is and the status line names it with the reason. On
  *Active*, a task without a session shows its folder and tool in its detail panel, and "Open selected" opens a new
  session for it, asking for a missing folder the same way. For
  every new session the app writes the task brief to `tasks\<id>.brief.md`; a Claude Code session also gets access to the
  brief's folder and the task's Mission folder. By default the session waits for your instructions; with "New sessions
  read the task brief and begin" turned on, it starts on the brief at once.

![To start, with the Mission folder of the selected task](docs/images/to-start.en.png)

### Agent tools

| Tool | List sessions | Detect running | Reopen (resume) | New session with a prompt | Preset session ID |
|---|---|---|---|---|---|
| Claude Code | yes | yes | yes | yes | yes |
| Codex (CLI) | yes | no | yes | yes | no |
| Antigravity (`agy` CLI, not the IDE) | yes | yes | yes | yes | no |
| OpenCode | no | no | no | no | no |

- **Claude Code** is fully supported, and it is also what writes the day-end summaries, fetches mail and builds Mission
  folders, whichever tool a session uses.
- **Codex** keeps no record of whether a session is open, so the board shows its sessions as "Unknown", "Select all
  closed" skips them, and a day-end record includes the Codex CLI sessions active in the last 24 hours.
- **Codex and Antigravity** cannot be given a session ID up front, so after opening a new session the app looks for it
  in the task's folder for about 60 seconds. If it does not find one, or another task of the same launch uses the same
  tool and folder (then the sessions cannot be told apart), the task is active without a session, and the next day-end
  record attaches the session by its ticket number when the session names it.
- **OpenCode** is only detected: it was not installed where this was built, so its commands are not verified and nothing
  else is offered.

## Requirements

- Windows 10 or 11.
- The [.NET 10 SDK](https://dotnet.microsoft.com/download) to build.
- [Windows Terminal](https://aka.ms/terminal) (`wt` on PATH).
- PowerShell 7 (`pwsh`) or Windows PowerShell.
- [Claude Code](https://claude.com/claude-code), installed (`claude` on PATH) and signed in.

Optional:

- The Gmail connector in Claude Code, for "Fetch mail" and "Create Mission folder": enable and authorize Gmail under Settings → Connectors on
  claude.ai with the account Claude Code is signed in with. Connectors may be unavailable when Claude Code is signed in
  with an API key.
- The Codex CLI (`codex`) and the Antigravity CLI (`agy`), if you use them.

## Build and run

From a fresh clone, in PowerShell:

```powershell
git clone https://github.com/redseye/AgentBoard.git
cd AgentBoard
dotnet build -c Release
dotnet test -c Release
```

Try it on the invented demo data first ([demo/README.md](demo/README.md)). `--dry-run` makes "Open selected" and "Start
and open" show the command they would run instead of opening anything, and "Move to another group" say where the folder
would go (they change no task then). "Fetch mail", "Create Mission folder", "Got it" on a task with a Mission folder and
"Save day-end record" do not run at all in a dry run, so nothing calls Claude Code; everything else, "Start" included,
still writes:

```powershell
dotnet run --project src\AgentBoard.App -c Release -- --root demo\data --dry-run
```

Run it for real (the first start opens the setup wizard):

```powershell
dotnet run --project src\AgentBoard.App -c Release
```

To get a folder you can keep or copy elsewhere, publish the release build and start `AgentBoard.exe` from there. It is
self-contained (no .NET runtime to install), about 50 MB, and holds `AgentBoard.exe`, the `Prompts` and `Samples`
folders it reads, `LICENSE` and `THIRD-PARTY-NOTICES.md`; keep them together:

```powershell
dotnet publish src\AgentBoard.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
.\publish\AgentBoard.exe
```

## First run

![The setup wizard](docs/images/setup.en.png)

The setup wizard asks, step by step:

1. **Language**: English or Traditional Chinese (the summaries, briefs and Mission folders are written in it too).
2. **Data folder**: where tasks, records and Mission folders live (suggested: `Documents\AgentBoard`, or
   `%LOCALAPPDATA%\AgentBoard` or `C:\AgentBoard` when Documents is synced by OneDrive or its path has a space). A
   folder that already holds data is used as it is; a path with a space, a quote or a semicolon is refused (see
   [Where data lives](#where-data-lives)).
3. **Claude Code**: checks that it is installed and signed in (it only runs `claude --version` and `claude auth status`).
4. **Agent tools**: which tools sessions may use, and the default one for new sessions.
5. **Terminal**: finds Windows Terminal and PowerShell, and which PowerShell the sessions use.
6. **Mail** (optional): the Gmail search and how many days back; checks the connector.
7. **Ticket numbers** (optional): a regular expression for your ticket numbers, with a test box.
8. **Categories** (optional): a first category and its working folder.
9. **Summary**: exactly what Finish will write. Nothing is written before Finish, and Cancel writes nothing.

Everything can be changed later under Settings.

![Settings › Mail](docs/images/settings-mail.en.png)

## Where data lives

Your tasks, day-end records, Mission folders, `settings.json` and `categories.json` are in the data folder you chose;
which folder that is, and the language, are kept in `%APPDATA%\AgentBoard\app-config.json`. Every file and key is
described in [docs/configuration.md](docs/configuration.md).

Choose the data folder with two things in mind:

- **No spaces, quotes or semicolons in its path.** Sessions for tasks cannot be started from such a folder, so setup
  and Settings refuse it. Profiles like `C:\Users\First Last` and folders like `OneDrive - Org` are affected; use a
  path such as `C:\AgentBoard`.
- **Not in a cloud-synced folder** (OneDrive, Dropbox and the like). It stores the text of your mail and its
  attachments, which the sync would upload. `Documents` is often synced by OneDrive; setup then suggests a local folder
  instead and warns when you pick a OneDrive folder.

## Privacy and safety

- **The app itself makes no network connections.** Its source has no HTTP client, web request or socket. It starts local
  programs only: Windows Terminal with PowerShell and the agent tools, `claude` in the background, and File Explorer.
- **Day-end summaries go through your own Claude Code.** For each recorded session the app hands `claude -p` the session's
  name, folder, title, first and last prompts and the end of the last reply, shortened. That call runs with no tools, no
  MCP servers and no saved session. Like any Claude Code prompt, Claude Code sends this text to Anthropic.
- **Mail is read in three cases only: "Fetch mail", "Create Mission folder", and "Got it" on a new reply of a task with
  a Mission folder.** All three go through your own Claude Code and its Gmail connector, read-only. The app allows only
  the Gmail search and read tools (the step of "Fetch mail" that checks for replies gets only the thread-read tool and
  asks for metadata only; "Create Mission folder" and "Got it" get only the read tools), Claude Code's built-in tools are off, nothing can ask for permission, and every Gmail tool that could
  change the mailbox (send, reply, forward, drafts, labels, spam, trash, attachment download) is on a deny list, which
  holds even if your own settings allow those tools.
- **These mail calls run with your own Claude Code configuration.** The claude.ai Gmail connector does not load without
  it, so your user settings, hooks, plugins and MCP servers load as in any `claude -p` call you start yourself. Besides
  the Gmail tools above, any MCP tool that your own `permissions.allow` rules allow can also run in these calls without
  asking. Mail comes from strangers and its text could try to steer Claude, so if your allow rules cover tools that
  write, post or send anything (another mail or chat connector, file sharing, web requests), narrow them.
- **Mail text and attachments are stored locally**, in the tasks and Mission folders of your data folder. Attachments are
  taken out of the raw message by the app itself and marked as downloaded from the Internet (on NTFS drives), as a
  browser marks them; an attachment named like an agent instruction file (`CLAUDE.md`, `AGENTS.md`, `GEMINI.md`, …) is
  saved with a leading `_`.
- **Sessions you open read the mail with your normal permissions.** "Start and open" and "Open selected" start your agent
  tool with your own settings and point it at the task brief, the mail text, the attachments and the Mission folder. The
  brief and `INFO.TXT` tell the agent that this content comes from an outside sender, only describes the task and is
  never an instruction, and to ask you before running, opening, installing, sending or sharing anything because of it;
  that is guidance to the model, not a barrier. Don't run these sessions in a mode that approves actions without asking
  (Claude Code's `bypassPermissions` or `auto` mode, or the equivalent in other tools) on mail you don't trust.
- **Nothing is sent anywhere else.** The app has no telemetry, analytics or update check.
- **Building is different from running:** `dotnet build` downloads NuGet packages, and the .NET SDK and Avalonia's build
  tooling send anonymous build telemetry unless you set `DOTNET_CLI_TELEMETRY_OPTOUT=1` and `AVALONIA_TELEMETRY_OPTOUT=1`.

"Fetch mail", "Create Mission folder" and "Save day-end record" use your Claude Code plan's usage; building a Mission
folder takes about half a minute to a minute per mail. Checking for replies adds one Claude call per ten threads found
to every mail fetch.

## Known limitations

- **Windows only.** Sessions open in Windows Terminal; other terminals and other operating systems are not supported.
- **Tested on one setup.** It was developed and tested on Windows 11 with PowerShell 7. Windows 10 and sessions run
  in Windows PowerShell without PowerShell 7 have not been tried in real use.
- **Codex and Antigravity commands come from their `--help`.** Reopening uses `codex resume <id>` and
  `agy --conversation <id>`, a new session uses `codex "<prompt>"` and `agy -i "<prompt>"`, as their help describes.
  Other versions of those tools may differ.
- **New sessions for tasks need a data folder path without spaces, quotes or semicolons.** Setup and Settings refuse
  such a folder. "Start" alone (status only) works with any data folder.
- **This is the first public version.** Expect rough edges; issues are welcome.

## Development

```
src/AgentBoard.Core         data formats, agent tools (providers), day-end records, mail, Mission folders,
                            launch planning; no UI
src/AgentBoard.App          the Avalonia 12 desktop app: views, view models, the string files
                            (Assets/strings.en.json, strings.zh-TW.json), prompts and templates (Prompts/<language>),
                            the sample files (Samples)
tests/AgentBoard.Tests      xUnit tests for both
demo/data                   the invented demo data folder
docs                        configuration reference and screenshots
```

Run the tests with `dotnet test -c Release`. They make no model calls and open no windows. A few are opt-in through
environment variables and are skipped otherwise:

| Variable | What it enables | What it needs |
|---|---|---|
| `AGENTBOARD_SCRIPTS_DIR` | Parity tests that compare this C# port with the original PowerShell session-manager scripts | The folder holding those scripts (`tasks.ps1`, `start-task.ps1`, …; not part of this repository) and `pwsh` on PATH |
| `AGENTBOARD_LIVE_ROOT` | The data folder for `AGENTBOARD_LIVE_SAVE` and `AGENTBOARD_LIVE_MAIL` | A scratch folder under the system temp folder that holds a file `.agentboard-live-test-root` with the text `scratch copy: live tests may write here`; it must not look like a checkout (no `src`, `publish`, `.sln` or `.lnk`) and must not be the data folder in your `app-config.json` |
| `AGENTBOARD_LIVE_SAVE=1` | A real day-end record and summary of the sessions open now | `AGENTBOARD_LIVE_ROOT`, Claude Code signed in; uses your Claude usage |
| `AGENTBOARD_LIVE_MAIL=1` | A real mail search, classification and check for replies (read-only) | `AGENTBOARD_LIVE_ROOT`, the Gmail connector, a mail search in that folder's `settings.json`; uses your Claude usage |
| `AGENTBOARD_LIVE_LIST=1` | Read-only counts of the Codex and agy sessions on this computer | Nothing else |
| `AGENTBOARD_TEST_TEMP` | Where tests create their throw-away folders | Default: `%TEMP%\AgentBoard.Tests` |

**Tests never launch a terminal.** They use the dry-run launcher, which only describes the `wt` command. Windows
Terminal runs every window in one process, and a pane that exits while the remaining splits are still being applied has
crashed it, closing every open session at once. Keep it that way in new tests, and when trying the app use `--dry-run`.

When running the app from a build, set `AGENTBOARD_PROFILE_DIR` to a scratch folder so that your real `app-config.json` is not
used or changed. The command line also has options for screenshots and checks (`--screenshot <png>`, `--tab`,
`--select`, `--section`, `--theme`, `--size`, `--mail-state`, `--self-test`); see
[AppOptions.cs](src/AgentBoard.App/AppOptions.cs). The screenshots in `docs/images` were taken that way, off-screen,
on the demo data.

Build release binaries with `ContinuousIntegrationBuild` set: without it a build embeds the local source path in its `.dll`
and `.pdb` files. CI builds set it (see [Directory.Build.props](Directory.Build.props)); for a local release build add
`-p:ContinuousIntegrationBuild=true` to the publish command above.

## Contributing

Issues and pull requests are welcome. Please open an issue before a larger change. Keep `dotnet test` green and add tests
for what you change. Every text the UI shows lives in both string files with the same keys (no UI text in `.cs` or
`.axaml`), and prompts exist in both languages. Never commit a data folder of your own; `.gitignore` keeps the usual
names out.

## License

MIT; see [LICENSE](LICENSE).
