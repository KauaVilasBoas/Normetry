# Chat API: conversations and answers over SSE

The AI service's chat routes, as the web app calls them through the core's gateway. Paths below are what the web app calls: `/api` is the web app's own prefix for the core (its dev server strips it), and the core's gateway forwards `/ai/...` to the AI service without `/ai` (`internal-http.md`). The browser never sends tenant, user, establishment or jurisdiction: the gateway derives them from the token and from the establishment in the path. Every body is JSON in camelCase; times are ISO 8601 with an offset (`2026-11-13T14:44:54.836893+00:00`). The AI service implements this in `src/ai/normetry_ai/api/conversations.py`.

## Routes

| Method and path | Body | Success | Errors |
|---|---|---|---|
| `POST /api/ai/establishments/{establishmentId}/conversations` | none | `201` with a [conversation summary](#conversation-summary) | `404`: establishment not the caller's (core) |
| `GET /api/ai/conversations` | | `200` with an array of summaries, the caller's conversations in every establishment, latest `updatedAt` first | |
| `GET /api/ai/conversations/{conversationId}` | | `200` with a [conversation](#conversation) | `404`: not the caller's conversation; `422`: not a UUID |
| `DELETE /api/ai/conversations/{conversationId}` | | `204`, no body; the messages go too | `404`, `422` as above |
| `POST /api/ai/establishments/{establishmentId}/conversations/{conversationId}/messages` | `{"text": "..."}` | `200`, `text/event-stream`: [events](#stream) | `404`: not the caller's conversation, or posted under another establishment or jurisdiction than the conversation's; `422`: invalid body; `429`: daily quota (core); `503`: the question could not be stored, so nothing is answered |

- A conversation belongs to one user and one establishment. Other users of the same tenant, and other tenants, get `404` for it on every route.
- No query parameter names the establishment, so the list holds every establishment's conversations; the web filters by `establishmentId`.
- A conversation keeps the jurisdiction of the establishment it was started in.
- The message body has exactly one field, `text`: 1 to 2,000 characters after trimming. Any other field, or none, gets `422` and nothing is stored or answered.
- Each posted message counts against the daily quota in the core, which sets the `RateLimit-*` headers (see `internal-http.md`). The AI service neither counts nor limits.
- Errors carry a JSON `detail`, for logs, not for display.

## Shapes

### Conversation summary

```json
{
  "id": "6f1c...",
  "establishmentId": "2b9c...",
  "title": "How cold must food be held?",
  "updatedAt": "2026-11-13T14:44:54.836893+00:00"
}
```

`title` is the first question, `null` until one is asked. `updatedAt` moves with every question and answer.

### Conversation

A summary plus `messages`, oldest first:

```json
{
  "id": "6f1c...",
  "establishmentId": "2b9c...",
  "title": "How cold must food be held?",
  "updatedAt": "...",
  "messages": [
    {"id": "...", "role": "user", "text": "How cold must food be held?", "createdAt": "..."},
    {
      "id": "...",
      "role": "assistant",
      "kind": "answer",
      "reason": null,
      "language": "en",
      "claims": [{"text": "...", "citations": [{"id": "...", "...": "..."}]}],
      "parts": [
        {
          "type": "data",
          "id": "7a0d...",
          "tool": "list_establishments",
          "title": "List establishments",
          "result": [{"id": "2b9c...", "name": "Bakery Austin", "type": "Bakery", "jurisdiction": "US"}]
        },
        {"type": "claim", "text": "...", "citations": [{"id": "...", "...": "..."}]}
      ],
      "createdAt": "..."
    }
  ]
}
```

An assistant message:

| Field | Value |
|---|---|
| `kind` | `answer`, `refusal` or `unavailable` |
| `reason` | for a refusal only: `low_score` (nothing relevant enough was found; no model call) or `no_supported_claims` (no claim survived the citation guard); otherwise `null` |
| `language` | `en` or `pt`, the language of the question, which the claims are written in. Each citation keeps its chunk's own `language`, which can differ: an English question for a BR establishment cites the Portuguese RDC. `null` only when the turn failed before retrieval (`unavailable`) |
| `claims` | the [claims](#claim) as they were streamed; empty for a refusal, possibly some for `unavailable` |
| `parts` | everything the answer showed, in the order it was streamed: the [parts](#parts) of the organization's records first, then one `claim` part per entry of `claims`. Render the answer from `parts`; `claims` stays for readers written before it |

Refusals and unavailable answers carry no display text: the web shows its own copy. A refusal or an unavailable answer can still have `data`, `proposal`, `needs_target`, `not_allowed` or `unavailable_data` parts, shown before that copy: the records were read before the regulation part failed.

### Parts

The chat can show the organization's own records, read from the core through its tools as the user who asked (ADR 018). One model call picks the tools from the question; what a tool returns is shown as it is, and never goes back to a model, except the candidates of an action on one record ([Actions on one record](#actions-on-one-record), ADR 019). Each part has a `type`:

| `type` | Other fields | Meaning |
|---|---|---|
| `data` | `id`, `tool`, `title`, `result` | what one tool call returned |
| `proposal` | `id`, `tool`, `title` | an action the core stored for the user to confirm; see [Proposed actions](#proposed-actions) |
| `needs_target` | `tool`, `title`, `count` (stored), `candidates` (live event only) | an action on one record whose record could not be told from the message, so nothing was proposed; see [Actions on one record](#actions-on-one-record) |
| `not_allowed` | `tool`, `title` | the question needs a tool that exists and the user's profiles do not allow; nothing was read |
| `unavailable_data` | `tool`, `title` | the tool was called and its result cannot be shown: the call failed or timed out, the core refused the arguments, the result was not JSON or was too large, or the turn's time for its tools ran out before the call finished. For an action tool: the core refused the proposal (the user already has five pending, the establishment is gone, an argument such as the date or a rejection's reason is missing or invalid) or returned no valid id or no usable list of candidates, so nothing was proposed |
| `claim` | `text`, `citations` | a [claim](#claim), the same object as in `claims` |

```json
{
  "type": "data",
  "id": "7a0d...",
  "tool": "list_establishments",
  "title": "List establishments",
  "result": [{"id": "2b9c...", "name": "Bakery Austin", "type": "Bakery", "jurisdiction": "US"}]
}
```

```json
{"type": "proposal", "id": "0f8fad5b-d9cb-469f-a165-70867728950e", "tool": "start_inspection", "title": "Start a simulated inspection"}
```

```json
{"type": "needs_target", "tool": "set_document_expiry", "title": "Set a document's expiry date", "count": 2}
```

```json
{"type": "not_allowed", "tool": "latest_findings", "title": "Latest findings"}
```

```json
{"type": "unavailable_data", "tool": "list_establishments", "title": "List establishments"}
```

- `tool` is the tool's name in the core, the key the web picks a renderer by. An unknown name gets the generic renderer: new tools arrive without a contract change.
- `title` is the tool's title in the core, or its name when it has none. It names the capability in the notices' fixed copy. Notices carry no other text.
- `result` is the tool's own result: its structured content, or its text parsed as JSON. It is always a JSON object or array, at most 64 KiB as compact UTF-8 JSON, and its shape belongs to the tool (`list_establishments`: an array of `{id, name, type, jurisdiction}`, ordered by name). The AI service does not reshape or check it further: render every string as text, never as markup.
- `id` is unique to the `data` part, a key for the UI. It identifies nothing else. The `id` of a `proposal` part is different: it is the pending action's id in the core.
- Order: one part per tool picked, in the order of the picks (`data`, `proposal`, `needs_target` or `unavailable_data`), then the `not_allowed` notices (one per tool), then the claims. A turn calls at most 4 tools, and at most one of them is an action.
- A `data` part is a copy stored with the answer, as shown to that user at that moment, under the permissions the user had then. Reopening the conversation returns it as stored: the core is not asked again, so a record that changed, or a permission the user lost since, does not change it. Only the user who asked can read the conversation; deleting it deletes the copy.
- The documents rule above is unchanged and applies to claims only: without `documents.read`, `GET /conversations/{conversationId}` leaves a claim that cites a document out of `claims` and out of `parts`. No tool result holds document text unless the core's tool returned it to that user, which the core decides from the user's profiles when the tool is called.
- Messages stored before parts existed have `parts` holding their claims.

### Proposed actions

The chat can propose an action, and only the user can make it happen (ADR 018). When the user's message asks for one (`start_inspection`, or one of the [actions on one record](#actions-on-one-record)), the AI service calls the core's action tool, which changes nothing and stores a pending action. The answer then carries a `proposal` part, and the web app shows a confirmation card for it.

- A `proposal` part holds the pending action's `id` (a UUID in lower-case 8-4-4-4-12 form), the tool's name and the tool's title. `title` is a fallback label, for when the core cannot be read. The part says nothing else about the action.
- The core owns the card. Its title, details, status, expiry and result come from the core, read by `id`, both live and in a reopened conversation:
  - `GET /api/pending-actions?conversationId={conversationId}`: the caller's pending actions of that conversation, each `{id, action, title, details, status, expiresAt, decidedAt, result}`;
  - `POST /api/pending-actions/{id}/confirm`: runs the action as the button on its screen would, and answers with the pending action or with the action's own problem response;
  - `POST /api/pending-actions/{id}/cancel`.

  These are the core's endpoints, called with the user's own sign-in, and `internal-http.md` has their shape. The AI service cannot call them and relays none of their fields, so the text a person confirms never passes through it or through a model.
- When the core does not list a `proposal` part's `id`, or cannot be read, the card shows `title` and its unavailable state.
- At most one `proposal` or `needs_target` per answer, never both. A second action picked in the same turn is dropped.
- No model writes about the action: a turn that only proposed one ends with `done`, with no claim and no refusal. If the message also asked about the rules, the cited answer follows the `proposal`, and it never says the action happened.
- The stored part is not updated when the action is confirmed, cancelled or expires. The AI service never learns of it.
- A user whose profiles do not allow the action gets `not_allowed` and nothing is stored in the core.

### Actions on one record

Three actions apply to one record of the establishment: `set_document_expiry`, `set_action_item_status` and `review_finding` (ADR 019, `internal-http.md`). The user names the record in words, never by id.

- The model that picks the tools never names the record. It gives only the action's other arguments (the date, done or reopen, accept or reject and the reason), from the user's message.
- The AI service asks the core for the candidates, which are the ids and titles of the records the action could apply to for this user and establishment. One more model call, the resolver, sees the user's message and those ids and titles, and can answer only with one of the ids or with none. The titles are in that prompt as data. The AI service checks the answer against the list.
- With one candidate chosen, the core stores the pending action and the answer carries a `proposal` part, as for any action. The card names the stored record, so a wrong choice shows before anything is confirmed.
- Otherwise the answer carries a `needs_target` part and nothing is stored in the core. That happens when the resolver answers none because no candidate clearly fits or several could, when it fails or its time runs out, and when there is no candidate at all.
- The live `needs_target` event carries `candidates`: what the action could apply to as `{"title"}` objects, in the core's order, at most 100, each title at most 200 characters. There are no ids: the web app cannot propose the action for a title, and the user answers by sending a new message that names the record and asks for the action again. An empty `candidates` means the establishment has nothing the action applies to. Titles are the tenant's own text: render them as text, never as markup.
- `title` is the tool's title in the core, as in the notices.
- The list is shown once, live, and never stored. The stored part, which a reopened conversation returns in `parts`, is `{"type": "needs_target", "tool", "title", "count"}` with no `candidates` key. `count` is the number of candidates the event listed, and 0 still means there was nothing the action applies to. A stored title would be returned to the user after they lost the permission to read that record, while the core hides the same text on its cards from then on. The AI service cannot check the permission again on a read, so it keeps no title.
- A turn that only asked which record ends with `done`, with no claim and no refusal.
- The candidates reach no other model. The answer model and the rewrite never see them, and a later turn sees only the marker `[action needs a target: set_document_expiry]`.

### Claim

```json
{
  "text": "Hold cold food at 5 °C (41 °F) or below.",
  "citations": [
    {
      "id": "0b6e...",
      "sourceType": "regulation",
      "sourceTitle": "FDA Food Code",
      "sourceVersion": "2026",
      "language": "en",
      "sectionPath": "3-501.16",
      "text": "... the whole cited chunk ...",
      "quote": "shall be maintained at 5°C (41°F) or less",
      "quoteStart": 412,
      "quoteEnd": 454,
      "officialUrl": "https://www.fda.gov/..."
    }
  ]
}
```

A citation of one of the establishment's own documents (the conversation's establishment only, its current version):

```json
{
  "id": "5d2a...",
  "sourceType": "document",
  "sourceTitle": null,
  "sourceVersion": null,
  "officialUrl": null,
  "documentId": "9e41...",
  "documentTitle": "Cold holding SOP",
  "documentType": "Sop",
  "documentVersion": 3,
  "language": "en",
  "sectionPath": "Page 1",
  "text": "... the whole cited chunk ...",
  "quote": "must read 4°C (39°F) or less",
  "quoteStart": 52,
  "quoteEnd": 80
}
```

| Field | Value |
|---|---|
| `sourceType` | `regulation` or `document`. Absent on citations stored before documents could be cited: read those as `regulation` |
| `sourceTitle`, `sourceVersion`, `officialUrl` | the regulation's; `null` for a document |
| `documentId` | document only: the core's document id, for the link to the document's page |
| `documentTitle` | document only: the title the core sent with the upload, or `null` (show a generic "Document" label) |
| `documentType` | document only: `Sop`, `License`, `Log`, `Report`, `Other`, or `null` |
| `documentVersion` | document only: the version number that was cited (an integer) |

- The change is additive: a regulation citation keeps every field it had, plus `sourceType`; the document fields appear only on document citations.
- The regulation states the rules; a document citation is evidence about the establishment, never a rule.
- A claim has at least one citation, each checked against its chunk before the claim was sent (ADR 007). Document citations go through the same check.
- A citation is a copy stored with the answer: `text` is the chunk as it was cited, so an old citation still opens after its source gets a new version, or after the document gets a new version or is deleted. The app never needs to fetch it.
- `text.slice(quoteStart, quoteEnd)` is the quote as the chunk writes it, to highlight. Both are `null` when the quote could not be mapped back exactly; `quote` (normalized whitespace) is then the only guide.
- `id` is unique to the citation, a key for the UI. It identifies nothing else.
- Documents need `documents.read` (`internal-http.md`, `X-Normetry-Documents-Read`). For a caller without it, the chat searches the regulation only, so no streamed claim cites a document, and `GET /conversations/{conversationId}` leaves out every stored claim with a `document` citation. The whole claim goes, also when it cites the regulation too, since its text can restate the document. An answer whose claims all cite documents then has `kind` `answer` and an empty `claims`. The caller's follow-ups are rewritten without those claims as well.

## Stream

`POST .../messages` answers `200` with `Content-Type: text/event-stream` (`Cache-Control: no-cache`, `X-Accel-Buffering: no`; the gateway does not buffer). Events:

| Event | `data` | When |
|---|---|---|
| `data` | `{"id", "tool", "title", "result"}`: a `data` [part](#parts) without its `type` | zero or more, before any claim: one per tool call that returned records |
| `proposal` | `{"id", "tool", "title"}`: a `proposal` [part](#parts) without its `type` | at most one, in the place of its tool call among the `data` events: an [action](#proposed-actions) the user can confirm |
| `needs_target` | `{"tool", "title", "candidates"}`: the candidates' titles, which only this event carries (the stored [part](#parts) has `count` instead) | at most one, in the place of its tool call, and never with a `proposal`: an [action on one record](#actions-on-one-record) whose record the user has to name |
| `unavailable_data` | `{"tool", "title"}` | in place of `data`, `proposal` or `needs_target`, for a tool call whose result cannot be shown |
| `not_allowed` | `{"tool", "title"}` | zero or more, after the tool calls and before any claim: a tool the user's profiles do not allow |
| `claim` | a [claim](#claim) plus `language` (the answer's, `pt` or `en`) | zero or more, in order, each already guarded |
| `done` | `{}` | last event of an answer |
| `refusal` | `{"reason": "low_score"}` or `{"reason": "no_supported_claims"}` | last event of a refusal; no claim comes before it |
| `unavailable` | `{}` | last event when the model failed (rate limit, credit, outage, no key) or something else broke; what was sent before it stands |

```text
event: data
data: {"id": "7a0d...", "tool": "list_establishments", "title": "List establishments", "result": [{"id": "2b9c...", "name": "Bakery Austin", "type": "Bakery", "jurisdiction": "US"}]}

event: proposal
data: {"id": "0f8fad5b-d9cb-469f-a165-70867728950e", "tool": "start_inspection", "title": "Start a simulated inspection"}

event: needs_target
data: {"tool": "set_document_expiry", "title": "Set a document's expiry date", "candidates": [{"title": "Pest control certificate"}, {"title": "Fire safety certificate"}]}

event: not_allowed
data: {"tool": "latest_findings", "title": "Latest findings"}

event: unavailable_data
data: {"tool": "list_establishments", "title": "List establishments"}
```

Every stream ends with exactly one of `done`, `refusal` or `unavailable`. A refusal has no claims before it. What was already sent is never taken back. Comment lines (`: ping`) keep an idle stream open; ignore them.

Order within one stream: `data`, `proposal`, `needs_target` and `unavailable_data` events (one per tool picked), then `not_allowed` events, then `claim` events, then the final event. These tool events all arrive together, once the tools answered.

- A turn whose question the records answer, or that only proposed an action or asked which record one is for, has only tool events and ends with `done`: the regulation is not searched, so there is no claim and no refusal.
- A turn that also needs the regulation, or for which no tool was picked, runs the cited answer as before, after the record events if there are any. Its `refusal` or `unavailable` then ends the stream, and the record events before it stand.
- The tools of one turn share one deadline (10 seconds by default, `NORMETRY_TOOLS_STEP_TIMEOUT_SECONDS`), so they delay the cited answer by that much at most. When it passes, the records already read are sent as `data`, every picked call that did not finish is `unavailable_data` (an action whose candidates were read and whose record was still being chosen is `needs_target`), and the `not_allowed` notices are sent as usual. If it passes before any tool was picked, the turn is the cited answer alone.
- When the tools cannot be used at all (the core does not answer, the message carries no delegated token, the planner model failed), the turn is the cited answer alone, exactly as before tools existed. No event says so.

The question is stored before the stream starts, and the answer just before the final event. If the client goes away mid-stream, the answer is stored with the parts sent so far, as `kind: "answer"` (or `unavailable` if none came), so reopening the conversation shows what was stored. If the answer itself cannot be stored, the stream ends with `unavailable`: what was sent before it stands, but the conversation will not show it.

A follow-up is rewritten into a standalone question from the last turns before retrieval. The rewrite is not shown or stored. Of an earlier answer the rewrite sees the claims' text and, for each tool part, only a fixed marker with the tool's name (`[data: list_establishments]`, `[action proposed: start_inspection]` for a proposal, without its id or its outcome, or `[action needs a target: review_finding]`, without the candidates): what a tool returned is never put into that prompt.

The model that picks the tools gets the message as the user typed it next to the standalone question. It may pick an action tool only when the typed message itself asks for that action, and it takes the action's arguments from that message, so text carried over from earlier turns, a record or a document does not propose one. That rule is a prompt, and the confirmation is what holds if it fails: a card the user did not ask for can be cancelled or left to expire.
