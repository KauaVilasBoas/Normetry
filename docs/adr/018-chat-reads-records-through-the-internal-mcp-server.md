# 018. Give the chat read tools through the internal MCP server, with a delegated token

- **Status:** Accepted (amends [015](015-lumen-mcp-enforces-mcp-access-over-the-core-permission-store.md): the MCP server serves the product's own chat, not outside Claude clients)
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
- The chat picks tools in one planner step, from the user's question only. Tool results are shown to the user as structured data and never go back into a model prompt.
- Outside clients are not served. The realm's `mcp:tools` client scope is removed.

## Consequences

- The chat reads records with the user's permissions, the tenant's RLS and one audit line per call, through code that already exists. An administrator's change in Settings › Profiles applies to the next call.
- The gap ADR 015 recorded is closed on the server: the client is checked (`azp`), and a web token that carried the scope is refused. `/mcp` is still an API path a browser can reach. The scheme protects it: no browser holds a token it accepts.
- What the AI service can do with a leaked or misused token is bounded: the tools only, one user, one tenant, one establishment, five minutes. Tools are read-only. A tool that writes (#277) needs its own decision.
- A compromised AI service holds, for each user who sent a message, a token it can replay for five minutes: `jti` is not tracked, so nothing limits it to one use. It reaches the read-only tools within that user's own permissions and nothing more.
- The records a tool showed are stored with the conversation and returned as stored to that same user, also after the user lost the permission, until the conversation is deleted. The first tool that returns document data must store the data permission with each part and filter on read, the way stored claims that cite a document are filtered today.
- The AI service now calls the core over HTTP, a new direction next to the queue. `internal-http.md` names the one path it may call.
- The key lives in one process. A second API instance would refuse the first one's tokens, and a restart drops the tokens in flight, so a turn in progress loses its tools and falls back to the regulation answer. More than one instance needs a shared key from configuration, which is then a secret to store and rotate.
- `conversation_id` is the path's conversation segment, and the gateway mints a token only when that segment is a UUID in lower-case 8-4-4-4-12 form. The core does not own conversations and cannot check that this one exists or is the user's. It is there for the audit trail, and no tool may authorize by it.
- `describe_capabilities` tells a signed-in user the names of tools they may not use. They are in this public repository already.
- `/mcp` has its own rate limit per tenant and user, outside the global one, so a busy chat does not spend the allowance of the user's own requests. It is the chat limit times the most requests one message makes (by default 20 × 8 = 160 a minute), so a user within the chat limit keeps their tools. A higher cap on tool calls per turn in the AI service needs `RateLimiting:McpRequestsPerChatMessage` raised with it.
- One planner step with no tool result fed back means text inside a record cannot steer the model. It also means the chat cannot chain tools or reason over what it read. Revisiting that needs its own review of prompt injection through records.
- Document text can still reach the planner indirectly: earlier claims in the history restate it, the rewrite model reads them, and the planner reads the rewritten question. The worst case is a read tool the same user may already use, shown to that user, or a regulation answer that goes missing. This must be revisited before any tool writes (#277).
- We would revisit this if outside clients come back. They would need an OAuth flow and a second accepted issuer on `/mcp`, and the delegated token would stay as it is.

## Alternatives considered

- **Forward the user's token to the AI service** — no new token to mint, but the AI service would hold a credential that works on every endpoint of the API for as long as the user's session, and a prompt-injected or compromised AI service could use all of it.
- **Trust the internal token plus the user and tenant headers on a core endpoint** — simplest, but it turns the AI service into a caller that can name any user of any tenant. The delegated token is something only the core can make, per message.
- **OAuth token exchange in Keycloak (RFC 8693)** — the standard way to get a down-scoped token, but the AI service would need the user's token to exchange, Keycloak would have to model establishments, and every chat message would wait on the identity provider.
- **An asymmetric key** — lets another service validate the token without being able to mint it. Only the core validates it, so a symmetric key held in one process is enough.
- **Plain REST endpoints for the AI service instead of MCP** — fewer moving parts, but the per-tool permission, the listing filter, the denied-call audit and the fail-closed startup check already exist on `/mcp` (ADR 015).
