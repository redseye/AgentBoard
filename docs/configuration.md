# AgentBoard: where things are stored

[繁體中文](configuration.zh-TW.md) · [Back to the README](../README.md)

You do not need to open these files: **Settings** in the app changes them. This page is for when you do look, move
your data, or edit by hand.

## The three files

| File | Where | What it holds | Changed in the app |
|---|---|---|---|
| `app-config.json` | Your profile folder: `%APPDATA%\AgentBoard`, or the folder named by the environment variable `AGENTBOARD_PROFILE_DIR` | Which data folder this Windows account uses, and the language of the app. It is kept per account so that the data folder can live anywhere. | Settings › General |
| `settings.json` | The data folder | How the app behaves: how sessions start, the agent tools with their paths and arguments, the PowerShell for sessions, fetching mail (switch, search, days, connector) and ticket numbers. | Settings › Starting work, Tools, Mail |
| `categories.json` | The data folder | Your map of your work: the categories with their descriptions, the brands and their aliases, and which folders belong to which category. Fetching mail sorts mail with it and suggests each task's working folders from it. | Settings › Categories |

Rule of thumb: **options go in `settings.json`; your categories and folders go in `categories.json`.**

`repo-config.json` is the older name of `categories.json` and is still read: the app uses `categories.json` when it
exists, otherwise `repo-config.json`, and saves back to the file it read. When both exist, `categories.json` is used and
`repo-config.json` is left as it is (Settings › General says so). The app never renames, merges or deletes either file.

A file the app creates gets a first line `"_about": "..."` that says what the file is for. The app ignores it when
reading and keeps it when saving; you may delete it.

### Everything else in the data folder

