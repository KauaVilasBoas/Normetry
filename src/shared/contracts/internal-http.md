# Internal HTTP contract: core gateway and AI service

The AI service has no public ingress (ADR 004). Every HTTP request it receives comes through the YARP routes `/ai/{**catch-all}` and `/ai/establishments/{**rest}` in `Normetry.Api`, which turn the validated JWT, and on establishment routes the establishment the core loaded, into the headers below. The AI service makes one kind of HTTP call back: to the core's MCP server, while it answers a chat message ([Calls from the AI service to the core](#calls-from-the-ai-service-to-the-core), ADR 018). Both sides implement this file; a change to it changes both sides in the same pull request.

## Headers

| Header | Value | Source on the core side | Read in Python by |
|---|---|---|---|
| `X-Normetry-Internal-Token` | Shared secret, 32 characters or more | Aspire parameter `internal-token`: `Ai:InternalToken` in the core, `NORMETRY_INTERNAL_TOKEN` in the AI service | `InternalTokenMiddleware` (`api/auth.py`) |
| `X-Normetry-Tenant-Id` | Non-nil UUID, lower-case 8-4-4-4-12 form | `tenant_id` claim | `request_context` (`api/context.py`) |
| `X-Normetry-User-Id` | Keycloak user id | `sub` claim | `request_context` |
| `X-Normetry-Establishment-Id` | Non-nil UUID, lower-case 8-4-4-4-12 form; only on establishment routes | the establishment the core loaded under RLS from the path | `establishment_context` (`api/context.py`) |
| `X-Normetry-Jurisdiction` | `US`, `EU` or `BR`; only on establishment routes | that establishment's `jurisdiction` column | `establishment_context` |
| `X-Normetry-Documents-Read` | `true`, and only when the caller holds `documents.read`; absent otherwise | the caller's permissions (ADR 012) | `request_context` (`documents_read`) |
| `X-Normetry-Delegated-Token` | A JWT the core signs (see [Delegated token](#delegated-token)); only on the chat message route | minted by the gateway from the validated JWT and the establishment it loaded | `request_context` |

Each header appears at most once on a forwarded request. The token, tenant and user headers are on every request; the establishment and jurisdiction headers only on establishment routes, and never on any other route; the documents-read header on both routes, only for a caller who may read the tenant's documents; the delegated token only on `POST .../conversations/{conversation_id}/messages` with a `conversation_id` that is a UUID in lower-case 8-4-4-4-12 form, after the quota counted the message. The JWT carries neither establishment nor jurisdiction: the core reads them from `core.establishments` under RLS, which proves the establishment belongs to the caller's tenant.

## Routes

| Browser calls | AI service receives | Establishment headers |
|---|---|---|
| `POST /ai/establishments/{establishment_id}/conversations` | `POST /establishments/{establishment_id}/conversations` | yes |
| `POST /ai/establishments/{establishment_id}/conversations/{conversation_id}/messages` (answered with SSE) | `POST /establishments/{establishment_id}/conversations/{conversation_id}/messages` | yes; counted against the daily quota; carries the delegated token |
| anything else under `/ai/establishments/{establishment_id}/` | the same path without `/ai` | yes |
| `GET /ai/conversations`, `GET /ai/conversations/{conversation_id}`, `DELETE /ai/conversations/{conversation_id}` | the same path without `/ai` | no |

Any other `/ai/*` path is forwarded the same way, without establishment headers. Bodies, shapes and server-sent events of the chat routes: `chat-api.md`.

`POST /establishments/{establishment_id}/conversations/{conversation_id}/messages` is the only route that generates an answer (and so calls a model). The core counts exactly that route against the daily quota. A new route that generates an answer, or makes the AI service call a model, needs a core change in the same pull request so that it is counted too; until then it would bypass the quota.

## Core gateway rules

- The route requires the `chat.ask` permission (ADR 012), whose policy includes `Tenant`. A request without a valid token gets 401, one without a valid tenant gets 403, and one whose profiles do not grant `chat.ask` gets 403 `permission.denied`; none of them reaches the AI service.
- The `/ai` prefix is removed: `/ai/health` arrives as `/health`.
- Before adding anything, the gateway removes every inbound header whose name starts with `X-Normetry-` (any case, and with underscores read as dashes, so `X_Normetry_Tenant_Id` goes too), plus `Authorization` and `Cookie`. It also drops an `access_token` query parameter. Credentials meant for the core never reach the AI service.
- It then sets the tenant, user and token headers from the validated token only, never from the body, query string or client headers.
- It sets `X-Normetry-Documents-Read: true` on both routes only when the caller's profiles grant `documents.read`, and leaves it out otherwise (the inbound copy is already removed).
- On `/ai/establishments/{establishment_id}/...` it first loads the establishment in a transaction scoped to the caller's tenant. An id that is malformed (anything but the lower-case 8-4-4-4-12 form, so the forwarded path holds exactly the header value), unknown or another tenant's gets 404 and nothing is forwarded. So does a path with an encoded slash or percent (`%2F`, `%252F`) or an empty segment (`//`; one trailing slash is fine), which the AI service could route differently from the core.
- Establishment paths are forwarded only by that route. On any other `/ai/*` path, a first non-empty segment of `establishments` (any case, as in `/ai//establishments/...`) or a `%` left after decoding gets 404. Otherwise it sets `X-Normetry-Establishment-Id` and `X-Normetry-Jurisdiction` from that row.
- On `POST .../conversations/{conversation_id}/messages`, after the permission, establishment and quota checks passed, it mints a delegated token for that message and sets `X-Normetry-Delegated-Token`, provided `conversation_id` is a UUID in lower-case 8-4-4-4-12 form. Any other conversation segment is counted and forwarded without a token. No other route gets one, and a copy the client sent is already removed. The user's own token is never forwarded, there or anywhere.
- `POST .../conversations/{conversation_id}/messages` (any case, trailing slash included) counts one message for the caller's tenant, user and UTC day before forwarding, so a message the AI service then fails on still counts. Over the plan's daily limit the core answers 429 with `Retry-After` (seconds to the next UTC midnight) and forwards nothing. Counted responses carry `RateLimit-Limit`, `RateLimit-Remaining` and `RateLimit-Reset` (seconds to the reset), set as the response starts, so they replace any the AI service sent and the stream is not buffered. Unlimited plans get none of the three. Plans and limits: `Chat` in the core's configuration.
- The destination is `http://ai`, resolved by Aspire service discovery from `Services:ai:http:0`. The core refuses to start without that setting: service discovery would otherwise fall back to a DNS lookup of `ai` and send the token to whatever host answers.
- Every `X-Normetry-*` response header is removed before the response reaches the client.
- Responses are not buffered, so server-sent events stream through.
- The core refuses to start when `Ai:InternalToken` is missing or shorter than 32 characters.

## AI service rules

- The token check runs as ASGI middleware before routing and body parsing: no token, a wrong token or the header twice gets 401 on every path. The comparison is constant time.
- Routes read the caller only through the `request_context` dependency. It requires exactly one tenant header holding a non-nil UUID in lower-case 8-4-4-4-12 form and exactly one non-empty user header, and answers 400 otherwise: a malformed value is a gateway bug, never something to guess around.
- Database work for the request goes through `tenant_transaction(engine, ctx.tenant_id)`. The first route that reads or writes tenant data adds a test proving one tenant cannot see another's rows through it.
- Routes under `/establishments/{establishment_id}/` take the establishment and its jurisdiction only from `X-Normetry-Establishment-Id` and `X-Normetry-Jurisdiction`, which are authoritative: the core checked the establishment belongs to the tenant. Any `/establishments/...` request whose establishment or jurisdiction header is missing, repeated, malformed (a non-nil lower-case UUID and one of `US`, `EU`, `BR` are expected) or whose establishment id does not match the path's `establishment_id` gets 400. Such a request did not come through the establishment route and must not be served.
- Routes under `/establishments/{establishment_id}/` depend on `establishment_context` at router level, so the 400 comes before anything else runs. Routes outside `/establishments/` must not read the establishment headers.
- `chat.ask` does not include `documents.read`, and a chat answer can quote the establishment's documents. So the AI service shows documents only to a caller whose request carries exactly one `X-Normetry-Documents-Read: true`; absent, repeated or any other value means no. Without it the chat searches the corpus only, and the conversation read (`GET /conversations/{conversation_id}`) and a follow-up's history leave out every stored claim that cites a document (`chat-api.md`).
- The AI service does not count or limit chat messages; the core does, before forwarding.
- No other header, body field or query parameter identifies the tenant, the user, the establishment or the jurisdiction.
- `X-Normetry-Delegated-Token` is read at most once per request. Absent (every route but the chat message, or a core without the feature) means the turn has no tools and answers from the regulation as before; repeated or empty is a 400, on any route. The AI service does not validate or decode it: only the core can, and the tenant, user and establishment still come from the headers above. It is a credential: never logged, stored, put in a trace or sent anywhere but the core's `/mcp`.

## Delegated token

The delegated token lets the AI service read the organization's records as the user who sent the message and propose actions to that user, and do nothing else (ADR 018).

- A JWT signed by the core with HS256. The key is 32 random bytes the core generates when it starts and keeps in memory, so only the core instance that minted a token accepts it, and a restart drops the tokens in flight.
- Claims: `iss` = `normetry-core`, `aud` = `normetry-mcp`, `azp` = `normetry-chat`, `sub` (the user), `tenant_id`, `establishment_id` (the one the core loaded under RLS from the path), `conversation_id` (the path's segment, a lower-case UUID), `scope` = `mcp:tools`, `jti`, `iat`, `nbf` and `exp` = five minutes after it was minted.
- One per chat message. It is valid for that user, tenant and establishment only, and it carries no permission: the core reads the user's profiles on every call, so a profile change applies to the next call.
- The core accepts it on `/mcp` only. On every other endpoint it is a 401, and `/mcp` answers 401 to every other token, the web app's included.

## Calls from the AI service to the core

- The only HTTP call the AI service makes to the core is to `{NORMETRY_CORE_URL}/mcp`, the core's MCP server (streamable HTTP, stateless), with `Authorization: Bearer {delegated token}`. It calls no other path of the core, and never with the internal token.
- `NORMETRY_CORE_URL` is the core's internal http address. The AppHost sets it; the AI service does not wait for the core to start. Without it, or when the core does not answer, the turn has no tools.
- `tools/list` shows only the tools the user may use. The tool `describe_capabilities` (which needs only the token's scope) returns every tool as `{ name, title, description, readOnly, allowed }`, so the chat can tell a tool the user's profile does not allow from one that does not exist. It returns none of the tenant's data.
- A tool takes the establishment from the token, never from an argument.
- `/mcp` has its own rate limit in the core, per tenant and user and apart from the limit on the user's other requests: the chat's requests per minute times `RateLimiting:McpRequestsPerChatMessage` (9: the AI service makes at most eight, which are `server/discover`, `tools/list`, `describe_capabilities`, four tool calls and the second call of an action tool with the target the resolver picked, and one is spare), 180 a minute by default. Past it the answer is 429 with `Retry-After`, and the turn goes on without tools. An AI service that makes more requests per message needs that setting raised in the same pull request.
- Tool results are data of the tenant's records. They are shown to the user as structured data and never go into a model prompt (`chat-api.md`). The one exception is the candidates of an action tool, below (ADR 019).
- A tool with `readOnly: false` changes nothing but a proposal. `start_inspection` (no arguments; it needs `mcp.start_inspection` and `inspections.run`) stores a pending action for the token's user, establishment and conversation and returns its id and nothing else, `{ "id": "uuid" }`. Every write tool answers a stored proposal that way. The pending action itself is read from the core by the web app, with the user's own token, and has this shape:

  ```json
  {
    "id": "uuid",
    "action": "start_inspection",
    "title": "Start a simulated inspection",
    "details": [
      { "label": "Establishment", "value": "Bistro São Paulo" },
      { "label": "Regulation", "value": "Anvisa RDC 216/2004" }
    ],
    "status": "Pending",
    "expiresAt": "2026-12-29T12:10:00+00:00",
    "decidedAt": null,
    "result": null
  }
  ```

  `title` and `details` are written by the core from the stored action and current rows, and they never pass through the AI service: a tool's answer holds no title, no current value and no reason. The AI service checks that the `id` it got is a UUID and sends it to the web app in a `proposal` part (`chat-api.md`). It writes no text of its own about the action. It calls at most one tool with `readOnly: false` per message, and treats a tool as one unless `describe_capabilities` says `readOnly: true`. A user with five pending actions gets the tool error `pending_action.too_many: ...`.
- Three write tools act on one record of the token's establishment (ADR 019). Each is called twice, and that protocol is written here only: the tools' descriptions say what the action is and what its other arguments are. The target argument of an action tool is the one whose name ends in `Id`, and every such tool keeps to that:

  | Tool | Permissions | Target argument | Other arguments | Candidates |
  |---|---|---|---|---|
  | `set_document_expiry` | `mcp.set_document_expiry`, `documents.upload`, `documents.read` | `documentId` | `expiresOn`: `"YYYY-MM-DD"`, or `null` to clear the date. The key is required | the establishment's documents that are not deleted, by title |
  | `set_action_item_status` | `mcp.set_action_item_status`, `inspections.review`, `inspections.read` | `actionItemId` | `done`: `true` (done) or `false` (reopen), required | the action items of the establishment's latest completed inspection, in checklist order; the title is the action's text |
  | `review_finding` | `mcp.review_finding`, `inspections.review`, `inspections.read` | `findingId` | `decision`: `"accept"` or `"reject"`, required; `note`: the reason, required for a rejection, at most 1000 characters, ignored for an acceptance | the findings of the establishment's latest completed inspection, in checklist order |

  - Without the target argument (absent or `null`) the tool stores nothing and returns the candidates, at most 100, each title cut to 200 characters, in the same order on every call:

    ```json
    {
      "needsTarget": true,
      "argument": "documentId",
      "candidates": [{ "id": "uuid", "title": "Pest control certificate" }]
    }
    ```

    `candidates` can be empty. The other arguments are validated in this call too: a wrong or missing one is the tool error `validation: ...` and no list is returned.
  - With the target argument the tool returns `{ "id": "uuid" }`, the id of the pending action it stored (whose `action` is the tool's name), or a tool error. The core accepts the target only when it is one of the candidates it would list, the cap of 100 included. Anything else, such as an unknown id, another establishment's or tenant's, an earlier inspection's or text that is not a UUID, is `document.not_found: ...`, `action_item.not_found: ...` or `finding.not_found: ...`, and nothing is stored. The inspection of a finding or an action item is resolved by the core and is not an argument.
  - A target argument's name ends in `Id`, and no other argument of a tool with `readOnly: false` does. The AI service never takes such an argument from the model that picks the tools: it leaves it out of the schema that model sees and drops it from the first call, whatever the model sent. A `needsTarget` result whose `argument` is not such a name is not used.
  - The ids and titles of `candidates` are the only tool result that may go into a model prompt, and only into the resolver call: one call for one action, with the titles escaped and marked as data, whose only outputs are one of those ids or none. The AI service checks that the chosen id is in the list before the second call. The other arguments are the ones from the first call and are sent again unchanged. Candidates never reach the answer model, the rewrite or a later turn, and are not logged or traced.
  - The cards' titles are `Set a document's expiry date`, `Update an action item` and `Review a finding`. The web app shows the core's text as it is.
  - The card's `details` name the stored record: `Document`, `Current expiry`, `New expiry` (dates as `Mar 31, 2027`, `None` and `Cleared` for no date); `Action`, `Current status`, `New status` (`Open` or `Done`); `Finding`, `Verdict`, `Severity`, `Decision` (`Accept` or `Reject`) and, for a rejection, `Reason`. A record that no longer exists is `No longer available`, without its current values. So is every record on a card read by a user who no longer holds all of the action's permissions (the tool's, the action's and the read): the card then shows only what was asked.
  - All three permissions are checked on every tool call and again at the confirmation. `tools/list` and `describe_capabilities` leave the tool out for a caller who lacks one, the read permission included.
- The AI service cannot confirm or cancel a pending action. The web app does, with the user's own token: `POST /pending-actions/{id}/confirm`, `POST /pending-actions/{id}/cancel` and `GET /pending-actions?conversationId={uuid}` on the core, where the delegated token is a 401. The answers have the shape above, with `status` `Pending`, `Confirmed`, `Cancelled` or `Expired` and, once confirmed, `result` = `{ "kind": "inspection", "id": "uuid", "establishmentId": "uuid" }`. For the actions on a record, `kind` is `document`, `action_item` or `finding`, `id` is that record, and the last two add `"inspectionId": "uuid"`. Confirmations have their own rate limit per tenant and user, the chat's requests per minute (20 by default); confirming a `start_inspection` also spends one of the starts the button allows (5 a minute). Past either the answer is 429 `rate_limited` with `Retry-After`, and the action is still pending.
