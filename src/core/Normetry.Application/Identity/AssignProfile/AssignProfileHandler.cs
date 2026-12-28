using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;

namespace Normetry.Application.Identity.AssignProfile;

internal sealed class AssignProfileHandler(IUserRepository users, IProfileRepository profiles)
    : ICommandHandler<AssignProfileCommand>
{
    public async Task<Result> HandleAsync(
        AssignProfileCommand request,
        CancellationToken cancellationToken
    )
    {
        // Only a user of this tenant, and only a profile this tenant owns.
        if (await users.FindSubjectAsync(request.UserId, cancellationToken) is not { } subject)
        {
            return IdentityErrors.UserNotFound;
        }
        // Locked before it is read, so a delete at the same moment ends as not found here.
        if (
            !await profiles.LockAsync(request.ProfileId, cancellationToken)
            || await profiles.GetAsync(request.ProfileId, cancellationToken) is null
        )
        {
            return IdentityErrors.ProfileNotFound;
        }

        await profiles.AssignAsync(subject, request.ProfileId, cancellationToken);
        return Result.Success();
    }
}
