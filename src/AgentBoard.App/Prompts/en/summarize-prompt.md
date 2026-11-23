Write a short progress summary for each of a batch of Claude Code sessions, so that the next day the user sees at a glance what each session is about and what to do next.

The input follows these instructions as a JSON array; each element is one session:

- `n`: a number; return it unchanged.
- `name`, `cwd`: the session name and its working folder.
- `status`: the state when it was recorded; `busy` means it was still working.
- `title`: a title the system generated; may be empty.
- `firstPrompt`: the user's first prompt.
- `lastPrompts`: the user's last few prompts, oldest first.
- `lastAssistant`: the text of Claude's last reply; when too long, its middle is cut and marked `[...]`.

For every session, return three fields:

- `topic`: what the session works on, in one sentence of at most 10 words. Prefer `title`; without one, condense the prompts.{{#ticketPattern}} Leave out ticket numbers{{#ticketExample}} (such as {{ticketExample}}){{/ticketExample}}; the program picks them up separately.{{/ticketPattern}}
- `progress`: how far it got. Two to four sentences of concrete facts: what was changed, how far it was verified, what is still missing. Keep file names, paths and numbers that will be useful the next day.
- `next`: the next step. One or two sentences, written as something the user can act on directly the next day.

Rules:

1. Write only from the input. When it is not enough to tell, write "Not enough in the record to tell; check after opening the session" in that field. Do not guess or make things up.
2. When `lastAssistant` is waiting for the user to answer, confirm or provide something (for example asking for a ticket number, or asking the user to confirm an assumption), `next` must say plainly what it is waiting for.
3. When the work is finished and nothing is left to do, `next` is "Done, nothing left to do".
4. For a session whose `status` is `busy`, start `progress` with "Still working when it was recorded; shutting down interrupts it." and make `next` remind the user to have it continue the interrupted work after opening it.
5. When `lastPrompts` is empty or holds only system messages, still write from `lastAssistant`.
6. Always write in English. No pleasantries, and no suggestions that are not in the input.

Output JSON only, with no other text, explanation or Markdown fence, in this format:

{"sessions":[{"n":1,"topic":"…","progress":"…","next":"…"}]}

`sessions` has exactly as many elements as the input has sessions, matched by `n`.
