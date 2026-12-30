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
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Normetry.Api.Auth;
using Normetry.Api.Mcp;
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
/// the token's tenant's. The tokens are delegated ones (ADR 018), signed with the key of the API
/// under test. Each test makes its own tenants and users.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class McpServerTests : IAsyncDisposable
{
    public const string Path = "/mcp";
    public const string Scope = "mcp:tools";
    private const string ListEstablishments = "list_establishments";
    private const string StartInspection = "start_inspection";
    private static readonly string[] WriteTools =
    [
        StartInspection,
        "set_document_expiry",
        "set_action_item_status",
        "review_finding",
    ];
    private const string Describe = "describe_capabilities";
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
        Assert.Contains(Describe, client.ServerInstructions);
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

        Assert.Equal(AllTools().Except([Describe]).Order(), ownerSees.Except(nobodySees).Order());
        // The catalog tool needs the scope only, and carries none of the tenant's data.
        Assert.Equal([Describe], nobodySees);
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
        Assert.Equal([Describe], await ToolNamesAsync(sharedInB));
        Assert.True(await IsAllowedAsync(sharedInA, ListEstablishments));
        Assert.False(await IsAllowedAsync(sharedInB, ListEstablishments));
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

        await TestTenants.SetPermissionsAsync(
            api,
            target.Tenant,
            profile,
            Permissions.Establishments.Read
        );

        Assert.Equal([Describe], await ToolNamesAsync(client));
        Assert.False(await IsAllowedAsync(client, ListEstablishments));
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
    public async Task The_catalog_tool_names_every_tool_and_says_which_the_caller_may_use()
    {
        // The seeded Manager holds establishments.read and no mcp.* permission.
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        var dataOnly = Guid.NewGuid().ToString();
        await TestTenants.GrantAsync(db, target.Tenant, dataOnly, Permissions.Establishments.Read);
        // The tool's own permission without the permission of the data it reads.
        var mcpOnly = Guid.NewGuid().ToString();
        await TestTenants.GrantAsync(
            db,
            target.Tenant,
            mcpOnly,
            [.. Permissions.All.Except([Permissions.Establishments.Read])]
        );
        (string Token, string[] Allowed)[] callers =
        [
            (Token(target.Tenant, target.Owner), [.. AllTools().Except([Describe])]),
            (Token(Guid.Parse(ApiFactory.TenantA), ApiFactory.BistroManager), []),
            (Token(target.Tenant, dataOnly), []),
            // The write tools need the permission of their action, not establishments.read.
            (Token(target.Tenant, mcpOnly), [.. ProbeTools.Names, .. WriteTools]),
            (Token(target.Tenant, Guid.NewGuid().ToString()), []),
        ];
        var registered = api
            .Services.GetRequiredService<IOptions<McpServerOptions>>()
            .Value.ToolCollection!.Where(tool => tool.ProtocolTool.Name != Describe)
            .OrderBy(tool => tool.ProtocolTool.Name, StringComparer.Ordinal)
            .ToArray();

        foreach (var caller in callers)
        {
            await using var client = await ConnectAsync(api, caller.Token);

            var capabilities = (await CapabilitiesAsync(client)).EnumerateArray().ToArray();

            // Every registered tool but itself, with what tools/list would say of it and nothing
            // else: no field could carry the tenant's data.
            Assert.Equal(
                registered.Select(tool =>
                    (
                        (string?)tool.ProtocolTool.Name,
                        tool.ProtocolTool.Title,
                        tool.ProtocolTool.Description,
                        tool.ProtocolTool.Annotations?.ReadOnlyHint == true,
                        caller.Allowed.Contains(tool.ProtocolTool.Name)
                    )
                ),
                capabilities.Select(item =>
                    (
                        TextOf(item, "name"),
                        TextOf(item, "title"),
                        TextOf(item, "description"),
                        item.GetProperty("readOnly").GetBoolean(),
                        item.GetProperty("allowed").GetBoolean()
                    )
                )
            );
            Assert.All(capabilities, item =>
                Assert.Subset(
                    new HashSet<string> { "name", "title", "description", "readOnly", "allowed" },
                    item.EnumerateObject().Select(property => property.Name).ToHashSet()
                )
            );
            // The same answer as the SDK's own filter gives in tools/list.
            Assert.Equal(
                (await ToolNamesAsync(client)).Except([Describe]).Order(),
                capabilities
                    .Where(item => item.GetProperty("allowed").GetBoolean())
                    .Select(item => item.GetProperty("name").GetString()!)
                    .Order()
            );
        }
        var list = registered.Single(tool => tool.ProtocolTool.Name == ListEstablishments);
        Assert.Equal("List establishments", list.ProtocolTool.Title);
        Assert.True(list.ProtocolTool.Annotations!.ReadOnlyHint);
        // The chat tells a tool that proposes from one that reads by this.
        Assert.All(WriteTools, name =>
            Assert.False(
                registered
                    .Single(tool => tool.ProtocolTool.Name == name)
                    .ProtocolTool.Annotations!.ReadOnlyHint
            )
        );
        await using var owner = await ConnectAsync(api, callers[0].Token);
        Assert.False(
            (await CapabilitiesAsync(owner))
                .EnumerateArray()
                .Single(item => item.GetProperty("name").GetString() == StartInspection)
                .GetProperty("readOnly")
                .GetBoolean()
        );
    }

    [Fact]
    public async Task The_catalog_tool_needs_the_scope_and_is_audited_like_any_call()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        await using var owner = await ConnectAsync(api, Token(target.Tenant, target.Owner));
        await using var withoutScope = await ConnectAsync(
            api,
            Token(target.Tenant, target.Owner, scope: false)
        );

        await CapabilitiesAsync(owner);

        Assert.Empty(await ToolNamesAsync(withoutScope));
        await Assert.ThrowsAnyAsync<McpException>(() =>
            withoutScope.CallToolAsync(Describe, cancellationToken: Ct).AsTask()
        );
        Assert.Single(AuditLines(Describe, "Allowed", target.Tenant, target.Owner));
        Assert.Single(AuditLines(Describe, "Denied", target.Tenant, target.Owner));
    }

    [Fact]
    public async Task A_tool_reads_the_establishment_from_the_token_never_from_an_argument()
    {
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        await using var client = await ConnectAsync(
            api,
            DelegatedToken(api, target.Tenant, target.Owner, establishment: target.Establishment)
        );

        var result = await client.CallToolAsync(
            ProbeTools.Establishment,
            new Dictionary<string, object?> { ["ignored"] = Guid.NewGuid().ToString() },
            cancellationToken: Ct
        );

        Assert.Equal($"\"{target.Establishment}\"", Text(result));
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
        Assert.Equal([Describe], await ToolNamesAsync(manager));
        Assert.Equal([Describe], await ToolNamesAsync(auditor));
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
        var ownerToken = Token(target.Tenant, target.Owner);
        var deniedToken = Token(target.Tenant, withoutScope, scope: false);
        await using var owner = await ConnectAsync(api, ownerToken);
        await using var denied = await ConnectAsync(api, deniedToken);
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
            line.Contains("client normetry-chat")
        );
        // The delegated tokens themselves are in no line and no tag either.
        foreach (var token in new[] { ownerToken, deniedToken })
        {
            var signature = token[(token.LastIndexOf('.') + 1)..];
            Assert.DoesNotContain(logs.Lines, line => line.Contains(signature));
            Assert.DoesNotContain(logs.Tags, tag => tag.Contains(signature));
        }
        // "Quolmsby" alone also catches an encoded space.
        Assert.DoesNotContain(logs.Lines, line =>
            line.Contains("Quolmsby", StringComparison.OrdinalIgnoreCase)
        );
        Assert.DoesNotContain(logs.Tags, tag =>
            tag.Contains("Quolmsby", StringComparison.OrdinalIgnoreCase)
        );
    }

    [Fact]
    public async Task Lumen_grants_only_in_the_scope_it_is_asked_about_and_the_scope_is_the_tokens_tenant()
    {
        // Lumen's service answers for whatever user and scope it is given: what keeps a tenant's
        // grants in that tenant is that every assignment carries its tenant as the scope, and
        // that the handlers take the scope from the validated token and nowhere else.
        var target = await TestTenants.NewTargetAsync(db, indexed: false);
        var owner = Guid.Parse(target.Owner);
        await using var scope = api.Services.CreateAsyncScope();
        var permissions = scope.ServiceProvider.GetRequiredService<IUserPermissionService>();

        Assert.True(
            await permissions.HasPermissionAsync(
                owner,
                Permissions.Mcp.ListEstablishments,
                target.Tenant,
                Ct
            )
        );
        Assert.Empty(await permissions.GetPermissionsAsync(owner, Guid.NewGuid(), Ct));
        Assert.Empty(await permissions.GetPermissionsAsync(owner, null, Ct));
        // No request, no scope: a check then finds nothing.
        Assert.Null(
            scope.ServiceProvider.GetRequiredService<ITenantScopeAccessor>().GetCurrentScopeId()
        );
    }

    private string Token(Guid tenant, string sub, bool scope = true) =>
        DelegatedToken(api, tenant, sub, scope);

    /// <summary>
    /// A delegated token as the gateway mints one for a chat message (ADR 018), spelled out here
    /// so the contract is pinned, and signed with the key of <paramref name="api"/>: another
    /// API's key service would not validate it. <paramref name="customize"/> breaks it for a
    /// single test.
    /// </summary>
    public static string DelegatedToken(
        WebApplicationFactory<Program> api,
        Guid tenant,
        string sub,
        bool scope = true,
        Guid? establishment = null,
        Action<SecurityTokenDescriptor>? customize = null
    )
    {
        var now = api.Services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = "normetry-core",
            Audience = "normetry-mcp",
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(5),
            SigningCredentials = new SigningCredentials(
                api.Services.GetRequiredService<DelegatedTokens>().Key,
                SecurityAlgorithms.HmacSha256
            ),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = sub,
                ["azp"] = "normetry-chat",
                ["tenant_id"] = tenant.ToString(),
                ["establishment_id"] = (establishment ?? Guid.NewGuid()).ToString(),
                ["conversation_id"] = Guid.NewGuid().ToString(),
                ["jti"] = Guid.NewGuid().ToString(),
            },
        };
        if (scope)
        {
            descriptor.Claims["scope"] = Scope;
        }
        customize?.Invoke(descriptor);
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(
            descriptor
        );
    }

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

    private static async Task<string[]> ToolNamesAsync(McpClient client) =>
        [.. (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name)];

    /// <summary>The catalog tool's answer, as the chat reads it.</summary>
    private static async Task<JsonElement> CapabilitiesAsync(McpClient client) =>
        JsonDocument
            .Parse(Text(await client.CallToolAsync(Describe, cancellationToken: Ct)))
            .RootElement;

    private static string? TextOf(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) ? value.GetString() : null;

    private static async Task<bool> IsAllowedAsync(McpClient client, string tool) =>
        (await CapabilitiesAsync(client))
            .EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == tool)
            .GetProperty("allowed")
            .GetBoolean();

    private string[] AllTools() =>
        [
            .. api
                .Services.GetRequiredService<IOptions<McpServerOptions>>()
                .Value.ToolCollection!.Select(tool => tool.ProtocolTool.Name),
        ];

    /// <summary>
    /// The API's own tools that read data (not this test's probes, and not the catalog tool, which
    /// needs the scope only) with what each requires.
    /// </summary>
    private (string Name, string McpPermission, string[] DataPermissions)[] ProductTools() =>
        [
            .. api
                .Services.GetRequiredService<IOptions<McpServerOptions>>()
                .Value.ToolCollection!.Where(tool =>
                    !ProbeTools.Names.Contains(tool.ProtocolTool.Name)
                    && tool.ProtocolTool.Name != Describe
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
    /// Tools only this test's API has: one returns the marker, one fails (both take it as an
    /// argument), and one returns the establishment a tool reads.
    /// </summary>
    [McpServerToolType]
    internal sealed class ProbeTools
    {
        public const string Echo = "probe_echo";
        public const string Fail = "probe_fail";
        public const string Establishment = "probe_establishment";
        public static readonly string[] Names = [Echo, Fail, Establishment];

        [McpServerTool(Name = Establishment, ReadOnly = true)]
        [RequirePermission(Permissions.Mcp.ListEstablishments)]
        [RequireScope(Scope)]
        public static Guid EstablishmentOf(TokenEstablishment establishment, string? ignored) =>
            establishment.Id;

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
