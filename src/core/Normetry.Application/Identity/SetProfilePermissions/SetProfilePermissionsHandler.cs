using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Identity;

namespace Normetry.Application.Identity.SetProfilePermissions;

internal sealed class SetProfilePermissionsHandler(IProfileRepository profiles)
    : ICommandHandler<SetProfilePermissionsCommand, ProfileResponse>
{
    public async Task<Result<ProfileResponse>> HandleAsync(
        SetProfilePermissionsCommand request,
        CancellationToken cancellationToken
    )
    {
        // Locked before it is read, so two concurrent saves apply one after the other.
        if (
            !await profiles.LockAsync(request.Id, cancellationToken)
            || await profiles.GetAsync(request.Id, cancellationToken) is not { } profile
        )
        {
            return IdentityErrors.ProfileNotFound;
        }
        if (profile.GrantsAll)
        {
            return IdentityErrors.OwnerLocked;
        }

        var permissions = Profile.WithImpliedReads(request.Permissions);
        await profiles.SetPermissionsAsync(profile.Id, permissions, cancellationToken);
        return profile with { Permissions = [.. permissions.Order(StringComparer.Ordinal)] };
    }
}
