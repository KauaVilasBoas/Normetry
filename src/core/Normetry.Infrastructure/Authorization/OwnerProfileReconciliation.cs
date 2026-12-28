using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Normetry.Infrastructure.Persistence;

namespace Normetry.Infrastructure.Authorization;

/// <summary>
/// Owner holds every permission of the catalog, and Lumen has no flag for that: the profile holds
/// each one as a row. A migration that adds a permission cannot write them (it has no tenant), so
/// this step runs at every start of the API, after the migrations, and gives each tenant's Owner
/// whatever the catalog has gained. Owners are found by their description in Lumen, which only
/// Normetry writes, because <c>app_core</c> cannot list tenants under RLS.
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
            if (
                listed.Description != ProfileNames.OwnerDescription
                || await lumen.GetProfileAsync(listed.Id, cancellationToken) is not { } owner
                || owner.Permissions.SequenceEqual(catalog)
            )
            {
                continue;
            }

            await lumen.SetPermissionsAsync(owner.Id, catalog, cancellationToken);
            logger.LogInformation(
                "Gave Owner profile {ProfileId} the permissions the catalog gained",
                owner.Id
            );
            if (ProfileNames.TenantOf(owner.Name) is { } tenantId)
            {
                await InvalidateAsync(tenantId, cancellationToken);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// The tenant's users get the new permissions on their next request. The tenant id only picks
    /// whose cache entries are dropped, under that tenant's own transaction.
    /// </summary>
    private async Task InvalidateAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await using var scope = TenantScope.Open(scopes, logger, tenantId);
        var db = scope.Services.GetRequiredService<CoreDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await ProfileRepository.InvalidateAsync(
            db,
            scope.Services.GetRequiredService<LumenGateway>(),
            tenantId,
            cancellationToken
        );
    }
}
