using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain;
using Normetry.Domain.Identity;

namespace Normetry.Application.Identity.CreateProfile;

internal sealed class CreateProfileHandler(IProfileRepository profiles)
    : ICommandHandler<CreateProfileCommand, Guid>
{
    public async Task<Result<Guid>> HandleAsync(
        CreateProfileCommand request,
        CancellationToken cancellationToken
    )
    {
        var name = Names.Required(request.Name, Profile.NameMaxLength, nameof(request.Name));
        return await profiles.CreateAsync(name, systemKey: null, [], cancellationToken) is { } id
            ? id
            : IdentityErrors.NameTaken;
    }
}
