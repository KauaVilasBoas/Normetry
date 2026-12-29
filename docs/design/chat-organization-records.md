# Spec: Organization records in the chat (#275)

Ask the Regulation can show the organization's own records next to its cited answers. An answer is an ordered list of parts: `claim` (unchanged), `data`, `not_allowed` and `unavailable_data`. The three new parts are drawn by the product from structured data and fixed copy, never from model prose. Records are facts about the organization and never a rule, so users must be able to tell them from the regulation by sight and with a screen reader. Everything below adds to DESIGN.md §5 (Chat, Inline notice, Table); what is not mentioned stays as it is there.

## 1. Parts in the assistant message

- All parts sit inside the one assistant bubble (`--bg-elevated`, padding 16), in a single column, in arrival order. Nothing moves outside the bubble and no second bubble is created.
- Spacing: claim to claim stays 12px. Between a record block or notice and whatever is next to it (a claim, another block, another notice) the gap is 16px.
- A turn can be blocks then claims, only blocks, only a notice, or only claims as today.
- **Behaviour change in `Answer.tsx`:** today a finished answer with no claims shows the refusal message. From now on that applies only when the answer has no part of any kind. A turn holding only a record block or only a notice is a complete answer.
- A turn-level failure after some parts keeps today's layout: the parts, a 1px `--bg-inset` divider, then the system message with "Try again".
- A part type the web does not know is dropped, in the stream and from history, as unknown stream events are today.

```
 (N)  ┌ bubble ─────────────────────────────────────────────────┐
      │ ┌ record block (--bg-inset) ──────────────────────────┐ │
      │ │ [db] Your organization's records                    │ │
      │ │      List establishments          3 establishments  │ │
      │ │ Establishment          Type         Jurisdiction    │ │
      │ │ [i] Cantina Aurora     Restaurant   Brazil          │ │
      │ │ [i] Harbor Grill       Restaurant   United States   │ │
      │ │ [i] Bistro Lumière     Restaurant   European Union  │ │
      │ │ Read Dec 29, 2026, 3:42 PM. These records may have  │ │
      │ │ changed since.                                      │ │
      │ └─────────────────────────────────────────────────────┘ │
      │                       (16px)                            │
      │ Cold foods must be held at 5°C or below.                │
      │ [ View source · 4.8.15 → ]                              │
      └─────────────────────────────────────────────────────────┘
```

## 2. Record block (the frame every `data` part uses)

One level only: an inset panel inside the bubble, not a bordered card.

- **Surface:** `--bg-inset`, `--radius-sm`, no border, full width of the bubble's content. It fades in whole with `motion-safe:animate-fade-in`; there is no word reveal.
- **Header** (padding 12/12/8), two lines beside a 16px Lucide `Database` in `--text-secondary`, top-aligned and decorative:
  - Label: "Your organization's records", 11px/500 `--text-secondary`. This line says the block is not the regulation. It is text, so the distinction never depends on the surface colour.
  - Title: the part's `title` ("List establishments"), 13px/600 `--text-primary`, wrapping. A blank or missing `title` reads "Records".
  - Count on the right of the title line: 12px `--text-secondary`, tabular ("3 establishments"). It wraps under the title when there is no room.
- **Body:** the per-tool component (§3) or the generic fallback (§4), inside the bounded scroller (below).
- **Footer** (padding 8/12/12): 11px `--text-secondary`, tabular: "Read {when}. These records may have changed since." This is the snapshot statement (§7).
- **Icon choice:** `Database` reads as stored records and is not used for documents (`FileText`) or sources. It is `--text-secondary`, not mint, because the block is not interactive; mint marks actions and links.
- **Bounded scroller:** the body's max height is 320px (`max-h-80`), `overflow-y: auto`, with the table header sticky on `--bg-inset`. There is no "show more" control: the count in the header tells the user there is more than what shows. The web renders at most 100 rows; beyond that a 12px `--text-secondary` line under the rows reads "Showing the first 100 of {count}."

