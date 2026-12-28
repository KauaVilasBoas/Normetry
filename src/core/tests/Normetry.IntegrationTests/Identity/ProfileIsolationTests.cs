using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Normetry.Application.Identity;
using Normetry.Application.Identity.GetCurrentUser;
using Normetry.Domain.Identity;
using Normetry.Infrastructure.Authorization;
using Normetry.IntegrationTests.Database;
using Xunit;

namespace Normetry.IntegrationTests.Identity;

/// <summary>
/// Profiles stay one tenant's own although Lumen stores them without a tenant and without RLS
/// (ADR 016): what a tenant can reach goes through its rows of <c>core.tenant_profiles</c>, and
/// an assignment counts only in the tenant it was made in. Also what keeps the two stores in
/// step: the Owner reconciliation and the profile a failed create leaves behind.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ProfileIsolationTests
{
    private readonly DatabaseFixture db;

    public ProfileIsolationTests(DatabaseFixture db)
    {
        db.SkipWithoutDocker();
        this.db = db;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private HttpClient Client(Guid tenant, string sub) =>
        db.Api.CreateClient(ApiFactory.CreateToken(tenant.ToString(), sub));

    private async Task<(Guid Tenant, string Sub, HttpClient Owner)> NewTenantAsync()
    {
        var owner = Guid.NewGuid().ToString();
        var tenant = await TestTenants.CreateAsync(db, null, owner);
        return (tenant, owner, Client(tenant, owner));
    }

    private static async Task<Guid> CreateAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/profiles", new { name }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Created>(Ct))!.Id;
    }

    private static Task<HttpResponseMessage> SetPermissionsAsync(
        HttpClient client,
        Guid id,
        params string[] permissions
    ) => client.PutAsJsonAsync($"/profiles/{id}/permissions", new { permissions }, Ct);

    private static async Task<UserResponse[]> UsersAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<UserResponse[]>("/users", Ct))!;

    private static async Task<ProfileListItem[]> ProfilesAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<ProfileListItem[]>("/profiles", Ct))!;

    private static async Task AssertNotFoundAsync(Task<HttpResponseMessage> call, string code)
    {
        var response = await call;
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        Assert.Equal(code, problem!.Extensions["code"]!.ToString());
    }

    private sealed record Created(Guid Id);

    [Fact]
    public async Task Two_tenants_each_have_a_profile_of_the_same_name_and_neither_reaches_the_others()
    {
        var (_, _, ownerA) = await NewTenantAsync();
        var (tenantB, _, ownerB) = await NewTenantAsync();
        var kitchenA = await CreateAsync(ownerA, "Kitchen");
        var kitchenB = await CreateAsync(ownerB, "Kitchen");
        (
            await SetPermissionsAsync(ownerB, kitchenB, Permissions.Establishments.Read)
        ).EnsureSuccessStatusCode();
        using var cookB = Client(tenantB, Guid.NewGuid().ToString());
        (await cookB.GetAsync("/me", Ct)).EnsureSuccessStatusCode(); // first sign-in
        var cookIdB = (await UsersAsync(ownerB)).Single(user => !user.IsCurrentUser).Id;
        (
            await ownerB.PutAsync($"/users/{cookIdB}/profiles/{kitchenB}", null, Ct)
        ).EnsureSuccessStatusCode();
        var meA = (await UsersAsync(ownerA)).Single().Id;

        // Tenant A knows the id of B's profile and of B's user, and gets nowhere with them.
        await AssertNotFoundAsync(
            ownerA.GetAsync($"/profiles/{kitchenB}", Ct),
            "profile.not_found"
        );
        await AssertNotFoundAsync(
            ownerA.PatchAsJsonAsync($"/profiles/{kitchenB}", new { name = "Taken" }, Ct),
            "profile.not_found"
        );
        await AssertNotFoundAsync(SetPermissionsAsync(ownerA, kitchenB), "profile.not_found");
        await AssertNotFoundAsync(
            ownerA.DeleteAsync($"/profiles/{kitchenB}", Ct),
            "profile.not_found"
        );
        await AssertNotFoundAsync(
            ownerA.PutAsync($"/users/{meA}/profiles/{kitchenB}", null, Ct),
            "profile.not_found"
        );
        await AssertNotFoundAsync(
            ownerA.DeleteAsync($"/users/{meA}/profiles/{kitchenB}", Ct),
            "profile.not_found"
        );
        await AssertNotFoundAsync(
            ownerA.PutAsync($"/users/{cookIdB}/profiles/{kitchenA}", null, Ct),
            "user.not_found"
        );
        await AssertNotFoundAsync(
            ownerA.DeleteAsync($"/users/{cookIdB}/profiles/{kitchenB}", Ct),
            "user.not_found"
        );

        // A renames, empties and deletes its own namesake.
        (
            await ownerA.PatchAsJsonAsync($"/profiles/{kitchenA}", new { name = "Cooks" }, Ct)
        ).EnsureSuccessStatusCode();
        (await SetPermissionsAsync(ownerA, kitchenA)).EnsureSuccessStatusCode();
        (await ownerA.DeleteAsync($"/profiles/{kitchenA}", Ct)).EnsureSuccessStatusCode();

        // B's profile is as B left it, and its holder still has what it grants.
        var stored = await ownerB.GetFromJsonAsync<ProfileResponse>($"/profiles/{kitchenB}", Ct);
        Assert.Equal("Kitchen", stored!.Name);
        Assert.Equal([Permissions.Establishments.Read], stored.Permissions);
        Assert.Equal(
            ["Kitchen"],
            (await UsersAsync(ownerB))
                .Single(user => user.Id == cookIdB)
                .Profiles.Select(profile => profile.Name)
        );
        Assert.Equal(HttpStatusCode.OK, (await cookB.GetAsync("/establishments", Ct)).StatusCode);
        Assert.DoesNotContain(await ProfilesAsync(ownerA), profile => profile.Id == kitchenB);
        Assert.DoesNotContain(await UsersAsync(ownerA), user => user.Id == cookIdB);
    }

    [Fact]
    public async Task One_user_id_in_two_tenants_holds_in_each_only_what_that_tenant_gave_it()
    {
        var (tenantA, sub, inA) = await NewTenantAsync();
        var (tenantB, _, _) = await NewTenantAsync();
        var chatOnly = await TestTenants.GrantAsync(db, tenantB, sub, Permissions.Chat.Ask);
        using var inB = Client(tenantB, sub);

        var meA = await inA.GetFromJsonAsync<CurrentUserResponse>("/me", Ct);
        var meB = await inB.GetFromJsonAsync<CurrentUserResponse>("/me", Ct);

        Assert.Equal(Permissions.All.Order(StringComparer.Ordinal), meA!.Permissions);
        Assert.Equal([Profile.SystemKeys.Owner], meA.Profiles.Select(profile => profile.SystemKey));
        Assert.Equal([Permissions.Chat.Ask], meB!.Permissions);
        Assert.Equal([chatOnly], meB.Profiles.Select(profile => profile.Id));
        Assert.Equal(HttpStatusCode.OK, (await inA.GetAsync("/profiles", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await inB.GetAsync("/profiles", Ct)).StatusCode);
        Assert.Equal(tenantA, meA.TenantId);
    }

    [Fact]
    public async Task The_repository_refuses_to_write_a_profile_the_tenant_does_not_own()
    {
        // Whatever a handler checked or forgot: every write to Lumen starts from the tenant's
        // own row for the profile.
        var (tenantA, subA, _) = await NewTenantAsync();
        var (_, _, ownerB) = await NewTenantAsync();
        var kitchenB = await CreateAsync(ownerB, "Kitchen");
        (
            await SetPermissionsAsync(ownerB, kitchenB, Permissions.Chat.Ask)
        ).EnsureSuccessStatusCode();

        foreach (
            var write in new Func<IProfileRepository, Task>[]
            {
                profiles => profiles.RenameAsync(kitchenB, "Taken", Ct),
                profiles => profiles.SetPermissionsAsync(kitchenB, Permissions.All, Ct),
                profiles => profiles.DeleteAsync(kitchenB, Ct),
                profiles => profiles.AssignAsync(Guid.Parse(subA), kitchenB, Ct),
                profiles => profiles.UnassignAsync(Guid.Parse(subA), kitchenB, Ct),
            }
        )
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                TestTenants.InTenantAsync(db.Api, tenantA, services =>
                    write(services.GetRequiredService<IProfileRepository>())
                )
            );
        }

        var stored = await ownerB.GetFromJsonAsync<ProfileResponse>($"/profiles/{kitchenB}", Ct);
        Assert.Equal("Kitchen", stored!.Name);
        Assert.Equal([Permissions.Chat.Ask], stored.Permissions);
        await using var session = await Session.BeginAsync(db.ConnectionString("app_core"));
        Assert.Equal(0L, await session.ScalarAsync<long>(StoredProfiles.HolderCount, kitchenB));
    }

    [Fact]
    public async Task The_startup_step_gives_an_Owner_the_permissions_it_lacks()
    {
        // What a new permission looks like to an existing tenant: its Owner holds less than the
        // catalog. Written straight to Lumen, which the API never does to an Owner.
        var (tenant, sub, owner) = await NewTenantAsync();
        var ownerProfile = (await ProfilesAsync(owner)).Single(profile => profile.GrantsAll).Id;
        using (var scope = db.Api.Services.CreateScope())
        {
            var lumen = scope.ServiceProvider.GetRequiredService<LumenGateway>();
            await lumen.SetPermissionsAsync(ownerProfile, [Permissions.Chat.Ask], Ct);
            await lumen.InvalidateAsync(Guid.Parse(sub), tenant);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/profiles", Ct)).StatusCode);

        var step = db
            .Api.Services.GetServices<IHostedService>()
            .OfType<OwnerProfileReconciliation>()
            .Single();
        await step.StartAsync(Ct);
        await step.StartAsync(Ct);

        // The same token, on its next request.
        var stored = await owner.GetFromJsonAsync<ProfileResponse>($"/profiles/{ownerProfile}", Ct);
        Assert.Equal(Permissions.All.Order(StringComparer.Ordinal), stored!.Permissions);
    }

    /// <summary>
    /// A gap of the published Lumen.Authorization 3.0.1, pinned: when a profile's permissions
    /// change (or it is deleted), Lumen drops its holders' cache entries without a scope, and
    /// Normetry's are all scoped to a tenant. <c>ProfileRepository</c> drops them itself. When
    /// this test fails after a Lumen upgrade, that loop can go.
    /// </summary>
    [Fact]
    public async Task Lumen_keeps_a_scoped_cache_entry_when_a_profiles_permissions_change()
    {
        var (tenant, _, _) = await NewTenantAsync();
        var user = Guid.NewGuid();
        var profile = await TestTenants.GrantAsync(
            db,
            tenant,
            user.ToString(),
            Permissions.Chat.Ask,
            Permissions.Documents.Read
        );
        using var scope = db.Api.Services.CreateScope();
        var lumen = scope.ServiceProvider.GetRequiredService<LumenGateway>();
        Assert.Equal(2, (await lumen.GetPermissionsAsync(user, tenant, Ct)).Count);

        await lumen.SetPermissionsAsync(profile, [Permissions.Chat.Ask], Ct);
        var stale = await lumen.GetPermissionsAsync(user, tenant, Ct);
        await lumen.InvalidateAsync(user, tenant);
        var fresh = await lumen.GetPermissionsAsync(user, tenant, Ct);

        Assert.Contains(Permissions.Documents.Read, stale);
        Assert.Equal([Permissions.Chat.Ask], fresh);
    }

    [Fact]
    public async Task A_profile_a_failed_create_left_in_Lumen_is_taken_over_by_the_next_create()
    {
        // Lumen saved the profile, and the request failed before its row in core.tenant_profiles
        // was committed: nothing lists it, and its name must not stay taken.
        var (tenant, _, owner) = await NewTenantAsync();
        Guid left;
        using (var scope = db.Api.Services.CreateScope())
        {
            var lumen = scope.ServiceProvider.GetRequiredService<LumenGateway>();
            left = (
                await lumen.CreateProfileAsync(
                    ProfileNames.Stored(tenant, "Kitchen"),
                    ProfileNames.CustomDescription,
                    Ct
                )
            )!.Value;
            await lumen.SetPermissionsAsync(left, Permissions.All, Ct);
        }
        Assert.DoesNotContain(await ProfilesAsync(owner), profile => profile.Id == left);
        await AssertNotFoundAsync(owner.GetAsync($"/profiles/{left}", Ct), "profile.not_found");

        var created = await CreateAsync(owner, "Kitchen");

        Assert.Equal(left, created);
        Assert.Empty(
            (await owner.GetFromJsonAsync<ProfileResponse>($"/profiles/{created}", Ct))!.Permissions
        );
    }

    [Fact]
    public async Task A_row_for_a_profile_Lumen_does_not_have_is_skipped()
    {
        // What a delete leaves when Lumen removed the profile and the request then failed.
        var (tenant, _, owner) = await NewTenantAsync();
        var gone = Guid.NewGuid();
        await using (
            var session = await Session.BeginAsync(db.ConnectionString("app_core"), tenant)
        )
        {
            await session.ExecuteAsync(
                "INSERT INTO core.tenant_profiles (tenant_id, id) VALUES ($1, $2)",
                tenant,
                gone
            );
            await session.CommitAsync();
        }

        Assert.Equal(3, (await ProfilesAsync(owner)).Length);
        await AssertNotFoundAsync(owner.GetAsync($"/profiles/{gone}", Ct), "profile.not_found");
        await AssertNotFoundAsync(owner.DeleteAsync($"/profiles/{gone}", Ct), "profile.not_found");
    }
}
