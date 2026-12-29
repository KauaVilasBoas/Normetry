using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;

namespace Normetry.Application.Auditing.ListAuditEvents;

internal sealed class ListAuditEventsHandler(IAuditEventRepository audit)
    : IQueryHandler<ListAuditEventsQuery, AuditEventPage>
{
    public async Task<Result<AuditEventPage>> HandleAsync(
        ListAuditEventsQuery request,
        CancellationToken cancellationToken
    )
    {
        // One more than the page: its presence says another page follows.
        var events = await audit.ListAsync(
            new(request.UserId, request.Action, request.Channel, request.From, request.To),
            AuditCursor.TryParse(request.Before),
            request.Limit + 1,
            cancellationToken
        );
        var page = events.Take(request.Limit).ToArray();
        return new AuditEventPage(
            [.. page.Select(AuditEventResponse.From)],
            events.Count > request.Limit
                ? new AuditCursor(page[^1].OccurredAt, page[^1].Id).Encode()
                : null
        );
    }
}
