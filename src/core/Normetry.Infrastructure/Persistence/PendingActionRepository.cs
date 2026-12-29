using Microsoft.EntityFrameworkCore;
using Normetry.Application.Abstractions;
using Normetry.Application.PendingActions;
using Normetry.Domain.PendingActions;

namespace Normetry.Infrastructure.Persistence;

// No tenant filter here: row-level security returns and accepts only the transaction's tenant.
// The user's sub is a condition next to it. The scope's tenant keys the proposal lock.
internal sealed class PendingActionRepository(CoreDbContext db, ITenantContext tenant)
    : IPendingActionRepository
{
    public void Add(PendingAction action) => db.PendingActions.Add(action);

    public Task<PendingAction?> GetAsync(
        Guid id,
        string userSub,
        CancellationToken cancellationToken
    ) =>
        db
            .PendingActions.AsNoTracking()
            .FirstOrDefaultAsync(
                action => action.Id == id && action.UserSub == userSub,
                cancellationToken
            );

    public async Task<PendingAction?> GetForUpdateAsync(
        Guid id,
        string userSub,
        CancellationToken cancellationToken
    )
    {
        // The lock carries the user too, so another user's row is not even locked. A second
        // confirmation waits here and then reads what the first one committed.
        var locked = await db
            .Database.SqlQuery<Guid>(
                $"""
                SELECT id AS "Value" FROM core.pending_actions
                WHERE id = {id} AND user_sub = {userSub}
                FOR UPDATE
                """
            )
            .ToListAsync(cancellationToken);
        return locked.Count == 0
            ? null
            : await db.PendingActions.FirstOrDefaultAsync(
                action => action.Id == id && action.UserSub == userSub,
                cancellationToken
            );
    }

    public async Task<IReadOnlyList<PendingAction>> ListAsync(
        Guid conversationId,
        string userSub,
        CancellationToken cancellationToken
    ) =>
        await db
            .PendingActions.AsNoTracking()
            .Where(action => action.UserSub == userSub && action.ConversationId == conversationId)
            .OrderBy(action => action.CreatedAt)
            .ThenBy(action => action.Id)
            .ToListAsync(cancellationToken);

    // The first key of the two-key advisory locks taken on proposals, so they never meet another
    // advisory lock; a hash collision between users only serializes their proposals.
    private const int ProposalsLockClass = 3;

    public Task LockProposalsAsync(string userSub, CancellationToken cancellationToken)
    {
        var key = $"{tenant.TenantId}:{userSub}";
        return db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({ProposalsLockClass}, hashtext({key}))",
            cancellationToken
        );
    }

    public Task<int> CountPendingAsync(
        string userSub,
        DateTimeOffset now,
        CancellationToken cancellationToken
    ) =>
        db.PendingActions.CountAsync(
            action =>
                action.UserSub == userSub
                && action.Status == PendingActionStatus.Pending
                && action.ExpiresAt > now,
            cancellationToken
        );
}
