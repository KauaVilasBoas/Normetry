# 017. Write the audit trail from the transaction behavior

- **Status:** Accepted
- **Date:** 2026-12-29

## Context

An organization's administrator needs one place that answers who changed what, when and how (#276). Some rows already carry part of it (who uploaded a version, who reviewed a finding), and the MCP server writes a log line per tool call (ADR 015). Neither covers every change, and neither can be listed or filtered. #277 will let the chat propose actions that a user confirms, and those must be told apart from actions done on the screens.

Every command already runs inside `TransactionBehavior` (ADR 009). It knows a command from a query, when the command succeeded and when its transaction rolled back.

## Decision

- `core.audit_events` holds one row per attempted command: tenant, time, the caller's `sub`, the action, the target's kind and id, the channel, the outcome, and for the chat channel the conversation and the confirmed proposal. It is tenant-owned and under RLS like every other table of `core`.
- A row holds ids and fixed names only. The action is the command's type name without `Command`. The target kind comes from a fixed list. The outcome is `succeeded`, the refusal's error code, or `unexpected` for an exception. No argument value and no error message is stored.
- `TransactionBehavior` writes the row through `CommandAudit`, so no handler has to. The row of a command that succeeded is added to the command's own unit of work, so the change and its row commit together or not at all. The row of a command that was refused or threw is saved in a second transaction on the same context, after the rollback. When that second write fails, a warning is logged with type names only, and the caller still gets the refusal or the exception.
- A request its caller cancels before the handler returned rolls back and leaves no row: the caller leaving is not a failure of the command. Once the handler returned success, the save and the commit ignore the request's cancellation, so the change and its row are both kept. Any other cancellation, such as a timeout inside the command, is `unexpected`.
- A command says what it targets by implementing `IAuditedCommand`, or it carries `[NotAudited("reason")]`. An architecture test fails on a command with neither or with both. Audited: the commands a person decides. Left out: the user sync on sign-in, the chat message count, the progress events of ingestion and inspection, and the two timeout sweeps. The start of that work is audited, and its state is on its own row.
- Input that validation rejects leaves no row. The validation behavior answers before the transaction, so nothing was attempted against data.
- The actor is always a user's `sub`. There is no system actor, because nothing without a person behind it is audited.
- The channel comes from a scoped `IAuditOrigin` and is `ui` by default. Only the confirmation of a chat proposal (#277) sets `chat`, in code. Nothing reads a channel from a header, a body or a query string.
- The table is append-only for the running application. `app_core` has `INSERT` and `SELECT` on it, and its two policies cover only those. There are no foreign keys, so a row outlives its target and its user.
- `GET /audit-events` lists the tenant's rows, newest first, behind the new permission `audit.read`. Paging is by keyset on `(occurred_at, id)` with an opaque cursor, served by the index `(tenant_id, occurred_at DESC, id DESC)`. Owner holds `audit.read`; Manager and Auditor get it only when an administrator grants it.

## Consequences

- A new command cannot skip the trail by accident: the build's tests fail until it declares a target or a reason.
- Every audited command costs one more `INSERT`. A refused one opens a second short transaction.
- Profile commands save in Lumen outside the request's transaction (ADR 016). When the core save fails after Lumen saved, the row says `unexpected` although part of the change exists. A caller who disconnects can no longer cause this, because the save does not follow the request's cancellation. A database failure still can, and so can a cancellation while the handler runs, between Lumen's write and the handler's return. That last case leaves no row at all. A test pins the first case.
- A refusal's row can be lost when the second write fails. A lost row leaves a warning in the log and the user still gets the 404 or 409. The alternative was to turn that refusal into a 500.
- A refusal that a handler returns with the `validation` code is audited, because it comes back through the transaction. Only what the validation behavior stops is left out.
- The actor is a `sub`, and `GET /users` returns the `core.users` id. A screen that shows names needs one of the two to carry the other.
- Rows are kept forever for now. Retention comes with the other retention jobs (#241).
- The per-row facts and the MCP log line stay as they are. The trail does not replace them.
- We would revisit this if background work needs an entry of its own (a system actor), or if the volume calls for partitioning by time.

## Alternatives considered

- **A separate audit behavior with its own connection** — it would sit outside the transaction for refusals and inside it for successes, and a success row could commit without its change, or the reverse.
- **A database trigger per table** — it sees rows and knows neither the command's name nor its channel, and profile changes live in tables the core does not own.
- **Each handler writes its own row** — a new command could forget it, and nothing would notice.
- **Explicit action constants** — a second list to keep in step with the commands. The type name is already stable and reviewed. Renaming a command changes the action of new rows, which the rename's review has to weigh.
- **Offset paging** — it repeats or skips rows while new ones arrive.
