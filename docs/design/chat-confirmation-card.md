# Spec: Confirmation card in the chat (#277)

A user can ask the assistant to do what a button does. The first action is starting a simulated inspection. The assistant changes nothing: the answer carries a `proposal` part, and the chat draws it as a confirmation card with a title and details written by the core, the time it expires, and Cancel and Confirm. Pressing Confirm is the user's own act, sent from the browser to the core with the user's sign-in. The action then runs as the button would, and the card shows the result.

The card is drawn by the product from structured data and fixed copy, never from model prose. Everything below adds to DESIGN.md §5 (Chat, Record block, Inline notice) and to [`chat-organization-records.md`](chat-organization-records.md). What is not mentioned stays as it is there.

The answer's part, in the stream and in a stored message, carries only a reference:

```
{ type: "proposal", id, tool, title }
```

The card's content always comes from the core, read with `GET /pending-actions?conversationId=`:

```
{ id, action, title, details: [{ label, value }],
  status: Pending | Confirmed | Cancelled | Expired,
  expiresAt, decidedAt,
  result: null | { kind: "inspection", id, establishmentId } }
```

The part's `title` is a fallback label for the header while the core's copy loads, and nothing else. The title, details, status and expiry a person confirms are the core's own.

## 1. Place in the answer

- The card is one more part inside the assistant bubble, in arrival order, with 16px between it and whatever is next to it. An answer holds at most one card.
- A turn holding only a card is a complete answer. It never shows the refusal message.
- No claim says the action happened. The card is the assistant's whole statement about the action.
- A live card appears whole, with the record block's fade, once every part before it has finished revealing. Arrival never moves focus.
- Live and history are one code path. The part places the card and names it; the card then reads the conversation's actions from the core.
  - The read runs when a conversation's first card is drawn, so a conversation without cards asks the core nothing.
  - When a `proposal` part arrives in a live answer, the web refetches `GET /pending-actions?conversationId=`.
  - Until that read answers, the card shows its header with the part's title and the row "Checking the current status…" with the Small ring. It has no details and no buttons.
  - Once the read answers, the card shows the core's title, details, expiry and buttons.

```
 (N)  ┌ bubble ─────────────────────────────────────────────────┐
      │ ┌ card (--bg-inset) ──────────────────────────────────┐ │
      │ │ [user-check] Proposed action                        │ │
      │ │              Start a simulated inspection           │ │
      │ │ Establishment     Bistro São Paulo                  │ │
      │ │ Regulation        Anvisa RDC 216/2004               │ │
      │ │                                                     │ │
      │ │ Nothing has been done yet. If you confirm, Normetry │ │
      │ │ does this in your name and records it in the audit  │ │
      │ │ trail.                                              │ │
      │ │                                                     │ │
      │ │                      [ Cancel ] [ Start inspection ]│ │
      │ │ You can confirm until Dec 29, 2026, 3:52 PM.        │ │
      │ └─────────────────────────────────────────────────────┘ │
      └─────────────────────────────────────────────────────────┘
```

## 2. The card

The frame is the Record block: `--bg-inset`, `--radius-sm`, no border, full width of the bubble's content. It is one level only, with no bordered card inside the bubble.

- **Header** (padding 12/12/8), beside a 16px `UserCheck` in `--text-secondary`:
  - Label: "Proposed action", 11px/500 `--text-secondary`. This line is what tells the card apart from the regulation and from the organization's records, in text.
  - Title: the core's `title`, 13px/600 `--text-primary`, wrapping. Until the core's copy arrives, the part's `title`. A blank title reads "Action".
  - There is no count.
- **Details** (padding 0/12): a `<dl>` drawn like the generic record fields, shown only from the core's copy.
  - Label: 12px `--text-secondary`. Value: 13px `--text-primary`, `wrap-break-word`, not tabular: the values are prose (a title, a verdict, a reason), and tabular figures widen a hyphen.
  - From 640px it is a 1:2 grid; below 640px the label sits above the value.
  - Rows are in the order sent. A row without a string label and value is dropped. With no details the list is left out.
