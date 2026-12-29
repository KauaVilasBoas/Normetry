using Normetry.Application.Abstractions;
using Normetry.Application.Establishments;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Establishments;

namespace Normetry.Application.PendingActions.ListPendingActions;

internal sealed class ListPendingActionsHandler(
    IPendingActionRepository actions,
    IEstablishmentRepository establishments,
    ICurrentUser user,
    TimeProvider clock
) : IQueryHandler<ListPendingActionsQuery, IReadOnlyList<PendingActionResponse>>
{
    public async Task<Result<IReadOnlyList<PendingActionResponse>>> HandleAsync(
        ListPendingActionsQuery request,
        CancellationToken cancellationToken
    )
    {
        var found = await actions.ListAsync(request.ConversationId, user.Sub, cancellationToken);
        // A conversation belongs to one establishment, so this is one read.
        var places = new Dictionary<Guid, Establishment>();
        foreach (var id in found.Select(action => action.EstablishmentId).Distinct())
        {
            if (await establishments.GetAsync(id, cancellationToken) is { } establishment)
            {
                places[id] = establishment;
            }
        }
        var now = clock.GetUtcNow();
        return found
            .Where(action => places.ContainsKey(action.EstablishmentId))
            .Select(action =>
                PendingActionResponse.From(action, places[action.EstablishmentId], now)
            )
            .ToArray();
    }
}
