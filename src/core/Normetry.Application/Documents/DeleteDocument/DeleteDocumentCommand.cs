using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.Domain.Auditing;

namespace Normetry.Application.Documents.DeleteDocument;

/// <summary>
/// Soft-deletes a document and tells the AI service, which removes its chunks. Its rows and
/// blobs stay.
/// </summary>
public sealed record DeleteDocumentCommand(Guid Id) : ICommand, IAuditedCommand
{
    public AuditTarget? Target => new(AuditTargetKinds.Document, Id);
}
