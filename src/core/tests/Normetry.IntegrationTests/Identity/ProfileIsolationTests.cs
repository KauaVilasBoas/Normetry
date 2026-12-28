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

    private async Task<OwnerProfileReconciliation> RunOwnerStepAsync()
    {
        var step = db
            .Api.Services.GetServices<IHostedService>()
            .OfType<OwnerProfileReconciliation>()
            .Single();
        await step.StartAsync(Ct);
        return step;
    }

    /// <summary>A Lumen profile with the tenant's prefix that no row of the core claims.</summary>
    private async Task<Guid> LeaveInLumenAsync(
        Guid tenant,
        string name,
        string description,
        params string[] permissions
    )
    {
        using var scope = db.Api.Services.CreateScope();
        var lumen = scope.ServiceProvider.GetRequiredService<LumenGateway>();
        var id = (
            await lumen.CreateProfileAsync(ProfileNames.Stored(tenant, name), description, Ct)
        )!.Value;
        await lumen.SetPermissionsAsync(id, permissions, Ct);
        return id;
    }

    private async Task<LumenProfile> InLumenAsync(Guid id)
    {
        using var scope = db.Api.Services.CreateScope();
        return (
            await scope.ServiceProvider.GetRequiredService<LumenGateway>().GetProfileAsync(id, Ct)
        )!;
    }

    private async Task ClaimAsync(Guid tenant, Guid profile)
    {
        await using var session = await Session.BeginAsync(db.ConnectionString("app_core"), tenant);
        await session.ExecuteAsync(
            "INSERT INTO core.tenant_profiles (tenant_id, id) VALUES ($1, $2)",
            tenant,
            profile
        );
        await session.CommitAsync();
    }

    /// <summary>
    /// Assignments nobody can make through the API, written straight into Lumen's table as
    /// app_core (which holds INSERT there, and the table has no RLS). Pinned as it behaves, the
    /// weak spots included: see the comments.
    /// </summary>
    [Fact]
    public async Task Assignments_written_outside_the_API_behave_as_pinned_here()
    {
        var (tenantA, _, ownerA) = await NewTenantAsync();
        var (tenantB, _, ownerB) = await NewTenantAsync();
        var kitchenB = await TestTenants.GrantAsync(
            db,
            tenantB,
            Guid.NewGuid().ToString(),
            Permissions.Establishments.Read
        );
        var (unscoped, crossed) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        foreach (var sub in new[] { unscoped, crossed })
        {
            await TestTenants.AddUserAsync(db, tenantA, sub);
            await TestTenants.AddUserAsync(db, tenantB, sub);
        }
        await using (var session = await Session.BeginAsync(db.ConnectionString("app_core")))
        {
            const string Insert = """
                INSERT INTO "Lumen"."UserProfile" ("Id", "UserId", "ProfileId", "ScopeId", "IsDeleted")
                VALUES (gen_random_uuid(), $1, $2, $3, false)
                """;
            await session.ExecuteAsync(Insert, Guid.Parse(unscoped), kitchenB, null);
            await session.ExecuteAsync(Insert, Guid.Parse(crossed), kitchenB, tenantA);
            await session.CommitAsync();
        }

        async Task<CurrentUserResponse> MeAsync(Guid tenant, string sub)
        {
            using var client = Client(tenant, sub);
            return (await client.GetFromJsonAsync<CurrentUserResponse>("/me", Ct))!;
        }
        var (unscopedInA, unscopedInB) = (
            await MeAsync(tenantA, unscoped),
            await MeAsync(tenantB, unscoped)
        );
        var (crossedInA, crossedInB) = (
            await MeAsync(tenantA, crossed),
            await MeAsync(tenantB, crossed)
        );

        // An assignment without a scope grants nothing in any tenant.
        Assert.Empty(unscopedInA.Permissions);
        Assert.Empty(unscopedInB.Permissions);
        Assert.Empty(unscopedInA.Profiles);
        // An assignment scoped to A of a profile B owns grants nothing in B...
        Assert.Empty(crossedInB.Permissions);
        // ...but it does grant B's profile's permissions inside A, where no screen shows it: A
        // does not own the profile. Lumen joins assignment to profile with no tenant between
        // them. The API never writes such a row; only SQL on Lumen's tables can.
        Assert.Equal([Permissions.Establishments.Read], crossedInA.Permissions);
        Assert.Empty(crossedInA.Profiles);
        // Lumen 3.0.1 lists a user's profiles without their scope, so in B, which owns the
        // profile, both users are shown as holding it although it grants them nothing there.
        Assert.Equal([kitchenB], unscopedInB.Profiles.Select(profile => profile.Id));
        Assert.Equal([kitchenB], crossedInB.Profiles.Select(profile => profile.Id));
        var usersB = await UsersAsync(ownerB);
        Assert.All(usersB.Where(user => user.Profiles.Count == 1 && !user.IsCurrentUser), user =>
            Assert.Equal(kitchenB, user.Profiles[0].Id)
        );
        Assert.DoesNotContain(
            (await UsersAsync(ownerA)).SelectMany(user => user.Profiles),
            profile => profile.Id == kitchenB
        );
    }

    [Fact]
    public async Task A_profile_named_like_another_tenants_stored_name_stays_the_namers_own()
    {
        var (_, _, ownerA) = await NewTenantAsync();
        var (tenantB, _, ownerB) = await NewTenantAsync();
        var kitchenB = await CreateAsync(ownerB, "Kitchen");
        (
            await SetPermissionsAsync(ownerB, kitchenB, Permissions.Chat.Ask)
        ).EnsureSuccessStatusCode();
        // Exactly what Lumen holds for B's Kitchen, typed in by tenant A.
        var lookalike = ProfileNames.Stored(tenantB, "Kitchen");

        var created = await CreateAsync(ownerA, lookalike);
        (
            await SetPermissionsAsync(ownerA, created, Permissions.Documents.Read)
        ).EnsureSuccessStatusCode();

        Assert.NotEqual(kitchenB, created);
        Assert.Equal(
            lookalike,
            (await ownerA.GetFromJsonAsync<ProfileResponse>($"/profiles/{created}", Ct))!.Name
        );
        var stored = await ownerB.GetFromJsonAsync<ProfileResponse>($"/profiles/{kitchenB}", Ct);
        Assert.Equal("Kitchen", stored!.Name);
        Assert.Equal([Permissions.Chat.Ask], stored.Permissions);
        Assert.Equal(4, (await ProfilesAsync(ownerB)).Length);
    }

    [Fact]
    public async Task The_startup_step_gives_nothing_to_a_profile_that_is_not_a_tenants_Owner()
    {
        var (tenant, _, owner) = await NewTenantAsync();
        var kitchen = await CreateAsync(owner, "Kitchen");
        (await SetPermissionsAsync(owner, kitchen, Permissions.Chat.Ask)).EnsureSuccessStatusCode();
        // Described as an Owner in Lumen, which is only where the step looks first: one that no
        // tenant owns, and one its tenant owns as a profile of its own.
        var orphan = await LeaveInLumenAsync(tenant, "Ghost", ProfileNames.OwnerDescription);
        var claimed = await LeaveInLumenAsync(tenant, "Pretender", ProfileNames.OwnerDescription);
        await ClaimAsync(tenant, claimed);

        await RunOwnerStepAsync();

        Assert.Empty((await InLumenAsync(orphan)).Permissions);
        Assert.Empty((await InLumenAsync(claimed)).Permissions);
        Assert.Equal([Permissions.Chat.Ask], (await InLumenAsync(kitchen)).Permissions);
    }

    [Fact]
    public async Task Taking_a_permission_or_the_profile_away_applies_to_the_same_tokens_next_request()
    {
        var (tenant, _, owner) = await NewTenantAsync();
        using var cook = Client(tenant, Guid.NewGuid().ToString());
        (await cook.GetAsync("/me", Ct)).EnsureSuccessStatusCode(); // first sign-in
        var cookId = (await UsersAsync(owner)).Single(user => !user.IsCurrentUser).Id;
        var kitchen = await CreateAsync(owner, "Kitchen");
        (
            await owner.PutAsync($"/users/{cookId}/profiles/{kitchen}", null, Ct)
        ).EnsureSuccessStatusCode();
        async Task<HttpStatusCode> ReadAsync() =>
            (await cook.GetAsync("/establishments", Ct)).StatusCode;

        var none = await ReadAsync();
        (
            await SetPermissionsAsync(owner, kitchen, Permissions.Establishments.Read)
        ).EnsureSuccessStatusCode();
        var granted = await ReadAsync();
        (await SetPermissionsAsync(owner, kitchen)).EnsureSuccessStatusCode();
        var revoked = await ReadAsync();
        (
            await SetPermissionsAsync(owner, kitchen, Permissions.Establishments.Read)
        ).EnsureSuccessStatusCode();
        var grantedAgain = await ReadAsync();
        (await owner.DeleteAsync($"/profiles/{kitchen}", Ct)).EnsureSuccessStatusCode();
        var deleted = await ReadAsync();

        Assert.Equal(
            [
                HttpStatusCode.Forbidden,
                HttpStatusCode.OK,
                HttpStatusCode.Forbidden,
                HttpStatusCode.OK,
                HttpStatusCode.Forbidden,
            ],
            [none, granted, revoked, grantedAgain, deleted]
        );
    }

    [Fact]
    public async Task A_row_pointing_at_another_tenants_Lumen_profile_reads_and_writes_nothing()
    {
        // The unique index keeps a tenant from claiming a profile another tenant has a row for.
        // This is the case it cannot see: B's profile has no row, and A's row names it.
        var (tenantA, subA, ownerA) = await NewTenantAsync();
        var (tenantB, _, _) = await NewTenantAsync();
        var loose = await LeaveInLumenAsync(
            tenantB,
            "Loose",
            ProfileNames.CustomDescription,
            Permissions.Chat.Ask
        );
        await ClaimAsync(tenantA, loose);
        var meA = (await UsersAsync(ownerA)).Single().Id;

        Assert.DoesNotContain(await ProfilesAsync(ownerA), profile => profile.Id == loose);
        await AssertNotFoundAsync(ownerA.GetAsync($"/profiles/{loose}", Ct), "profile.not_found");
        await AssertNotFoundAsync(
            ownerA.PatchAsJsonAsync($"/profiles/{loose}", new { name = "Mine" }, Ct),
            "profile.not_found"
        );
        await AssertNotFoundAsync(
            SetPermissionsAsync(ownerA, loose, Permissions.Documents.Read),
            "profile.not_found"
        );
        await AssertNotFoundAsync(
            ownerA.DeleteAsync($"/profiles/{loose}", Ct),
            "profile.not_found"
        );
        await AssertNotFoundAsync(
            ownerA.PutAsync($"/users/{meA}/profiles/{loose}", null, Ct),
            "profile.not_found"
        );
        foreach (
            var write in new Func<IProfileRepository, Task>[]
            {
                profiles => profiles.RenameAsync(loose, "Mine", Ct),
                profiles => profiles.SetPermissionsAsync(loose, Permissions.All, Ct),
                profiles => profiles.DeleteAsync(loose, Ct),
                profiles => profiles.AssignAsync(Guid.Parse(subA), loose, Ct),
            }
        )
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                TestTenants.InTenantAsync(db.Api, tenantA, services =>
                    write(services.GetRequiredService<IProfileRepository>())
                )
            );
        }

        await using (var session = await Session.BeginAsync(db.ConnectionString("app_core")))
        {
            Assert.Equal(0L, await session.ScalarAsync<long>(StoredProfiles.HolderCount, loose));
        }

        // Held, by a row only SQL can write: still not shown as one of A's profiles.
        await using (var sql = await Session.BeginAsync(db.ConnectionString("app_core")))
        {
            await sql.ExecuteAsync(
                """
                INSERT INTO "Lumen"."UserProfile" ("Id", "UserId", "ProfileId", "ScopeId", "IsDeleted")
                VALUES (gen_random_uuid(), $1, $2, $3, false)
                """,
                Guid.Parse(subA),
                loose,
                tenantA
            );
            await sql.CommitAsync();
        }
        var me = await ownerA.GetFromJsonAsync<CurrentUserResponse>("/me", Ct);
        Assert.Equal([Profile.SystemKeys.Owner], me!.Profiles.Select(held => held.SystemKey));
        Assert.Equal(
            [Profile.SystemKeys.Owner],
            (await UsersAsync(ownerA)).Single().Profiles.Select(held => held.SystemKey)
        );
        // A stored name without a tenant's prefix is shown as it is, never sliced.
        Assert.Equal("x", ProfileNames.Display("x"));

        var stored = await InLumenAsync(loose);
        Assert.Equal(ProfileNames.Stored(tenantB, "Loose"), stored.Name);
        Assert.Equal([Permissions.Chat.Ask], stored.Permissions);
    }

    [Fact]
    public async Task A_profile_deleted_at_the_same_moment_is_not_found_and_never_a_500()
    {
        var (tenant, _, owner) = await NewTenantAsync();
        var me = (await UsersAsync(owner)).Single().Id;
        var (twice, raced) = (await CreateAsync(owner, "Twice"), await CreateAsync(owner, "Raced"));

        // Each request locks the tenant's row before it reads the profile, so the loser of the
        // race sees the row gone.
        var deletes = await Task.WhenAll(
            owner.DeleteAsync($"/profiles/{twice}", Ct),
            owner.DeleteAsync($"/profiles/{twice}", Ct)
        );
        var mixed = await Task.WhenAll(
            owner.DeleteAsync($"/profiles/{raced}", Ct),
            owner.PutAsync($"/users/{me}/profiles/{raced}", null, Ct),
            owner.PatchAsJsonAsync($"/profiles/{raced}", new { name = "Renamed" }, Ct)
        );

        Assert.Equal(
            [HttpStatusCode.NoContent, HttpStatusCode.NotFound],
            deletes.Select(response => response.StatusCode).Order()
        );
        Assert.Equal(HttpStatusCode.NoContent, mixed[0].StatusCode);
        Assert.All(mixed.Skip(1), response =>
            Assert.Contains(
                response.StatusCode,
                new[] { HttpStatusCode.NoContent, HttpStatusCode.NotFound }
            )
        );
        // And what the repository says afterwards: no row to lock, nothing to read.
        await TestTenants.InTenantAsync(db.Api, tenant, async services =>
        {
            var profiles = services.GetRequiredService<IProfileRepository>();
            Assert.False(await profiles.LockAsync(twice, Ct));
            Assert.Null(await profiles.GetAsync(twice, Ct));
        });
    }

    [Fact]
    public async Task A_rename_takes_a_name_only_a_failed_create_left_in_Lumen()
    {
        var (tenant, _, owner) = await NewTenantAsync();
        var left = await LeaveInLumenAsync(
            tenant,
            "Bar",
            ProfileNames.CustomDescription,
            Permissions.Chat.Ask
        );
        var kitchen = await CreateAsync(owner, "Kitchen");

        var renamed = await owner.PatchAsJsonAsync(
            $"/profiles/{kitchen}",
            new { name = "Bar" },
            Ct
        );

        Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);
        var stored = await owner.GetFromJsonAsync<ProfileResponse>($"/profiles/{kitchen}", Ct);
        Assert.Equal("Bar", stored!.Name);
        Assert.Empty(stored.Permissions);
        using var scope = db.Api.Services.CreateScope();
        Assert.Null(
            await scope.ServiceProvider.GetRequiredService<LumenGateway>().GetProfileAsync(left, Ct)
        );
    }

    [Theory]
    [InlineData("upper")]
    [InlineData("braces")]
    [InlineData("digits")]
    public async Task A_sub_that_is_not_a_UUID_in_its_canonical_form_holds_nothing(string spelling)
    {
        // Another spelling of the Owner's own id: the same Guid to a parser, another user here.
        var (tenant, sub, owner) = await NewTenantAsync();
        var id = Guid.Parse(sub);
        var other = spelling switch
        {
            "upper" => sub.ToUpperInvariant(),
            "braces" => id.ToString("B"),
            _ => id.ToString("N"),
        };
        using var client = Client(tenant, other);

        var me = await client.GetFromJsonAsync<CurrentUserResponse>("/me", Ct);
        var profiles = await client.GetAsync("/profiles", Ct);
        var row = (await UsersAsync(owner)).Single(user => !user.IsCurrentUser);
        var ownerProfile = (await ProfilesAsync(owner)).Single(profile => profile.GrantsAll).Id;

        Assert.Empty(me!.Permissions);
        Assert.Empty(me.Profiles);
        Assert.Equal(HttpStatusCode.Forbidden, profiles.StatusCode);
        Assert.Empty(row.Profiles);
        await AssertNotFoundAsync(
            owner.PutAsync($"/users/{row.Id}/profiles/{ownerProfile}", null, Ct),
            "user.not_found"
        );
    }
}