- **Responsibility sentence** (padding 0/12, 12px above): 13px `--text-secondary`, shown only while Confirm is shown.
- **Note** (only after a refused or failed confirm, §4): the Inline notice, between the sentence and the buttons.
- **Buttons** (padding 0/12, 12px above): right-aligned, 8px apart, in this DOM order:
  - Cancel: secondary.
  - Confirm: primary, labelled with the action's verb.
  - Both are 36px tall. The card is `--bg-inset`, so the secondary hovers to `--bg-elevated`; do not pass `onElevated`.
- **Footer** (padding 8/12/12): 11px `--text-secondary`, tabular, with the expiry (§5). Shown only while Confirm is shown.
- **Status row** (loading and decided states, §3): the Inline notice in place of the sentence, buttons and footer. It sits on the same `--bg-inset`, so no second surface shows.

Once the core's copy is there, the details stay in every state. A decided card still says what was confirmed, cancelled or left to expire.

## 3. States

"Pending" on screen means the core returned status `Pending` and `expiresAt` is still in the future by the browser clock. The core is the authority: a confirm it refuses as expired also flips the card.

| State | When | What shows |
|---|---|---|
| Status loading | the read has not answered yet, live or in history | header with the part's title and "Checking the current status…"; no details, no buttons |
| Pending | status `Pending`, not expired | details, sentence, Cancel and Confirm, expiry footer |
| Working | the confirm or cancel request is in flight | as pending; the pressed button shows the Small ring and its working label; both buttons are `aria-disabled` and ignore presses, and the one that was not pressed is dimmed as the Disabled control; the group is `aria-busy` |
| Confirmed | status `Confirmed` | details and the status row with a link to the inspection |
| Refused by the action's rule | confirm returned the command's own refusal | as pending, with a note saying why; Confirm stays available until expiry |
| Profile no longer allows it | confirm returned 403 | details, a `Lock` note and Cancel only; Confirm, the responsibility sentence and the expiry footer are removed |
| Cancelled | status `Cancelled` | details and the status row |
| Expired | status `Expired`, or pending past `expiresAt` | details and the status row |
| Could not be reached | network failure or 5xx on confirm or cancel, and the card is still pending | as pending, with a note; both buttons stay |
| Status unknown | the read failed, live or in history | the header, the details if an earlier read gave them, and a status row with "Try again"; no Cancel or Confirm |
| No longer available | 404, the card's id is missing from the read, or a status the web does not know | the header, the details if known, and the status row; no buttons |

Rules that tie the states together:

- Cancel and Confirm are offered only on the core's own copy of the card. A card whose read has not answered, or failed, never shows them.
- A refused confirm changes nothing on the server. The card stays pending and the note is local: it is not stored and is gone after a reload.
- `pending_action.already_decided` and `pending_action.expired` on confirm or cancel are not shown as errors. The web refetches the conversation's cards and shows the status the core returns.
- After a network failure the outcome is not known, since the request may have reached the core. The web refetches the cards first.
  - If the refetch answers with another status, the card shows that status and no note.
  - If the card is still pending, or the refetch fails too, the card shows "Could not be reached" on the copy it has, so the press always gets an answer. Pressing Confirm again is safe, because the core runs the action at most once.
- After a successful confirm or cancel, the response's card replaces the cached one.
- After a 403, Confirm stays removed until the card is mounted again, and the sentence and the expiry footer go with it: both are about confirming. The group is then not described by a footer. Cancel remains so the user can clear the card from their pending limit.
- A note stays through the next press and goes when that press is answered.
- One `setTimeout` per pending card fires at `expiresAt` and flips it to Expired. Nothing else is timed.

## 4. Copy by state (English)

### Pending

| Element | Text |
|---|---|
| Label | Proposed action |
| Untitled | Action |
| Sentence | Nothing has been done yet. If you confirm, Normetry does this in your name and records it in the audit trail. |
| Confirm, `start_inspection` | Start inspection |
| Confirm, an action the web does not know | Confirm |
| Cancel | Cancel |
| Footer | You can confirm until {when}. |

