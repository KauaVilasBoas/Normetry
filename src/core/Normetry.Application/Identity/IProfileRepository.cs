namespace Normetry.Application.Identity;

/// <summary>
/// The current tenant's profiles, what they grant and who holds them. Lumen.Authorization stores
/// them, and its profiles have no tenant (ADR 016): every call here goes through the tenant's
/// rows of <c>core.tenant_profiles</c> (row-level security), so a profile another tenant owns is
/// not found, and a write to one throws. Lumen saves on its own connection, at once: a refusal
/// decided after a write here does not undo it, so handlers check before they write.
/// </summary>
public interface IProfileRepository
{
    /// <summary>Ordered by name.</summary>
    Task<IReadOnlyList<ProfileResponse>> ListAsync(CancellationToken cancellationToken);

    /// <summary>The profile, or none when the tenant does not own it.</summary>
    Task<ProfileResponse?> GetAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a profile granting exactly <paramref name="permissions"/> and returns its id, or
    /// none when the tenant already has a profile with this name.
    /// </summary>
    Task<Guid?> CreateAsync(
        string name,
        string? systemKey,
        IEnumerable<string> permissions,
        CancellationToken cancellationToken
    );

    /// <summary>False when another profile of the tenant has this name.</summary>
    Task<bool> RenameAsync(Guid id, string name, CancellationToken cancellationToken);

    /// <summary>Replaces what the profile grants; it applies to its holders' next request.</summary>
    Task SetPermissionsAsync(
        Guid id,
        IEnumerable<string> permissions,
        CancellationToken cancellationToken
    );

    /// <summary>Deletes the profile and takes it from everyone who holds it.</summary>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Locks the tenant's row for the profile until the transaction ends, so changes to it (its
    /// permissions, who holds Owner) run one at a time. False when the tenant does not own it.
    /// </summary>
    Task<bool> LockAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Every permission code of the catalog, ordered.</summary>
    Task<IReadOnlyList<string>> ListCatalogAsync(CancellationToken cancellationToken);

    /// <summary>
    /// What the profiles the user holds in this tenant grant, ordered by name. Empty for a user
    /// with no profile, or whose <paramref name="sub"/> is not a UUID.
    /// </summary>
    Task<IReadOnlyList<string>> GetPermissionsAsync(
        string sub,
        CancellationToken cancellationToken
    );

    /// <summary>The tenant's profiles the user holds, ordered by name.</summary>
    Task<IReadOnlyList<ProfileSummary>> GetHeldAsync(
        string sub,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gives <paramref name="subject"/> the profile in this tenant only; nothing changes when
    /// they already hold it.
    /// </summary>
    Task AssignAsync(Guid subject, Guid profileId, CancellationToken cancellationToken);

    /// <summary>Takes the profile from the user; nothing changes when they do not hold it.</summary>
    Task UnassignAsync(Guid subject, Guid profileId, CancellationToken cancellationToken);

    /// <summary>The subjects of the tenant's users who hold the profile.</summary>
    Task<IReadOnlyList<Guid>> ListHoldersAsync(Guid profileId, CancellationToken cancellationToken);
}
