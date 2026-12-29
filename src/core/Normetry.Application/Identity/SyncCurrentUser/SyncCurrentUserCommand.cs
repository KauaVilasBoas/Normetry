using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;

namespace Normetry.Application.Identity.SyncCurrentUser;

/// <summary>
/// Creates the caller's user row on their first sign-in, with no profiles, and keeps its display
/// name and email in step with the token. Idempotent.
/// </summary>
[NotAudited("Bookkeeping on sign-in: it copies the token's name and email, no person decided it.")]
public sealed record SyncCurrentUserCommand : ICommand;
