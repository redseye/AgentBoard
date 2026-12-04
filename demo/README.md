# Demo data

`demo\data` is a small, invented data folder for trying AgentBoard without setting anything up. Every task, ticket,
company, mail address, folder and session in it is made up (Acme, Globex and Initech, `example.com`, tickets `TK-1xxxx`).

From the repository root:

```powershell
dotnet run --project src\AgentBoard.App -c Release -- --root demo\data --dry-run
```

What it holds:

- `tasks\`: four active tasks (one marked "Waiting"), four to start (two with a Mission folder, one added by hand) and
  three done.
- `records\`: two day-end records with their summaries (`*.notes.json`).
- `Mission\WEB_ACM\PRO1` and `Mission\BATCH_INI\PRO1`: an `INFO.TXT` each and a generated chart as the attachment.
- `settings.json` and `categories.json`: neutral options and categories (mail search `from:example.com`).

Keep `--dry-run`: the sessions are invented, so "Open selected" and "Start and open" should only show the command they
would run. "Open selected" skips the invented sessions (their folders and transcripts do not exist), and "Start and open"
reports a missing folder until you choose an existing one with "Browse…" (the folder you choose is saved in the task).
"Fetch mail", "Create Mission folder" and "Save day-end record" do not run in a dry run: they would call your own Claude
Code and write real mail, or the sessions really open on your computer, into this folder, so they only say that nothing
was run. Everything else still writes into this folder ("Start", Mark done, Add task, Save settings and so on), except
"Move to another group", which only says where the Mission folder would go;
`git checkout -- demo/data` and `git clean -fd demo/data` put it back.

The folders in `categories.json` (`C:\Work\...`) do not need to exist. See [docs/configuration.md](../docs/configuration.md)
for what each file holds.
