using Microsoft.EntityFrameworkCore;
using Normetry.Application.Auditing;
using Normetry.Domain.Auditing;
using Normetry.Infrastructure.Persistence;

namespace Normetry.Infrastructure.Auditing;

// No tenant filter here: row-level security returns only the rows of the transaction's tenant.
internal sealed class AuditEventRepository(CoreDbContext db) : IAuditEventRepository
{
    public async Task<IReadOnlyList<AuditEvent>> ListAsync(
        AuditEventFilter filter,
        AuditCursor? before,
        int take,
        CancellationToken cancellationToken
    )
    {
        var events = db.AuditEvents.AsNoTracking();
        if (filter.UserId is { } userId)
        {
            events = events.Where(audit => audit.ActorSub == userId);
        }
        if (filter.Action is { } action)
        {
            events = events.Where(audit => audit.Action == action);
        }
        if (filter.Channel is { } channel)
        {
            events = events.Where(audit => audit.Channel == channel);
        }
        // timestamptz takes UTC only.
        if (filter.From?.ToUniversalTime() is { } from)
        {
            events = events.Where(audit => audit.OccurredAt >= from);
        }
        if (filter.To?.ToUniversalTime() is { } to)
        {
            events = events.Where(audit => audit.OccurredAt < to);
        }
        if (before is not null)
        {
            // Keyset paging as one row comparison, (occurred_at, id) < (@time, @id), which the
            // index (tenant_id, occurred_at DESC, id DESC) answers without reading earlier pages.
            var (time, id) = (before.OccurredAt, before.Id);
            events = events.Where(audit =>
                EF.Functions.LessThan(
                    ValueTuple.Create(audit.OccurredAt, audit.Id),
                    ValueTuple.Create(time, id)
                )
            );
        }
        return await events
            .OrderByDescending(audit => audit.OccurredAt)
            .ThenByDescending(audit => audit.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }
}
