using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.Domain.Auditing;

namespace Normetry.Application.Identity.AssignProfile;

/// <summary>Gives a user of the tenant one of its profiles. Idempotent.</summary>
public sealed record AssignProfileCommand(Guid UserId, Guid ProfileId) : ICommand, IAuditedCommand
{
    public AuditTarget? Target => new(AuditTargetKinds.User, UserId);
}
