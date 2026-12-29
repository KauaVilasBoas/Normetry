using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.Domain.Auditing;

namespace Normetry.Application.Identity.UnassignProfile;

/// <summary>
/// Takes a profile from a user. Refused for the tenant's last Owner (the lockout guard), so a
/// tenant always keeps someone who can manage profiles. Idempotent otherwise.
/// </summary>
public sealed record UnassignProfileCommand(Guid UserId, Guid ProfileId) : ICommand, IAuditedCommand
{
    public AuditTarget? Target => new(AuditTargetKinds.User, UserId);
}
