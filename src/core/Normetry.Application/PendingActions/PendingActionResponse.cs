using Normetry.Domain.Establishments;
using Normetry.Domain.PendingActions;

namespace Normetry.Application.PendingActions;

/// <summary>
/// A proposed action as the chat's confirmation card shows it. <see cref="Title"/> and
/// <see cref="Details"/> are written here, from the stored action and the establishment's current
/// row, on every read: never by a model, never from a client (ADR 018). <see cref="Status"/> is
/// <c>Pending</c>, <c>Confirmed</c>, <c>Cancelled</c> or <c>Expired</c>.
/// </summary>
public sealed record PendingActionResponse(
    Guid Id,
    string Action,
    string Title,
    IReadOnlyList<PendingActionDetail> Details,
    string Status,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? DecidedAt,
    PendingActionResult? Result
)
{
    public const string Expired = "Expired";

    internal static PendingActionResponse From(
        PendingAction action,
        Establishment establishment,
        DateTimeOffset now
    )
    {
        var kind = ProposedActions.Of(action.Action);
        return new(
            action.Id,
            action.Action,
            kind.Title,
            kind.Details(establishment),
            action.IsExpiredAt(now) ? Expired : action.Status.ToString(),
            action.ExpiresAt,
            action.DecidedAt,
            action.ResultId is { } result
                ? new(kind.ResultKind, result, action.EstablishmentId)
                : null
        );
    }
}

public sealed record PendingActionDetail(string Label, string Value);

/// <summary>What the confirmed action created: enough for a link to it.</summary>
public sealed record PendingActionResult(string Kind, Guid Id, Guid EstablishmentId);
