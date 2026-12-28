using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Normetry.Application.Identity;
using Normetry.Domain.Establishments;
using Normetry.Domain.Identity;
using Normetry.Domain.Tenancy;

namespace Normetry.Infrastructure.Persistence;

/// <summary>
/// Creates the two demo tenants of the local Keycloak realm (<c>deploy/keycloak/README.md</c>)
/// when the API starts in Development, each in one transaction with its system profiles (Owner,
/// Manager, Auditor), its demo users and their profiles, and its demo establishments, one per
/// jurisdiction across the two. For a tenant that exists, it is also the startup step that adds
/// the system profiles it lacks. Idempotent: a tenant, system profile, user (by <c>sub</c>) or
/// establishment name that exists is left alone. It connects as <c>app_core</c> like any request,
/// scoped to each tenant: the <c>core.tenants</c> policies let a session read and insert only its
/// own row, so no owner role or RLS bypass is involved. Profiles and assignments go through
/// <see cref="IProfileRepository"/> like a request's, so Lumen saves them at once (ADR 016): a
/// start that fails halfway leaves nothing the next start does not pick up.
/// </summary>
public sealed class DemoTenantSeed(
    IServiceScopeFactory scopes,
    IHostEnvironment environment,
    ILogger<DemoTenantSeed> logger
) : IHostedService
{
    // Same ids as the tenant_id attributes and the user ids in deploy/keycloak/normetry-realm.json,
    // so the token's sub finds its row.
    internal static readonly DemoTenant[] Tenants =
    [
        new(
            Guid.Parse("11111111-1111-4111-8111-111111111111"),
            "Demo Bistro",
            [("Bistro São Paulo", Jurisdiction.BR), ("Bistro Lisboa", Jurisdiction.EU)],
            [
                new(
                    "11111111-0000-4000-8000-000000000001",
                    "Olivia Owner",
                    "owner@bistro.example",
                    Profile.SystemKeys.Owner
                ),
                new(
                    "11111111-0000-4000-8000-000000000002",
                    "Marco Manager",
                    "manager@bistro.example",
                    Profile.SystemKeys.Manager
                ),
            ]
        ),
        new(
            Guid.Parse("22222222-2222-4222-8222-222222222222"),
            "Demo Bakery",
            [("Bakery Austin", Jurisdiction.US)],
            [
                new(
                    "22222222-0000-4000-8000-000000000001",
                    "Bruna Owner",
                    "owner@bakery.example",
                    Profile.SystemKeys.Owner
                ),
                new(
                    "22222222-0000-4000-8000-000000000002",
                    "Ana Auditor",
                    "auditor@bakery.example",
                    Profile.SystemKeys.Auditor
                ),
            ]
        ),
    ];

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Demo data must never reach a deployed database.
        if (!environment.IsDevelopment())
        {
            throw new InvalidOperationException("The demo tenant seed runs only in Development.");
        }

        foreach (var tenant in Tenants)
        {
            // The tenant's own row passes the core.tenants policies too, so all four steps run in
            // one transaction under its tenant.
            await using var scope = TenantScope.Open(scopes, logger, tenant.Id);
            var db = scope.Services.GetRequiredService<CoreDbContext>();
            var profiles = scope.Services.GetRequiredService<IProfileRepository>();
            await using var transaction = await db.Database.BeginTransactionAsync(
                cancellationToken
            );
            await EnsureTenantRowAsync(db, tenant, cancellationToken);
            var system = await EnsureSystemProfilesAsync(profiles, cancellationToken);
            await EnsureDemoUsersAsync(db, profiles, tenant, system, cancellationToken);
            await EnsureDemoEstablishmentsAsync(db, tenant, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task EnsureTenantRowAsync(
        CoreDbContext db,
        DemoTenant tenant,
        CancellationToken cancellationToken
    )
    {
        if (!await db.Tenants.AnyAsync(row => row.Id == tenant.Id, cancellationToken))
        {
            db.Tenants.Add(Tenant.Create(tenant.Id, tenant.Name));
            // Saved now: the tenant's profile rows reference it.
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Seeding demo tenant {TenantName}", tenant.Name);
        }
    }

    /// <summary>
    /// Adds the system profiles the tenant lacks, each with its defaults, and returns the id of
    /// every one by system key. RLS shows only this tenant's profiles.
    /// </summary>
    private async Task<Dictionary<string, Guid>> EnsureSystemProfilesAsync(
        IProfileRepository profiles,
        CancellationToken cancellationToken
    )
    {
        var system = (await profiles.ListAsync(cancellationToken))
            .Where(profile => profile.SystemKey is not null)
            .ToDictionary(profile => profile.SystemKey!, profile => profile.Id);
        foreach (var key in Profile.SystemKeys.All.Except(system.Keys))
        {
            var name = Profile.SystemName(key);
            system[key] = await profiles.CreateAsync(
                name,
                key,
                Profile.DefaultPermissions(key),
                cancellationToken
            ) ?? throw new InvalidOperationException($"A profile is already named {name}.");
            logger.LogInformation("Seeding system profile {ProfileName}", name);
        }
        return system;
    }

    /// <summary>
    /// Each demo user the tenant lacks (by <c>sub</c>), with its one system profile; every demo
    /// user gets its profile when the tenant has no Owner.
    /// </summary>
    private async Task EnsureDemoUsersAsync(
        CoreDbContext db,
        IProfileRepository profiles,
        DemoTenant tenant,
        Dictionary<string, Guid> system,
        CancellationToken cancellationToken
    )
    {
        var existing = await db.Users.Select(user => user.Sub).ToListAsync(cancellationToken);
        // A tenant always has an Owner, so one without any is a database from before the Lumen
        // store (ADR 016), whose assignments went with the dropped tables: its demo users get
        // their profiles again.
        var ownerless =
            (
                await profiles.ListHoldersAsync(system[Profile.SystemKeys.Owner], cancellationToken)
            ).Count == 0;
        foreach (var (sub, displayName, email, systemKey) in tenant.Users)
        {
            var isNew = !existing.Contains(sub);
            if (isNew)
            {
                db.Users.Add(User.Create(tenant.Id, sub, displayName, email));
                logger.LogInformation("Seeding demo user {DisplayName}", displayName);
            }
            if (isNew || ownerless)
            {
                await profiles.AssignAsync(Guid.Parse(sub), system[systemKey], cancellationToken);
            }
        }
    }

    /// <summary>Each demo establishment the tenant lacks, by name.</summary>
    private async Task EnsureDemoEstablishmentsAsync(
        CoreDbContext db,
        DemoTenant tenant,
        CancellationToken cancellationToken
    )
    {
        var existing = await db
            .Establishments.Select(establishment => establishment.Name)
            .ToListAsync(cancellationToken);
        foreach (var (name, jurisdiction) in tenant.Establishments)
        {
            if (!existing.Contains(name))
            {
                db.Establishments.Add(
                    Establishment.Create(
                        tenant.Id,
                        name,
                        EstablishmentType.Restaurant,
                        jurisdiction
                    )
                );
                logger.LogInformation("Seeding demo establishment {EstablishmentName}", name);
            }
        }
    }

    internal sealed record DemoTenant(
        Guid Id,
        string Name,
        (string Name, Jurisdiction Jurisdiction)[] Establishments,
        DemoUser[] Users
    );

    /// <summary><paramref name="Sub"/> is the Keycloak user id; the user holds one system profile.</summary>
    internal sealed record DemoUser(string Sub, string DisplayName, string Email, string SystemKey);
}
