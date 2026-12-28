using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Lumen.Authorization.AspNetCore;
using Lumen.Authorization.Contracts;
using Lumen.Mcp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Normetry.Api.Auth;
using Normetry.Domain.Establishments;
using Normetry.Domain.Identity;
using Normetry.IntegrationTests.Database;
using Normetry.IntegrationTests.Logging;
using Xunit;

namespace Normetry.IntegrationTests.Mcp;

/// <summary>
/// The MCP server at <c>/mcp</c>, through the SDK client against the API in memory and the test
/// database as app_core. A tool is listed and callable only with its <c>mcp.*</c> permission,
/// the permission of the data it reads and the <c>mcp:tools</c> scope; everything it returns is
/// the token's tenant's. Each test makes its own tenants and users.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class McpServerTests : IAsyncDisposable
{
    public const string Path = "/mcp";
    public const string Scope = "mcp:tools";
    private const string ListEstablishments = "list_establishments";
    private const string Marker = "Zephyrine Quolmsby";

    private readonly DatabaseFixture db;
    private readonly LogCapture logs = new();

    /// <summary>The names of the tools whose call got past authorization, in order.</summary>
    private readonly ConcurrentQueue<string> ran = new();
    private readonly WebApplicationFactory<Program> api;

    public McpServerTests(DatabaseFixture db)
    {
        db.SkipWithoutDocker();
        this.db = db;
        api = db.Api.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logs.Attach);
            builder.ConfigureTestServices(services =>
            {
                // A tool filter runs only for a call the SDK's authorization let through.
                services.Configure<McpServerOptions>(options =>
                    options.Filters.Request.CallToolFilters.Add(next =>
                        (context, cancellationToken) =>
                        {
                            ran.Enqueue(context.Params?.Name ?? "");
                            return next(context, cancellationToken);
                        }
                    )
                );
                services.AddMcpServer().WithTools<ProbeTools>();
            });
        });
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await api.DisposeAsync();
        logs.Dispose();
    }

    /// <summary>Why a caller is refused a tool: each lacks exactly one thing, the last everything.</summary>
    public enum Lacking
    {
        McpPermission,
        DataPermission,
        Scope,
        Profile,
    }

    [Theory]
    [InlineData(Lacking.McpPermission)]
    [InlineData(Lacking.DataPermission)]
    [InlineData(Lacking.Scope)]
    [InlineData(Lacking.Profile)]
    public async Task A_caller_lacking_one_requirement_neither_sees_nor_calls_any_tool(
        Lacking lacking
    )
    {
        var tools = ProductTools();
        Assert.Contains(tools, tool => tool.Name == ListEstablishments);
        foreach (var tool in tools)
        {
            var target = await TestTenants.NewTargetAsync(db, indexed: false);
            var sub = Guid.NewGuid().ToString();
            if (lacking != Lacking.Profile)
            {
                await TestTenants.GrantAsync(
                    db,
                    target.Tenant,
                    sub,
                    [
                        .. Permissions.All.Except(
                            lacking switch
                            {
                                Lacking.McpPermission => [tool.McpPermission],
                                Lacking.DataPermission => tool.DataPermissions,
                                _ => [],
                            }
                        ),
                    ]
                );
            }
            await using var client = await ConnectAsync(
                api,
                Token(target.Tenant, sub, scope: lacking != Lacking.Scope)
            );

            var listed = await client.ListToolsAsync(cancellationToken: Ct);
            var refusal = await Assert.ThrowsAnyAsync<McpException>(() =>
                client.CallToolAsync(tool.Name, cancellationToken: Ct).AsTask()
            );

            Assert.DoesNotContain(listed, item => item.Name == tool.Name);
            Assert.DoesNotContain(target.Establishment.ToString(), refusal.Message);
            Assert.DoesNotContain(tool.Name, ran);
            Assert.DoesNotContain(logs.Lines, line => line.Contains("ListEstablishmentsQuery"));
            Assert.Single(AuditLines(tool.Name, "Denied", target.Tenant, sub));
        }
    }

    [Fact]
    public async Task A_caller_with_both_permissions_and_the_scope_lists_the_tenants_establishments()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        var second = await TestTenants.CreateEstablishmentAsync(db, target.Tenant, Jurisdiction.BR);
        var sub = Guid.NewGuid().ToString();
        await TestTenants.GrantAsync(
            db,
            target.Tenant,
            sub,
            Permissions.Mcp.ListEstablishments,
            Permissions.Establishments.Read
        );
        await using var client = await ConnectAsync(api, Token(target.Tenant, sub));

        var listed = await client.ListToolsAsync(cancellationToken: Ct);
        var result = await client.CallToolAsync(ListEstablishments, cancellationToken: Ct);

        var tool = Assert.Single(listed, item => item.Name == ListEstablishments);
        Assert.True(tool.ProtocolTool.Annotations!.ReadOnlyHint);
        Assert.NotEqual(true, result.IsError);
        var establishments = JsonDocument.Parse(Text(result)).RootElement;
        Assert.Equal(
            new[] { target.Establishment, second }.Order(),
            establishments.EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Order()
        );
        // Enums by name, like the HTTP API.
        Assert.Equal(
            ["BR", "US"],
            establishments
                .EnumerateArray()
                .Select(item => item.GetProperty("jurisdiction").GetString())
                .Order()
        );
        Assert.Contains(ListEstablishments, ran);
        Assert.Single(AuditLines(ListEstablishments, "Allowed", target.Tenant, sub));
        Assert.Contains("list_establishments", client.ServerInstructions);
    }

    [Fact]
    public async Task What_an_Owner_sees_and_a_user_with_no_profile_does_not_is_every_tool()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        await using var owner = await ConnectAsync(api, Token(target.Tenant, target.Owner));
        await using var nobody = await ConnectAsync(
            api,
            Token(target.Tenant, Guid.NewGuid().ToString())
        );

        var ownerSees = (await owner.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name);
        var nobodySees = (await nobody.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name);

        Assert.Equal(AllTools().Order(), ownerSees.Except(nobodySees).Order());
        Assert.Empty(nobodySees);
    }

    [Fact]
    public async Task Each_tenant_sees_only_its_own_establishments_and_profiles()
    {
        // One user id in both tenants: Owner of A, a user with no profile in B.
        var shared = Guid.NewGuid().ToString();
        var a = await TestTenants.CreateAsync(db, null, shared);
        var ownerOfB = Guid.NewGuid().ToString();
        var b = await TestTenants.CreateAsync(db, null, ownerOfB);
        var inA = await TestTenants.CreateEstablishmentAsync(db, a);
        var inB = await TestTenants.CreateEstablishmentAsync(db, b);
        // In B the shared id holds the data permission only; in A a second profile grants both.
        await TestTenants.GrantAsync(db, b, shared, Permissions.Establishments.Read);
        await TestTenants.GrantAsync(
            db,
            a,
            shared,
            Permissions.Mcp.ListEstablishments,
            Permissions.Establishments.Read
        );
        await using var sharedInA = await ConnectAsync(api, Token(a, shared));
        await using var sharedInB = await ConnectAsync(api, Token(b, shared));
        await using var ownerInB = await ConnectAsync(api, Token(b, ownerOfB));

        Assert.Equal([inA], await EstablishmentIdsAsync(sharedInA));
        Assert.Equal([inB], await EstablishmentIdsAsync(ownerInB));
        Assert.Empty(await sharedInB.ListToolsAsync(cancellationToken: Ct));
        await Assert.ThrowsAnyAsync<McpException>(() =>
            sharedInB.CallToolAsync(ListEstablishments, cancellationToken: Ct).AsTask()
        );
        Assert.Single(AuditLines(ListEstablishments, "Denied", b, shared));
    }

    [Fact]
    public async Task Removing_the_permission_hides_the_tool_on_the_next_request_with_the_same_token()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        var sub = Guid.NewGuid().ToString();
        var profile = await TestTenants.GrantAsync(
            db,
            target.Tenant,
            sub,
            Permissions.Mcp.ListEstablishments,
            Permissions.Establishments.Read
        );
        await using var client = await ConnectAsync(api, Token(target.Tenant, sub));
        Assert.Equal([target.Establishment], await EstablishmentIdsAsync(client));

        await using (
            var session = await Session.BeginAsync(db.ConnectionString("app_core"), target.Tenant)
        )
        {
            await session.ExecuteAsync(
                "DELETE FROM core.profile_permissions WHERE profile_id = $1 AND permission = $2",
                profile,
                Permissions.Mcp.ListEstablishments
            );
            await session.CommitAsync();
        }

        Assert.Empty(await client.ListToolsAsync(cancellationToken: Ct));
        await Assert.ThrowsAnyAsync<McpException>(() =>
            client.CallToolAsync(ListEstablishments, cancellationToken: Ct).AsTask()
        );
    }

    [Fact]
    public async Task One_request_calls_a_tool_with_no_session_before_it()
    {
        // Stateless: what curl sends, with no initialize and no session id.
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        using var http = api.CreateClient(Token(target.Tenant, target.Owner));
        using var request = new HttpRequestMessage(HttpMethod.Post, Path)
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"list_establishments","arguments":{}}}""",
                Encoding.UTF8,
                "application/json"
            ),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");

        using var response = await http.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Mcp-Session-Id"));
        Assert.Contains(
            target.Establishment.ToString(),
            await response.Content.ReadAsStringAsync(Ct)
        );
    }

    [Theory]
    [InlineData("\"Zephyrine Quolmsby\"")]
    [InlineData("42")]
    [InlineData("{\"a\":\"Zephyrine Quolmsby\"}")]
    [InlineData("null")]
    public async Task A_name_that_is_no_registered_tool_is_refused_with_one_audit_line_and_no_log_of_it(
        string name
    )
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);

        using var response = await PostAsync(
            Token(target.Tenant, target.Owner),
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":NAME,"arguments":{}}}""".Replace(
                "NAME",
                name
            )
        );

        // A JSON-RPC error, not a 500, and nothing of the tenant in it.
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"code\":-32602,\"message\":\"Unknown tool.\"", body);
        Assert.DoesNotContain(target.Establishment.ToString(), body);
        Assert.DoesNotContain("Quolmsby", body);
        Assert.Empty(ran);
        Assert.Single(AuditLines("(unknown)", "Failed", target.Tenant, target.Owner));
        Assert.Equal(1, logs.Lines.Count(line => line.Contains("MCP tool call")));
        Assert.DoesNotContain(logs.Lines, line => line.Contains("Quolmsby"));
    }

    /// <summary>
    /// A known gap (ADR 015): the SDK tags the request's span with the tool name it was sent,
    /// before any filter of ours runs. When this fails, the SDK changed: update the ADR.
    /// </summary>
    [Fact]
    public async Task The_SDK_still_puts_an_unknown_tool_name_in_its_span_tag()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);

        using var response = await PostAsync(
            Token(target.Tenant, target.Owner),
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"Zephyrine Quolmsby"}}"""
        );

        Assert.Contains(logs.Tags, tag => tag.Contains($"gen_ai.tool.name={Marker}"));
    }

    /// <summary>
    /// A known gap (ADR 015): Lumen.Mcp 0.1.0-preview.1 reports Denied for any call that never
    /// reached the tool, here an Owner's call the SDK could not bind, and not only for an
    /// authorization refusal. The next preview reports nothing for it: update this test then.
    /// </summary>
    [Fact]
    public async Task A_call_the_SDK_cannot_bind_runs_nothing_and_is_never_audited_as_Allowed()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);

        using var response = await PostAsync(
            Token(target.Tenant, target.Owner),
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"list_establishments","arguments":5}}"""
        );

        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"code\":-32603,\"message\":\"An error occurred.\"", body);
        Assert.DoesNotContain(target.Establishment.ToString(), body);
        Assert.Empty(ran);
        // The shipped preview publishes its Denied line after the response, with the request's
        // cancellation token, so the line may or may not be there yet: never Allowed, never two.
        Assert.Empty(AuditLines(ListEstablishments, "Allowed", target.Tenant, target.Owner));
        Assert.InRange(logs.Lines.Count(line => line.Contains("MCP tool call")), 0, 1);
    }

    [Fact]
    public async Task Until_the_MCP_scheme_of_222_a_web_token_that_carried_the_scope_would_use_the_tools()
    {
        // Nothing in the API refuses normetry-web here: the realm never gives it the scope
        // (McpConfigurationTests reads the realm file). #222 adds the server's own check.
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        await using var web = await ConnectAsync(
            api,
            Token(target.Tenant, target.Owner, client: "normetry-web")
        );
        await using var webAsIssued = await ConnectAsync(
            api,
            Token(target.Tenant, target.Owner, scope: false, client: "normetry-web")
        );

        Assert.Equal([target.Establishment], await EstablishmentIdsAsync(web));
        Assert.Empty(await webAsIssued.ListToolsAsync(cancellationToken: Ct));
    }

    private async Task<HttpResponseMessage> PostAsync(string token, string json)
    {
        using var http = api.CreateClient(token);
        using var request = new HttpRequestMessage(HttpMethod.Post, Path)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        return await http.SendAsync(request, Ct);
    }

    [Fact]
    public async Task The_demo_Owner_holds_the_tool_and_the_demo_Manager_does_not()
    {
        await using var owner = await ConnectAsync(
            api,
            Token(Guid.Parse(ApiFactory.TenantA), ApiFactory.BistroOwner)
        );
        await using var manager = await ConnectAsync(
            api,
            Token(Guid.Parse(ApiFactory.TenantA), ApiFactory.BistroManager)
        );
        await using var auditor = await ConnectAsync(
            api,
            Token(Guid.Parse(ApiFactory.TenantB), ApiFactory.BakeryAuditor)
        );

        Assert.Contains(await owner.ListToolsAsync(cancellationToken: Ct), tool =>
            tool.Name == ListEstablishments
        );
        Assert.Empty(await manager.ListToolsAsync(cancellationToken: Ct));
        Assert.Empty(await auditor.ListToolsAsync(cancellationToken: Ct));
    }

    [Fact]
    public async Task A_request_loads_the_callers_permissions_once()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        await using var client = await ConnectAsync(api, Token(target.Tenant, target.Owner));
        int Loads() =>
            logs.Lines.Count(line => line.Contains("GetCurrentUserPermissionsQuery handled"));

        var before = Loads();
        await client.ListToolsAsync(cancellationToken: Ct);
        var afterList = Loads();
        await client.CallToolAsync(ListEstablishments, cancellationToken: Ct);

        Assert.Equal(1, afterList - before);
        Assert.Equal(1, Loads() - afterList);
    }

    [Fact]
    public async Task Every_call_leaves_one_audit_line_and_no_argument_or_result_anywhere()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        await using (
            var session = await Session.BeginAsync(db.ConnectionString("app_core"), target.Tenant)
        )
        {
            await session.ExecuteAsync(
                "UPDATE core.establishments SET name = $1 WHERE id = $2",
                $"Kitchen of {Marker}",
                target.Establishment
            );
            await session.CommitAsync();
        }
        var withoutScope = Guid.NewGuid().ToString();
        await TestTenants.GrantAsync(db, target.Tenant, withoutScope, [.. Permissions.All]);
        await using var owner = await ConnectAsync(api, Token(target.Tenant, target.Owner));
        await using var denied = await ConnectAsync(
            api,
            Token(target.Tenant, withoutScope, scope: false)
        );
        var arguments = new Dictionary<string, object?> { ["text"] = $"asked by {Marker}" };

        var real = await owner.CallToolAsync(ListEstablishments, cancellationToken: Ct);
        var echo = await owner.CallToolAsync(ProbeTools.Echo, arguments, cancellationToken: Ct);
        var failed = await owner.CallToolAsync(ProbeTools.Fail, arguments, cancellationToken: Ct);
        await Assert.ThrowsAnyAsync<McpException>(() =>
            denied.CallToolAsync(ProbeTools.Echo, arguments, cancellationToken: Ct).AsTask()
        );

        // The marker did travel: in the results and in the arguments.
        Assert.Contains(Marker, Text(real));
        Assert.Contains(Marker, Text(echo));
        Assert.True(failed.IsError);
        Assert.Single(AuditLines(ListEstablishments, "Allowed", target.Tenant, target.Owner));
        Assert.Single(AuditLines(ProbeTools.Echo, "Allowed", target.Tenant, target.Owner));
        Assert.Single(AuditLines(ProbeTools.Fail, "Failed", target.Tenant, target.Owner));
        Assert.Single(AuditLines(ProbeTools.Echo, "Denied", target.Tenant, withoutScope));
        Assert.Equal(4, logs.Lines.Count(line => line.Contains("MCP tool call")));
        Assert.Contains(AuditLines(ProbeTools.Echo, "Denied", target.Tenant, withoutScope), line =>
            line.Contains("client normetry-dev")
        );
        // "Quolmsby" alone also catches an encoded space.
        Assert.DoesNotContain(logs.Lines, line =>
            line.Contains("Quolmsby", StringComparison.OrdinalIgnoreCase)
        );
        Assert.DoesNotContain(logs.Tags, tag =>
            tag.Contains("Quolmsby", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task Asked_about_anyone_but_the_requests_caller_the_permission_service_grants_nothing()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        await using var scope = api.Services.CreateAsyncScope();
        var permissions = scope.ServiceProvider.GetRequiredService<IUserPermissionService>();

        // No request: nobody to answer for, even for a real Owner and tenant.
        Assert.Empty(
            await permissions.GetPermissionsAsync(Guid.Parse(target.Owner), target.Tenant, Ct)
        );
        Assert.False(
            await permissions.HasPermissionAsync(
                Guid.Parse(target.Owner),
                Permissions.Mcp.ListEstablishments,
                target.Tenant,
                Ct
            )
        );
        Assert.Null(
            scope.ServiceProvider.GetRequiredService<ITenantScopeAccessor>().GetCurrentScopeId()
        );
    }

    /// <summary>A token for <c>/mcp</c>: Keycloak's <c>scope</c> claim, with or without <c>mcp:tools</c>.</summary>
    public static string Token(
        Guid tenant,
        string sub,
        bool scope = true,
        string client = "normetry-dev"
    ) =>
        ApiFactory.CreateToken(token =>
        {
            token.Claims["tenant_id"] = tenant.ToString();
            token.Claims["sub"] = sub;
            token.Claims["scope"] = scope ? $"openid profile {Scope}" : "openid profile";
            token.Claims["azp"] = client;
        });

    /// <summary>The SDK client over the in-memory server, streamable HTTP.</summary>
    public static Task<McpClient> ConnectAsync(WebApplicationFactory<Program> api, string? token)
    {
        var http = api.CreateClient(token);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, Path),
                TransportMode = HttpTransportMode.StreamableHttp,
            },
            http,
            loggerFactory: null,
            ownsHttpClient: true
        );
        return McpClient.CreateAsync(transport, cancellationToken: Ct);
    }

    private static string Text(CallToolResult result) =>
        string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private static async Task<Guid[]> EstablishmentIdsAsync(McpClient client) =>
        [
            .. JsonDocument
                .Parse(Text(await client.CallToolAsync(ListEstablishments, cancellationToken: Ct)))
                .RootElement.EnumerateArray()
                .Select(item => item.GetProperty("id").GetGuid()),
        ];

    private string[] AllTools() =>
        [
            .. api
                .Services.GetRequiredService<IOptions<McpServerOptions>>()
                .Value.ToolCollection!.Select(tool => tool.ProtocolTool.Name),
        ];

    /// <summary>The API's own tools (not this test's probes) with what each requires.</summary>
    private (string Name, string McpPermission, string[] DataPermissions)[] ProductTools() =>
        [
            .. api
                .Services.GetRequiredService<IOptions<McpServerOptions>>()
                .Value.ToolCollection!.Where(tool =>
                    !ProbeTools.Names.Contains(tool.ProtocolTool.Name)
                )
                .Select(tool =>
                    (
                        tool.ProtocolTool.Name,
                        tool.Metadata.OfType<RequirePermissionAttribute>().Single().Code!,
                        tool.Metadata.OfType<HasPermissionAttribute>()
                            .SelectMany(attribute => attribute.AnyOf)
                            .ToArray()
                    )
                ),
        ];

    private string[] AuditLines(string tool, string outcome, Guid tenant, string sub) =>
        [
            .. logs.Lines.Where(line =>
                line.Contains(
                    $"MCP tool call {tool} {outcome}: tenant {tenant}, subject {sub}, client "
                )
            ),
        ];

    /// <summary>
    /// Tools only this test's API has: one returns the marker, one fails. Both take it as an
    /// argument.
    /// </summary>
    [McpServerToolType]
    public sealed class ProbeTools
    {
        public const string Echo = "probe_echo";
        public const string Fail = "probe_fail";
        public static readonly string[] Names = [Echo, Fail];

        [McpServerTool(Name = Echo)]
        [RequirePermission(Permissions.Mcp.ListEstablishments)]
        [RequireScope(Scope)]
        public static string EchoText(string text) => $"{Marker} heard: {text}";

        [McpServerTool(Name = Fail)]
        [RequirePermission(Permissions.Mcp.ListEstablishments)]
        [RequireScope(Scope)]
        public static string FailWith(string text) => throw new McpException("probe.failed");
    }
}
