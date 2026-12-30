# Spec addendum: more chat actions and "which one do you mean?" (#278)

Adds to [`chat-confirmation-card.md`](chat-confirmation-card.md) (the card) and [`chat-organization-records.md`](chat-organization-records.md) (the record block and notices). Layout, states, focus, announcements and trust rules stay as written there. This file holds only what is new.

Two things are new:

- Three more actions on the same card: `set_document_expiry`, `set_action_item_status`, `review_finding`. The core writes the title and details. After Confirm, `result` is `{ kind: "document" | "action_item" | "finding", id, establishmentId, inspectionId? }`.
- A new answer part, `needs_target`: the assistant could not tell which record the user meant, or there is nothing the action applies to. No card is shown. The live stream event is `{ tool, title, candidates: [{ title }] }`; the part stored with the conversation is `{ type, tool, title, count }`, with no titles (§5).

## 1. Confirm's label (`copy.chat.proposal.verbs`)

| `action` | Confirm | Working |
|---|---|---|
| `set_document_expiry` | Save expiry date | Saving… |
| `review_finding` | Save review | Saving… |
| `set_action_item_status` | Update action | Updating… |

- Accept and reject share "Save review"; done and reopen share "Update action"; setting and clearing a date share "Save expiry date". The web knows only the `action` code. The decision, the new status and the new date are in the core's details, and the web never reads a detail's text to pick a label.
- Cancel, the responsibility sentence and the expiry footer are unchanged.

## 2. Confirmed row

| `result.kind` | Title | Link | Goes to | Shown with |
|---|---|---|---|---|
| `document` | Confirmed. The expiry date was saved. | Open document, 16px `FileText` | `paths.document(result.id)` | `documents.read` |
| `finding` | Confirmed. The review was saved. | View inspection, 16px `ClipboardCheck` | `paths.inspection(result.inspectionId)` | `inspections.read` |
| `action_item` | Confirmed. The action was updated. | View inspection, 16px `ClipboardCheck` | `paths.inspection(result.inspectionId)` | `inspections.read` |

- The line under the title, the Text action style, `arrivalState` and the focus rule (status row, never the link) are #277's.
- The link shows only when `result.establishmentId` is the selected establishment. Otherwise a second line replaces it: "It belongs to another establishment. Switch to it to open the document." for a document, and the existing inspection line for the other two.
- A `finding` or `action_item` result without a string `inspectionId` shows no link and no extra line. `toPendingAction` must keep `inspectionId`; today it drops it.
- There is no link to the finding itself: `routes.ts` has no route for one, and none is added here.
- An unknown `result.kind` keeps "Confirmed." with no link.

## 3. Refusals at confirm

Two groups. The first is #277's refused state: the note sits above the buttons, Confirm stays, and the note ends with "Nothing was done. You can confirm again until {when}."

