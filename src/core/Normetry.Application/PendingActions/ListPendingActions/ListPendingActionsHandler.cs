using Normetry.Application.Abstractions;
using Normetry.Application.Documents;
using Normetry.Application.Establishments;
using Normetry.Application.Identity;
using Normetry.Application.Inspections;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Establishments;

namespace Normetry.Application.PendingActions.ListPendingActions;

internal sealed class ListPendingActionsHandler(
    IPendingActionRepository actions,
    IEstablishmentRepository establishments,
    IDocumentRepository documents,
    IInspectionRepository inspections,
    IProfileRepository profiles,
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
        // One set of reads for the whole list: cards on the same inspection share its load.
        ActionReads reads = new(documents, inspections, profiles, user.Sub);
        var cards = new List<PendingActionResponse>();
        foreach (var action in found.Where(action => places.ContainsKey(action.EstablishmentId)))
        {
            cards.Add(
                await PendingActionResponse.FromAsync(
                    action,
                    places[action.EstablishmentId],
                    reads,
                    now,
                    cancellationToken
                )
            );
        }
        return cards;
    }
}
