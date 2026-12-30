using Normetry.Application.Abstractions;
using Normetry.Application.Documents;
using Normetry.Application.Establishments;
using Normetry.Application.Identity;
using Normetry.Application.Inspections;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain;

namespace Normetry.Application.PendingActions.ListActionCandidates;

internal sealed class ListActionCandidatesHandler(
    IEstablishmentRepository establishments,
    IDocumentRepository documents,
    IInspectionRepository inspections,
    IProfileRepository profiles,
    ICurrentUser user
) : IQueryHandler<ListActionCandidatesQuery, ActionCandidates>
{
    public async Task<Result<ActionCandidates>> HandleAsync(
        ListActionCandidatesQuery request,
        CancellationToken cancellationToken
    )
    {
        if (ProposedActions.Of(request.Action).Target is not { } targeting)
        {
            throw new InvalidOperationException($"{request.Action} has no target to list.");
        }
        var found = await establishments.FindOrNotFoundAsync(
            request.EstablishmentId,
            cancellationToken
        );
        if (!found.IsSuccess)
        {
            return found.Error;
        }
        var rest = targeting.Rest(request.Arguments);
        if (!rest.IsSuccess)
        {
            return rest.Error;
        }
        var candidates = await ProposedActions.CandidatesAsync(
            targeting,
            new(documents, inspections, profiles, user.Sub),
            request.EstablishmentId,
            cancellationToken
        );
        return new ActionCandidates(
            true,
            targeting.Argument,
            [
                .. candidates.Select(candidate => new ActionCandidate(
                    candidate.Id,
                    Names.Truncate(candidate.Title, ProposedActions.CandidateTitleMaxLength)
                )),
            ]
        );
    }
}