### Working

| Element | Text |
|---|---|
| Confirm, `start_inspection` | Starting… |
| Confirm, unknown action | Confirming… |
| Cancel | Cancelling… |

### Loading and decided (status row: title, then line)

| State | Icon | Title | Line |
|---|---|---|---|
| Status loading | Small ring | Checking the current status… | (none) |
| Confirmed, `result.kind` = `inspection` | `CircleCheck`, mint | Confirmed. The inspection was requested. | You confirmed this on {when}. |
| Confirmed, any other result | `CircleCheck`, mint | Confirmed. | You confirmed this on {when}. |
| Cancelled | `CircleX` | Cancelled. Nothing was done. | You cancelled this on {when}. |
| Expired | `TimerOff` | Expired. Nothing was done. | It wasn't confirmed by {when}. Ask again if you still want it. |
| No longer available | `CircleAlert` | This action is no longer available. | Nothing was done. |
| A status the web does not know | `CircleAlert` | This action is no longer available. | (none: the web cannot say that nothing was done) |
| Status unknown | `CircleAlert` | Couldn't load this action's current status. | Check your connection and try again. Button: Try again |

- `{when}` is `dateTime()` of `decidedAt` (of `expiresAt` for Expired). Always the full date and time, as in the record block's footer.
- If `decidedAt` is missing or does not parse, the line is left out.
- "Try again" is a secondary button in the notice's action slot. It refetches the conversation's cards.
- **Link on Confirmed:** "View inspection", the Text action (mint 12px/500, 24px tall) with a 16px `ClipboardCheck`, in the notice's action slot. It goes to `paths.inspection(result.id)`.
  - It shows only when the user holds `inspections.read` and `result.establishmentId` is the selected establishment.
  - For another establishment a second line replaces it: "It belongs to another establishment. Switch to it to open the inspection."
  - Without `inspections.read` there is no link and no extra line.

### Notes on a pending card (Inline notice: title, then lines)

Every refusal note ends with the same second paragraph: "Nothing was done. You can confirm again until {when}."

| Cause | Icon | Title | First line |
|---|---|---|---|
| 409 `inspection_running` | `CircleAlert` | An inspection is running. (`inspections.runningTitle`) | You can run another one when it finishes. (`inspections.runningBody`) |
| 429 `inspection_quota` | `CircleAlert` | Your organization has run all of today's inspections. (`inspections.quotaTitle`) | You can run another inspection {when}. (`inspections.quotaBody`) |
| 409 `inspection_capacity` | `CircleAlert` | `inspections.capacityTitle` | `inspections.capacityBody` |
| 409 `no_indexed_documents` | `CircleAlert` | This establishment has no indexed documents yet. | `inspections.noDocumentsBody` |
| 429 `rate_limited` | `CircleAlert` | Too many requests right now. (`inspections.rateLimitedTitle`) | Try again {when}. (`inspections.rateLimitedBody`) |
| any other refusal | `CircleAlert` | Normetry refused this action. | (only the shared second paragraph) |
| 403 `permission.denied` | `Lock` | Your profile no longer allows this action. | Nothing was done. An administrator can change that in Settings › Profiles. |
| network failure or 5xx | `WifiOff` | Couldn't reach Normetry. | This may not have gone through. Check your connection and try again. |

- The 403 note and the network note do not get the shared second paragraph.
- `{when}` in the quota and rate limit lines is `untilReset()` from the `Retry-After` header, worked out once when the refusal arrives. It does not tick.
- Confirm is not held after a quota or rate limit refusal. Pressing it again asks the core again.
- "Settings › Profiles" is plain text, not a link, as in the `not_allowed` notice.
- No note has a "Try again" button. Confirm is the retry.

### An action that could not be prepared (`unavailable_data` for an action tool)

When no card could be created, the answer carries the existing `unavailable_data` notice. For a notice whose tool is an action, the copy is its own, because nothing was read:

