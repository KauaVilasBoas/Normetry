using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.Domain.Auditing;
using Normetry.Domain.Establishments;

namespace Normetry.Application.Establishments.CreateEstablishment;

/// <summary>Creates an establishment in the caller's tenant and returns its id.</summary>
public sealed record CreateEstablishmentCommand(
    string Name,
    EstablishmentType Type,
    Jurisdiction Jurisdiction
) : ICommand<Guid>, IAuditedCommand
{
    public AuditTarget? Target => new(AuditTargetKinds.Establishment);
}
