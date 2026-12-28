using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Normetry.Application.Identity;
using Normetry.Domain.Establishments;
using Normetry.Domain.Identity;
using Normetry.Infrastructure.Persistence;

namespace Normetry.IntegrationTests.Database;

/// <summary>
/// Tenants, users, establishments and documents a test makes for itself, as app_core under RLS.
/// Rows of the core are written in SQL; profiles and who holds them go through the API's own
/// <see cref="IProfileRepository"/> (Lumen stores them, ADR 016), so the permission cache of
/// that API learns of every change. Profiles get exactly the permissions given: no implied reads,
/// unlike the API. A user who holds a profile needs a <c>sub</c> that is a UUID.
/// </summary>
public static class TestTenants
{
    /// <summary>A tenant, its Owner and one establishment (US).</summary>
    public sealed record Target(Guid Tenant, Guid Establishment, string Owner);

    /// <summary>
    /// A new tenant with its three system profiles, Owner held by one user per
    /// <paramref name="owners"/> sub.
    /// </summary>
    public static async Task<Guid> CreateAsync(
        DatabaseFixture db,
        Guid? id = null,
        params string[] owners
    )
    {
        var tenant = id ?? Guid.NewGuid();
        await using (
            var session = await Session.BeginAsync(db.ConnectionString("app_core"), tenant)
        )
        {
            await session.ExecuteAsync(
                "INSERT INTO core.tenants (id, name) VALUES ($1, 'Tenant')",
                tenant
            );
            await session.CommitAsync();
        }
        await InTenantAsync(db.Api, tenant, async services =>
        {
            var profiles = services.GetRequiredService<IProfileRepository>();
            // Manager and Auditor exist like in a real tenant, but grant nothing here.
            var owner = await CreateSystemAsync(profiles, Profile.SystemKeys.Owner);
            await CreateSystemAsync(profiles, Profile.SystemKeys.Manager);
            await CreateSystemAsync(profiles, Profile.SystemKeys.Auditor);
            foreach (var sub in owners)
            {
                await AssignAsync(services, sub, owner);
            }
        });
        return tenant;
    }

    /// <summary>
    /// Gives the user <paramref name="sub"/> (created when missing) a new profile of
    /// <paramref name="tenant"/> granting exactly <paramref name="permissions"/>. Returns the profile id.
    /// </summary>
    public static async Task<Guid> GrantAsync(
        DatabaseFixture db,
        Guid tenant,
        string sub,
        params string[] permissions
    )
    {
        var profile = Guid.Empty;
        await InTenantAsync(db.Api, tenant, async services =>
        {
            profile = (
                await services
                    .GetRequiredService<IProfileRepository>()
                    .CreateAsync($"Test {Guid.NewGuid()}", null, permissions, default)
            )!.Value;
            await AssignAsync(services, sub, profile);
        });
        return profile;
    }

    /// <summary>A user row of <paramref name="tenant"/> who holds no profile.</summary>
    public static Task AddUserAsync(DatabaseFixture db, Guid tenant, string sub) =>
        InTenantAsync(db.Api, tenant, services =>
            services.GetRequiredService<IUserRepository>().SyncAsync(sub, null, null, default)
        );

    /// <summary>
    /// Replaces what a profile of <paramref name="tenant"/> grants, the way a request to
    /// <paramref name="api"/> would: the change reaches that API's next permission check.
    /// </summary>
    public static Task SetPermissionsAsync(
        WebApplicationFactory<Program> api,
        Guid tenant,
        Guid profile,
        params string[] permissions
    ) =>
        InTenantAsync(api, tenant, services =>
            services
                .GetRequiredService<IProfileRepository>()
                .SetPermissionsAsync(profile, permissions, default)
        );

    /// <summary>Takes the profile from the user, the way a request to <paramref name="api"/> would.</summary>
    public static Task UnassignAsync(
        WebApplicationFactory<Program> api,
        Guid tenant,
        string sub,
        Guid profile
    ) =>
        InTenantAsync(api, tenant, services =>
            services
                .GetRequiredService<IProfileRepository>()
                .UnassignAsync(Guid.Parse(sub), profile, default)
        );