| Element | Text |
|---|---|
| Title | “{title}” isn't available right now. |
| Line | The action couldn't be prepared. Nothing was done. Ask again in a few minutes. |

The icon stays `CircleAlert`. The `not_allowed` notice is unchanged: "Your profile doesn't allow “{title}”."

## 5. Expiry display

The footer gives an absolute time: "You can confirm until Dec 29, 2026, 3:52 PM." There is no ticking countdown, for four reasons:

- A countdown puts pressure on a decision the user should take calmly.
- It changes text every second, which is noise for screen readers and motion for everyone else.
- The browser clock is not the authority, so a precise countdown would promise more than the web knows.
- The lifetime is ten minutes. An absolute time is enough to judge it.

The full date and time is used, not a bare "3:52 PM", because a reopened conversation may be read the next day. When the time passes, the card flips to Expired once (§3).

## 6. Icons

All are Lucide outline, 16px, `aria-hidden`, and `--text-secondary` unless said otherwise.

| Icon | Where | Why |
|---|---|---|
| `UserCheck` | card header | A person approving. It says who acts, and it is not `Database` (records) or `FileText` (documents). |
| `CircleCheck`, mint | Confirmed | The app's "done" glyph (Indexed pill, Checklist). Mint, not `--success`: green means Compliant. |
| `CircleX` | Cancelled | The Rejected review pill's glyph: a person said no. It is not a fault, so no red. |
| `TimerOff` | Expired | Time ran out. `Clock` is the Waiting pill's, which means something is still coming. |
| `CircleAlert` | refusals, no longer available, status unknown | The glyph "not available right now" already uses across the chat. |
| `Lock` | profile no longer allows it | The same sign as the `not_allowed` notice: access is set by the profile. |
| `WifiOff` | could not be reached | The chat's and the live notices' connection glyph. |
| `ClipboardCheck` | "View inspection" link | The Simulated Inspection nav icon, so the link shows where it leads. |

There is no amber and no red anywhere in the card. An expired proposal needs no attention, unlike an expired document, so it does not use the Attention style.

## 7. Keyboard and focus

- Tab order is DOM order: the parts before the card, then Cancel, then Confirm, then the parts after it. On a confirmed card the one stop is "View inspection". Any other decided card has no stop, except "Try again" on Status unknown.
- Cancel comes first, as in the Alert dialog, so the first stop on a card is the safe one.
- Arrival never moves focus, and neither does the core's copy arriving. The composer keeps focus, and Enter in the composer sends a message and nothing else.
- There is no keyboard shortcut for Confirm.
- **While working:** focus stays on the pressed button. Both buttons are `aria-disabled`, not `disabled`, so focus is not lost and a second press does nothing.
- **After Confirm succeeds:** the buttons go away. If focus was on one, it moves to the status row (the notice, `tabIndex={-1}`), which reads "Confirmed. The inspection was requested." "View inspection" is the next tab stop.
  - Focus does not go to the link itself: a repeated Enter would navigate away before the user has heard the result.
- **After Cancel succeeds:** the same rule. Focus moves to the status row, "Cancelled. Nothing was done."
- **On a refused confirm:** focus stays on Confirm, which is available again. Confirm is described by the note, so the reason is read with the button.
- **On a 403:** Confirm goes away. If it held focus, focus moves to the `Lock` note (`tabIndex={-1}`). Cancel is the next tab stop.
- **On expiry while a button holds focus:** focus moves to the status row.
- **After "Try again" loads the status:** the button goes away, and focus that was on it moves to the status row or, on a pending card, to the responsibility sentence (`tabIndex={-1}`), never to Confirm.
- All of these are one rule, the existing `useRefocusWhenGone`: a control that held focus went away, so the card's status row, note or sentence takes it. Focus elsewhere on the page is never pulled to the card.

## 8. Screen reader

**Structure**

