using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;

namespace Normetry.Application.Identity.DeleteProfile;

internal sealed class DeleteProfileHandler(IProfileRepository profiles)
    : ICommandHandler<DeleteProfileCommand>
{
    public async Task<Result> HandleAsync(
        DeleteProfileCommand request,
        CancellationToken cancellationToken
    )
    {
        if (await profiles.GetAsync(request.Id, cancellationToken) is not { } profile)
        {
            return IdentityErrors.ProfileNotFound;
        }
        // Owner is a system profile too, so the lockout guard holds here as well.
        if (profile.SystemKey is not null)
        {
            return IdentityErrors.SystemProfile;
        }

        // Lumen removes its permissions and takes it from its holders.
        await profiles.DeleteAsync(profile.Id, cancellationToken);
        return Result.Success();
    }
}