## 3. Establishments (`tool: list_establishments`)

A real `<table>`: these are records with comparable columns, and the tools that follow (expiring documents, findings) are tables too.

| Column | Content | Style |
|---|---|---|
| Establishment | 16px `TypeIcon` (decorative, `--text-secondary`) + `name` | 13px/500 `--text-primary`, wraps (`wrap-break-word`), never truncated |
| Type | `copy.establishmentTypes[type]`, else the raw `type` | 13px `--text-secondary`, no wrap |
| Jurisdiction | `copy.jurisdictions[code].name` ("Brazil"), else the raw code | 13px `--text-secondary`, no wrap |

- **Header row:** the existing `th` classes (36px, 11px/500 `--text-muted`, which is allowed here because the block is `--bg-inset`).
- **Rows:** min 36px, padding 8/12, 1px `--border` separators, no zebra, no hover state. Rows are not links.
- **Order:** as the server sent it; the web does not sort.
- `id` is never shown. It is the React key only.
- **Below 640px** (the DocumentList pattern): Type and Jurisdiction columns are hidden with `hidden sm:table-cell`. Their values move to a second line under the name: "Restaurant · Brazil", 12px `--text-secondary`, `sm:hidden`.
- **At 360px** the block's content is about 188px wide. One column, two-line rows, the name wraps, and there is no horizontal scroll.
- **Row limits:** about 8 rows show before the scroller starts (about 6 two-line rows below 640px). The 100-row cap from §2 applies.
- **Empty result** (`result: []`): the frame with header and footer, no table, and one line in the body: "No establishments to show." (13px `--text-secondary`, padding 0/12). The count is omitted.
- **Malformed data:** a row without a string `name` is dropped. A `result` that is not an array is drawn by the generic fallback (§4).

## 4. Generic fallback (a tool the web does not know)

Same frame, same header (the `title` tells the user what was read), same footer and scroller. The body depends on the JSON shape:

| `result` | Rendering |
|---|---|
| array of objects | `<table>`. Columns are the keys in first-seen order across the rows, at most 6. Header cells are the key made readable (`days_left` and `daysLeft` become "Days left"). Count: "{count} rows". |
| one object | `<dl>` in two columns (key 12px `--text-secondary`, value 13px `--text-primary`); stacked, key above value, below 640px. No count. |
| array of scalars | `<ul>`, 13px, one item per line. Count: "{count} rows". |
| a scalar | one 13px paragraph. |
| empty array or object, or `null` | "Nothing to show." |

- Keys named `id`, or ending in `_id` or `Id`, are not shown.
- Values: strings and numbers are shown as sent, with tabular numbers and no date or number guessing. Booleans read "Yes" or "No". `null` shows "—" with a visually hidden "No value". A nested object or array shows as one line of compact JSON.
- Cells wrap with a max width of 240px. A table wider than the block scrolls horizontally inside the same scroller. Nothing is truncated, so nothing is hidden.
- **Trust boundary:** every value is a text node. Nothing from `result` or `title` becomes HTML, a link, an attribute or a class. A URL stays text.
- If the value cannot be drawn at all, show the `unavailable_data` notice (§5) in its place.

## 5. Notices (`not_allowed`, `unavailable_data`)

Both use the existing Inline notice (`Notice` in `ui/feedback.tsx`): `--bg-inset`, `--radius-sm`, padding 12, a 16px icon in `--text-secondary` at the top left, a 13px/600 `--text-primary` title and a 12px `--text-secondary` line. They take the slot a record block would take, with the 16px gap from §1. There are no status colours and no buttons.

| Part | Icon | Why this icon | Title | Line |
|---|---|---|---|---|
| `not_allowed` | `Lock` | Access is set by the profile; it is the plain "not yours to open" sign. `Ban`, `ShieldAlert` and `CircleX` read as a fault or a violation, which this is not. | Your profile doesn't allow “{title}”. | An administrator can change that in Settings › Profiles. |
| `unavailable_data` | `CircleAlert` | The glyph "The assistant is unavailable right now." already uses, so "not available right now" looks the same everywhere. | “{title}” isn't available right now. | Your organization's records couldn't be read. Ask again in a few minutes. |

