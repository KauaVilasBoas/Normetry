using Normetry.Application.Abstractions;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;

namespace Normetry.Application.Identity.ListUsers;

internal sealed class ListUsersHandler(
    IUserRepository users,
    IProfileRepository profiles,
    ICurrentUser currentUser
) : IQueryHandler<ListUsersQuery, IReadOnlyList<UserResponse>>
{
    public async Task<Result<IReadOnlyList<UserResponse>>> HandleAsync(
        ListUsersQuery request,
        CancellationToken cancellationToken
    )
    {
        var result = new List<UserResponse>();
        foreach (var user in await users.ListAsync(cancellationToken))
        {
            result.Add(
                new UserResponse(
                    user.Id,
                    user.DisplayName,
                    user.Email,
                    user.Sub == currentUser.Sub,
                    await profiles.GetHeldAsync(user.Sub, cancellationToken)
                )
            );
        }
        return result;
    }
}
