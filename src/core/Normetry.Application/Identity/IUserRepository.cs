namespace Normetry.Application.Identity;

/// <summary>
/// Users of the current tenant (<c>core.users</c>). Row-level security scopes every call to the
/// tenant of the request's transaction, so another tenant's users do not exist here. What a user
/// holds and may do is in <see cref="IProfileRepository"/>.
/// </summary>
public interface IUserRepository
{
    /// <summary>
    /// Creates the user with <paramref name="sub"/> on first sight, or refreshes their display
    /// name and email when the token's differ. Does nothing when the core has no row for the
    /// current tenant.
    /// </summary>
    Task SyncAsync(
        string sub,
        string? displayName,
        string? email,
        CancellationToken cancellationToken
    );

    /// <summary>Every user of the tenant, ordered by display name.</summary>
    Task<IReadOnlyList<UserRow>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The user's <c>sub</c> as the id profiles are assigned to. None for an unknown user, or for
    /// one whose <c>sub</c> is not a UUID: such a user cannot hold a profile (ADR 016).
    /// </summary>
    Task<Guid?> FindSubjectAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>The <c>core.users</c> id of the user with <paramref name="sub"/>, or none.</summary>
    Task<Guid?> FindIdAsync(string sub, CancellationToken cancellationToken);

    /// <summary>The display name of each of <paramref name="ids"/> that exists.</summary>
    Task<IReadOnlyDictionary<Guid, string?>> GetDisplayNamesAsync(
        IEnumerable<Guid> ids,
        CancellationToken cancellationToken
    );

    /// <summary>The <c>sub</c> of each of <paramref name="ids"/> that exists.</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetSubsAsync(
        IEnumerable<Guid> ids,
        CancellationToken cancellationToken
    );
}

/// <summary>A row of <c>core.users</c>.</summary>
public sealed record UserRow(Guid Id, string Sub, string? DisplayName, string? Email);
