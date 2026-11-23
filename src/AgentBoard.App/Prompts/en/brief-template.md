# Task: {{subject}}

- Ticket: {{ticket}}
- Sender: {{from}}
- Mail date: {{date}}
- Category / brand: {{category}} / {{brand}}
- Gmail thread ID: {{threadId}}

## Mail summary

{{summary}}

{{#mission}}
## Mission folder

{{mission}}

The full task spec, the original mail and its attachments (pictures included) are in this folder; read INFO.TXT first. Use the Gmail tools to read the thread only when something you need is not in the folder.
Save what this task produces (SQL scripts, deployment packages, notes, ...) in this folder.

{{/mission}}
## Before you start, in this order

{{#mission}}
1. Read INFO.TXT and the attachments in the Mission folder first. The summary above was written automatically by a background program; the original mail in INFO.TXT is what counts. Only for something missing from the folder, use the Gmail tools to read the thread ID above (read only; do not change or reply to any mail).
{{/mission}}
{{^mission}}
1. This summary was written automatically from the mail by a background program and may be incomplete. When you need the full mail or details of an attachment, use the Gmail tools to read the thread ID above (read only; do not change or reply to any mail).
{{/mission}}
2. First tell the user how you understand this task, your assumptions, and how you plan to verify that it is done, and wait for the user to confirm before you change anything.
3. The ticket of this task is {{ticket}}. Use it when you commit; if the ticket above is empty, ask the user before committing as usual.
