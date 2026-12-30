using Normetry.Application.Abstractions;
using Normetry.Application.Auditing;
using Normetry.Application.Documents;
using Normetry.Application.Establishments;
using Normetry.Application.Identity;
using Normetry.Application.Inspections;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.PendingActions;

namespace Normetry.Application.PendingActions.ProposePendingAction;

internal sealed class ProposePendingActionHandler(
    IPendingActionRepository actions,
    IEstablishmentRepository establishments,
    IDocumentRepository documents,
    IInspectionRepository inspections,
    IProfileRepository profiles,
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
        // Validated and, for an action on a record, resolved to one of the establishment's own
        // before anything is stored or counted.
        ActionReads reads = new(documents, inspections, profiles, user.Sub);
        var arguments = await ProposedActions.ArgumentsAsync(
            ProposedActions.Of(request.Action),
            reads,
            request.EstablishmentId,
            request.Arguments,
            cancellationToken
        );
        if (!arguments.IsSuccess)
        {
            return arguments.Error;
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
            arguments.Value,
            now,
            options.Lifetime
        );
        actions.Add(action);
        return await PendingActionResponse.FromAsync(
            action,
            found.Value,
            reads,
            now,
            cancellationToken
        );
    }
}
