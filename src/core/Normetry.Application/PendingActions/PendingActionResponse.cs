using System.Text.Json.Serialization;
using Normetry.Domain.Establishments;
using Normetry.Domain.PendingActions;

namespace Normetry.Application.PendingActions;

/// <summary>
/// A proposed action as the chat's confirmation card shows it. <see cref="Title"/> and
/// <see cref="Details"/> are written here, from the stored action, its stored arguments and the
/// current rows, on every read: never by a model, never from a client (ADR 018). <see cref="Status"/> is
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

    /// <summary>One card. <paramref name="reads"/> is shared by the cards of one answer.</summary>
    internal static async Task<PendingActionResponse> FromAsync(
        PendingAction action,
        Establishment establishment,
        ActionReads reads,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        var kind = ProposedActions.Of(action.Action);
        // The current values are for a reader who could still do the action: without one of its
        // permissions the card names no record, whatever its status.
        var visible = await reads.HoldsAsync(kind.Required, cancellationToken);
        return new(
            action.Id,
            action.Action,
            kind.Title,
            await kind.Details(
                visible ? reads : reads.Blind(),
                action,
                establishment,
                cancellationToken
            ),
            action.IsExpiredAt(now) ? Expired : action.Status.ToString(),
            action.ExpiresAt,
            action.DecidedAt,
            kind.ResultOf(action)
        );
    }
}

public sealed record PendingActionDetail(string Label, string Value);

/// <summary>
/// What the confirmed action created or changed: enough for a link to it. A finding or an action
/// item also names its inspection; for anything else the field is left out.
/// </summary>
public sealed record PendingActionResult(
    string Kind,
    Guid Id,
    Guid EstablishmentId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        Guid? InspectionId = null
);
