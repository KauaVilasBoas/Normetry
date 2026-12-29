---
name: cqrs-slice
description: How to add a use case (command or query) to the Normetry .NET core as a vertical slice across Domain, Application, Infrastructure and Api, with its tests. Use when implementing a new endpoint, command, query or handler in src/core.
---

# CQRS slice in src/core

## First: copy the house pattern

Find the most recent existing slice (search `src/core` for `Handler`) and mirror its file layout, naming, registration and test style. This skill states the rules; the existing code is the template.

## Dispatcher

Normetry uses its own dispatcher in `Normetry.BuildingBlocks/Cqrs` ([ADR 009](../../../docs/adr/009-in-house-cqrs-dispatcher.md)). Do not add MediatR or another mediator.

- A command implements `ICommand` (returns `Result`) or `ICommand<TValue>` (returns `Result<TValue>`); a query implements `IQuery<TValue>`. The handler implements `ICommandHandler<TCommand>`, `ICommandHandler<TCommand, TValue>` or `IQueryHandler<TQuery, TValue>`.
- Registration is automatic: `AddDispatcher(...)` in `Program.cs` scans the Application assembly for handlers and FluentValidation validators. Do not register them by hand.
- Endpoints are MVC controller actions (`[ApiController]`, mapped by `MapControllers`). The controller injects `IDispatcher` and calls `SendAsync` (commands) or `QueryAsync` (queries), passing the request's `CancellationToken`.
- Expected failures are values: return a failed `Result` with an `Error` (`Validation`, `NotFound`, `Conflict`, `Forbidden`, `RateLimited`, `Unexpected`) and a stable code (`document.not_found`). Throw only for unexpected failures.
- Input validation is an `AbstractValidator<TRequest>` next to the command. The validation behavior runs it and returns a 400 without calling the handler.
- The action maps a failure with `result.ToActionResult()` (`Normetry.Api`), which picks 400/404/409/403/429/500, puts the error code in `code` and hides the message on a 500. On success it returns `Ok`, `Created`, `Accepted` or `NoContent`.
- A race the handler's own check cannot see (two concurrent requests) ends at a unique index. Map that index to its refusal in `TransactionBehavior`'s `UniqueRefusals` instead of letting it become a 500.
- Every command declares its place in the audit trail ([ADR 017](../../../docs/adr/017-write-the-audit-trail-from-the-transaction-behavior.md)). One a person decides implements `IAuditedCommand`: `Target` is `new(AuditTargetKinds.X, Id)` from the command's own ids, or the kind alone for a command that creates its target (the id then comes from the result: automatic for `ICommand<Guid>`, otherwise implement `CreatedId`). Bookkeeping and progress events carry `[NotAudited("reason")]` instead. `AuditCoverageTests` fails on a command with neither or both. The handler writes nothing: `TransactionBehavior` adds the row. A new target kind goes in `AuditTargetKinds`. Never put a value a user typed in a target, an error code or a command's type name.
- Cross-cutting steps are `IPipelineBehavior<TRequest, TResult>`. Behaviors run in registration order: logging, then validation (both registered by `AddDispatcher`), then anything registered after it. A behavior must never log the request payload.

## Placement

| Piece | Project | Notes |
|---|---|---|
| Entity, value object, domain event | `Normetry.Domain` | Invariants live here. No EF Core, ASP.NET Core or dispatcher references. |
| Command / query, handler, validator | `Normetry.Application` | One folder per bounded context and use case, e.g. `Establishments/CreateEstablishment/`. Handlers depend on abstractions. |
| EF Core configuration, repositories, outbox writer | `Normetry.Infrastructure` | Schema `core` only. |
| Controller action | `Normetry.Api`, next to its context (`Documents/DocumentsController.cs`) | Thin: bind, authorize with `[HasPermission]`, dispatch, map the result to HTTP. |

## Authorization

- Every action carries `[HasPermission(Permissions.Area.Action)]` (names in `Normetry.Domain/Identity/Permissions.cs`, ADR 012), or `[AllowAnonymous]` where one is truly needed. `AuthConfigurationTests` fails on an action with neither, or with a name outside the catalog.
- A new permission goes in `Permissions` and in a new data migration that seeds it into the Lumen catalog with `SeedLumenPermission` (ADR 016; `SeedLumenPermissionCatalog` is the model). The startup step gives it to every Owner.
- A new action adds its row to `PermissionTests.Actions`: a user lacking only that permission gets 403 `permission.denied`, a user holding only it gets through.
- A SignalR hub takes the attribute on the class, which checks every call.

## Rules

- Commands change state and return at most an id or a small result. Queries never change state.
- Validate input at the API boundary; enforce invariants in the domain.
- A state change other services must learn about writes an outbox message in the same transaction: the handler calls `IOutbox.EnqueueAsync` with a message type of `src/shared/contracts/messages`, and `TransactionBehavior` saves both.
- Long-running work (ingestion, inspection) returns `202 Accepted` and continues asynchronously. Never block a request on the AI service.
- Errors map to ProblemDetails. Never leak exception details.
- The tenant comes from the authenticated user context, never from the request body.

## Tests

- Domain invariants: unit tests.
- Handler + persistence: integration test with Testcontainers PostgreSQL. Tenant-owned data needs the isolation test from the `rls-table` skill.
- The action end to end: `fixture.Api` (`ApiFactory`) with a token from `ApiFactory.CreateToken`, on a tenant and users the test makes with `TestTenants`.
- A new project reference or layer crossing: the NetArchTest suite must still pass. Fix the dependency, not the rule.