| Cause | Icon | Title | First line |
|---|---|---|---|
| 409 `inspection_not_completed` | `CircleAlert` | This inspection can't be reviewed right now. | Findings and actions can be changed only once the inspection has completed. |
| 429 `rate_limited` | `CircleAlert` | unchanged (#277) | unchanged |
| any other refusal (fallback) | `CircleAlert` | Normetry refused this action. | (only the shared paragraph) |

The second group is new: the card can no longer succeed, because the record is gone or the stored change no longer passes validation. Pressing Confirm again would get the same answer, so the card behaves as it does after a 403: Confirm, the sentence and the footer go, Cancel stays, and focus that was on Confirm moves to the note. These notes do not get the "confirm again" paragraph.

| Cause | Icon | Title | Line |
|---|---|---|---|
| 404 `document.not_found` | `CircleAlert` | This document isn't available anymore. | It may have been deleted. Nothing was done. Cancel this and ask again if you still need it. |
| 404 `finding.not_found` | `CircleAlert` | This finding isn't available anymore. | Nothing was done. Cancel this and ask again if you still need it. |
| 404 `action_item.not_found` | `CircleAlert` | This action isn't available anymore. | Nothing was done. Cancel this and ask again if you still need it. |
| 400 `validation` | `CircleAlert` | This change can't be saved as proposed. | Nothing was done. Cancel this and ask again. |

- **In `proposals.ts`:** under #277 every 404 turned the card into "This action is no longer available." Now only a 404 without one of the three record codes does that (`pending_action.not_found` included). The three record codes get their note.
- The core's field errors on a `validation` refusal are not shown. The copy is fixed.
- 403, network failure, 5xx, `already_decided` and `expired` are unchanged.

## 4. A long rejection reason in the details

- The reason is a detail row like any other. The web does not know which row it is, and does not need to.
- Every `<dd>` keeps `wrap-break-word` and gains `whitespace-pre-wrap`, so line breaks the person typed show as they will be saved. It drops `tabular-nums`: the values are now prose, and tabular figures widen the hyphen of "Non-compliant".
- Nothing is clamped, truncated or collapsed, and there is no "Show more". The person confirms the whole text, so the whole text is on screen.
- The card stays unbounded. A 1,000-character reason makes it about 700px tall at 360px, which is accepted: the buttons must never sit inside a scroller.
- From 640px the row keeps the 1:2 grid; below, the label sits above the value.

## 5. The `needs_target` part

**Layout.** One slot in the bubble, with 16px around it like any record part, holding two existing primitives 8px apart:

1. An Inline notice (`Notice`) with the question or the "nothing to apply to" statement.
2. With one candidate or more, a `RecordBlock` under it with the titles. With none, the notice alone.

The notice carries the question because a `RecordBlock` header is too quiet for it. The block keeps the label "Your organization's records", so the titles read as the organization's data, not as the assistant's words.

**Notice copy, by `tool`** (own entries only; an unknown tool takes the last row):

| `tool` | With candidates: title | Empty: title | Empty: line |
|---|---|---|---|
| `set_document_expiry` | Which document do you mean? | This establishment has no documents. | There is no expiry date to set. Nothing was done. |
| `review_finding` | Which finding do you mean? | There are no findings to review. | Findings come from this establishment's latest completed inspection. Nothing was done. |
| `set_action_item_status` | Which action do you mean? | There are no actions to update. | Actions come from this establishment's latest completed inspection. Nothing was done. |
| any other | Which one do you mean? | There is nothing this applies to. | Nothing was done. |

- With candidates the notice has two lines, the same for every tool: "Normetry couldn't tell which one your message refers to. Nothing was done." and "Ask again and name it as it appears below." A reply holding only the name produces no card: the assistant proposes an action only when the message itself asks for it (for example "Set the expiry of Pest control certificate 2026 to 31 March 2027").
- The part does not say whether several fit or none clearly did, so one copy covers both. It is also right when a single title is listed.
- The part's `title` is not shown.

**Record block.**

| Element | Content |
|---|---|
| Icon, label | `Database`, "Your organization's records" (defaults) |
| Title | Documents / Findings from the latest inspection / Actions from the latest inspection / Records |
| Count | the number of titles shown: 1 document, {count} documents / 1 finding, {count} findings / 1 action, {count} actions / the existing rows pair; at the cap, "First 100" for every tool, since the part carries no total |
| Body | a `<ul>`; each `<li>` at least 36px, padding 8/12, 13px `--text-primary`, `wrap-break-word`, 1px `--border` between rows, no hover |
| Footer | the existing "Read {when}. These records may have changed since.", stamped as a `data` part is |

- Order is as sent. A candidate without a non-blank string `title` is dropped.
- **Cap:** at most 100 titles (`MAX_ROWS`, also the core's cap), in the existing 320px scroller with its tab stop when it overflows. The part carries no total, so when 100 titles show, a 12px `--text-secondary` line under them reads: "Showing the first 100. A record beyond these can't be changed from the chat: open it in Normetry." Beyond the first 100 the core neither lists nor accepts a record, so the line must not tell the person to ask again.
- A part whose `candidates` is not an array, or whose non-empty list has no usable title, shows the `unavailable_data` notice instead: the action line for the three tools, the records line for a tool the web does not know. It must not read as "no documents".

**Icons.**

- With candidates: `CircleQuestionMark`, 16px, `--text-secondary`. The assistant is asking. `CircleAlert` would read as a fault and `Lock` as a refusal.
- Empty: `SearchX`, the chat's "looked and found nothing" glyph.

**A reopened conversation.** The titles are the organization's data: they are shown once, live, and are not stored with the conversation, so a person who has since lost the read permission cannot read them again. A stored part carries only `count`.

- `count` above 0: the notice alone, with the tool's "Which … do you mean?" title, `CircleQuestionMark`, and the lines "Normetry couldn't tell which one your message referred to. Nothing was done." and "The list shown then isn't kept. Ask again to see it." No record block.
- `count` 0: the empty copy above, unchanged.
- A live part the person keeps on screen stays as it is, titles included, until the conversation is loaded again.
- A stored part with neither a list nor a whole `count` of 0 or more shows the `unavailable_data` notice.

**Arrival, history, screen reader.**

- It waits for the parts before it and fades in whole, as a record block does. A turn holding only this part is a complete answer, not a refusal. `Answer.tsx` needs its own branch for it: the current default would draw it as a `RecordNotice`.
- Live only, polite, each said once: the notice's title, then its lines, then the count ("5 documents", or "First 100" at the cap). Titles are not read out; the user moves to the list. History is silent.
- No `role="status"` or `role="alert"` on the notice. Arrival never moves focus. The only tab stop is an overflowing scroller.

**At 360px.** The content is about 188px wide. Titles of up to 200 characters wrap, the notice wraps, and nothing truncates or scrolls sideways. About six wrapped rows show before the scroller starts.

**What it must not do.**

- Titles are not buttons or links in this version. They are plain text that can be selected and copied.
  - The part carries no ids by design (ADR 019), so a click could only send the title as a new message, which costs a quota message and goes through the resolver again.
  - A title is the tenant's text arriving through the AI service. Nothing from it may become a control.
  - A pressable row inside an action flow would look like choosing or confirming. Only the core's card does that.
- No "Try again", no button of any kind, no status colours, no mint.
- No title as HTML, a link, an attribute, a class or a lookup key. A URL stays text.
- No second read of the records, and no title in logs, analytics or error reports.

## 6. Profile editor (AI agents group)

Order after "Propose an inspection": document expiry, finding review, action status. This is the areas' order, with review before actions as on the inspection screen. It is the key order in `copy.permissions`.

| Key | Label | Description | `toolRequirements` |
|---|---|---|---|
| `mcp.set_document_expiry` | Propose a document's expiry date | Lets the agent see the titles of the establishment's documents and prepare a change to one's expiry date. It is saved only after the person confirms it in Normetry. | `documents.upload` |
| `mcp.review_finding` | Propose a finding review | Lets the agent see the finding titles of the latest inspection and prepare accepting or rejecting one. It is saved only after the person confirms it in Normetry. | `inspections.review` |
| `mcp.set_action_item_status` | Propose an action's status | Lets the agent see the actions of the latest inspection and prepare marking one done or reopening it. It is saved only after the person confirms it in Normetry. | `inspections.review` |

- Each description says the agent sees titles: that is what ADR 019 newly allows, and an administrator should read it where they grant it.
- The existing note then reads, for example, "Won't work yet: this profile also needs “Upload documents”." Its announcements are unchanged.
- No `.read` requirement is listed: granting `documents.upload` or `inspections.review` already grants the area's read.

## 7. Contract and copy plumbing

- `api/contract.ts`:
  - `partTypes.needsTarget` and its stream event;
  - the three codes in `actions` and in `actionTools`, so `unavailable_data` uses the action copy;
  - `resultKinds.document`, `finding`, `actionItem`;
  - `problemCodes` for `document.not_found`, `finding.not_found`, `action_item.not_found`, `inspection_not_completed`;
  - the three `permissions.mcp` entries.
- Every string above goes in `copy.ts`: card strings under `chat.proposal`, the part's under `chat.needsTarget` with one entry per tool, counts as one/other pairs. No sentence is concatenated.
- No new primitive. `RecordBlock`, `Notice`, `textAction` and `useRefocusWhenGone` are used as they are.
- `DESIGN.md`: add "a `needs_target` notice with its titles" to the Chat row's list of parts, link this file from the Ask the Regulation row in §8, and add to the Confirmation card row that Confirm, the sentence and the footer also go when the action can no longer succeed.

## 8. Decisions, and what is not built

1. **A refusal that cannot succeed removes Confirm (§3).** #277 kept Confirm after every rule refusal. For a deleted record or a failed validation that would leave a button that can only fail.
2. **Only an unrecognised 404 means "no longer available" (§3).** This replaces #277's rule for 404.
3. **The 100-title line is a guess (§5).** It shows whenever 100 titles arrive, since the part has no total, and the count then reads "First 100" so it is never taken for one. A `total` on the part would make both exact. The line sends the person to the screen, not to another message: a record beyond the first 100 cannot be picked from the chat.
4. **Candidate titles are shown once, live (§5).** They are the organization's data, so they are not stored with the conversation and a reopened one shows the notice alone, saying the list isn't kept. This keeps a title from being read again after the read permission is taken away.
5. **Not built:**
   - choosing a candidate by pressing it;
   - a second field to tell apart two records with the same title (they show as sent, twice);
   - a link from the Confirmed row to the finding itself;
   - Confirm labels that name the decision ("Reject finding"), which would need a field from the core.

## 9. Review checklist

**Card**

- [ ] Confirm reads "Save expiry date", "Save review", "Update action"; working "Saving…", "Saving…", "Updating…"; an unknown action still reads "Confirm".
- [ ] No label, icon or link is chosen by reading a detail's text.
- [ ] Each confirmed title matches §2. "Open document" needs `documents.read`; "View inspection" needs `inspections.read`; both need the selected establishment.
- [ ] Another establishment shows the matching "Switch to it" line; a missing `inspectionId` shows no link.
- [ ] `inspection_not_completed` shows its note with the "confirm again" paragraph and keeps Confirm.
- [ ] The three record `not_found` codes and `validation` show their notes, remove Confirm, the sentence and the footer, keep Cancel, and move focus from Confirm to the note.
- [ ] A 404 with no record code still shows "This action is no longer available."
- [ ] A 1,000-character reason with line breaks shows whole, wrapped, with its breaks, no clamp and no scroller, at 360px and at 1280px.
- [ ] axe passes for the three pending cards, the three confirmed cards and a "cannot succeed" note.

**`needs_target`**

- [ ] Notice and block sit 8px apart with 16px around the pair, both `--bg-inset`, no border, no status colour, no mint.
- [ ] Each tool shows its own title and its empty copy; an unknown tool shows the generic row.
- [ ] Zero candidates: the notice alone, with `SearchX`. With candidates: `CircleQuestionMark` and the two fixed lines.
- [ ] The block has the records label, the tool's title, the count pair, a `<ul>` with separators and the "Read {when}" footer.
- [ ] 100 titles show the "first 100" line; more than about eight scroll within 320px with a focusable scroller.
- [ ] Titles are text: not focusable, no pointer cursor, no hover, selectable. A title with HTML or a URL shows literally.
- [ ] A malformed `candidates` shows the action's `unavailable_data` notice, never "no documents".
- [ ] A turn with only this part is not a refusal. A live part fades in after the parts before it, with no fade under reduced motion and none from history.
- [ ] A live part announces title, lines and count once, politely. History announces nothing. Focus never moves.
- [ ] At 360px there is no horizontal scroll, and a 200-character title wraps.
- [ ] A reopened conversation shows the notice alone: the question with "The list shown then isn't kept. Ask again to see it." for a count above 0, the empty copy for 0, and no titles.
- [ ] axe passes for: with candidates, one candidate, empty, 100 candidates, reopened.

**Profile editor**

- [ ] The three rows follow "Propose an inspection" in the order of §6, with their descriptions.
- [ ] Each shows the "Won't work yet" note while its data permission is missing, and announces it.

**Copy**

- [ ] Every string comes from `copy.ts`; counts use one/other pairs; nothing compares a literal outside `contract.ts`.
