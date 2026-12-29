using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Auditing;
using Normetry.Domain.Documents;

namespace Normetry.Application.Documents.UploadDocument;

/// <summary>
/// Creates a document of the establishment with its first version, stores the file and announces
/// it to the AI service. Returns the document as stored, with the version Uploaded.
/// <paramref name="ExpiresOn"/> is optional; a past date is allowed.
/// </summary>
public sealed record UploadDocumentCommand(
    Guid EstablishmentId,
    string Title,
    DocumentType Type,
    UploadedFile? File,
    DateOnly? ExpiresOn = null
) : ICommand<DocumentResponse>, IAuditedCommand
{
    public AuditTarget? Target => new(AuditTargetKinds.Document);

    Guid? IAuditedCommand.CreatedId(Result result) => ((Result<DocumentResponse>)result).Value.Id;
}
