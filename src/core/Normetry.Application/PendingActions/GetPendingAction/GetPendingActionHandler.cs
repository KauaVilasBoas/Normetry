using Normetry.Application.Abstractions;
using Normetry.Application.Documents;
using Normetry.Application.Establishments;
using Normetry.Application.Identity;
using Normetry.Application.Inspections;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;

namespace Normetry.Application.PendingActions.GetPendingAction;

internal sealed class GetPendingActionHandler(
    IPendingActionRepository actions,
    IEstablishmentRepository establishments,
    IDocumentRepository documents,
    IInspectionRepository inspections,
    IProfileRepository profiles,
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
            await PendingActionResponse.FromAsync(
                action,
                establishment,
                new(documents, inspections, profiles, user.Sub),
                clock.GetUtcNow(),
                cancellationToken
            ),
            ProposedActions.Of(action.Action).Command(action)
        );
    }
}