    /// <summary>
    /// Runs <paramref name="work"/> in a scope of <paramref name="api"/> for the tenant, inside
    /// one committed transaction, like a background service of the API.
    /// </summary>
    public static async Task InTenantAsync(
        WebApplicationFactory<Program> api,
        Guid tenant,
        Func<IServiceProvider, Task> work
    )
    {
        await using var scope = TenantScope.Open(
            api.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger.Instance,
            tenant
        );
        var core = scope.Services.GetRequiredService<CoreDbContext>();
        await using var transaction = await core.Database.BeginTransactionAsync();
        await work(scope.Services);
        await core.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    /// <summary>A new establishment of <paramref name="tenant"/>. Returns its id.</summary>
    public static async Task<Guid> CreateEstablishmentAsync(
        DatabaseFixture db,
        Guid tenant,
        Jurisdiction jurisdiction = Jurisdiction.US
    )
    {
        var establishment = Guid.CreateVersion7();
        await using var session = await Session.BeginAsync(db.ConnectionString("app_core"), tenant);
        await session.ExecuteAsync(
            """
            INSERT INTO core.establishments (id, tenant_id, name, type, jurisdiction)
            VALUES ($1, $2, 'Kitchen', 'Restaurant', $3)
            """,
            establishment,
            tenant,
            jurisdiction.ToString()
        );
        await session.CommitAsync();
        return establishment;
    }

    /// <summary>
    /// A new tenant with its Owner and a US establishment, with one indexed document unless told
    /// otherwise. That document's id is the establishment's, so an inspection's completion can cite
    /// it as the establishment's evidence.
    /// </summary>
    public static async Task<Target> NewTargetAsync(DatabaseFixture db, bool indexed = true)
    {
        var owner = Guid.NewGuid().ToString();
        var tenant = await CreateAsync(db, null, owner);
        var target = new Target(tenant, await CreateEstablishmentAsync(db, tenant), owner);
        if (indexed)
        {
            await AddDocumentAsync(db, target, "Indexed", id: target.Establishment);
        }
        return target;
    }

    /// <summary>A document of the establishment whose one version has <paramref name="status"/>. Returns its id.</summary>
    public static async Task<Guid> AddDocumentAsync(
        DatabaseFixture db,
        Target target,
        string status,
        bool deleted = false,
        Guid? id = null
    )
    {
        var document = id ?? Guid.CreateVersion7();
        await using var session = await Session.BeginAsync(
            db.ConnectionString("app_core"),
            target.Tenant
        );
        await session.ExecuteAsync(
            """
            INSERT INTO core.documents (id, tenant_id, establishment_id, title, type, created_at, deleted_at)
            VALUES ($1, $2, $3, 'SOP', 'Sop', now(), CASE WHEN $4 THEN now() END)
            """,
            document,
            target.Tenant,
            target.Establishment,
            deleted
        );
        await session.ExecuteAsync(
            """
            INSERT INTO core.document_versions (id, tenant_id, document_id, number, file_name,
                content_type, size, sha256, blob_path, uploaded_by, uploaded_at, status, status_changed_at)
            SELECT $1, $2, $3, 1, 'sop.pdf', 'application/pdf', 1, '00', 'path', id, now(), $4, now()
            FROM core.users WHERE sub = $5
            """,
            Guid.CreateVersion7(),
            target.Tenant,
            document,
            status,
            target.Owner
        );
        await session.CommitAsync();
        return document;
    }

    private static async Task<Guid> CreateSystemAsync(IProfileRepository profiles, string key) =>
        (
            await profiles.CreateAsync(
                Profile.SystemName(key),
                key,
                key == Profile.SystemKeys.Owner ? Permissions.All : [],
                default
            )
        )!.Value;

    private static async Task AssignAsync(IServiceProvider services, string sub, Guid profile)
    {
        await services.GetRequiredService<IUserRepository>().SyncAsync(sub, null, null, default);
        await services
            .GetRequiredService<IProfileRepository>()
            .AssignAsync(Guid.Parse(sub), profile, default);
    }
}
