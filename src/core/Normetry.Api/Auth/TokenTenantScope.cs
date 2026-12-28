using Lumen.Authorization.Contracts;

namespace Normetry.Api.Auth;

/// <summary>
/// The scope Lumen checks permissions in: the tenant of the validated token, or none. A profile
/// is assigned in one tenant only, so a user holds it only where this returns that tenant. It
/// never throws.
/// </summary>
internal sealed class TokenTenantScope(IHttpContextAccessor accessor) : ITenantScopeAccessor
{
    public Guid? GetCurrentScopeId() =>
        accessor.HttpContext?.User is { } user && user.TryGetTenantId(out var tenantId)
            ? tenantId
            : null;
}
