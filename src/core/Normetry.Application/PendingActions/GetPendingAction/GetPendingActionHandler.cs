using Normetry.Application.Abstractions;
using Normetry.Application.Establishments;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;

namespace Normetry.Application.PendingActions.GetPendingAction;

internal sealed class GetPendingActionHandler(
    IPendingActionRepository actions,
    IEstablishmentRepository establishments,
    ICurrentUser user,
    TimeProvider clock
) : IQueryHandler<GetPendingActionQuery, FoundPendingAction>
{
    public async Task<Result<FoundPendingAction>> HandleAsync(
        GetPendingActionQuery request,
        CancellationToken cancellationToken
    )
    {
        if (
            await actions.GetAsync(request.Id, user.Sub, cancellationToken) is not { } action
            || await establishments.GetAsync(action.EstablishmentId, cancellationToken)
                is not { } establishment
        )
        {
            return PendingActionErrors.NotFound;
        }
        return new FoundPendingAction(
            PendingActionResponse.From(action, establishment, clock.GetUtcNow()),
            ProposedActions.Of(action.Action).Command(action)
        );
    }
}
