using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Normetry.Application.Auditing.ListAuditEvents;
using Normetry.Domain.Identity;
using Normetry.IntegrationTests.Database;
using Xunit;

namespace Normetry.IntegrationTests.Auditing;

/// <summary>
/// <c>GET /audit-events</c> against rows written in SQL as app_core, at fixed times, in a tenant
/// of the test's own. The reader holds <c>audit.read</c> and nothing else.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AuditEventEndpointTests
{
    private const string Ana = "ana";
    private const string Bruno = "bruno";

    private static readonly DateTimeOffset Noon = new(2031, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly DatabaseFixture db;

    public AuditEventEndpointTests(DatabaseFixture db)
    {
        db.SkipWithoutDocker();
        this.db = db;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A new tenant and a client of its reader.</summary>
    private async Task<(Guid Tenant, HttpClient Client)> ReaderAsync()
    {
        var tenant = await TestTenants.CreateAsync(db);
        var reader = Guid.NewGuid().ToString();
        await TestTenants.GrantAsync(db, tenant, reader, Permissions.Audit.Read);
        return (tenant, db.Api.CreateClient(ApiFactory.CreateToken(tenant.ToString(), reader)));
    }

    private async Task<Guid> AddAsync(
        Guid tenant,
        DateTimeOffset at,
        string actor = Ana,
        string action = "CreateProfile",
        bool chat = false,
        Guid? id = null
    )
    {
        var audit = id ?? Guid.CreateVersion7();
        await using var session = await Session.BeginAsync(db.ConnectionString("app_core"), tenant);
        await session.ExecuteAsync(
            """
            INSERT INTO core.audit_events (id, tenant_id, occurred_at, actor_sub, action, channel,
                outcome, conversation_id, pending_action_id)
            VALUES ($1, $2, $3, $4, $5, CASE WHEN $6 THEN 'chat' ELSE 'ui' END, 'succeeded',
                CASE WHEN $6 THEN gen_random_uuid() END, CASE WHEN $6 THEN gen_random_uuid() END)
            """,
            audit,
            tenant,
            at,
            actor,
            action,
            chat
        );
        await session.CommitAsync();
        return audit;
    }

    private static async Task<AuditEventPage> PageAsync(HttpClient client, string query = "")
    {
        var page = await client.GetFromJsonAsync<AuditEventPage>($"/audit-events{query}", Ct);
        return page!;
    }

    private static string Instant(DateTimeOffset at) => Uri.EscapeDataString(at.ToString("O"));

    [Fact]
    public async Task The_trail_lists_the_tenants_events_newest_first_as_the_contract_says()
    {
        var (tenant, client) = await ReaderAsync();
        var (target, conversation, pendingAction) = (
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid()
        );
        var older = Guid.CreateVersion7();
        var newer = Guid.CreateVersion7();
        await using (
            var session = await Session.BeginAsync(db.ConnectionString("app_core"), tenant)
        )
        {
            await session.ExecuteAsync(
                """
                INSERT INTO core.audit_events (id, tenant_id, occurred_at, actor_sub, action,
                    target_kind, target_id, channel, outcome, conversation_id, pending_action_id)
                VALUES ($1, $3, $4, 'ana', 'StartInspection', 'inspection', $6, 'ui', 'inspection_running', NULL, NULL),
                       ($2, $3, $5, 'bruno', 'DeleteDocument', NULL, NULL, 'chat', 'succeeded', $7, $8)
                """,
                older,
                newer,
                tenant,
                Noon,
                Noon.AddMinutes(1),
                target,
                conversation,
                pendingAction
            );
            await session.CommitAsync();
        }

        using var response = await client.GetAsync("/audit-events", Ct);
        var page = await response.Content.ReadFromJsonAsync<AuditEventPage>(Ct);
        var json = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(
            [
                new AuditEventResponse(
                    newer,
                    Noon.AddMinutes(1),
                    Bruno,
                    "DeleteDocument",
                    null,
                    "chat",
                    "succeeded",
                    conversation,
                    pendingAction
                ),
                new AuditEventResponse(
                    older,
                    Noon,
                    Ana,
                    "StartInspection",
                    new("inspection", target),
                    "ui",
                    "inspection_running",
                    null,
                    null
                ),
            ],
            page!.Items
        );
        Assert.Null(page.Next);
        // The contract's names, and a null target for an action without one.
        Assert.Contains("\"target\":null", json);
        Assert.Contains($"\"target\":{{\"kind\":\"inspection\",\"id\":\"{target}\"}}", json);
        Assert.Contains("\"userId\":\"bruno\"", json);
        Assert.Contains("\"next\":null", json);
    }

    [Fact]
    public async Task Each_filter_narrows_the_trail_alone_and_together()
    {
        var (tenant, client) = await ReaderAsync();
        var anaCreates = await AddAsync(tenant, Noon, Ana, "CreateProfile");
        var anaDeletes = await AddAsync(tenant, Noon.AddHours(1), Ana, "DeleteProfile");
        var brunoCreates = await AddAsync(tenant, Noon.AddHours(2), Bruno, "CreateProfile");
        var brunoInChat = await AddAsync(tenant, Noon.AddDays(1), Bruno, "DeleteProfile", true);

        async Task<Guid[]> IdsAsync(string query) =>
            [.. (await PageAsync(client, query)).Items.Select(item => item.Id)];

        Assert.Equal([anaDeletes, anaCreates], await IdsAsync("?userId=ana"));
        Assert.Equal([brunoCreates, anaCreates], await IdsAsync("?action=CreateProfile"));
        Assert.Equal([brunoInChat], await IdsAsync("?channel=chat"));
        Assert.Equal([brunoCreates, anaDeletes, anaCreates], await IdsAsync("?channel=ui"));
        // From is inclusive, to exclusive; an offset other than UTC names the same instant.
        Assert.Equal(
            [brunoCreates, anaDeletes],
            await IdsAsync($"?from={Instant(Noon.AddHours(1))}&to={Instant(Noon.AddDays(1))}")
        );
        Assert.Equal(
            [brunoInChat, brunoCreates],
            await IdsAsync($"?from={Instant(Noon.AddHours(2).ToOffset(TimeSpan.FromHours(-3)))}")
        );
        Assert.Equal([anaCreates], await IdsAsync($"?to={Instant(Noon.AddHours(1))}"));
        Assert.Equal(
            [brunoCreates],
            await IdsAsync($"?userId=bruno&action=CreateProfile&channel=ui&from={Instant(Noon)}")
        );
        Assert.Empty(await IdsAsync("?userId=bruno&action=CreateProfile&channel=chat"));
        Assert.Empty(await IdsAsync("?userId=nobody"));
    }

    [Fact]
    public async Task Pages_repeat_and_skip_nothing_while_new_events_arrive()
    {
        var (tenant, client) = await ReaderAsync();
        // Two pairs share their instant: within one, the id decides.
        var ids = new List<Guid>();
        foreach (var minutes in new[] { 0, 0, 1, 2, 2 })
        {
            ids.Add(await AddAsync(tenant, Noon.AddMinutes(minutes)));
        }
        await using (
            var session = await Session.BeginAsync(db.ConnectionString("app_core"), tenant)
        )
        {
            ids = await session.ColumnAsync<Guid>(
                "SELECT id FROM core.audit_events ORDER BY occurred_at DESC, id DESC"
            );
        }

        var first = await PageAsync(client, "?limit=2");
        var arrived = await AddAsync(tenant, Noon.AddMinutes(5));
        var second = await PageAsync(client, $"?limit=2&before={first.Next}");
        var third = await PageAsync(client, $"?limit=2&before={second.Next}");

        Assert.Equal(
            ids,
            new[] { first, second, third }.SelectMany(page => page.Items).Select(item => item.Id)
        );
        Assert.Equal([2, 2, 1], new[] { first, second, third }.Select(page => page.Items.Count));
        Assert.NotNull(second.Next);
        Assert.Null(third.Next);
        // The newcomer is on a first page asked for again, and a filter goes with the cursor.
        Assert.Equal(arrived, (await PageAsync(client, "?limit=1")).Items[0].Id);
        Assert.Empty((await PageAsync(client, $"?userId=bruno&before={first.Next}")).Items);
    }

    [Fact]
    public async Task A_page_holds_50_events_unless_asked_for_up_to_100()
    {
        var (tenant, client) = await ReaderAsync();
        await using (
            var session = await Session.BeginAsync(db.ConnectionString("app_core"), tenant)
        )
        {
            await session.ExecuteAsync(
                """
                INSERT INTO core.audit_events (id, tenant_id, occurred_at, actor_sub, action, channel, outcome)
                SELECT gen_random_uuid(), $1, $2 + n * interval '1 second', 'ana', 'CreateProfile', 'ui', 'succeeded'
                FROM generate_series(1, 120) n
                """,
                tenant,
                Noon
            );
            await session.CommitAsync();
        }

        var byDefault = await PageAsync(client);
        var most = await PageAsync(client, "?limit=100");
        var rest = await PageAsync(client, $"?limit=100&before={most.Next}");

        Assert.Equal(50, byDefault.Items.Count);
        Assert.NotNull(byDefault.Next);
        Assert.Equal((100, 20), (most.Items.Count, rest.Items.Count));
        Assert.Null(rest.Next);
    }

    [Theory]
    [InlineData("?limit=0", "Limit")]
    [InlineData("?limit=101", "Limit")]
    [InlineData("?channel=sms", "Channel")]
    [InlineData("?channel=UI", "Channel")]
    [InlineData("?before=not-a-cursor", "Before")]
    [InlineData("?before=MTIz", "Before")]
    public async Task An_invalid_value_gets_the_validation_problem(string query, string field)
    {
        var (_, client) = await ReaderAsync();

        using var response = await client.GetAsync($"/audit-events{query}", Ct);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("validation", problem!.Extensions["code"]!.ToString());
        Assert.Contains(field, problem.Errors.Keys);
    }

    [Theory]
    [InlineData("?from=yesterday")]
    [InlineData("?to=2031-13-45")]
    [InlineData("?limit=many")]
    public async Task A_value_of_the_wrong_type_gets_400(string query)
    {
        var (_, client) = await ReaderAsync();

        using var response = await client.GetAsync($"/audit-events{query}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_reader_sees_none_of_another_tenants_events_not_even_of_the_same_user()
    {
        var (tenantA, clientA) = await ReaderAsync();
        var (tenantB, clientB) = await ReaderAsync();
        var inA = await AddAsync(tenantA, Noon);
        var inB = await AddAsync(tenantB, Noon.AddMinutes(1));

        var olderInB = await AddAsync(tenantB, Noon.AddMinutes(-1));

        var pageA = await PageAsync(clientA, "?userId=ana");
        var pageB = await PageAsync(clientB);
        // A cursor one tenant was given opens nothing of that tenant to another.
        var cursorOfB = (await PageAsync(clientB, "?limit=1")).Next;
        var crossed = await PageAsync(clientA, $"?before={cursorOfB}");

        Assert.Equal([inA], pageA.Items.Select(item => item.Id));
        Assert.Equal([inB, olderInB], pageB.Items.Select(item => item.Id));
        Assert.NotNull(cursorOfB);
        Assert.Equal([inA], crossed.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task A_forged_cursor_or_another_tenants_user_opens_nothing_of_that_tenant()
    {
        var (tenantA, clientA) = await ReaderAsync();
        var (tenantB, _) = await ReaderAsync();
        var inA = await AddAsync(tenantA, Noon);
        await AddAsync(tenantB, Noon.AddMinutes(1), Bruno);
        // Not from any page: a time after every row and an id nobody has.
        var forged = new Normetry.Application.Auditing.AuditCursor(
            Noon.AddYears(50),
            Guid.NewGuid()
        ).Encode();

        var behindForged = await PageAsync(clientA, $"?before={forged}");
        var ofTheOtherTenantsUser = await PageAsync(clientA, "?userId=bruno");

        Assert.Equal([inA], behindForged.Items.Select(item => item.Id));
        Assert.Empty(ofTheOtherTenantsUser.Items);
        Assert.Null(ofTheOtherTenantsUser.Next);
    }

    /// <summary>The system profiles as the seed makes them: Owner reads the trail, Manager and Auditor do not.</summary>
    [Theory]
    [InlineData(ApiFactory.TenantA, ApiFactory.BistroOwner, HttpStatusCode.OK)]
    [InlineData(ApiFactory.TenantA, ApiFactory.BistroManager, HttpStatusCode.Forbidden)]
    [InlineData(ApiFactory.TenantB, ApiFactory.BakeryAuditor, HttpStatusCode.Forbidden)]
    public async Task Only_Owner_reads_the_trail_by_default(
        string tenant,
        string sub,
        HttpStatusCode expected
    )
    {
        using var client = db.Api.CreateClient(ApiFactory.CreateToken(tenant, sub));

        using var response = await client.GetAsync("/audit-events", Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    /// <summary>
    /// SC-006, on 20,000 rows of one tenant next to another's: a page deep in the trail comes from
    /// the index (tenant, time and id, newest first) without a sort, and well under a second.
    /// </summary>
    [Fact]
    public async Task A_page_deep_in_a_long_trail_comes_from_the_index()
    {
        var (tenant, client) = await ReaderAsync();
        var (other, _) = await ReaderAsync();
        foreach (var owner in new[] { tenant, other })
        {
            await using var session = await Session.BeginAsync(
                db.ConnectionString("app_core"),
                owner
            );
            await session.ExecuteAsync(
                """
                INSERT INTO core.audit_events (id, tenant_id, occurred_at, actor_sub, action, channel, outcome)
                SELECT gen_random_uuid(), $1, $2 + n * interval '1 second', 'ana', 'CreateProfile', 'ui', 'succeeded'
                FROM generate_series(1, 20000) n
                """,
                owner,
                Noon
            );
            await session.CommitAsync();
        }
        await using (var owner = await Session.BeginAsync(db.ConnectionString("core_owner")))
        {
            await owner.ExecuteAsync("ANALYZE core.audit_events");
            await owner.CommitAsync();
        }
        var middle = new Normetry.Application.Auditing.AuditCursor(
            Noon.AddSeconds(10000),
            Guid.Empty
        ).Encode();
        await PageAsync(client, "?limit=1"); // the first request pays for the query's compilation

        var watch = Stopwatch.StartNew();
        var page = await PageAsync(client, $"?before={middle}");
        watch.Stop();
        List<string> plan;
        await using (
            var session = await Session.BeginAsync(db.ConnectionString("app_core"), tenant)
        )
        {
            plan = await session.ColumnAsync<string>(
                """
                EXPLAIN SELECT * FROM core.audit_events
                WHERE (occurred_at, id) < ($1, $2)
                ORDER BY occurred_at DESC, id DESC LIMIT 51
                """,
                Noon.AddSeconds(10000),
                Guid.Empty
            );
        }

        Assert.Equal(50, page.Items.Count);
        Assert.Equal(Noon.AddSeconds(9999), page.Items[0].OccurredAt);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1));
        Assert.Contains(plan, line => line.Contains("ix_audit_events_tenant_id_occurred_at_id"));
        Assert.DoesNotContain(plan, line => line.Contains("Sort"));
    }
}
