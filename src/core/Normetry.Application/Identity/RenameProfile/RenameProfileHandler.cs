using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain;
using Normetry.Domain.Identity;

namespace Normetry.Application.Identity.RenameProfile;

internal sealed class RenameProfileHandler(IProfileRepository profiles)
    : ICommandHandler<RenameProfileCommand>
{
    public async Task<Result> HandleAsync(
        RenameProfileCommand request,
        CancellationToken cancellationToken
    )
    {
        if (await profiles.GetAsync(request.Id, cancellationToken) is not { } profile)
        {
            return IdentityErrors.ProfileNotFound;
        }
        if (profile.SystemKey is not null)
        {
            return IdentityErrors.SystemProfile;
        }

        var name = Names.Required(request.Name, Profile.NameMaxLength, nameof(request.Name));
        // Keeping its own name is no clash.
        return
            name == profile.Name || await profiles.RenameAsync(profile.Id, name, cancellationToken)
            ? Result.Success()
            : IdentityErrors.NameTaken;
    }
}
