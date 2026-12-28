using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Normetry.Domain.Identity;
using Normetry.Infrastructure.Persistence;

namespace Normetry.Infrastructure.Authorization;

/// <summary>
/// Owner holds every permission of the catalog, and Lumen has no flag for that: the profile holds
/// each one as a row. A migration that adds a permission cannot write them (it has no tenant), so
/// this step runs at every start of the API, after the migrations, and gives each tenant's Owner
/// whatever the catalog has gained. <c>app_core</c> cannot list tenants under RLS, so candidates
/// are found by their description in Lumen and then checked against the tenant's own rows.
/// </summary>
public sealed class OwnerProfileReconciliation(
    IServiceScopeFactory scopes,
    ILogger<OwnerProfileReconciliation> logger
) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var lumen = scope.ServiceProvider.GetRequiredService<LumenGateway>();
        var catalog = await lumen.ListCatalogAsync(cancellationToken);
        // ponytail: reads every Lumen profile and then each Owner, at every start. Fine while
        // tenants are few; one SQL statement in the migration step if they become many.
        foreach (var listed in await lumen.ListProfilesAsync(cancellationToken))
        {
            if (listed.Description == ProfileNames.OwnerDescription)
            {
                await CompleteAsync(listed, catalog, cancellationToken);
            }
        }
    }

    /// <summary>
    /// The description only finds candidates. The catalog goes to a profile only when the tenant
    /// in its name has it as its Owner in <c>core.tenant_profiles</c>, read under that tenant's
    /// own transaction: a profile no tenant owns, or one a tenant owns as something else, gets
    /// nothing.
    /// </summary>
    private async Task CompleteAsync(
        LumenProfile listed,
        IReadOnlyList<string> catalog,
        CancellationToken cancellationToken
    )
    {
        if (ProfileNames.TenantOf(listed.Name) is not { } tenantId)
        {
            logger.LogWarning(
                "Profile {ProfileId} is described as an Owner of no tenant",
                listed.Id
            );
            return;
        }

        await using var scope = TenantScope.Open(scopes, logger, tenantId);
        var db = scope.Services.GetRequiredService<CoreDbContext>();
        var lumen = scope.Services.GetRequiredService<LumenGateway>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Locked like every other write to the profile: two instances starting together give
        // the catalog one after the other, and the second finds nothing left to give.
        if (
            !await db.LockByIdAsync<Profile>(listed.Id, cancellationToken)
            || !await db.Profiles.AnyAsync(
                profile => profile.Id == listed.Id && profile.SystemKey == Profile.SystemKeys.Owner,
                cancellationToken
            )
        )
        {
            logger.LogWarning(
                "Profile {ProfileId} is described as an Owner its tenant does not own",
                listed.Id
            );
            return;
        }
        if (
            await lumen.GetProfileAsync(listed.Id, cancellationToken) is not { } owner
            || owner.Permissions.SequenceEqual(catalog)
        )
        {
            return;
        }

        await lumen.SetPermissionsAsync(owner.Id, catalog, cancellationToken);
        logger.LogInformation(
            "Gave Owner profile {ProfileId} the permissions the catalog gained",
            owner.Id
        );
        // The tenant's users get them on their next request.
        await ProfileRepository.InvalidateAsync(db, lumen, tenantId, CancellationToken.None);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