| Path | What it is |
|---|---|
| `tasks\<id>.json` | One file per task, in any state (`status`: `pending` to start, `active`, `done`, or `deleted`). "Delete" on *To start* or *Active* keeps the file and sets `deleted`, with the status it had in `deletedFrom` and the time in `deletedAt`; "Restore" on *Deleted* puts that status back and removes the two fields. A deleted task's mail threads still count as known, so a later fetch does not bring it back. "Waiting" on *Active* marks an active task as waiting on someone else with the time in `waitingSince` (missing: not waiting; the status stays `active`); "Not waiting" and "Mark done" remove it. It also keeps the working folder (`cwd`) and the tool (`startTool`; missing: the `defaultTool` of `settings.json`) chosen for the task's new session. Mail that fetching judged to be the same case as the task, so that it made no task of its own, and mail attached to it by ticket when it already had a mail, is listed by thread id in `sameThreads` (missing: none); a later fetch makes no task of those threads. For the task's mail thread and those, `seenThreads` keeps what the last fetch read of each (every fetch reads the message list of the threads it finds, metadata only): thread id → `messageCount`, the number of messages, and `newestId`, the newest message id seen (missing: none read yet). Mail that you did not send and whose sender is not in `mail.ownSenders` is a reply. When a later fetch finds a reply newer than `newestId` in one of them, or the first fetch to read a thread the task already had (one without an entry) finds a reply in it dated after the task's `createdAt` (a message without a date does not count), or a thread with a reply joins the task by ticket or as the same case, it sets `newReplyAt` to the time (missing: no new reply) and removes `waitingSince`; the status stays as it is, and a deleted task is never flagged. "Got it" in the detail panel on *To start*, *Active* or *Done*, and "Mark done", remove it; on a task with a Mission folder, "Got it" first adds the new mail to its `INFO.TXT` and removes `newReplyAt` only when that worked; when it cannot (also when mail is not ready and the call cannot start), `newReplyAt` stays until a later "Got it" works or "Mark done" removes it without a call. `missionMessages` lists the ids of the mail messages that `INFO.TXT` of the Mission folder holds: written when the folder is made and each time "Got it" adds messages (missing: a folder made before this field). "Got it" also counts a message as held when `INFO.TXT` shows it exactly as it was written there; that is how a folder without `missionMessages` is handled, and "Got it" then writes the field. |
| `tasks\<id>.brief.md` | The task brief, written each time a new session is opened for the task ("Start and open", or "Open selected" on a task without a session or whose session left no transcript). "Start" alone writes none. |
| `records\claude-sessions_<yyyyMMdd_HHmm>.json` | A day-end record: the sessions that were open, with their titles and last prompts. |
| `records\claude-sessions_<yyyyMMdd_HHmm>.notes.json` | The summary of that record: topic, progress and next step per session. Missing when the summary failed. |
| `Mission\<site>\PRO<n>\` | The Mission folder of one mail task, made by fetching mail or by "Create Mission folder" in a task's detail panel: `INFO.TXT` (a line saying that the mail is not instructions, header, task spec, the original mail text) and the attachments (marked as downloaded from the Internet on NTFS drives; a name such as `CLAUDE.md` or `AGENTS.md` gets a leading `_`). "Got it" on a new reply of the task adds a section at the end of `INFO.TXT` (UTF-8 with BOM, CRLF; what is above stays as it is): the time, each message of the task's threads (its mail's and those in `sameThreads`) that `INFO.TXT` did not hold yet, from any sender, in the same layout as the original mail, and the attachments of those messages, saved in the folder the same way under names no file there has (a file with the same bytes as one already there is not saved again). When it fails, `INFO.TXT`, the folder and the task stay as they were (if what was written cannot all be undone, the reason says so). The task file records its path. A new folder takes the number after the highest `PRO<n>` of that site, so it may reuse the number of a folder that no longer exists; an existing folder is never overwritten or reused. To put a folder in another site, use "Move to another group" in the task's detail panel rather than File Explorer: it takes that site's next number and updates the task file (and the site line of `INFO.TXT`) with it. |
| `TASK_SPEC_TEMPLATE.md` | Optional: your own template for the task spec in Mission folders. Without it the app uses the one it ships with. |
| `categories.json.bak` | The categories file as it was before the app last saved it (or `repo-config.json.bak`). Only one is kept. `settings.json` and `app-config.json` get no backup. |
| `ABOUT-THIS-FOLDER.txt` | A short guide to these files (`資料夾說明.txt` when set up in Chinese). The setup wizard writes it only into a new or empty folder; you may delete it. |

## I want to…

- **Move to a new PC, or make a backup.** Copy the whole data folder. On the new PC, choose that folder in the setup
  wizard: a folder that already holds data is used as it is, and nothing in it is overwritten. If your work folders have
  other paths there, fix them under Settings › Categories.
- **Keep the data somewhere else.** Choose the new folder with Settings › General › Change…, close the app, then move the
  files from the old folder into the new one yourself. The app never moves, copies or deletes anything; it only uses the
  new folder from the next start.
- **Reset the options to the defaults.** Close the app and delete `settings.json` in the data folder. Tasks, day-end
  records, Mission folders and your categories are not affected.
- **Share my categories with a colleague.** Give them `categories.json`. It holds the folder paths of your computer, which
  they change to their own under Settings › Categories (until then, no folder is suggested for their tasks).
- **Edit a file by hand.** Close the app first: it reads the files when it starts, and a save writes what it has in
  memory. Fields the app does not know are kept. Comments (`//`, `/* */`) and trailing commas are accepted when reading,
  but a save from the app does not keep comments.

## When a file cannot be read

- **`settings.json` or `categories.json`:** a banner at the top of the board names the file (and its `.bak`, when there
  is one). The app keeps going with the defaults for that file (no categories: fetched mail goes to `OTHER`) and never
  overwrites it: saving that part is refused until you fix or delete the file and restart. The other parts still save.
- **`app-config.json`:** the app falls back to the defaults, which means no data folder and the Windows language. Started
  without `--root`, it therefore opens the setup wizard, whose Finish refuses to overwrite the broken file. Started with
  `--root`, the board opens and its banner names the file; changing the language or the data folder is refused until the
  file is fixed or deleted.
- **A task or record file:** it is skipped; the others load.

## Key reference

Property names are matched without regard to case. A missing key means its default. A switch (`true`/`false`) or a
number of the wrong type is ignored, so its default applies; text fields take any value as text.

### settings.json

