# 018. Give the chat read tools through the internal MCP server, with a delegated token

- **Status:** Accepted (amends [015](015-lumen-mcp-enforces-mcp-access-over-the-core-permission-store.md): the MCP server serves the product's own chat, not outside Claude clients; amended 2026-12-29: a tool that writes stores a proposal, and only the user confirms it; one rule relaxed by [019](019-chat-model-sees-candidate-ids-and-titles-to-pick-a-target.md): the ids and titles of an action's candidates reach one model call that picks its target)
- **Date:** 2026-12-29

## Context

ADR 015 built the MCP server at `/mcp` for outside Claude clients acting for a signed-in user. That plan is cancelled (#222): the OAuth flow for outside clients is not built. The tools, their per-tool permission, the data permission and the audit line stay.

The product's chat answers from the regulation and the establishment's documents. It cannot answer "which establishments do we have?", because those records live in schema `core` and the AI service may not read it (ADR 002). The chat needs them the way a user gets them: through the core, with the user's permissions.

The AI service never sees the user's token. The gateway strips it and sends the tenant and user as headers behind a shared internal token (ADR 004). That internal token identifies the AI service and says nothing about which user is asking. A core endpoint that trusted it together with a user id header would let the AI service act as any user of any tenant.

## Decision

- The chat is an MCP client of the core's `/mcp`. The AI service calls it over the internal network, and calls no other path of the core.
- For each chat message, after the permission, establishment and quota checks, the gateway mints a delegated token and sends it in `X-Normetry-Delegated-Token`. It is a JWT signed with HS256: `iss` `normetry-core`, `aud` `normetry-mcp`, `azp` `normetry-chat`, the user's `sub` and `tenant_id`, the `establishment_id` the core loaded under RLS, the `conversation_id`, `scope` `mcp:tools`, a `jti`, and an `exp` five minutes later.
- The signing key is 32 random bytes generated when the API starts and kept in memory.
- `/mcp` accepts only that token. It has its own authentication scheme, which checks the issuer, the audience, the lifetime, the signature and the `azp`, and its policy names no other scheme. No other endpoint names that scheme. So a delegated token is a 401 on every other endpoint, and every Keycloak token, `normetry-web`'s and `normetry-dev`'s included, is a 401 on `/mcp`.
- The user's own token is still never forwarded.
- A tool takes the establishment from the token, never from an argument.
- The tool `describe_capabilities` needs only the scope. It returns every registered tool with `allowed` true or false for the caller, decided by the same authorization the SDK applies to `tools/list`. It returns none of the tenant's data.
- The chat picks tools in one planner step, from the user's question only. Tool results are shown to the user as structured data and never go back into a model prompt. The one exception came later, in [ADR 019](019-chat-model-sees-candidate-ids-and-titles-to-pick-a-target.md): the ids and titles of one action's candidates go to a call that can only answer one of those ids or none.
- Outside clients are not served. The realm's `mcp:tools` client scope is removed.

Amendment (2026-12-29, #277), the confirmation rule for tools that write:

- A model never executes a write. A write tool on `/mcp` (the first is `start_inspection`) does not run its action. It stores a pending action in `core.pending_actions` for the token's user, tenant, establishment and conversation, and returns it. Nothing else changes.
- A write tool needs its own `mcp.*` permission, the permission of the action it proposes (`inspections.run`, what the button on the screen needs) and the scope. A caller without them does not see the tool and stores nothing.
- The text a person confirms is the core's. The title and the details of a pending action are built by the core, on every read, from the stored action code, its stored arguments and the current rows. No model output and no client text is part of it.
- Confirmation goes from the browser to the core: `POST /pending-actions/{id}/confirm` with the user's own sign-in. The delegated token is a 401 there, like on every endpoint but `/mcp`, so the AI service cannot confirm what it proposed.
- A confirmation checks again, under a lock on the row: the action is the caller's own (another user's or tenant's id is not found), still pending, not expired (ten minutes by default), and the caller still holds both the action's permission and the tool's own. An administrator who takes the chat's actions from a profile stops what the chat already proposed, while the button keeps working. Then the command the button runs is dispatched, in one transaction with the mark `Confirmed`, at most once.
- The confirmation is a step inside the confirmed command's own pipeline, after the transaction behavior. The command runs as itself, so its refusals, its unique-index race, its outbox message and its audit row work as they do for the button. A refusal rolls the transaction back, the pending action stays pending and the caller gets the command's own problem response.
- The audit trail (ADR 017) records the proposal, a cancellation and the confirmed command with the channel `chat`, the conversation and the pending action. The same command from a screen is `ui`.
- A user has at most five pending actions that have not expired. Nothing sweeps them: `Expired` is derived from the expiry time on read and on confirm, and an expired row stays as it is.

## Consequences

- The chat reads records with the user's permissions, the tenant's RLS and one audit line per call, through code that already exists. An administrator's change in Settings › Profiles applies to the next call.
- The gap ADR 015 recorded is closed on the server: the client is checked (`azp`), and a web token that carried the scope is refused. `/mcp` is still an API path a browser can reach. The scheme protects it: no browser holds a token it accepts.
- What the AI service can do with a leaked or misused token is bounded: the tools only, one user, one tenant, one establishment, five minutes. Most tools only read. A tool that writes stores a proposal and nothing else (the amendment).
- A compromised AI service holds, for each user who sent a message, a token it can replay for five minutes: `jti` is not tracked, so nothing limits it to one use. It reaches the tools within that user's own permissions and nothing more: it can read what that user may read and add proposals, up to the cap, to that user's conversations. It cannot confirm one.
- The records a tool showed are stored with the conversation and returned as stored to that same user, also after the user lost the permission, until the conversation is deleted. The first tool that returns document data must store the data permission with each part and filter on read, the way stored claims that cite a document are filtered today.
- The AI service now calls the core over HTTP, a new direction next to the queue. `internal-http.md` names the one path it may call.
- The key lives in one process. A second API instance would refuse the first one's tokens, and a restart drops the tokens in flight, so a turn in progress loses its tools and falls back to the regulation answer. More than one instance needs a shared key from configuration, which is then a secret to store and rotate.
- `conversation_id` is the path's conversation segment, and the gateway mints a token only when that segment is a UUID in lower-case 8-4-4-4-12 form. The core does not own conversations and cannot check that this one exists or is the user's. It is there for the audit trail, and no tool may authorize by it.
- `describe_capabilities` tells a signed-in user the names of tools they may not use. They are in this public repository already.
- `/mcp` has its own rate limit per tenant and user, outside the global one, so a busy chat does not spend the allowance of the user's own requests. It is the chat limit times the most requests one message makes (by default 20 × 8 = 160 a minute; 20 × 9 = 180 since ADR 019, whose actions call their tool twice), so a user within the chat limit keeps their tools. A higher cap on tool calls per turn in the AI service needs `RateLimiting:McpRequestsPerChatMessage` raised with it.
- One planner step with no tool result fed back means text inside a record cannot steer the model. It also means the chat cannot chain tools or reason over what it read. Revisiting that needs its own review of prompt injection through records.
- Document text can still reach the planner indirectly: earlier claims in the history restate it, the rewrite model reads them, and the planner reads the rewritten question. The worst case is a read tool the same user may already use, shown to that user, or a regulation answer that goes missing. With a write tool the same path ends at a confirmation card: planted text can at most make a card appear, with the core's own words on it, and the action still waits for the person.
- The confirmed command's audit row names the command (`StartInspection`), also when the confirmation itself refuses (`pending_action.expired`, `permission.denied`). The audit row of a refused proposal names a pending action id that was never stored, because a `chat` row needs one. A confirmation or a cancellation of an id the caller cannot see is a 404 before any command and leaves no row, and the id a client sent is never a row's target.
- Accepted risks of the confirmation:
  - With more than one API instance, a removed permission can still pass at confirm for up to five minutes on another instance, the lifetime of Lumen's cache. The button has the same lag.
  - A replayed delegated token can keep its user's five pending actions full for as long as each lives, ten minutes. That user then gets no new card. Nothing runs.
  - Nothing sweeps the table and `app_core` cannot delete from it, so it grows with use. The chat quota bounds the rate.
  - A proposal can be stored and never shown, when the AI service's deadline for the tool step passes during the call. It expires on its own.
  - Planted text can still reach the planner through the rewritten question. The rule that an action comes from the user's own message is a prompt. The confirmation is the control.
  - The delegated scheme is chosen by the `/mcp` path prefix. A test fails when another endpoint gets a route that can match a path under it.
- A new chat action adds a tool, a permission, a case in `ProposedActions` (its permission, its command, its card text) and a dispatch in `PendingActionConfirmer`. The confirm endpoint carries the inspection start's rate limit, the only action so far. Since ADR 019 the case in `ProposedActions` also holds the dispatch, and three more actions share that limit.
- We would revisit this if outside clients come back. They would need an OAuth flow and a second accepted issuer on `/mcp`, and the delegated token would stay as it is.

## Alternatives considered

- **Forward the user's token to the AI service** — no new token to mint, but the AI service would hold a credential that works on every endpoint of the API for as long as the user's session, and a prompt-injected or compromised AI service could use all of it.
- **Trust the internal token plus the user and tenant headers on a core endpoint** — simplest, but it turns the AI service into a caller that can name any user of any tenant. The delegated token is something only the core can make, per message.
- **OAuth token exchange in Keycloak (RFC 8693)** — the standard way to get a down-scoped token, but the AI service would need the user's token to exchange, Keycloak would have to model establishments, and every chat message would wait on the identity provider.
- **An asymmetric key** — lets another service validate the token without being able to mint it. Only the core validates it, so a symmetric key held in one process is enough.
- **Let the write tool run the action** — one step fewer for the user, but then a model, or text planted in a document, decides a state change. The project's rule is that an agent proposes and a person decides.
- **Confirm through the AI service** — the chat already talks to it, but it holds only the delegated token, and a confirmation it could send is no proof a person pressed anything.
- **A confirm command whose handler dispatches the proposed command** — the transaction behavior would have to nest, defer the inner refusal's audit row until the outer rollback and map the inner unique-index race, and a handler that ignored an inner failure would commit half of it.
- **A confirm command that calls the other handler directly** — one transaction with no nesting, but the audit row would name the confirmation instead of the command, and the command would skip its own pipeline.
- **Plain REST endpoints for the AI service instead of MCP** — fewer moving parts, but the per-tool permission, the listing filter, the denied-call audit and the fail-closed startup check already exist on `/mcp` (ADR 015).
