using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;

namespace Normetry.Application.Identity.UnassignProfile;

internal sealed class UnassignProfileHandler(IUserRepository users, IProfileRepository profiles)
    : ICommandHandler<UnassignProfileCommand>
{
    public async Task<Result> HandleAsync(
        UnassignProfileCommand request,
        CancellationToken cancellationToken
    )
    {
        if (await users.FindSubjectAsync(request.UserId, cancellationToken) is not { } subject)
        {
            return IdentityErrors.UserNotFound;
        }
        // Locked before it is read, so a delete at the same moment ends as not found here.
        if (
            !await profiles.LockAsync(request.ProfileId, cancellationToken)
            || await profiles.GetAsync(request.ProfileId, cancellationToken) is not { } profile
        )
        {
            return IdentityErrors.ProfileNotFound;
        }
        if (await IsLastOwnerAsync(profile, subject, cancellationToken))
        {
            return IdentityErrors.LastOwner;
        }

        await profiles.UnassignAsync(subject, request.ProfileId, cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// The profile is Owner and <paramref name="subject"/> is its only holder, so removing it
    /// would leave the tenant without one.
    /// </summary>
    private async Task<bool> IsLastOwnerAsync(
        ProfileResponse profile,
        Guid subject,
        CancellationToken cancellationToken
    )
    {
        if (!profile.GrantsAll)
        {
            return false;
        }
        // Owner removals run one at a time, and the holders are read after the lock: two Owners
        // removing each other cannot both succeed. The first one's removal is already saved (Lumen
        // commits on its own connection) when the second gets the lock.
        await profiles.LockAsync(profile.Id, cancellationToken);
        return await profiles.ListHoldersAsync(profile.Id, cancellationToken) is [var only]
            && only == subject;
    }
}