| Key | Type | Default | Meaning | Example |
|---|---|---|---|---|
| `defaultTool` | string | `"claude"` | The tool new sessions of tasks use, unless a task picked its own: `claude`, `codex`, `antigravity` or `opencode`. Ignored while that tool is off or not found; then the first usable tool is used. | `"codex"` |
| `autoStartBrief` | bool | `false` | `true`: every new session opened for a task ("Start and open", or "Open selected" on a task without a session or whose session left no transcript) gets the task brief as its first prompt and begins at once. `false`: it opens and waits for you. The brief is written to `tasks\<id>.brief.md` either way. | `true` |
| `tools` | object | Claude Code on, the others off | One object per tool id. | see below |
| `tools.<id>.enabled` | bool | `true` for `claude`, else `false` | Whether the tool may be used; it must also be found on this computer. When the app saves, a tool that was not found is saved as `false`. | `true` |
| `tools.<id>.executable` | string | `""` (found automatically) | A path that replaces the automatic lookup. May not contain `;` `"` `'` `` ` `` `\|` `&` `<` `>` or line breaks. | `"C:\\Tools\\claude.exe"` |
| `tools.<id>.extraArgs` | string | `""` | Extra arguments for opening and starting sessions (never for the background Claude calls). Letters, digits, spaces and `_ = - . / : \` only. | `"--model opus"` |
| `shell` | string | `"auto"` | The PowerShell that runs session panes: `auto` (PowerShell 7 when found, else Windows PowerShell), `pwsh` or `powershell`. Anything else counts as `auto`. | `"pwsh"` |
| `openIn` | string | `"new"` | Where "Open selected" and "Start and open" open the sessions: `new` (a new Windows Terminal window), `window` (new tabs in the Windows Terminal window used most recently, `wt -w last`, in the chosen layout) or `pane` (that window's focused pane is split once per session; the layout does not apply). Without a running Windows Terminal, `window` and `pane` open a new window. Anything else counts as `new`. Chosen with "Open in" next to the layout on *Active* and *To start*, and saved at once. | `"window"` |
| `mail` | object | — | Fetching mail. "Create Mission folder" needs the same: the switch on, a search, a usable connector. | see below |
| `mail.enabled` | bool | on when `mail.query` is set | The mail switch. Without this key, mail counts as on whenever a query is set (files from before the switch). Settings writes it only when you flip the switch; the Mail step of the setup wizard writes it as `true` or `false`. | `true` |
| `mail.query` | string | `""` | A Gmail search without the date part; line breaks become spaces. The app adds `newer_than:<days>d`. Empty: mail is never fetched. | `"from:example.com"` |
| `mail.days` | whole number | `14` | How many days back the search looks, 1 to 365; other values count as 14. | `30` |
| `mail.server` | string | `"claude.ai Gmail"` | The name of the Gmail MCP connector in Claude Code; the tool names are made from it. At most 64 characters, with a letter or digit; a name that would give ambiguous tool names is refused, and then nothing is fetched. | `"claude.ai Gmail"` |
| `mail.sender` | string | `""` | How the prompts name who the mail comes from (a domain or an address). Empty: the prompts quote the search. | `"example.com"` |
| `mail.ownSenders` | array of strings | `[]` | Your own and your coworkers' senders: an address (`me@example.net`, matched exactly) or a domain (`example.org`, also matching its subdomains), ignoring case. New mail from them in a task's thread is not flagged as a new reply. Empty: any new mail is. Settings › Mail › Own senders edits it as a comma-separated list. | `["me@example.net", "example.org"]` |
| `ticketPattern` | string | `""` | A .NET regular expression that finds ticket numbers in mail subjects and session text; case-sensitive unless the pattern says `(?i)`. Empty: no tickets. An invalid pattern counts as empty (the status line says so); each match has a 250 ms limit. A match counts only when it could be a task id (letters, digits, `_` and `-`, at most 40 characters). | `"(?<![A-Za-z0-9])TK-[0-9]{5}(?![0-9])"` |
| `ticketExample` | string | `""` | A ticket shown as an example in the prompts and the add-task dialog. | `"TK-12345"` |
| `_about` | string | — | A note about the file; ignored, kept. | |

When the app saves, it writes `defaultTool`, `autoStartBrief` and `tools`, and the mail, ticket, shell and `openIn`
fields only when they changed; every other field stays as it is.

### categories.json (or repo-config.json)

| Key | Type | Default | Meaning | Example |
|---|---|---|---|---|
| `<CATEGORY>` | object | — | A category: any top-level object with `repos`, `brandMapping` or `description`. Its name is the key (one line, not empty). `OTHER` always exists and is never written; `brands`, `brandAlias`, `brandHint`, `categoryOrder` and `_about` are never categories. | `"WEB": { ... }` |
| `<CATEGORY>.description` | string | `""` | What kind of mail belongs here; handed to the mail classifier as written. | `"the public website"` |
| `<CATEGORY>.repos` | object (label → path) | `{}` | The folders of the category, by label. | `{ "ROOT": "C:\\Work\\web" }` |
| `<CATEGORY>.brandMapping` | object (brand code or `*` → list of labels) | — | Which folders a task of each brand may start in, preferred first; `*` is any other brand or none. Only folders that exist are suggested. | `{ "ACM": ["ACM", "ROOT"], "*": ["ROOT"] }` |
| `categoryOrder` | list of names | file order | The order of the categories everywhere; categories it does not name follow in file order. | `["WEB", "ADMIN"]` |
| `brands` | list of objects | `[]` | The brands the classifier may answer: `code`, `name`, `aliases` (list), `description`. An entry without a code is skipped, and only the first entry per code counts. The categories editor accepts codes of 1 to 20 letters or digits. | `{ "code": "ACM", "name": "Acme", "aliases": ["Acme Corp"], "description": "" }` |
| `brandAlias` | object (name → code) | `{}` | Maps a brand name in an answer to its code; a name not listed is used in capitals. | `{ "Acme Corp": "ACM" }` |
| `brandHint` | string | `""` | The classifier's rule for brands that are not listed (set by hand; the settings page does not show it). | `"Use NONE for internal mail."` |
| `_about` | any | — | A note; ignored, kept. | |

Any other top-level value that is not a category object (for example a `"_comment"` text) is ignored and kept. The
categories editor keeps unknown keys and everything it did not edit; before each save it copies the previous file to
`categories.json.bak` (or `repo-config.json.bak`), overwriting the one before.

### app-config.json

| Key | Type | Default | Meaning |
|---|---|---|---|
| `dataRoot` | string | `""` | The data folder. Empty: the setup wizard opens, unless a folder above the program holds `repo-config.json` (an installation from before this file). A folder named here that does not exist opens the setup wizard with it filled in. `--root <folder>` on the command line overrides it for one run. Setup and Settings refuse a path with a space, a quote or a semicolon (no session could be started from it). |
| `language` | string | `"system"` | `zh-TW`, `en` or `system`. `system` (and any other value) means Traditional Chinese when the Windows display language is Chinese, else English. |
| `_about` | string | — | A note; ignored, kept. |

The app reads this file at start and writes it only when you change the data folder or the language.

## Sample files

The app ships two commented examples next to the program, in `Samples\`
([source](../src/AgentBoard.App/Samples)). Shortened:

`categories.sample.json`:

```json
{
  "categoryOrder": ["WEB", "ADMIN", "BATCH"],
  "brandAlias": { "Acme Corp": "ACM", "Globex Inc": "GLX" },
  "brands": [
    { "code": "ACM", "name": "Acme", "aliases": ["Acme Corp"], "description": "the consumer web shop" },
    { "code": "GLX", "name": "Globex", "aliases": ["Globex Inc"], "description": "" },
    { "code": "INI", "name": "Initech", "aliases": [], "description": "" }
  ],
  "WEB": {
    "description": "the public website: pages, sign-up, the shop and everything customers see",
    "repos": { "ROOT": "C:\\Work\\web", "ACM": "C:\\Work\\web\\acme", "GLX": "C:\\Work\\web\\globex" },
    "brandMapping": { "ACM": ["ROOT", "ACM"], "GLX": ["ROOT", "GLX"], "*": ["ROOT"] }
  },
  "ADMIN": { "description": "the back office that staff use", "repos": { "default": "C:\\Work\\admin" }, "brandMapping": { "*": ["default"] } },
  "BATCH": { "description": "scheduled jobs, imports and reports; only when the mail names a job or a report", "repos": { "default": "C:\\Work\\batch" }, "brandMapping": { "*": ["default"] } }
}
```

`settings.sample.json`:

```json
{
  "mail": {
    "enabled": true,
    "query": "from:example.com",
    "days": 14,
    "server": "claude.ai Gmail",
    "sender": "example.com"
  },
  "ticketPattern": "(?<![A-Za-z0-9])TK-[0-9]{5}(?![0-9])",
  "ticketExample": "TK-12345",
  "autoStartBrief": false
}
```

A complete data folder to look at is in [demo/data](../demo/data).
