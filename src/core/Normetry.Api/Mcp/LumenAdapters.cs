using Lumen.Authorization.Contracts;
using Normetry.Api.Auth;
using Normetry.Application.Identity.GetCurrentUserPermissions;
using Normetry.BuildingBlocks.Cqrs;

namespace Normetry.Api.Mcp;

/// <summary>
/// The caller's permissions, loaded at most once per MCP request under its tenant transaction
/// (RLS). A tool is checked by Lumen's handler and by <see cref="PermissionHandler"/>, and a
/// listing checks every tool, so both read this instead of querying each time. The scope is the
/// HTTP request (the server is stateless), so the next request loads again and a profile change
/// applies at once.
/// </summary>
internal sealed class RequestPermissions(IDispatcher dispatcher)
{
    private Task<IReadOnlyList<string>>? loaded;

    public Task<IReadOnlyList<string>> GetAsync(CancellationToken cancellationToken) =>
        loaded ??= LoadAsync(cancellationToken);

    private async Task<IReadOnlyList<string>> LoadAsync(CancellationToken cancellationToken) =>
        (
            await dispatcher.QueryAsync(new GetCurrentUserPermissionsQuery(), cancellationToken)
        ).Value;
}

/// <summary>
/// What Lumen asks about a user's permissions, answered from the profiles of schema
/// <c>core</c>. It answers only for the request's own caller in the token's tenant: asked about
/// any other user or scope, or outside a request, it grants nothing.
/// </summary>
internal sealed class ProfilePermissionService(
    IHttpContextAccessor accessor,
    RequestPermissions permissions
) : IUserPermissionService
{
    public async Task<HashSet<string>> GetPermissionsAsync(
        Guid userId,
        Guid? scopeId = null,
        CancellationToken cancellationToken = default
    ) =>
        accessor.HttpContext?.User is { } user
        && user.TryGetCaller(out var tenantId, out var subject)
        && scopeId == tenantId
        && Guid.TryParse(subject, out var callerId)
        && userId == callerId
            ? [.. await permissions.GetAsync(cancellationToken)]
            : [];

    public async Task<bool> HasPermissionAsync(
        Guid userId,
        string permissionCode,
        Guid? scopeId = null,
        CancellationToken cancellationToken = default
    ) => (await GetPermissionsAsync(userId, scopeId, cancellationToken)).Contains(permissionCode);
}

/// <summary>The tenant of the validated token, or none. It never throws.</summary>
internal sealed class TokenTenantScope(IHttpContextAccessor accessor) : ITenantScopeAccessor
{
    public Guid? GetCurrentScopeId() =>
        accessor.HttpContext?.User is { } user && user.TryGetTenantId(out var tenantId)
            ? tenantId
            : null;
}
