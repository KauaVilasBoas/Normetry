using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.Domain.Auditing;

namespace Normetry.Application.Documents.SetDocumentExpiry;

/// <summary>
/// Sets or, with <c>null</c>, clears the expiry date of a document of the establishment. A past
/// date is allowed. A deleted document, or one of another establishment, is not found.
/// </summary>
public sealed record SetDocumentExpiryCommand(
    Guid EstablishmentId,
    Guid DocumentId,
    DateOnly? ExpiresOn
) : ICommand, IAuditedCommand
{
    public AuditTarget? Target => new(AuditTargetKinds.Document, DocumentId);
}
