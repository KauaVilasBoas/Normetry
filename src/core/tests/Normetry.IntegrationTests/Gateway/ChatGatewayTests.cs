using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Normetry.Api.Gateway;
using Normetry.Domain.Establishments;
using Normetry.IntegrationTests.Database;
using Normetry.IntegrationTests.Logging;
using Normetry.IntegrationTests.Mcp;
using Xunit;

namespace Normetry.IntegrationTests.Gateway;

/// <summary>
/// Establishment routes and the daily chat quota, against the test database as app_core and a
/// stub AI service that echoes what it received. Every test makes its own tenants, establishments
/// and users, and the clock is fixed one hour before a UTC midnight.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ChatGatewayTests : IAsyncLifetime
{
    private const int DemoLimit = 20;

    private static readonly DateTimeOffset Start = new(2031, 3, 14, 23, 0, 0, TimeSpan.Zero);

    private readonly DatabaseFixture db;
    private readonly TestClock clock = new() { Now = Start };
    private readonly LogCapture logs = new();
    private readonly Guid unlimitedTenant = Guid.NewGuid();
    private WebApplication? upstream;
    private WebApplicationFactory<Program>? api;
    private int hits;

    /// <summary>Every delegated token the stub AI service was sent, whatever the route.</summary>
    private readonly ConcurrentQueue<string> delegated = new();

    public ChatGatewayTests(DatabaseFixture db)
    {
        db.SkipWithoutDocker();
        this.db = db;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WebApplicationFactory<Program> Api => api!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        upstream = builder.Build();
        upstream.Map("/{**path}", (HttpRequest request, HttpResponse response) =>
        {
            Interlocked.Increment(ref hits);
            foreach (
                var header in request.Headers.Where(header =>
                    header
                        .Key.Replace('_', '-')
                        .Equals(InternalHeaders.DelegatedToken, StringComparison.OrdinalIgnoreCase)
                )
            )
            {
                delegated.Enqueue(header.Value.ToString());
            }
            if (request.Path.Value!.Contains("/fail/"))
            {
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
            return Results.Ok(
                new Echo(
                    request.Path.Value!,
                    request.Headers.ToDictionary(
                        header => header.Key,
                        header => header.Value.ToString(),
                        StringComparer.OrdinalIgnoreCase
                    )
                )
            );
        });
        await upstream.StartAsync(Ct);
        var address = upstream
            .Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.Single();

        api = db.Api.WithWebHostBuilder(host =>
        {
            host.UseSetting("Services:ai:http:0", address);
            host.UseSetting($"Chat:TenantPlans:{unlimitedTenant}", "unlimited");
            host.ConfigureLogging(logs.Attach);
            host.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock));
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (api is not null)
        {
            await api.DisposeAsync();
        }
        if (upstream is not null)
        {
            await upstream.DisposeAsync();
        }
        logs.Dispose();
    }

    [Fact]
    public async Task An_establishment_route_forwards_the_establishment_and_jurisdiction_loaded_by_the_core()
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant, Jurisdiction.EU);
        using var client = Client(tenant);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/ai/establishments/{establishment}/conversations"
        );
        request.Headers.Add(InternalHeaders.EstablishmentId, Guid.NewGuid().ToString());
        request.Headers.Add("x-normetry-jurisdiction", "US");
        request.Headers.Add("X_Normetry_Jurisdiction", "BR");
        // Creating a conversation is no message: no delegated token, the client's copy included.
        request.Headers.Add(InternalHeaders.DelegatedToken, "client-sent");

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = await response.Content.ReadFromJsonAsync<Echo>(Ct);
        Assert.Equal($"/establishments/{establishment}/conversations", echo!.Path);
        var headers = new Dictionary<string, string>(
            echo.Headers,
            StringComparer.OrdinalIgnoreCase
        );
        // One value each: a client copy would show up as a second, comma-joined value.
        Assert.Equal(establishment.ToString(), headers[InternalHeaders.EstablishmentId]);
        Assert.Equal("EU", headers[InternalHeaders.Jurisdiction]);
        Assert.Equal(tenant.ToString(), headers[InternalHeaders.TenantId]);
        Assert.Equal(new[]
            {
                // The test tenant's Owner holds documents.read.
                InternalHeaders.DocumentsRead,
                InternalHeaders.EstablishmentId,
                InternalHeaders.Jurisdiction,
                InternalHeaders.TenantId,
                InternalHeaders.Token,
                InternalHeaders.UserId,
            }.Select(name => name.ToUpperInvariant()).Order(), headers.Keys.Select(name => name.Replace('_', '-').ToUpperInvariant()).Where(name => name.StartsWith(InternalHeaders.Prefix.ToUpperInvariant())).Order());
        // Creating a conversation is not a message: nothing counted.
        Assert.False(response.Headers.Contains("RateLimit-Limit"));
        Assert.Equal(DemoLimit, (await QuotaAsync(client)).Remaining);
    }

    [Theory]
    [InlineData("/conversations")]
    [InlineData("/conversations/c1/messages")]
    [InlineData("/conversations/c0ffee00-3333-4333-8333-333333333333/messages")]
    public async Task Another_tenants_establishment_gets_404_and_never_reaches_the_AI_service(
        string route
    )
    {
        var (owner, caller) = (await NewTenantAsync(), await NewTenantAsync());
        var establishment = await TestTenants.CreateEstablishmentAsync(db, owner);
        using var client = Client(caller);

        using var response = await client.PostAsync(
            $"/ai/establishments/{establishment}{route}",
            null,
            Ct
        );

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, hits);
        Assert.Empty(delegated);
        Assert.Equal(DemoLimit, (await QuotaAsync(client)).Remaining);
    }

    [Theory]
    [InlineData("GET", "/ai/establishments/{id}/conversations/{conversation}/messages")]
    [InlineData("DELETE", "/ai/establishments/{id}/conversations/{conversation}/messages")]
    [InlineData("POST", "/ai/establishments/{id}/conversations/{conversation}/messages/extra")]
    [InlineData("POST", "/ai/establishments/{id}/conversations/{conversation}")]
    [InlineData("POST", "/ai/establishments/{id}/conversations/c1/messages")]
    [InlineData("POST", "/ai/establishments/{id}/conversations/{CONVERSATION}/messages")]
    [InlineData("POST", "/ai/establishments/{id}/conversations/{conversation}x/messages")]
    [InlineData("POST", "/ai/conversations/{conversation}/messages")]
    [InlineData("GET", "/ai/conversations/{conversation}")]
    public async Task Only_a_message_naming_its_conversation_by_a_canonical_UUID_gets_a_delegated_token(
        string method,
        string path
    )
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        using var client = Client(tenant);
        using var request = new HttpRequestMessage(
            new HttpMethod(method),
            path.Replace("{id}", establishment.ToString())
                .Replace("{conversation}", Conversation)
                .Replace("{CONVERSATION}", Conversation.ToUpperInvariant())
        );
        request.Headers.Add(InternalHeaders.DelegatedToken, "client-sent");

        using var response = await client.SendAsync(request, Ct);

        // Forwarded (the AI service answers for its own paths), with no token, the client's
        // copy included.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, hits);
        Assert.Empty(delegated);
    }

    [Theory]
    [InlineData("/ai/establishments")]
    [InlineData("/ai/establishments/")]
    [InlineData("/ai/establishments/not-a-uuid/conversations")]
    [InlineData("/ai/Establishments/not-a-uuid/conversations/c1/messages")]
    [InlineData("/ai/establishments/{ID}/conversations")]
    [InlineData("/ai/establishments/{id}x/conversations")]
    [InlineData("/ai/establishments/{unknown}/conversations/c1/messages")]
    public async Task A_malformed_or_unknown_establishment_id_gets_404_and_never_reaches_the_AI_service(
        string path
    )
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        using var client = Client(tenant);
        path = path.Replace("{id}", establishment.ToString())
            .Replace("{ID}", establishment.ToString().ToUpperInvariant())
            .Replace("{unknown}", Guid.CreateVersion7().ToString());

        using var response = await client.PostAsync(path, null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, hits);
        Assert.Equal(DemoLimit, (await QuotaAsync(client)).Remaining);
    }

    [Theory]
    [InlineData("/ai/establishments/{id}%2Fconversations/c1/messages")]
    [InlineData("/ai/establishments/{id}%2fconversations/c1/messages")]
    [InlineData("/ai/establishments/{id}%252Fconversations/c1/messages")]
    [InlineData("/ai/establishments/{id}/conversations%2Fc1%2Fmessages")]
    [InlineData("/ai/establishments/{id}/conversations/c1%2fmessages")]
    [InlineData("/ai/establishments/{id}/conversations/c1%252Fmessages")]
    [InlineData("/ai/establishments/{id}//conversations/c1/messages")]
    [InlineData("/ai/establishments/{id}/conversations/c1/messages//")]
    public async Task A_path_with_an_encoded_slash_or_an_empty_segment_gets_404_and_is_not_counted(
        string path
    )
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        using var client = Client(tenant);

        using var response = await client.PostAsync(
            path.Replace("{id}", establishment.ToString()),
            null,
            Ct
        );

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, hits);
        Assert.Equal(DemoLimit, (await QuotaAsync(client)).Remaining);
    }

    [Fact]
    public async Task A_message_with_one_trailing_slash_is_counted_and_forwarded()
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        using var client = Client(tenant);

        using var response = await client.PostAsync(
            $"/ai/establishments/{establishment}/conversations/c1/messages/",
            null,
            Ct
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, hits);
        Assert.Equal(DemoLimit - 1, Header(response, "RateLimit-Remaining"));
    }

    [Theory]
    [InlineData("GET", "/ai/conversations", "/conversations")]
    [InlineData("GET", "/ai/conversations/c1", "/conversations/c1")]
    [InlineData("DELETE", "/ai/conversations/c1", "/conversations/c1")]
    public async Task Conversation_routes_without_an_establishment_carry_no_establishment_headers(
        string method,
        string path,
        string forwarded
    )
    {
        using var client = Client(await NewTenantAsync());
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add(InternalHeaders.EstablishmentId, Guid.NewGuid().ToString());
        request.Headers.Add(InternalHeaders.Jurisdiction, "US");
        request.Headers.Add(InternalHeaders.DelegatedToken, "client-sent");
        request.Headers.Add("X_Normetry_Delegated_Token", "client-sent");

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = await response.Content.ReadFromJsonAsync<Echo>(Ct);
        Assert.Equal(forwarded, echo!.Path);
        var headers = new Dictionary<string, string>(
            echo.Headers,
            StringComparer.OrdinalIgnoreCase
        );
        Assert.False(headers.ContainsKey(InternalHeaders.EstablishmentId));
        Assert.False(headers.ContainsKey(InternalHeaders.Jurisdiction));
        Assert.DoesNotContain(headers.Keys, name =>
            name.Replace('_', '-')
                .Equals(InternalHeaders.DelegatedToken, StringComparison.OrdinalIgnoreCase)
        );
        Assert.False(response.Headers.Contains("RateLimit-Limit"));
    }

    [Fact]
    public async Task A_message_carries_a_delegated_token_for_its_user_establishment_and_conversation()
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        var conversation = Guid.NewGuid().ToString();
        var userToken = ApiFactory.CreateToken(tenant.ToString(), User1);
        using var client = Api.CreateClient(userToken);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/ai/establishments/{establishment}/conversations/{conversation}/messages"
        );
        request.Headers.Add(InternalHeaders.DelegatedToken, "client-sent");
        request.Headers.Add("X_Normetry_Delegated_Token", "client-sent");

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = await response.Content.ReadFromJsonAsync<Echo>(Ct);
        var headers = new Dictionary<string, string>(
            echo!.Headers,
            StringComparer.OrdinalIgnoreCase
        );
        // One value, the core's: the client's copies are gone, in either spelling.
        Assert.Single(headers.Keys, name =>
            name.Replace('_', '-')
                .Equals(InternalHeaders.DelegatedToken, StringComparison.OrdinalIgnoreCase)
        );
        Assert.Equal("X-Normetry-Delegated-Token", InternalHeaders.DelegatedToken);
        var token = new JsonWebToken(headers[InternalHeaders.DelegatedToken]);
        Assert.Equal("HS256", token.Alg);
        Assert.Equal("normetry-core", token.Issuer);
        Assert.Equal(["normetry-mcp"], token.Audiences);
        Assert.Equal("normetry-chat", token.GetClaim("azp").Value);
        Assert.Equal(User1, token.Subject);
        Assert.Equal(tenant.ToString(), token.GetClaim("tenant_id").Value);
        Assert.Equal(establishment.ToString(), token.GetClaim("establishment_id").Value);
        Assert.Equal(conversation, token.GetClaim("conversation_id").Value);
        Assert.Equal("mcp:tools", token.GetClaim("scope").Value);
        Assert.True(Guid.TryParse(token.Id, out _));
        Assert.Equal(Start.UtcDateTime, token.ValidFrom);
        Assert.Equal(Start.AddMinutes(5).UtcDateTime, token.ValidTo);
        Assert.Equal(
            [
                "aud",
                "azp",
                "conversation_id",
                "establishment_id",
                "exp",
                "iat",
                "iss",
                "jti",
                "nbf",
                "scope",
                "sub",
                "tenant_id",
            ],
            token.Claims.Select(claim => claim.Type).Order()
        );
        // The user's own token never reaches the AI service, and nothing internal comes back.
        Assert.False(headers.ContainsKey("Authorization"));
        Assert.DoesNotContain(echo.Headers.Values, value => value.Contains(userToken));
        Assert.DoesNotContain(response.Headers, header =>
            header.Key.StartsWith(InternalHeaders.Prefix, StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task The_delegated_token_of_a_message_calls_the_MCP_tools_as_that_user_for_five_minutes()
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        using var client = Client(tenant, User1);
        using var message = await SendMessageAsync(client, establishment);
        var echo = await message.Content.ReadFromJsonAsync<Echo>(Ct);
        var token = new Dictionary<string, string>(echo!.Headers, StringComparer.OrdinalIgnoreCase)[
            InternalHeaders.DelegatedToken
        ];

        string[] establishments;
        await using (var mcp = await McpServerTests.ConnectAsync(Api, token))
        {
            var result = await mcp.CallToolAsync("list_establishments", cancellationToken: Ct);
            establishments =
            [
                .. JsonDocument
                    .Parse(
                        string.Concat(
                            result.Content.OfType<TextContentBlock>().Select(block => block.Text)
                        )
                    )
                    .RootElement.EnumerateArray()
                    .Select(item => item.GetProperty("id").GetString()!),
            ];
        }
        using var elsewhere = Api.CreateClient(token);
        using var quota = await elsewhere.GetAsync("/chat/quota", Ct);
        clock.Now = Start.AddMinutes(5);
        using var expired = await elsewhere.PostAsync(
            McpServerTests.Path,
            new StringContent("{}", Encoding.UTF8, "application/json"),
            Ct
        );

        Assert.Equal([establishment.ToString()], establishments);
        Assert.Equal(HttpStatusCode.Unauthorized, quota.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        // The token is in no log line and no trace tag, minted, forwarded, accepted or refused.
        var signature = token[(token.LastIndexOf('.') + 1)..];
        Assert.DoesNotContain(logs.Lines, line => line.Contains(signature));
        Assert.DoesNotContain(logs.Tags, tag => tag.Contains(signature));
        Assert.Contains(logs.Lines, line => line.Contains("MCP tool call list_establishments"));
    }

    [Fact]
    public async Task Each_message_gets_its_own_token_and_one_the_quota_refuses_gets_none()
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        using var client = Client(tenant);

        var tokens = new List<string>();
        for (var sent = 0; sent < DemoLimit; sent++)
        {
            using var accepted = await SendMessageAsync(client, establishment);
            var echo = await accepted.Content.ReadFromJsonAsync<Echo>(Ct);
            tokens.Add(
                new Dictionary<string, string>(echo!.Headers, StringComparer.OrdinalIgnoreCase)[
                    InternalHeaders.DelegatedToken
                ]
            );
        }
        using var refused = await SendMessageAsync(client, establishment);

        Assert.Equal(DemoLimit, tokens.Distinct().Count());
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(DemoLimit, hits);
    }

    [Fact]
    public async Task The_21st_message_of_a_demo_user_gets_429_without_reaching_the_AI_service()
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        using var client = Client(tenant);

        for (var sent = 1; sent <= DemoLimit; sent++)
        {
            using var accepted = await SendMessageAsync(client, establishment);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
            Assert.Equal(
                (DemoLimit, DemoLimit - sent, 3600),
                (
                    Header(accepted, "RateLimit-Limit"),
                    Header(accepted, "RateLimit-Remaining"),
                    Header(accepted, "RateLimit-Reset")
                )
            );
        }
        using var response = await SendMessageAsync(client, establishment);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(TimeSpan.FromHours(1), response.Headers.RetryAfter!.Delta);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        Assert.Equal("chat.quota_exceeded", problem!.Extensions["code"]!.ToString());
        Assert.Equal(DemoLimit, hits);
    }

    [Fact]
    public async Task Concurrent_messages_never_pass_the_limit_or_lose_a_count()
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        using var client = Client(tenant);

        var responses = await Task.WhenAll(
            Enumerable.Range(0, DemoLimit + 10).Select(_ => SendMessageAsync(client, establishment))
        );

        Assert.Equal(DemoLimit, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(10, responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Equal(DemoLimit, hits);
        Assert.Equal(0, (await QuotaAsync(client)).Remaining);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    [Fact]
    public async Task An_unlimited_tenant_is_never_limited()
    {
        await NewTenantAsync(unlimitedTenant);
        var establishment = await TestTenants.CreateEstablishmentAsync(db, unlimitedTenant);
        using var client = Client(unlimitedTenant);

        for (var sent = 1; sent <= DemoLimit + 5; sent++)
        {
            using var response = await SendMessageAsync(client, establishment);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.False(response.Headers.Contains("RateLimit-Limit"));
        }

        Assert.Equal(new Quota(null, null, Start.AddHours(1)), await QuotaAsync(client));
    }

    [Fact]
    public async Task Users_and_tenants_are_counted_separately()
    {
        var (tenantA, tenantB) = (await NewTenantAsync(), await NewTenantAsync());
        var (establishmentA, establishmentB) = (
            await TestTenants.CreateEstablishmentAsync(db, tenantA),
            await TestTenants.CreateEstablishmentAsync(db, tenantB)
        );
        using var user = Client(tenantA, User1);
        await ExhaustAsync(user, establishmentA);

        using var sameTenantOtherUser = Client(tenantA, User2);
        using var sameUserOtherTenant = Client(tenantB, User1);
        using var other = await SendMessageAsync(sameTenantOtherUser, establishmentA);
        using var elsewhere = await SendMessageAsync(sameUserOtherTenant, establishmentB);

        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal(DemoLimit - 1, Header(other, "RateLimit-Remaining"));
        Assert.Equal(HttpStatusCode.OK, elsewhere.StatusCode);
        Assert.Equal(DemoLimit - 1, Header(elsewhere, "RateLimit-Remaining"));
    }

    [Fact]
    public async Task Counts_reset_on_the_next_UTC_day()
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        using var client = Client(tenant);
        await ExhaustAsync(client, establishment);

        clock.Now = Start.AddHours(1); // midnight UTC
        using var response = await SendMessageAsync(client, establishment);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(DemoLimit - 1, Header(response, "RateLimit-Remaining"));
        Assert.Equal(24 * 3600, Header(response, "RateLimit-Reset"));
    }

    [Fact]
    public async Task A_message_the_AI_service_fails_on_still_counts()
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        using var client = Client(tenant);

        using var response = await client.PostAsync(
            $"/ai/establishments/{establishment}/conversations/fail/messages",
            null,
            Ct
        );

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(DemoLimit - 1, Header(response, "RateLimit-Remaining"));
        Assert.Equal(DemoLimit - 1, (await QuotaAsync(client)).Remaining);
    }

    [Fact]
    public async Task The_quota_endpoint_shows_what_is_left_today()
    {
        var tenant = await NewTenantAsync();
        var establishment = await TestTenants.CreateEstablishmentAsync(db, tenant);
        using var client = Client(tenant);
        var resetsAt = new DateTimeOffset(2031, 3, 15, 0, 0, 0, TimeSpan.Zero);

        var before = await QuotaAsync(client);
        (await SendMessageAsync(client, establishment)).Dispose();
        var after = await QuotaAsync(client);

        Assert.Equal(new Quota(DemoLimit, DemoLimit, resetsAt), before);
        Assert.Equal(new Quota(DemoLimit, DemoLimit - 1, resetsAt), after);
    }

    // A user who holds a profile needs a sub that is a UUID (ADR 016).
    private const string User1 = "aaaaaaaa-0000-4000-8000-000000000001";
    private const string User2 = "aaaaaaaa-0000-4000-8000-000000000002";

    /// <summary>A conversation id as the AI service makes them: only such a message gets a token.</summary>
    private const string Conversation = "c0ffee00-3333-4333-8333-333333333333";

    // Every user these tests sign in as is an Owner, so chat.ask is never what is tested here.
    private Task<Guid> NewTenantAsync(Guid? id = null) =>
        TestTenants.CreateAsync(db, id, ApiFactory.UserId, User1, User2);

    private HttpClient Client(Guid tenant, string user = ApiFactory.UserId) =>
        Api.CreateClient(
            ApiFactory.CreateToken(token =>
            {
                token.Claims["tenant_id"] = tenant.ToString();
                token.Claims["sub"] = user;
            })
        );

    private static Task<HttpResponseMessage> SendMessageAsync(
        HttpClient client,
        Guid establishment
    ) =>
        client.PostAsJsonAsync(
            $"/ai/establishments/{establishment}/conversations/{Conversation}/messages",
            new { content = "Which temperature for hot holding?" },
            Ct
        );

    /// <summary>Sends the whole daily allowance, then checks the next message is refused.</summary>
    private static async Task ExhaustAsync(HttpClient client, Guid establishment)
    {
        for (var sent = 0; sent < DemoLimit; sent++)
        {
            using var accepted = await SendMessageAsync(client, establishment);
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        }
        using var refused = await SendMessageAsync(client, establishment);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
    }

    private static async Task<Quota> QuotaAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<Quota>("/chat/quota", Ct))!;

    private static int Header(HttpResponseMessage response, string name) =>
        int.Parse(response.Headers.GetValues(name).Single(), CultureInfo.InvariantCulture);

    private sealed record Echo(string Path, Dictionary<string, string> Headers);

    private sealed record Quota(int? Limit, int? Remaining, DateTimeOffset ResetsAt);

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
