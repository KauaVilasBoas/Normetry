using Normetry.BuildingBlocks.Cqrs;
using Normetry.Domain.Auditing;

namespace Normetry.Application.Auditing.ListAuditEvents;

/// <summary>
/// A page of the tenant's audit trail, newest first. Every filter given narrows it:
/// <paramref name="UserId"/> is the actor's <c>sub</c> (what <c>/me</c> calls <c>userId</c>),
/// <paramref name="From"/> is inclusive and <paramref name="To"/> exclusive.
/// <paramref name="Before"/> is the <c>Next</c> of the previous page.
/// </summary>
public sealed record ListAuditEventsQuery(
    string? UserId = null,
    string? Action = null,
    string? Channel = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    string? Before = null,
    int Limit = ListAuditEventsQuery.DefaultLimit
) : IQuery<AuditEventPage>
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 100;
}

/// <summary><paramref name="Next"/> asks for the following page; null on the last one.</summary>
public sealed record AuditEventPage(IReadOnlyList<AuditEventResponse> Items, string? Next);

/// <summary>
/// <paramref name="UserId"/> is the actor's <c>sub</c>. <paramref name="Outcome"/> is
/// <c>succeeded</c>, a refusal's error code or <c>unexpected</c>.
/// </summary>
public sealed record AuditEventResponse(
    Guid Id,
    DateTimeOffset OccurredAt,
    string UserId,
    string Action,
    AuditTarget? Target,
    string Channel,
    string Outcome,
    Guid? ConversationId,
    Guid? PendingActionId
)
{
    public static AuditEventResponse From(AuditEvent audit) =>
        new(
            audit.Id,
            audit.OccurredAt,
            audit.ActorSub,
            audit.Action,
            audit.TargetKind is { } kind ? new(kind, audit.TargetId) : null,
            audit.Channel,
            audit.Outcome,
            audit.ConversationId,
            audit.PendingActionId
        );
}
