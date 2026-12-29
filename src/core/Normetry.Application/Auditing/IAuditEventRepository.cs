using Normetry.Domain.Auditing;

namespace Normetry.Application.Auditing;

/// <summary>
/// Reads the current tenant's audit trail (<c>core.audit_events</c>); row-level security scopes
/// it. Rows are written by <c>TransactionBehavior</c> only, so there is nothing to add here.
/// </summary>
public interface IAuditEventRepository
{
    /// <summary>
    /// Up to <paramref name="take"/> events the filter keeps, newest first, starting after
    /// <paramref name="before"/> (the last event of the previous page) when it is given.
    /// </summary>
    Task<IReadOnlyList<AuditEvent>> ListAsync(
        AuditEventFilter filter,
        AuditCursor? before,
        int take,
        CancellationToken cancellationToken
    );
}

/// <summary>Each value given narrows the list. <paramref name="From"/> is inclusive, <paramref name="To"/> exclusive.</summary>
public sealed record AuditEventFilter(
    string? UserId,
    string? Action,
    string? Channel,
    DateTimeOffset? From,
    DateTimeOffset? To
);