- No red and no amber: neither is a compliance state. `--warning` stays for Attention and `--danger` for Non-Compliant.
- "Settings › Profiles" is plain text, not a link. The reader is usually the person who cannot change it.
- There is no "Try again" on a notice: retrying is asking again, which costs a message. The turn-level "Try again" stays only for turn failures.
- A blank `title` uses "Records", as in §2.

## 6. Streaming and loading

- Parts arrive in order. A part shows only after every part before it has fully shown, so a block that follows a claim waits for that claim's word reveal and the screen never reorders.
- **Pending:** "Checking {regulation}…" with the Small ring shows until the first part of any kind, not only the first claim. After it, the lone Small ring under the last part stays until the final event, as today. That ring covers a tool running in the middle of an answer.
- **No "tool started" event is needed for #275.** A list read is one short internal call, the wait before the first part is already covered by the pending line, and keep-alive comments hold the idle timeout. No skeleton block is drawn, because the web cannot know a block is coming.
- "Answer complete." is announced at `done` when at least one part of any kind was shown.

## 7. Reopened conversation: the block is a snapshot

- History shows parts exactly as stored, whole, in order, with no animation and no announcements. The web never re-reads the records.
- The footer carries the time: "Read Dec 29, 2026, 3:42 PM. These records may have changed since." It uses `dateTime()` from `copy.ts`, and always the full date and time: a bare "3:42 PM" would be wrong the next day.
- `{when}` is the assistant message's `createdAt` for a stored turn, and the moment the part arrived (the browser clock) for a live one. The `data` part carries no time of its own. The web stamps it on its own copy of the part (`readAt` in `api/chat.ts`); it is not a contract field.
- The footer shows on live blocks too, so the block reads the same before and after a reload.
- Notices have no time line: they state nothing about the records.

## 8. Accessibility

**Structure**

- The record block is `role="group"` with `aria-labelledby` pointing at the label and the title, so it reads "Your organization's records, List establishments". `aria-describedby` points at the footer.
- No heading is added: answers have none, and one per block would flood heading navigation.
- The table is named by the title (`aria-labelledby`), with `<th scope="col">` and the establishment name as `<th scope="row">`.
- Icons are `aria-hidden`.
- The generic `<dl>` and `<ul>` keep their native semantics.

