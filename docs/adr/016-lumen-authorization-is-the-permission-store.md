# 016. Make Lumen.Authorization the permission store

- **Status:** Accepted
- **Date:** 2026-12-28

## Context

ADR 012 put profiles, their permissions and the user links in schema `core`, under RLS. ADR 015 then brought in `Lumen.Mcp` for the MCP server and kept that store: Normetry implemented Lumen's two contracts over its own tables and never called `AddLumenAuthorization`.

That left two authorization systems in one process, the core's own and the library's, joined by an adapter. The product owner, who also writes the Lumen libraries, decided to use [`Lumen.Authorization`](https://www.nuget.org/packages/Lumen.Authorization) `3.0.1` as the authorization system of Normetry: its store, its migrations and its permission resolution. Nothing is deployed, so no data has to move.

Lumen's store does not fit two invariants as it ships. Its tables live in a schema named `Lumen`, not `core`. They have no tenant column and no RLS: a profile is global, its name is unique across the whole database, and only an assignment carries a scope.

## Decision

- Lumen owns schema `Lumen` (`Profile`, `Permission`, `PermissionGroup`, `PermissionProfile`, `UserProfile`). The core's `permissions`, `profiles`, `profile_permissions` and `user_profiles` tables are dropped. `core.users` stays.
- Lumen's migrations run in the core migration step as `core_owner`, before the core's own. The API registers only Lumen's core services and never its migration service. The database bootstrap creates the schema for `core_owner`, and a core migration grants `app_core` `SELECT` on the catalog and `SELECT`, `INSERT`, `UPDATE` on the other three tables. Lumen marks rows deleted, so there is no `DELETE`.
- The catalog is the same `area.action` codes, seeded by a data migration as Lumen permissions, one Lumen group per area.
- Profiles stay per tenant. `core.tenant_profiles (tenant_id, id, system_key)`, under RLS, records which tenant owns which Lumen profile, with a unique index on the profile id. Every read and write of a profile starts from the tenant's rows there: another tenant's profile is a 404, and the repository throws before a write to a profile the tenant does not own. A row is not enough by itself: the profile's stored name must also carry the tenant's prefix. A profile's name is stored in Lumen as the tenant's id (22 characters of base64url), a colon and the name, so two tenants can use one name and Lumen's unique index is the per-tenant rule.
- An assignment always carries the token's tenant as its scope, and only for a user of `core.users` in that tenant. Lumen identifies a user by a UUID, read from `sub`. Only the canonical lower-case form counts: any other `sub`, another spelling of a UUID included, holds nothing and cannot be assigned a profile.
- Owner, Manager and Auditor keep the rules of ADR 012, enforced by Normetry from `system_key`. They are not Lumen system profiles, because Lumen refuses to change the permissions of one. Lumen has no "grants all": Owner holds every permission as rows, and a step at every start of the API gives each Owner what the catalog has gained. It finds candidates by their description in Lumen and gives the catalog only to a profile that the tenant in its name owns as Owner in `core.tenant_profiles`.
- Lumen answers every permission check. `[HasPermission]` and its policy provider stay, because they carry the any-of policy (`A|B`), the `Tenant` policy, the YARP route policies and the `permission.denied` problem. Their handler asks Lumen's `IUserPermissionService` for the token's `sub` in the token's tenant. Lumen's policy provider is not registered (ASP.NET Core uses one, the last). Normetry's wraps it and passes it only Lumen's own names, so `Lumen` and `Lumen:{code}` policies still resolve. Lumen's provider alone would turn any other name with a dot into a permission policy without the tenant; here such a name is no policy and the request fails. MCP tools keep Lumen's `[RequirePermission]` next to `[HasPermission]` and `[RequireScope]`.
- MediatR, which Lumen's commands need, is used in one class, `LumenGateway`. Everything else keeps the dispatcher of ADR 009.

This supersedes the store decision of ADR 015 and amends ADR 012 and two invariants:

- .NET writes schemas `core` and `Lumen`. Python still writes only `ai`.
- Every tenant-owned table in `core` and `ai` is under RLS. Lumen's tables are not.

## Consequences

- RLS protects `core.tenant_profiles` and `core.users`, so a tenant cannot see or claim another tenant's profile or user through any query of the core. Application code protects Lumen's tables: the ownership check in `ProfileRepository` and the scope on every assignment. `app_core` can read and change every tenant's rows in schema `Lumen`, so a bug in that code, or SQL injection on that connection, is not stopped by the database. Lumen's context runs on its own connection with no tenant set, so it reads nothing from `core`.
- The two stores share no transaction. Lumen saves at once, and the core row commits with the request. Creates and deletes write Lumen first. A failure in between leaves a Lumen profile no tenant owns, which a later create of the same name takes over (a rename to that name deletes it), or a core row for a profile Lumen no longer has, which every read skips. A profile people hold is never left without its owner row. Handlers refuse before they write, because a refusal after a Lumen write does not undo it.
- Lumen caches a user's permissions for five minutes per user and scope, in the memory of one process, and drops the entry when a profile or assignment changes. A change applies on the next request of the same token only on the instance that made it. More than one API instance needs Redis (`RedisConnectionString`) for immediate revocation; until then another instance can serve a revoked permission for up to five minutes.
- Authorization no longer costs a query per request, only a cache read.
- A request that touches profiles holds two connections: its core transaction's, and one Lumen takes for each of its queries. Lumen gets its own pool (the same `app_core` role, another `Application Name`), so those requests do not wait on the pool they are filling. The server then sees up to two pools of connections from each API instance.
- Profile names and assignments sit in tables without RLS. Names carry no personal data, and the tenant prefix is an id.
- Listing profiles and users costs two Lumen queries per profile or user, because 3.0.1 has no batch query. The Owner step reads every Lumen profile at each start. Both are fine for a handful of tenants and are marked in the code.
- `Lumen.Modularity` brings the ASP.NET Core framework reference into Infrastructure and the migration step, and Lumen brings MediatR, FluentValidation 11, the SQL Server provider and a Redis client. Lumen is built for EF Core 8 and runs here on EF Core 10; the integration tests are what tells us an upgrade of either still works.
- An existing local database lacks schema `Lumen`: delete its volume (`deploy/postgres/README.md`).
- Gaps of the published 3.0.1, each worked around in Normetry:
  - `SetProfilePermissionsCommand` and `DeleteProfileCommand` drop only the cache entry without a scope, so a scoped assignment keeps stale permissions. Normetry drops the entries of the tenant's users itself. A test pins it.
  - `UserPermissionService.GetPermissionsAsync` reads the store and then sets the cache. A request that missed the cache just before a revocation can write the old grants back after the entry was dropped, and they then last up to five minutes, in that tenant only. Nothing short of replacing the cache fixes it.
  - No query returns a user's profiles in one scope, the holders of a profile, or several profiles with their permissions. `ListUserProfilesQuery` ignores the scope, so a row whose scope is not the owning tenant's shows that user as a holder in the owning tenant, where it grants nothing.
  - A permission check joins an assignment to its profile with no tenant between them. An assignment scoped to tenant A of a profile tenant B owns grants B's profile's permissions inside A, and A's screens do not show it. The API cannot write such a row (ownership is checked first); SQL on Lumen's tables can. A test pins it.
  - `SetProfilePermissionsCommand` saves each change separately, with no transaction. Normetry does not pass the request's cancellation to it.
  - Create, rename and assign check and then insert. A concurrent duplicate ends in a raw unique-index error. Normetry serializes them with a lock per tenant or per profile.
  - The migrations history table has no configurable name or schema and defaults to `public`. The migration step sets the search path to `Lumen`.
  - The context is internal, so a host cannot add an interceptor (for a tenant setting or RLS) or its own options.
  - The first applied migration logs an error for the missing history table before creating it.
- We would revisit this if Lumen gains a tenant column or RLS support (the ownership table could then go), or if the API runs on more than one instance.

## Alternatives considered

- **Keep ADR 015's adapters over the core store** — full RLS on every authorization row and one transaction, but two authorization systems to keep in step, and the library's author wants Normetry on the library.
- **Opaque names in Lumen and the real name in `core.tenant_profiles`** — keeps names under RLS and makes a rename one write, but Lumen's own screens and audit events would show ids instead of names.
- **Move to Lumen's `[RequirePermission]` on controllers** — one attribute everywhere, but it has no any-of form, does not include the `Tenant` policy, and its refusal is a plain 403 without the `permission.denied` code the web app reads.
- **A migration that gives Owner each new permission** — no startup step, but migrations cannot see `core.tenant_profiles` under RLS, and it would write Lumen's tables by hand for every new permission.
