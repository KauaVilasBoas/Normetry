using Microsoft.EntityFrameworkCore;
using Normetry.Application.Abstractions;
using Normetry.Application.Identity;

namespace Normetry.Infrastructure.Persistence;

// No tenant filter here: row-level security returns and accepts only the transaction's tenant.
// The rows it inserts carry the scope's tenant, and RLS refuses any other.
internal sealed class UserRepository(CoreDbContext db, ITenantContext tenant) : IUserRepository
{
    public Task SyncAsync(
        string sub,
        string? displayName,
        string? email,
        CancellationToken cancellationToken
    ) =>
        // One statement, safe under concurrent first requests. Without the tenant row (RLS shows
        // only the transaction's own) the foreign key would fail, so nothing is inserted. An
        // existing row is written only when the token's name or email changed.
        db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO core.users AS u (tenant_id, id, sub, display_name, email)
            SELECT {tenant.TenantId}, {Guid.CreateVersion7()}, {sub}, {displayName}::text, {email}::text
            WHERE EXISTS (SELECT FROM core.tenants WHERE id = {tenant.TenantId})
            ON CONFLICT (tenant_id, sub) DO UPDATE
                SET display_name = excluded.display_name, email = excluded.email
                WHERE (u.display_name, u.email) IS DISTINCT FROM (excluded.display_name, excluded.email)
            """,
            cancellationToken
        );

    public async Task<IReadOnlyList<UserRow>> ListAsync(CancellationToken cancellationToken) =>
        await db
            .Users.OrderBy(user => user.DisplayName)
            .ThenBy(user => user.Id)
            .Select(user => new UserRow(user.Id, user.Sub, user.DisplayName, user.Email))
            .ToListAsync(cancellationToken);

    public async Task<Guid?> FindSubjectAsync(Guid id, CancellationToken cancellationToken) =>
        SubjectId.TryParse(
            await db
                .Users.Where(user => user.Id == id)
                .Select(user => user.Sub)
                .FirstOrDefaultAsync(cancellationToken),
            out var subject
        )
            ? subject
            : null;

    public async Task<Guid?> FindIdAsync(string sub, CancellationToken cancellationToken) =>
        await db
            .Users.Where(user => user.Sub == sub)
            .Select(user => (Guid?)user.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, string?>> GetDisplayNamesAsync(
        IEnumerable<Guid> ids,
        CancellationToken cancellationToken
    )
    {
        var wanted = ids.ToArray();
        return await db
            .Users.Where(user => wanted.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetSubsAsync(
        IEnumerable<Guid> ids,
        CancellationToken cancellationToken
    )
    {
        var wanted = ids.ToArray();
        return await db
            .Users.Where(user => wanted.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.Sub, cancellationToken);
    }
}
