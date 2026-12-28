using Lumen.Authorization.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Options;
using Normetry.Application.Identity;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Identity;
using LumenPolicy = Lumen.Authorization.AspNetCore.LumenPolicy;
using LumenPolicyProvider = Lumen.Authorization.AspNetCore.PermissionPolicyProvider;

namespace Normetry.Api.Auth;

/// <summary>The caller's profiles must grant one of <see cref="AnyOf"/>.</summary>
public sealed record PermissionRequirement(IReadOnlyList<string> AnyOf) : IAuthorizationRequirement;

/// <summary>
/// Turns <c>permission:{name}</c> or <c>permission:{name}|{name}</c> (from
/// <see cref="HasPermissionAttribute"/> or a YARP route) into <see cref="Policies.Tenant"/> plus a
/// <see cref="PermissionRequirement"/>. A name outside the catalog throws, so a typo cannot become
/// a check nobody passes. It is the one policy provider of the API (a second registration would
/// replace it): it serves the configured policies (<see cref="Policies.Tenant"/>) itself and
/// passes only Lumen's own names (<c>Lumen</c>, <c>Lumen:{code}</c>) to Lumen's provider.
/// </summary>
internal sealed class PermissionPolicyProvider(IOptions<AuthorizationOptions> options)
    : DefaultAuthorizationPolicyProvider(options)
{
    private readonly AuthorizationOptions options = options.Value;
    private const string LumenPrefix = LumenPolicy.Default + ":";

    private readonly LumenPolicyProvider lumen = new(options);

    // The policy for a name never changes, so endpoints may cache it.
    public override bool AllowsCachingPolicies => true;

    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (!policyName.StartsWith(HasPermissionAttribute.PolicyPrefix, StringComparison.Ordinal))
        {
            // Lumen's provider would turn any name with a dot into a permission policy without
            // the tenant, so a typo ("chat.ask" for "permission:chat.ask") would pass as one.
            // Only its own names go to it; any other unknown name is no policy, and fails loudly.
            return await base.GetPolicyAsync(policyName)
                ?? (
                    policyName == LumenPolicy.Default
                    || policyName.StartsWith(LumenPrefix, StringComparison.Ordinal)
                        ? await lumen.GetPolicyAsync(policyName)
                        : null
                );
        }

        var anyOf = policyName[HasPermissionAttribute.PolicyPrefix.Length..]
            .Split(HasPermissionAttribute.AnyOfSeparator);
        if (anyOf.FirstOrDefault(name => !Permissions.All.Contains(name)) is { } unknown)
        {
            throw new InvalidOperationException($"'{unknown}' is not in the permission catalog.");
        }
        return new AuthorizationPolicyBuilder()
            .Combine(options.GetPolicy(Policies.Tenant)!)
            .AddRequirements(new PermissionRequirement(anyOf))
            .Build();
    }
}

/// <summary>
/// Asks Lumen what the caller's profiles grant in the token's tenant (ADR 016) and meets every
/// <see cref="PermissionRequirement"/> they cover. Lumen caches the answer per user and tenant
/// and drops it when a profile or an assignment changes. It only reads: the user row is created
/// by <c>/me</c>, which the web app calls first at sign-in.
/// </summary>
internal sealed class PermissionHandler(IUserPermissionService lumen) : IAuthorizationHandler
{
    public async Task HandleAsync(AuthorizationHandlerContext context)
    {
        var pending = context.PendingRequirements.OfType<PermissionRequirement>().ToArray();
        // Without a non-empty sub and a valid tenant, the policy's Tenant part (AuthSetup) fails
        // anyway, and there is no user to load permissions for.
        if (pending.Length == 0 || !context.User.TryGetCaller(out var tenantId, out var subject))
        {
            return;
        }

        var http = context.Resource as HttpContext;
        // Lumen knows a user by a UUID. A sub that is not one, in its canonical form, holds no
        // profile.
        IReadOnlySet<string> permissions = SubjectId.TryParse(subject, out var userId)
            ? await lumen.GetPermissionsAsync(userId, tenantId, http?.RequestAborted ?? default)
            : new HashSet<string>();
        // The gateway reads the same set (AiGateway), so it never loads it a second time.
        http?.Features.Set(new CallerPermissions(permissions));
        foreach (var requirement in pending)
        {
            if (requirement.AnyOf.Any(permissions.Contains))
            {
                context.Succeed(requirement);
            }
        }
    }
}

/// <summary>
/// The permissions <see cref="PermissionHandler"/> loaded for this request, kept as a request
/// feature. Present on every request a permission policy let through.
/// </summary>
internal sealed record CallerPermissions(IReadOnlySet<string> Names);

/// <summary>
/// A caller with a valid tenant who lacks a permission gets a 403 problem with the code
/// <c>permission.denied</c>, so a client can tell it from a token without a tenant (a plain 403,
/// which <c>/me</c> answers too). Everything else goes to the default handling.
/// </summary>
internal sealed class PermissionDeniedResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler fallback = new();

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult
    )
    {
        if (
            authorizeResult.Forbidden
            && authorizeResult.AuthorizationFailure?.FailedRequirements.ToArray()
                is { Length: > 0 } failed
            && failed.All(requirement => requirement is PermissionRequirement)
        )
        {
            var missing = string.Join(
                ", ",
                failed
                    .Cast<PermissionRequirement>()
                    .Select(requirement => string.Join(" or ", requirement.AnyOf))
            );
            await Result
                .Failure(
                    new Error(
                        "permission.denied",
                        $"Your profiles do not grant {missing}. Ask an administrator of your organization.",
                        ErrorType.Forbidden
                    )
                )
                .ToProblemDetails()
                .ExecuteAsync(context);
            return;
        }

        await fallback.HandleAsync(next, context, policy, authorizeResult);
    }
}
