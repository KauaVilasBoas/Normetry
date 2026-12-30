using Normetry.Application.Abstractions;
using Normetry.Application.Auditing;
using Normetry.Application.Documents;
using Normetry.Application.Establishments;
using Normetry.Application.Identity;
using Normetry.Application.Inspections;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;

namespace Normetry.Application.PendingActions.CancelPendingAction;

internal sealed class CancelPendingActionHandler(
    IPendingActionRepository actions,
    IEstablishmentRepository establishments,
    IDocumentRepository documents,
    IInspectionRepository inspections,
    IProfileRepository profiles,
    ICurrentUser user,
    IChatAuditOrigin origin,
    TimeProvider clock
) : ICommandHandler<CancelPendingActionCommand, PendingActionResponse>
{
    public async Task<Result<PendingActionResponse>> HandleAsync(
        CancelPendingActionCommand request,
        CancellationToken cancellationToken
    )
    {
        if (
            await actions.GetForUpdateAsync(request.Id, user.Sub, cancellationToken)
                is not { } action
            || await establishments.GetAsync(action.EstablishmentId, cancellationToken)
                is not { } establishment
        )
        {
            return PendingActionErrors.NotFound;
        }
        origin.InChat(action.ConversationId, action.Id);
        var now = clock.GetUtcNow();
        if (PendingActionErrors.Undecidable(action, now) is { } refusal)
        {
            return refusal;
        }
        action.Cancel(now);
        return await PendingActionResponse.FromAsync(
            action,
            establishment,
            new(documents, inspections, profiles, user.Sub),
            now,
            cancellationToken
        );
    }
}
