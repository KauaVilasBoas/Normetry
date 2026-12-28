# 015. Let Lumen.Mcp enforce MCP access over the core permission store

- **Status:** Accepted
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

## Consequences

- Administrators grant MCP access in the Profiles tab they already use, and a change applies on the next request with the same token.
- A person who lacks `establishments.read` cannot reach establishments through an agent either, whatever `mcp.*` permission their profile holds.
- The package is a preview (`0.x`), and its API may change between releases. Its behavior depends on the order of the SDK's internal filters, so an upgrade of either package needs the MCP integration tests to pass before it merges.
- Lumen's handler accepts only a `sub` that is a UUID. Keycloak issues one. Another identity provider would need its own `IUserIdAccessor`.
- The package brings `Lumen.Authorization` with it, and with that MediatR, a Redis cache client and the EF Core SQL Server provider. Normetry calls none of them (the dispatcher stays the one of ADR 009), but they ship in the API's output. The SQL Server client needed a patched `Microsoft.Bcl.Cryptography` pinned in `Directory.Packages.props`. A Lumen package holding only the enforcement would remove all of this.
- A missing scope is a refused call (a JSON-RPC error), not the HTTP 403 `insufficient_scope` challenge of the MCP authorization specification, so a client does not ask for the scope by itself.
- The audit trail is a log line, with the retention of the logs. A stored trail with its own screen would be a tenant-owned table under RLS.
- We would revisit this if the preview stalls or the SDK ships permission and audit support of its own.

## Alternatives considered

- **Lumen's own permission store** — the documented way to use the library, but it is a second profile system next to the Profiles tab, its tables have no RLS, and it makes .NET write a schema other than `core` (ADR 002, ADR 003).
- **Hand-written filters on the SDK, as #222 first planned** — no dependency on a preview, but it means writing and testing the listing filter, the denied-call audit (the SDK refuses a call before the tool filters run) and the startup check that the library already has.
- **Scopes only, one per tool** — keeps authorization in the token, but tenants cannot manage Keycloak scopes, and a change would wait for a new token (the reasons ADR 012 moved away from realm roles).