- The card is `role="group"`, named by the label and the title ("Proposed action, Start a simulated inspection"). While Confirm is shown it is described by the footer.
- It is `aria-busy="true"` while its status loads and while working.
- The details keep the native `<dl>` semantics.
- Confirm has `aria-describedby` pointing at the note, when there is one, and then at the responsibility sentence. A screen reader user hears what confirming means on the button itself.
- Cancel and Confirm keep their visible text as their name. The group gives the context when a conversation holds several cards.
- The status row and the notes carry no `role="status"` or `role="alert"`. The live region says them once.

**Live region** (the screen's polite region, `announce`)

| Event | Line |
|---|---|
| A live card's copy arrives from the core, pending | Proposed action: {title}. Nothing has been done yet. Confirm or cancel it in the conversation. |
| A live card's read fails | the Status unknown title, then its line |
| Confirmed | the status row's title |
| Cancelled | the status row's title |
| Refused, denied, could not be reached | the note's title, then its lines |
| Expired while the conversation is open | “{title}” expired. Nothing was done. |
| A refetch shows another status (decided in another tab) | that status row's title |

- The arrival line is said when the card becomes confirmable, not when its placeholder shows. "Checking the current status…" is not announced. A live card drawn already confirmable, because the read answered while a claim before it was revealing, says it too.
- A card that came with a stored conversation is silent while it loads: it says neither the arrival line nor a failed read. Once it shows as pending, the user's own press (confirmed, cancelled, refused, denied, could not be reached), its expiry and a status another tab gave it are said, exactly as on a live card.
- All are polite. Nothing here is urgent enough to interrupt, and after a press the user's focus is already on the control the message describes.

## 9. At 360px

- The card's content is about 184px wide. Nothing scrolls horizontally.
- Details are stacked, label above value, and values wrap.
- The buttons stack in a column at full width below 640px, Cancel above Confirm, so the visual order matches the DOM order. From 640px they sit in a row, right-aligned.
- The notice's link or "Try again" takes a line of its own under the text below 640px, and sits on the right from 640px.
- The card has no inner scroller and no maximum height. It is short, and buttons must never sit inside a scrolling region.

## 10. Reopened conversation

A reopened conversation uses the same path as a live one. There is no separate history rendering.

- The stored part gives the card's place in the answer and its fallback title.
- One `GET /pending-actions?conversationId=` gives every card's title, details, status, expiry and result. It runs when the conversation's first card is drawn, and again when a live `proposal` part arrives. A conversation without cards does not ask.
- Until it answers, each card shows its header with "Checking the current status…" and the Small ring.
- A card that is still pending and not expired is confirmable, exactly as a live one.
- Cards that came with the stored conversation show with no fade and load in silence. What the user then does to one, its expiry and another tab's decision are announced (§8).
- A card the read does not return shows "This action is no longer available."
- If the read fails, every card shows "Couldn't load this action's current status." with "Try again".

## 11. Reuse and the one change to a primitive

| Need | Use |
|---|---|
| Frame | `RecordBlock` (`ui/display.tsx`), with three new optional props (below) |
| Status row and notes | `Notice` (`ui/feedback.tsx`), unchanged; it takes `id` and `tabIndex` as props already |
| Buttons | `Button` primary and secondary (`ui/buttons.tsx`), without `onElevated` |
| Working ring | `Spinner surface="mint"` on Confirm, `Spinner` (card surface) on Cancel and in the loading row |
| Link | `textAction` on a router `Link` |
| Focus | `useRefocusWhenGone` (`ui/focus.ts`) |
| Announcements | the screen's `announce` / `PoliteRegion` |
| The cards' read | one TanStack query per conversation in `api/chat.ts`, with its path builder and key |
| Confirm and cancel | `useSend` with `problemCode` and `seconds` (`api/`) |
| Time | `dateTime()` and `untilReset()` in `copy.ts` |
| Refusal copy | the existing `copy.inspections` strings named in §4 |

- **`RecordBlock` gains three props:**
  - `icon` (a Lucide icon, default `Database`);
  - `bounded` (default `true`). `false` drops the 320px maximum height, the scroller and its tab stop;
  - `busy`, which sets `aria-busy` on the group (§8).
- No new primitive. A separate card component would copy the same header, label, title and footer.
- The card itself (`ProposalPart`) is a chat component, and its state lives in a named hook in `chat/`, as the feature rules ask.
- `api/contract.ts` gains the part type, the action code, the action tools and the `pending_action.*` problem codes. No literal is compared anywhere else.

## 12. Profile editor: `mcp.start_inspection`

It is a new row in the AI agents group, after "List establishments".

| Key | Text |
|---|---|
| `permissions["mcp.start_inspection"].label` | Propose an inspection |
| `permissions["mcp.start_inspection"].description` | Lets the agent prepare a simulated inspection. It starts only after the person confirms it in Normetry. |

- The label says "propose", not "start", because that is all the permission gives the agent.
- `toolRequirements` gains `mcp.start_inspection: [inspections.run]`. The existing note then reads "Won't work yet: this profile also needs “Run inspections”." with its existing announcements.
- The area description gains one sentence at the end: "An agent never changes anything on its own: an action waits for the person to confirm it."

## 13. Decisions

1. **Confirm is a primary button.** A conversation can hold a pending card beside the mint send button, and up to five pending cards. DESIGN.md's primary button rule gains "a pending confirmation card in an answer has its own primary". The button that takes responsibility must not look like Cancel.
2. **The card's content is always the core's.** The `proposal` part carries only `{ id, tool, title }`, and the title is a fallback label. Title, details, status and expiry come from `GET /pending-actions?conversationId=`, live and in history. Live and history are one code path, and Cancel and Confirm are offered only on the core's own copy.
3. **`unavailable_data` for an action has its own copy.** The title and line are in §4.
4. **The editor label and the card title differ.** The editor says "Propose an inspection"; the card and the `not_allowed` notice say "Start a simulated inspection" (the core's title).
5. **DESIGN.md changes to make with the build:**
   - a "Confirmation card" row in §5;
   - the two props in the Record block row;
   - "confirmation cards" in the Chat row's list of parts;
   - the primary button sentence from point 1;
   - the link in §8.
6. **Not built here:**
   - a message of its own for the pending limit (`pending_action.too_many`): it needs a `code` on the notice part, so the copy of point 3 shows for now;
   - a link from the "An inspection is running." note to the running inspection;
   - a hold on Confirm after a quota refusal;
   - hiding Confirm up front from `/me` (the core's 403 decides);
   - the inspection's live progress inside the card.
7. **A press always gets an answer.** After a network failure or a 5xx, the note shows whenever the card is still pending; only a changed status replaces it (§3).
8. **A 403 hides what is about confirming.** The sentence and the expiry footer go with Confirm (§3).
9. **A stored card loads in silence and then speaks like a live one.** A refused Confirm on a reopened card must not be silent to a screen reader (§8, §10).
10. **The read belongs to the cards.** It runs when the first card is drawn, so a conversation without cards costs no request (§1, §10).
11. **`RecordBlock` takes `busy`.** The group itself must be `aria-busy`, and the primitive had no way to say so (§11).
12. **A status the web does not know** reads "This action is no longer available." without "Nothing was done.", which the web cannot know (§4).

## 14. What must not be done

- No auto-confirm, by timer, by a follow-up message, by the model, or by opening the conversation.
- No focus on Confirm when a card arrives, when its status loads or when a conversation opens, and no key that confirms from outside the button.
- No second request while one is in flight.
- No Cancel or Confirm on a card whose content the core has not returned, live or in history.
- No details, status or expiry taken from the stream or from the stored part. The part's title is a header fallback only.
- No text from `title`, `details` or `action` as HTML, a link, an attribute or a class. They are text nodes only, and a URL stays text. A label or icon looked up by `action` or `result.kind` takes own entries only.
- No claim, title or status written by the model about the action.
- No card text built in the web from the action's arguments.
- No ticking countdown.
- No red, amber or green, and no mint on anything that is neither a control nor the done glyph.
- No border on the card, no card inside it, and no scroller around the buttons.
- No `disabled` attribute on the buttons while working. Use `aria-disabled`.
- No tenant, user or establishment id sent by the web on confirm or cancel. The card's id is the only input.
- No argument value or card text in logs, analytics or error reports.

## 15. Review checklist (against the built screen)

**Layout and tokens**

- [ ] The card sits inside the assistant bubble with 16px around it: `--bg-inset`, `--radius-sm`, no border.
- [ ] Header: 16px `UserCheck` in `--text-secondary`, "Proposed action" 11px/500, title 13px/600 white.
- [ ] Details are a `<dl>`: label 12px `--text-secondary`, value 13px white; 1:2 grid from 640px, stacked below.
- [ ] Cancel (secondary, hover `--bg-elevated`) then Confirm (primary, `--on-mint` text), 36px, right-aligned, 8px apart.
- [ ] Only tokens. No status colour anywhere.

**One source, one path**

- [ ] The `proposal` part is read for `id`, `tool` and `title` only.
- [ ] A live card shows the part's title and "Checking the current status…" until the core's read answers, with no details and no buttons.
- [ ] A live `proposal` part triggers the read; opening a conversation with a card triggers it once, and one without a card not at all.
- [ ] Title, details, status and expiry on screen are the core's. A part whose title differs from the core's shows the core's once loaded.
- [ ] The same component and hook draw a live card and a stored one.

**States**

- [ ] Pending: sentence, both buttons, "You can confirm until {date and time}."
- [ ] Working: ring and working label on the pressed button, both `aria-disabled`, a second press sends nothing.
- [ ] Confirmed: mint `CircleCheck`, the confirmed line, and "View inspection" only with `inspections.read` on the selected establishment.
- [ ] Each refusal in §4 shows its note with the shared second paragraph, and Confirm works again.
- [ ] 403: `Lock` note, Confirm, the sentence and the footer gone, Cancel still there.
- [ ] Cancelled and Expired show their rows with the time, and the details stay.
- [ ] Expiry flips the card once at `expiresAt` with no countdown.
- [ ] Network failure or 5xx on confirm or cancel: the cards are refetched first; a changed status shows with no note, and a card still pending (or a refetch that fails too) shows the note.
- [ ] `already_decided` and `expired` responses show the core's status, not an error.
- [ ] A failed read shows "Couldn't load this action's current status." with "Try again" on every card, live or stored, and no Cancel or Confirm.
- [ ] A card missing from the read shows "This action is no longer available."
- [ ] An action that could not be prepared shows the notice copy from §4, not the records line.

**Reopened conversation**

- [ ] A pending card in a reopened conversation can be confirmed.
- [ ] Stored cards show with no fade and load in silence; a press on one, its expiry and another tab's decision are announced.

**Keyboard and screen reader**

- [ ] Neither the card's arrival nor its status loading moves focus, and Enter in the composer never confirms.
- [ ] Tab reaches Cancel before Confirm.
- [ ] After Confirm, Cancel or expiry, focus that was on a button lands on the status row, also when Cancel was the only button left after a 403. After a refusal it stays on Confirm.
- [ ] After "Try again", focus never lands on Confirm.
- [ ] The group is named "Proposed action, {title}", is busy while loading and working, and Confirm is described by the note and the sentence.
- [ ] The arrival line is said once, when the live card becomes confirmable. Each other announcement in §8 is said once, politely.
- [ ] axe passes for every state in §3.

**At 360px**

- [ ] No horizontal scroll; buttons stacked at full width, Cancel above Confirm; values wrap.

**Copy and trust**

- [ ] Every string comes from `copy.ts`; none is concatenated.
- [ ] A title or detail containing HTML or a URL shows literally.
- [ ] An unknown `action` shows "Confirm"; an unknown `result.kind` shows no link.

**Profile editor**

- [ ] "Propose an inspection" shows in AI agents after "List establishments", with its description and the "Run inspections" note when that is missing.
