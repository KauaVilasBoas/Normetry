# 015. Let Lumen.Mcp enforce MCP access over the core permission store

- **Status:** Accepted (the store decision, Lumen reading the ADR 012 tables through Normetry's adapters, is superseded by [016](016-lumen-authorization-is-the-permission-store.md); who the server serves and which tokens `/mcp` accepts are amended by [018](018-chat-reads-records-through-the-internal-mcp-server.md))
- **Date:** 2026-12-28

## Context

Phase 3 adds an MCP server so a Claude client can query the product for a signed-in user (#222 to #225). An agent must never get more than the person it acts for, and a tenant administrator needs to decide, per profile, which tools an agent may use. Profiles and permissions already live in schema `core` under RLS (ADR 012).

The official C# MCP SDK has authorization filters that honor ASP.NET Core authorization attributes on tools. It leaves the rest to the host: a permission per tool, an OAuth scope check, an audit record of each call and a check that no tool ships unprotected.

[`Lumen.Mcp`](https://www.nuget.org/packages/Lumen.Mcp) `0.1.0-preview.1` adds those four on top of the SDK. It belongs to the Lumen authorization library, which has its own permission store: a schema named `Lumen`, with profiles and assignments but no tenant column and no RLS.

## Decision

- `/mcp` in the core API is the SDK's streamable HTTP endpoint in stateless mode, so a tool runs in the HTTP request's scope, with the same caller, tenant transaction and RLS as a controller action. The endpoint requires the `Tenant` policy.
- `Lumen.Mcp` enforces access. A tool is listed and callable only when all three of its attributes pass: `[RequirePermission]` with the tool's own `mcp.*` permission, `[HasPermission]` with the permission of the data it reads, and `[RequireScope("mcp:tools")]`. A tool, prompt or resource with no authorization attribute stops the API at startup.
- Lumen reads permissions from the ADR 012 store. Normetry implements Lumen's two contracts: `IUserPermissionService` answers from the caller's profiles under the tenant transaction, and `ITenantScopeAccessor` returns the tenant of the validated JWT. `AddLumenAuthorization` is not called, so there is no `Lumen` schema, no Lumen migration and no second policy provider.
- `mcp.*` permissions are ordinary catalog rows, one per tool. Owner holds them through `grants_all`. Manager and Auditor do not get them by default; an administrator with `profiles.manage` grants them.
- Each `tools/call` writes one log line with the tool, the outcome (`Allowed`, `Denied`, `Failed`), the tenant, the subject, the client and the duration. Arguments and results are never logged. The SDK logs every message it sends at Trace, so the API keeps its log categories above Trace whatever the configuration says.
- A `tools/call` whose name is not a registered tool is refused by a filter of the API before the SDK's tool pipeline and Lumen see it, with its own audit line (`(unknown)`, `Failed`). Otherwise the SDK writes the client's text in an error log line, and Lumen puts it in the audit event.

## Consequences

- Administrators grant MCP access in the Profiles tab they already use, and a change applies on the next request with the same token.
- A person who lacks `establishments.read` cannot reach establishments through an agent either, whatever `mcp.*` permission their profile holds.
- The package is a preview (`0.x`), and its API may change between releases. Its behavior depends on the order of the SDK's internal filters, so an upgrade of either package needs the MCP integration tests to pass before it merges.
- Lumen's handler accepts only a `sub` that is a UUID. Keycloak issues one. Another identity provider would need its own `IUserIdAccessor`.
- The package brings `Lumen.Authorization` with it, and with that MediatR, a Redis cache client and the EF Core SQL Server provider. Normetry calls none of them (the dispatcher stays the one of ADR 009), but they ship in the API's output. The SQL Server client needed a patched `Microsoft.Bcl.Cryptography` pinned in `Directory.Packages.props`. A Lumen package holding only the enforcement would remove all of this.
- A missing scope is a refused call (a JSON-RPC error), not the HTTP 403 `insufficient_scope` challenge of the MCP authorization specification, so a client does not ask for the scope by itself.
- The audit trail is a log line, with the retention of the logs. A stored trail with its own screen would be a tenant-owned table under RLS. Lumen's in-process event bus runs the audit handler in a new scope made from the root provider, outside the request: that scope has no caller and no tenant transaction. A handler that stores rows must open its own tenant transaction from the event's tenant, the way the queue consumers do (`rls-table`), and cannot reuse the log handler as it is.
- Until #222 the endpoint accepts the API's bearer tokens, `normetry-web`'s included. What keeps the web app's tokens away from the tools is the identity provider's configuration (the realm offers `mcp:tools` to `normetry-dev` only, and a test reads the realm file for that), and the server does not check the client. A `normetry-web` token that carried the scope would be served. #222 adds the audience-bound scheme that closes this on the server.
- The published `0.1.0-preview.1` binary is older than the source the integration brief describes (it is built from Lumen commit `4677162`). Checked against the package and pinned by tests where a request can show it:
  - It reports `Denied` for any `tools/call` that did not reach the tool, from a `finally`, where the source reports it only for the SDK's authorization refusal. An authorized call the SDK cannot bind (for example `arguments` that is not an object) is audited as `Denied`. Nothing runs and nothing is returned; the outcome in the audit line is wrong.
  - It reads `params.name` as a string outside its `try`, so a name of another JSON type made the audit throw and the caller got the generic JSON-RPC internal error. The API's unknown-tool filter now answers those calls first.
  - It publishes the audit event with the request's cancellation token, so a request cancelled after the tool ran can lose its line.
  - `[RequireScope]` accepts a value with a space (which no token then satisfies), and the scope is read from `scope` and `scp` only. Keycloak issues `scope`, and the one attribute in use names a single scope.
  - When publishing the audit event fails, Lumen's warning logs the tool name as the client sent it. With the filter above, only registered names reach it.
  Lumen's source after that commit fixes the first four, so the bump to the next preview closes them. The bump needs the pinned test updated (`A_call_the_SDK_cannot_bind...`).
- The SDK tags the span of a `tools/call` with the tool name it was sent (`gen_ai.tool.name`) before any filter runs, so text a caller sends as a tool name reaches that one trace tag. It is the caller's own input, never stored tenant data, and a filter cannot remove it; a test pins it. Removing it needs a span processor in ServiceDefaults or a change in the SDK.
- A caller who may not use a registered tool gets the SDK's "Access forbidden" error, and a name that is no tool gets "Unknown tool.", so the two can be told apart. Tool names are not secret: they are in this public repository. `tools/list` hides them to keep an agent from trying tools it cannot use, not to conceal them.
- We would revisit this if the preview stalls or the SDK ships permission and audit support of its own.

## Alternatives considered

- **Lumen's own permission store** — the documented way to use the library, but it is a second profile system next to the Profiles tab, its tables have no RLS, and it makes .NET write a schema other than `core` (ADR 002, ADR 003).
- **Hand-written filters on the SDK, as #222 first planned** — no dependency on a preview, but it means writing and testing the listing filter, the denied-call audit (the SDK refuses a call before the tool filters run) and the startup check that the library already has.
- **Scopes only, one per tool** — keeps authorization in the token, but tenants cannot manage Keycloak scopes, and a change would wait for a new token (the reasons ADR 012 moved away from realm roles).
