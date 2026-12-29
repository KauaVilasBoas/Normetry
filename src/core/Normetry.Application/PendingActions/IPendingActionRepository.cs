using Normetry.Domain.PendingActions;

namespace Normetry.Application.PendingActions;

/// <summary>
/// The pending actions of one user of the current tenant. Row-level security scopes every call
/// to the tenant of the request's transaction; the user's <c>sub</c> is a condition next to it,
/// so another user's row is neither returned nor locked.
/// </summary>
public interface IPendingActionRepository
{
    void Add(PendingAction action);

    Task<PendingAction?> GetAsync(Guid id, string userSub, CancellationToken cancellationToken);

    /// <summary>Locks the row until the transaction ends, so it is decided at most once.</summary>
    Task<PendingAction?> GetForUpdateAsync(
        Guid id,
        string userSub,
        CancellationToken cancellationToken
    );

    /// <summary>The user's pending actions of one conversation, oldest first.</summary>
    Task<IReadOnlyList<PendingAction>> ListAsync(
        Guid conversationId,
        string userSub,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Holds the user's other proposals until this transaction ends, so the count that follows
    /// sees them.
    /// </summary>
    Task LockProposalsAsync(string userSub, CancellationToken cancellationToken);

    /// <summary>How many of the user's are pending and not expired at <paramref name="now"/>.</summary>
    Task<int> CountPendingAsync(
        string userSub,
        DateTimeOffset now,
        CancellationToken cancellationToken
    );
}
