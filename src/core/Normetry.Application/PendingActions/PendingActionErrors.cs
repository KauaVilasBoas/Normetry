using Normetry.BuildingBlocks.Results;
using Normetry.Domain.PendingActions;

namespace Normetry.Application.PendingActions;

public static class PendingActionErrors
{
    // Another user's or another tenant's pending action is not found either: the answer never
    // tells whether the id exists.
    public static readonly Error NotFound = new(
        "pending_action.not_found",
        "The proposed action was not found.",
        ErrorType.NotFound
    );

    public static readonly Error AlreadyDecided = new(
        "pending_action.already_decided",
        "This proposed action was already confirmed or cancelled.",
        ErrorType.Conflict
    );

    public static readonly Error Expired = new(
        "pending_action.expired",
        "This proposed action has expired. Ask the assistant again.",
        ErrorType.Conflict
    );

    public static readonly Error TooMany = new(
        "pending_action.too_many",
        "You have too many proposed actions waiting. Confirm or cancel one, or wait for it to expire.",
        ErrorType.Conflict
    );

    /// <summary>Why the action can no longer be confirmed or cancelled, or null when it can.</summary>
    public static Error? Undecidable(PendingAction action, DateTimeOffset now) =>
        action.Status != PendingActionStatus.Pending ? AlreadyDecided
        : action.IsExpiredAt(now) ? Expired
        : null;

    /// <summary>
    /// The user no longer holds the action's own permission: the refusal a screen's button gets
    /// from the API, with the same code.
    /// </summary>
    public static Error PermissionDenied(string permission) =>
        new(
            "permission.denied",
            $"Your profiles do not grant {permission}. Ask an administrator of your organization.",
            ErrorType.Forbidden
        );
}
