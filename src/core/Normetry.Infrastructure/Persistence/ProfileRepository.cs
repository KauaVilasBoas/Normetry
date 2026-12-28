using Microsoft.EntityFrameworkCore;
using Normetry.Application.Abstractions;
using Normetry.Application.Identity;
using Normetry.Domain.Identity;
using Normetry.Infrastructure.Authorization;

namespace Normetry.Infrastructure.Persistence;

/// <summary>
/// The tenant's profiles, kept in two stores (ADR 016): Lumen holds each profile, what it grants
/// and who holds it, with no tenant and no RLS; <c>core.tenant_profiles</c>, under RLS, says
/// which tenant owns which Lumen profile. No tenant filter here: row-level security returns only
/// the transaction's tenant rows, and every read and write starts from them, so an id another
/// tenant owns never reaches Lumen.
/// <para>
/// The two stores do not share a transaction: Lumen saves at once, the core row with the request.
/// The order of the writes makes a failure in between harmless. A create writes Lumen first (the
/// id comes from it), so what can be left is a Lumen profile no tenant owns: nothing lists it,
/// and a later create of the same name takes it over. A delete also writes Lumen first, so what
/// can be left is a row here for a profile Lumen no longer has: every read skips it, so it is as
/// gone as the profile. A profile people hold is never left without its row.
/// </para>
/// </summary>
internal sealed class ProfileRepository(CoreDbContext db, ITenantContext tenant, LumenGateway lumen)
    : IProfileRepository
{
    // The first key of the advisory lock that makes a tenant's creates and renames run one at a
    // time (the inspection starts use 1). A hash collision between tenants only serializes them.
    private const int NamesLockClass = 2;

    public async Task<IReadOnlyList<ProfileResponse>> ListAsync(CancellationToken cancellationToken)
    {
        var result = new List<ProfileResponse>();
        // ponytail: two Lumen queries per profile, since 3.0.1 has no query for several profiles
        // with their permissions. Fine for a tenant's handful; batch it if Lumen adds one.
        foreach (var row in await db.Profiles.AsNoTracking().ToListAsync(cancellationToken))
        {
            if (await ReadAsync(row, cancellationToken) is { } profile)
            {
                result.Add(profile);
            }
        }
        return
        [
            .. result
                .OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(profile => profile.Id),
        ];
    }

    public async Task<ProfileResponse?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await db
            .Profiles.AsNoTracking()
            .FirstOrDefaultAsync(profile => profile.Id == id, cancellationToken)
            is { } row
            ? await ReadAsync(row, cancellationToken)
            : null;

    public async Task<Guid?> CreateAsync(
        string name,
        string? systemKey,
        IEnumerable<string> permissions,
        CancellationToken cancellationToken
    )
    {
        await LockNamesAsync(cancellationToken);
        if ((await ListAsync(cancellationToken)).Any(profile => profile.Name == name))
        {
            return null;
        }

        var stored = ProfileNames.Stored(tenant.TenantId, name);
        var description = ProfileNames.DescriptionOf(systemKey);
        var id = await lumen.CreateProfileAsync(stored, description, cancellationToken);
        if (id is null)
        {
            // Lumen has the name, yet no profile of this tenant does: an earlier create saved it
            // there and failed before its row here was committed. Only this tenant writes names
            // with its prefix, so the profile is taken over, with the description and permissions
            // of this create. The unique index on the id refuses it if a tenant does own it.
            var left = (await lumen.ListProfilesAsync(cancellationToken)).Single(profile =>
                profile.Name == stored
            );
            if (ProfileNames.TenantOf(left.Name) != tenant.TenantId)
            {
                return null;
            }
            id = left.Id;
            await lumen.UpdateProfileAsync(left.Id, stored, description, cancellationToken);
        }

        db.Profiles.Add(Profile.Own(tenant.TenantId, id.Value, systemKey));
        // Saved now, still inside the request's transaction, so the calls below find the row.
        await db.SaveChangesAsync(cancellationToken);
        await SetPermissionsAsync(id.Value, permissions, cancellationToken);
        return id;
    }

    public async Task<bool> RenameAsync(Guid id, string name, CancellationToken cancellationToken)
    {
        await RequireOwnedAsync(id, cancellationToken);
        await LockNamesAsync(cancellationToken);
        if ((await ListAsync(cancellationToken)).Any(profile => profile.Name == name))
        {
            return false;
        }

        var stored = ProfileNames.Stored(tenant.TenantId, name);
        if (await RenameInLumenAsync())
        {
            return true;
        }
        // Lumen has the name, yet no profile of this tenant does: a failed create left it (see
        // CreateAsync). Nobody can reach that profile, so it is deleted and the name is free.
        var left = (await lumen.ListProfilesAsync(cancellationToken)).SingleOrDefault(profile =>
            profile.Name == stored
        );
        if (
            left is null
            || await db.Profiles.AnyAsync(profile => profile.Id == left.Id, cancellationToken)
        )
        {
            return false;
        }
        await lumen.DeleteProfileAsync(left.Id, cancellationToken);
        return await RenameInLumenAsync();

        Task<bool> RenameInLumenAsync() =>
            lumen.UpdateProfileAsync(id, stored, ProfileNames.CustomDescription, cancellationToken);
    }

    public async Task SetPermissionsAsync(
        Guid id,
        IEnumerable<string> permissions,
        CancellationToken cancellationToken
    )
    {
        await RequireOwnedAsync(id, cancellationToken);
        await lumen.SetPermissionsAsync(id, permissions, cancellationToken);
        // Lumen has saved: a client that disconnects now must not skip the invalidation.
        await InvalidateAsync(db, lumen, tenant.TenantId, CancellationToken.None);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await RequireOwnedAsync(id, cancellationToken);
        await lumen.DeleteProfileAsync(id, cancellationToken);
        // Lumen has saved: a client that disconnects now must not skip the rest.
        await db
            .Profiles.Where(profile => profile.Id == id)
            .ExecuteDeleteAsync(CancellationToken.None);
        await InvalidateAsync(db, lumen, tenant.TenantId, CancellationToken.None);
    }

    public Task<bool> LockAsync(Guid id, CancellationToken cancellationToken) =>
        db.LockByIdAsync<Profile>(id, cancellationToken);

    public Task<IReadOnlyList<string>> ListCatalogAsync(CancellationToken cancellationToken) =>
        lumen.ListCatalogAsync(cancellationToken);

    public async Task<IReadOnlyList<string>> GetPermissionsAsync(
        string sub,
        CancellationToken cancellationToken
    ) =>
        SubjectId.TryParse(sub, out var subject)
            ?
            [
                .. (
                    await lumen.GetPermissionsAsync(subject, tenant.TenantId, cancellationToken)
                ).Order(StringComparer.Ordinal),
            ]
            : [];

    public async Task<IReadOnlyList<ProfileSummary>> GetHeldAsync(
        string sub,
        CancellationToken cancellationToken
    )
    {
        if (
            !SubjectId.TryParse(sub, out var subject)
            || await lumen.ListProfilesOfUserAsync(subject, cancellationToken)
                is not { Count: > 0 } held
        )
        {
            return [];
        }
        // One user id can hold profiles in several tenants: only this tenant's rows are visible
        // here, so only its profiles are returned, and only those whose stored name is this
        // tenant's (see ReadAsync).
        held = [.. held.Where(profile => IsOwn(profile.Name))];
        var ids = held.Select(profile => profile.Id).ToArray();
        var owned = await db
            .Profiles.AsNoTracking()
            .Where(profile => ids.Contains(profile.Id))
            .ToDictionaryAsync(profile => profile.Id, cancellationToken);
        return
        [
            .. held.Where(profile => owned.ContainsKey(profile.Id))
                .Select(profile => new ProfileSummary(
                    profile.Id,
                    ProfileNames.Display(profile.Name),
                    owned[profile.Id].SystemKey
                ))
                .OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

    public async Task AssignAsync(Guid subject, Guid profileId, CancellationToken cancellationToken)
    {
        // The lock also makes two assignments of one profile run one at a time: Lumen checks for
        // an existing one and then inserts.
        await RequireOwnedAsync(profileId, cancellationToken);
        await lumen.AssignAsync(subject, profileId, tenant.TenantId, cancellationToken);
    }

    public async Task UnassignAsync(
        Guid subject,
        Guid profileId,
        CancellationToken cancellationToken
    )
    {
        await RequireOwnedAsync(profileId, cancellationToken);
        await lumen.UnassignAsync(subject, profileId, tenant.TenantId, cancellationToken);
    }

    public async Task<IReadOnlyList<Guid>> ListHoldersAsync(
        Guid profileId,
        CancellationToken cancellationToken
    )
    {
        var holders = new List<Guid>();
        // ponytail: two Lumen queries per user of the tenant, since 3.0.1 has no query for the
        // holders of a profile. Only the last-Owner guard needs it.
        foreach (var subject in await SubjectsAsync(db, cancellationToken))
        {
            var held = await lumen.ListProfilesOfUserAsync(subject, cancellationToken);
            if (held.Any(profile => profile.Id == profileId && IsOwn(profile.Name)))
            {
                holders.Add(subject);
            }
        }
        return holders;
    }

    /// <summary>
    /// Drops the cached permissions of every user of the tenant, so a change applies to their
    /// next request. Lumen would do it per holder, but 3.0.1 misses the scoped entries (see
    /// <see cref="LumenGateway.InvalidateAsync"/>). Runs in the tenant's transaction.
    /// </summary>
    internal static async Task InvalidateAsync(
        CoreDbContext db,
        LumenGateway lumen,
        Guid tenantId,
        CancellationToken cancellationToken
    )
    {
        foreach (var subject in await SubjectsAsync(db, cancellationToken))
        {
            await lumen.InvalidateAsync(subject, tenantId);
        }
    }

    /// <summary>The <c>sub</c> of every user of the tenant who can hold a profile.</summary>
    private static async Task<IReadOnlyList<Guid>> SubjectsAsync(
        CoreDbContext db,
        CancellationToken cancellationToken
    ) =>
        [
            .. (await db.Users.Select(user => user.Sub).ToListAsync(cancellationToken))
                .Select(sub => SubjectId.TryParse(sub, out var subject) ? subject : (Guid?)null)
                .OfType<Guid>(),
        ];

    private async Task<ProfileResponse?> ReadAsync(
        Profile row,
        CancellationToken cancellationToken
    ) =>
        await lumen.GetProfileAsync(row.Id, cancellationToken) is { } stored
        // A row here is not enough: the profile's stored name must carry this tenant's prefix,
        // so a row that somehow pointed at another tenant's profile shows and changes nothing.
        && IsOwn(stored.Name)
            ? new(
                row.Id,
                ProfileNames.Display(stored.Name),
                row.SystemKey,
                row.GrantsAll,
                stored.Permissions
            )
            : null;

    /// <summary>
    /// Every write to Lumen starts here: it locks the tenant's row for the profile and throws
    /// when there is none, or when the profile it points at is not this tenant's in Lumen,
    /// whatever the handler checked before.
    /// </summary>
    private async Task RequireOwnedAsync(Guid id, CancellationToken cancellationToken)
    {
        if (
            !await LockAsync(id, cancellationToken) || await GetAsync(id, cancellationToken) is null
        )
        {
            throw new InvalidOperationException("The tenant does not own this profile.");
        }
    }

    /// <summary>The stored name carries this tenant's prefix.</summary>
    private bool IsOwn(string stored) => ProfileNames.TenantOf(stored) == tenant.TenantId;

    private Task LockNamesAsync(CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({NamesLockClass}, hashtext({tenant.TenantId.ToString()}))",
            cancellationToken
        );
}
