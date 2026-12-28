using Lumen.Authorization.Application.Profiles.Create;
using Lumen.Authorization.Application.Profiles.Delete;
using Lumen.Authorization.Application.Profiles.SetPermissions;
using Lumen.Authorization.Application.Profiles.Update;
using Lumen.Authorization.Application.Queries;
using Lumen.Authorization.Application.UserProfiles.Assign;
using Lumen.Authorization.Application.UserProfiles.Remove;
using Lumen.Authorization.Contracts;
using Lumen.Authorization.Contracts.Events;
using Lumen.Authorization.Exceptions;
using Lumen.Modularity;
using MediatR;

namespace Normetry.Infrastructure.Authorization;

/// <summary>
/// The one place that talks to Lumen.Authorization (ADR 016), and the only use of MediatR: Lumen's
/// commands and queries are MediatR requests, and everything else in the core keeps the
/// dispatcher of ADR 009. Lumen knows no tenant. Its profiles are global, and it saves at once on
/// its own connection, outside the request's tenant transaction. Nothing here checks who owns a
/// profile: <see cref="Persistence.ProfileRepository"/> does, and is the only caller that takes an
/// id from a request.
/// </summary>
internal sealed class LumenGateway(
    ISender lumen,
    IUserPermissionService permissions,
    IEventBus events,
    LumenCatalog catalog
)
{
    /// <summary>The new profile's id, or none when a profile already has this name.</summary>
    public async Task<Guid?> CreateProfileAsync(
        string name,
        string description,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return (
                await lumen.Send(new CreateProfileCommand(name, description), cancellationToken)
            ).Id;
        }
        catch (AuthorizationConflictException)
        {
            return null;
        }
    }

    /// <summary>False when another profile already has this name.</summary>
    public async Task<bool> UpdateProfileAsync(
        Guid id,
        string name,
        string description,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await lumen.Send(new UpdateProfileCommand(id, name, description), cancellationToken);
            return true;
        }
        catch (AuthorizationConflictException)
        {
            return false;
        }
    }

    /// <summary>The profile with the codes it grants, or none when Lumen has no such profile.</summary>
    public async Task<LumenProfile?> GetProfileAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await lumen.Send(new GetProfileQuery(id), cancellationToken) is not { } profile)
        {
            return null;
        }
        var codes = (await CatalogAsync(cancellationToken)).ToDictionary(
            entry => entry.Value,
            entry => entry.Key
        );
        return new(
            profile.Id,
            profile.Name,
            profile.Description,
            [
                .. profile
                    .PermissionIds.Where(codes.ContainsKey)
                    .Select(permission => codes[permission])
                    .Order(StringComparer.Ordinal),
            ]
        );
    }

    /// <summary>Every profile of every tenant, without what it grants.</summary>
    public async Task<IReadOnlyList<LumenProfile>> ListProfilesAsync(
        CancellationToken cancellationToken
    ) =>
        [
            .. (await lumen.Send(new ListProfilesQuery(), cancellationToken)).Select(
                profile => new LumenProfile(profile.Id, profile.Name, profile.Description, [])
            ),
        ];

    /// <summary>
    /// Replaces what the profile grants. Lumen 3.0.1 saves each removed and the added permissions
    /// separately, so the request's cancellation is not passed on: a client that disconnects
    /// must not leave half of the change.
    /// </summary>
    public async Task SetPermissionsAsync(
        Guid id,
        IEnumerable<string> codes,
        CancellationToken cancellationToken
    )
    {
        var ids = await CatalogAsync(cancellationToken);
        await lumen.Send(
            new SetProfilePermissionsCommand(id, [.. codes.Distinct().Select(code => ids[code])]),
            CancellationToken.None
        );
    }

    /// <summary>
    /// Deletes the profile, its permissions and its assignments (Lumen marks them deleted). A
    /// profile Lumen no longer has is already deleted.
    /// </summary>
    public async Task DeleteProfileAsync(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            await lumen.Send(new DeleteProfileCommand(id), cancellationToken);
        }
        catch (AuthorizationNotFoundException) { }
    }

    /// <summary>
    /// The assignment counts only in <paramref name="scope"/>: Lumen answers a permission check
    /// with the assignments of the scope it is asked about.
    /// </summary>
    public Task AssignAsync(
        Guid user,
        Guid profile,
        Guid scope,
        CancellationToken cancellationToken
    ) => lumen.Send(new AssignUserProfileCommand(user, profile, scope), cancellationToken);

    /// <summary>Nothing changes when the user does not hold the profile in the scope.</summary>
    public async Task UnassignAsync(
        Guid user,
        Guid profile,
        Guid scope,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await lumen.Send(new RemoveUserProfileCommand(user, profile, scope), cancellationToken);
        }
        catch (AuthorizationNotFoundException) { }
    }

    /// <summary>
    /// The profiles the user holds in any scope, each with its stored name. Lumen 3.0.1 has no
    /// query by scope; the caller keeps the ones its tenant owns.
    /// </summary>
    public async Task<IReadOnlyList<(Guid Id, string Name)>> ListProfilesOfUserAsync(
        Guid user,
        CancellationToken cancellationToken
    ) =>
        [
            .. (await lumen.Send(new ListUserProfilesQuery(user), cancellationToken)).Select(held =>
                (held.ProfileId, held.ProfileName)
            ),
        ];

    /// <summary>Every permission code, ordered.</summary>
    public async Task<IReadOnlyList<string>> ListCatalogAsync(
        CancellationToken cancellationToken
    ) => [.. (await CatalogAsync(cancellationToken)).Keys.Order(StringComparer.Ordinal)];

    /// <summary>
    /// What the user's assignments in <paramref name="scope"/> grant. Lumen caches the answer for
    /// five minutes per user and scope, in this process's memory.
    /// </summary>
    public Task<HashSet<string>> GetPermissionsAsync(
        Guid user,
        Guid scope,
        CancellationToken cancellationToken
    ) => permissions.GetPermissionsAsync(user, scope, cancellationToken);

    /// <summary>
    /// Drops the cached permissions of the user in the scope, so the next check reads the store.
    /// Lumen does it itself for an assignment; for a profile's permissions or its deletion 3.0.1
    /// drops only the entry without a scope, which Normetry never uses.
    /// </summary>
    public Task InvalidateAsync(Guid user, Guid scope) =>
        events.PublishAsync(new UserPermissionsChangedEvent(user, scope), CancellationToken.None);

    private async Task<IReadOnlyDictionary<string, Guid>> CatalogAsync(
        CancellationToken cancellationToken
    ) =>
        catalog.Ids ??= (await lumen.Send(new ListPermissionsQuery(), cancellationToken))
            .SelectMany(group => group.Permissions)
            .ToDictionary(permission => permission.Code, permission => permission.Id);
}

/// <summary>A profile as Lumen stores it: the name carries the owning tenant's prefix.</summary>
internal sealed record LumenProfile(
    Guid Id,
    string Name,
    string Description,
    IReadOnlyList<string> Permissions
);

/// <summary>
/// The catalog's code-to-id map, read once per process: only a migration changes the catalog, and
/// the API starts after the migrations.
/// </summary>
internal sealed class LumenCatalog
{
    public IReadOnlyDictionary<string, Guid>? Ids { get; set; }
}
