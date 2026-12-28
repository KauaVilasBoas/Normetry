namespace Normetry.Application.Identity;

/// <summary>A row of the permission catalog.</summary>
public sealed record PermissionResponse(string Name);

/// <summary>A profile in the list. <see cref="GrantsAll"/> marks Owner, which holds the whole catalog.</summary>
public sealed record ProfileListItem(
    Guid Id,
    string Name,
    string? SystemKey,
    bool GrantsAll,
    int PermissionCount
);

/// <summary>One profile with what it grants, ordered by name: the whole catalog for Owner.</summary>
public sealed record ProfileResponse(
    Guid Id,
    string Name,
    string? SystemKey,
    bool GrantsAll,
    IReadOnlyList<string> Permissions
);

/// <summary>A user of the tenant with the profiles they hold.</summary>
public sealed record UserResponse(
    Guid Id,
    string? DisplayName,
    string? Email,
    bool IsCurrentUser,
    IReadOnlyList<ProfileSummary> Profiles
);