**Live region** (the screen's existing polite region, `announce`; live turns only)

- `data`: "Your organization's records: {title}." then the count line ("3 establishments"), or the empty line. Rows are not read out; the user moves to the table.
- `not_allowed` and `unavailable_data`: the title, then the line, as the quota notice does.
- All are polite, not `role="alert"`: the answer continues and nothing is urgent. The notices carry no `role="status"`, which would say them twice.
- Lines are in the interface language, so no `lang`. The claims' `lang` handling does not change.

**Keyboard**

- A block or notice has no control, so it adds no tab stop. Arrival never moves focus.
- The one exception is a scroller whose content overflows: it gets `tabindex="0"`, scrolls with the arrow keys, and shows the mint ring inset (`focus-visible:-outline-offset-2`, since the scroller clips an outer ring). A block that fits has no tab stop.
- Tab order is DOM order: parts top to bottom, chips inside their claim.

**Contrast** (on `--bg-inset` `#041425`)

| Pair | Ratio |
|---|---|
| `--text-primary` | about 18:1 |
| `--text-secondary` (label, footer, type, jurisdiction, notice line) | 9.2:1 |
| `--text-muted` (table header only) | 4.5:1 |
| `--mint` focus ring | 8.8:1 |

- The block's edge against the bubble is only about 1.1:1. That is acceptable because the block is not a control and the label line, not the surface, carries the meaning. Do not add a border to fix it: that would be a box in a box.
- No information is colour-only anywhere in the block.

## 9. Reuse and the one new primitive

| Need | Use |
|---|---|
| Notices | `Notice` (`ui/feedback.tsx`), unchanged |
| Table header cells | `th` (`ui/display.tsx`) |
| Establishment type icon | `TypeIcon` (`ui/display.tsx`) |
| Type and jurisdiction labels | `copy.establishmentTypes`, `copy.jurisdictions[code].name` |
| Pending and in-progress | `Spinner surface="elevated"`, unchanged |
| Announcements | the screen's `announce` / `PoliteRegion` |
| Time | `dateTime()` in `copy.ts` |

- **New primitive: `RecordBlock` in `ui/display.tsx`**, with `useOverflows` in `ui/focus.ts`, which gives the scroller its tab stop. It is the frame from §2: icon, label, title, count, bounded scroller, footer. No existing primitive is an inset panel with a header and a scrolling body, and every later tool needs it.
- The establishments table and the generic renderer are chat components that fill it, not primitives.
- No other new primitive. `SystemMessage` is not used for the notices: without a surface it would read as part of the answer's prose when claims follow it.

## 10. Copy (EN; PT with the language switch)

| Key | Text |
|---|---|
| `chat.recordsLabel` | Your organization's records |
| `chat.recordsUntitled` | Records |
| `chat.recordsReadAt` | Read {when}. These records may have changed since. |
| `chat.recordsTruncated` | Showing the first {shown} of {count}. |
| `chat.recordsArrived` | Your organization's records: {title}. |
| `chat.recordsRowsOne` / `recordsRowsOther` | 1 row / {count} rows |
| `chat.recordsEmpty` | Nothing to show. |
| `chat.recordsYes` / `recordsNo` | Yes / No |
| `chat.recordsNoValue` | No value (visually hidden, beside "—") |
| `chat.establishmentsColumn` | Establishment |
| `chat.establishmentsType` | Type |
| `chat.establishmentsJurisdiction` | Jurisdiction |
| `chat.establishmentsMeta` | {type} · {jurisdiction} (second line below 640px) |
| `chat.establishmentsCountOne` / `establishmentsCountOther` | 1 establishment / {count} establishments |
| `chat.establishmentsEmpty` | No establishments to show. |
| `chat.notAllowedTitle` | Your profile doesn't allow “{title}”. |
| `chat.notAllowedBody` | An administrator can change that in Settings › Profiles. |
| `chat.recordsUnavailableTitle` | “{title}” isn't available right now. |
| `chat.recordsUnavailableBody` | Your organization's records couldn't be read. Ask again in a few minutes. |

Reused unchanged: `chat.checking`, `chat.answerComplete`, `chat.assistant`, `copy.establishmentTypes`, `copy.jurisdictions`.

## 11. Decisions and open points

1. **DESIGN.md** has the Record block row (§5), the parts sentence in the Chat row, the fade clause in §6 and the link in §8.
2. **As built:**
   - a refusal after record parts uses the failure layout (parts, divider, message);
   - the fade is for live answers only, and the footer and `aria-describedby` are left out when the time does not parse;
   - with only one of type or jurisdiction, the second line shows that one alone;
   - a mixed array or an array of arrays renders as the list, table columns come from the first 100 rows, a result with only id keys reads "Nothing to show.", and the `<dl>` is a 1:2 grid from 640px;
   - the live lines are said when the part arrives, also while it waits behind a revealing claim.
3. **Contract:** the events, the stored message's `parts` and the part types are in `src/shared/contracts/chat-api.md` and `src/web/src/api/contract.ts`.
4. **No `readAt` on the `data` part (decided):** the part does not carry a read time. The web uses the message's `createdAt` and, live, the browser clock (§7).
5. **`title` language (decided for now):** the web shows `title` as sent, for known and unknown tools alike. A per-tool label in `copy.ts` (as `copy.permissions["mcp.list_establishments"].label` already is) is a question for the PT switch, not for #275.
6. **Pending line:** "Checking {regulation}…" also shows before an answer that turns out to be only records. A neutral line or a `tool_started { tool, title }` event ("Reading {title}…") is worth adding only if a tool gets slow enough to notice.
7. **Not built here:**
   - rows as links, or a "current establishment" marker;
   - a link to Settings › Profiles in the `not_allowed` notice;
   - sorting or filtering inside a block.
8. **Stored parts and permissions:** a stored `data` part is returned as stored to the user it was shown to, also after their profile changed (ADR 018).

## 12. Review checklist (against the built screen)

**Layout and tokens**

- [ ] Blocks and notices sit inside the assistant bubble in arrival order: 16px around them, 12px between claims.
- [ ] Record block: `--bg-inset`, `--radius-sm`, no border, no nested card.
- [ ] Header: 16px `Database` in `--text-secondary`, label 11px/500 `--text-secondary`, title 13px/600 white, count 12px tabular.
- [ ] Table: `th` header in `--text-muted`, 13px rows, 1px `--border` separators, no zebra, no hover.
- [ ] Only tokens: no raw hex, no arbitrary sizes, no mint on anything non-interactive.
- [ ] No red, amber or green anywhere in blocks or notices.

**Establishments**

- [ ] Columns Establishment · Type · Jurisdiction; the type icon is decorative; `id` is never shown.
- [ ] Jurisdiction shows the name ("Brazil"); an unknown code or type shows as sent.
- [ ] Below 640px: one column with "Restaurant · Brazil" under the name.
- [ ] At 360px: no horizontal scroll, and names wrap.
- [ ] More than about 8 rows: the body scrolls within 320px, the header stays visible, and the count shows the total.
- [ ] More than 100 rows: "Showing the first 100 of {count}."
- [ ] `result: []`: the frame with "No establishments to show." and no table.

**Generic fallback**

- [ ] An unknown tool renders with the same frame and its `title`: array of objects as a table (6 columns at most), object as `<dl>`, id keys hidden.
- [ ] Values are text only: a string with HTML or a URL shows literally, and nothing becomes a link.
- [ ] A wide table scrolls inside the block; the page and the bubble do not.

**Notices**

- [ ] `not_allowed`: `Notice` with `Lock`, title naming the capability in curly quotes, the Settings › Profiles line, no button, no link.
- [ ] `unavailable_data`: `Notice` with `CircleAlert` and the two lines from §10.
- [ ] A turn with only a notice or only a block does not show the refusal message.

**Streaming and history**

- [ ] "Checking {regulation}…" until the first part of any kind; then the lone ring under the last part until the end.
- [ ] A block after a claim appears only once that claim has finished revealing; blocks appear whole.
- [ ] Reduced motion: no fade.
- [ ] Reopened conversation: parts as stored, with the "Read {date and time}. These records may have changed since." footer and no network call for the records.
- [ ] The live block shows the same footer.
- [ ] An unknown part type is ignored, live and from history.

**Accessibility**

- [ ] The block is a group named "Your organization's records, {title}" and described by the footer; the table has column and row headers.
- [ ] Live turn: a new block is announced as "Your organization's records: {title}." plus the count; notices are announced as title then line; all polite and each said once.
- [ ] History announces nothing.
- [ ] No new tab stop unless a block overflows; an overflowing scroller is focusable, scrolls with the arrow keys and shows the inset mint ring.
- [ ] Focus never moves when a part arrives.
- [ ] `--text-muted` appears only in the table header on `--bg-inset`.
- [ ] axe passes for each state: block with rows, empty block, overflowing block, generic table, generic `<dl>`, both notices, notice plus claims.

**Copy**

- [ ] Every string comes from `copy.ts` with the keys in §10; no sentence is concatenated, and counts use the one/other pair.
- [ ] Content is Normetry's domain (establishments, FDA Food Code, EU 852/2004, RDC 216); no mock placeholders.
