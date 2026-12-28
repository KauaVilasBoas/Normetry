using System.Security.Claims;
using Lumen.Authorization.Contracts;
using Normetry.Application.Identity;

namespace Normetry.Api.Auth;

/// <summary>
/// The user Lumen's own handler checks (<c>[RequirePermission]</c> on the MCP tools): the
/// token's <c>sub</c>, under the same rule as every other check (<see cref="SubjectId"/>).
/// Lumen's <c>ClaimsUserIdAccessor</c> would accept any spelling of a UUID.
/// </summary>
internal sealed class TokenUserId : IUserIdAccessor
{
    public bool TryGetUserId(ClaimsPrincipal principal, out Guid userId)
    {
        userId = Guid.Empty;
        return principal.TryGetSubject(out var subject) && SubjectId.TryParse(subject, out userId);
    }
}
