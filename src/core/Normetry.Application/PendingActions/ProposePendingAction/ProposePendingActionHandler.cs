using Normetry.Application.Abstractions;
using Normetry.Application.Auditing;
using Normetry.Application.Establishments;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.PendingActions;

namespace Normetry.Application.PendingActions.ProposePendingAction;

internal sealed class ProposePendingActionHandler(
    IPendingActionRepository actions,
    IEstablishmentRepository establishments,
    ICurrentUser user,
    ITenantContext tenant,
    IChatAuditOrigin origin,
    PendingActionsOptions options,
    TimeProvider clock
) : ICommandHandler<ProposePendingActionCommand, PendingActionResponse>
{
    public async Task<Result<PendingActionResponse>> HandleAsync(
        ProposePendingActionCommand request,
        CancellationToken cancellationToken
    )
    {
        // The id exists before the row does, so a refused proposal is audited as chat too.
        var id = Guid.CreateVersion7();
        origin.InChat(request.ConversationId, id);
        var found = await establishments.FindOrNotFoundAsync(
            request.EstablishmentId,
            cancellationToken
        );
        if (!found.IsSuccess)
        {
            return found.Error;
        }
        var now = clock.GetUtcNow();
        await actions.LockProposalsAsync(user.Sub, cancellationToken);
        if (
            await actions.CountPendingAsync(user.Sub, now, cancellationToken)
            >= options.MaxPendingPerUser
        )
        {
            return PendingActionErrors.TooMany;
        }
        var action = PendingAction.Propose(
            id,
            tenant.TenantId,
            user.Sub,
            request.EstablishmentId,
            request.ConversationId,
            request.Action,
            now,
            options.Lifetime
        );
        actions.Add(action);
        return PendingActionResponse.From(action, found.Value, now);
    }
}
