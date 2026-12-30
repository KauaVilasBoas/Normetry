using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lumen.Authorization.AspNetCore;
using Lumen.Mcp;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Server;
using Normetry.Api.Auth;
using Normetry.Api.Mcp;
using Normetry.Domain.Identity;
using Xunit;

namespace Normetry.IntegrationTests.Mcp;

/// <summary>
/// How <c>/mcp</c> is protected before any permission is read: the delegated token it accepts
/// and nothing else (ADR 018), the endpoint's policy, what every tool must declare and the startup
/// check. No database is needed.
/// </summary>
public sealed class McpConfigurationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Initialize = """
        {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Tenant = Guid.Parse(ApiFactory.TenantA);

    private string Token(Action<SecurityTokenDescriptor>? customize = null) =>
        McpServerTests.DelegatedToken(factory, Tenant, ApiFactory.UserId, customize: customize);

    [Fact]
    public async Task A_delegated_token_is_accepted_and_no_token_is_401()
    {
        using var anonymous = factory.CreateClient(accessToken: null);
        using var chat = factory.CreateClient(Token());

        using var unauthorized = await PostAsync(anonymous);
        using var accepted = await PostAsync(chat);

        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    public enum Broken
    {
        Expired,
        NotYetValid,
        NoExpiry,
        OtherKey,
        IdentityProviderKey,
        Unsigned,
        OtherAudience,
        OtherIssuer,
        OtherClient,
        NoClient,
        TwoClients,
    }

    [Theory]
    [InlineData(Broken.Expired)]
    [InlineData(Broken.NotYetValid)]
    [InlineData(Broken.NoExpiry)]
    [InlineData(Broken.OtherKey)]
    [InlineData(Broken.IdentityProviderKey)]
    [InlineData(Broken.Unsigned)]
    [InlineData(Broken.OtherAudience)]
    [InlineData(Broken.OtherIssuer)]
    [InlineData(Broken.OtherClient)]
    [InlineData(Broken.NoClient)]
    [InlineData(Broken.TwoClients)]
    public async Task A_delegated_token_that_is_off_in_one_thing_is_401(Broken broken)
    {
        var now = DateTime.UtcNow;
        var token = Token(descriptor =>
        {
            switch (broken)
            {
                case Broken.Expired:
                    descriptor.IssuedAt = descriptor.NotBefore = now.AddMinutes(-6);
                    descriptor.Expires = now.AddSeconds(-1);
                    break;
                case Broken.NotYetValid:
                    descriptor.NotBefore = now.AddMinutes(1);
                    break;
                case Broken.NoExpiry:
                    descriptor.Expires = null;
                    break;
                case Broken.OtherKey:
                    descriptor.SigningCredentials = new SigningCredentials(
                        new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)),
                        SecurityAlgorithms.HmacSha256
                    );
                    break;
                case Broken.IdentityProviderKey:
                    // The key the default scheme trusts signs nothing /mcp accepts.
                    descriptor.SigningCredentials = ApiFactory.SigningCredentials;
                    break;
                case Broken.Unsigned:
                    descriptor.SigningCredentials = null;
                    break;
                case Broken.OtherAudience:
                    descriptor.Audience = "normetry-api";
                    break;
                case Broken.OtherIssuer:
                    descriptor.Issuer = ApiFactory.Issuer;
                    break;
                case Broken.OtherClient:
                    descriptor.Claims["azp"] = "normetry-web";
                    break;
                case Broken.NoClient:
                    descriptor.Claims.Remove("azp");
                    break;
                case Broken.TwoClients:
                    descriptor.Claims["azp"] = new[] { "normetry-chat", "normetry-web" };
                    break;
            }
        });
        using var client = factory.CreateClient(token);

        using var response = await PostAsync(client);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-uuid")]
    public async Task A_delegated_token_without_a_valid_tenant_or_subject_is_403(string? tenant)
    {
        using var withoutTenant = factory.CreateClient(
            Token(descriptor =>
            {
                if (tenant is null)
                {
                    descriptor.Claims.Remove("tenant_id");
                }
                else
                {
                    descriptor.Claims["tenant_id"] = tenant;
                }
            })
        );
        using var withoutSubject = factory.CreateClient(
            Token(descriptor => descriptor.Claims["sub"] = "")
        );

        using var noTenant = await PostAsync(withoutTenant);
        using var noSubject = await PostAsync(withoutSubject);

        Assert.Equal(HttpStatusCode.Forbidden, noTenant.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, noSubject.StatusCode);
    }

    [Theory]
    [InlineData("normetry-web")]
    [InlineData("normetry-dev")]
    public async Task A_token_of_the_identity_provider_is_401_whatever_its_client_and_scope(
        string clientId
    )
    {
        // Valid on every other endpoint, and carrying the scope the tools require.
        var token = ApiFactory.CreateToken(descriptor =>
        {
            descriptor.Claims["azp"] = clientId;
            descriptor.Claims["scope"] = $"openid profile {McpServerTests.Scope}";
        });
        using var client = factory.CreateClient(token);

        using var elsewhere = await client.GetAsync("/ai/conversations", Ct);
        using var response = await PostAsync(client);

        // Authenticated there (403: no database here to grant chat.ask), never here.
        Assert.NotEqual(HttpStatusCode.Unauthorized, elsewhere.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("/MCP", HttpStatusCode.OK)]
    [InlineData("/mcp/", HttpStatusCode.OK)]
    // No endpoint: the fallback policy still asks for a caller before the 404.
    [InlineData("/mcp/anything", HttpStatusCode.NotFound)]
    [InlineData("/Mcp/Anything/else", HttpStatusCode.NotFound)]
    public async Task Other_spellings_and_subpaths_of_the_endpoint_accept_the_delegated_token_only(
        string path,
        HttpStatusCode withDelegatedToken
    )
    {
        using var keycloak = factory.CreateClient(
            ApiFactory.CreateToken(descriptor =>
                descriptor.Claims["scope"] = $"openid profile {McpServerTests.Scope}"
            )
        );
        using var chat = factory.CreateClient(Token());

        using var refused = await PostAsync(keycloak, path: path);
        using var served = await PostAsync(chat, path: path);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(withDelegatedToken, served.StatusCode);
    }

    [Theory]
    [InlineData("/hubs/documents")]
    [InlineData("/hubs/inspections")]
    public async Task A_hub_refuses_a_delegated_token_in_access_token_at_negotiate_and_at_the_upgrade(
        string hub
    )
    {
        var token = Token();
        using var client = factory.CreateClient(accessToken: null);
        var sockets = factory.Server.CreateWebSocketClient();

        using var negotiate = await client.PostAsync(
            $"{hub}/negotiate?negotiateVersion=1&access_token={token}",
            null,
            Ct
        );
        var upgrade = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sockets.ConnectAsync(
                new Uri(factory.Server.BaseAddress, $"{hub}?access_token={token}"),
                Ct
            )
        );

        Assert.Equal(HttpStatusCode.Unauthorized, negotiate.StatusCode);
        Assert.Contains("401", upgrade.Message);
    }

    [Fact]
    public void The_default_scheme_accepts_only_the_identity_providers_signing_algorithm()
    {
        // An HS256 token is refused there by rule, not only because no symmetric key is trusted.
        var bearer = factory
            .Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        var delegated = factory
            .Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(DelegatedTokens.Scheme);

        Assert.Equal(["RS256"], bearer.TokenValidationParameters.ValidAlgorithms);
        Assert.Equal(["HS256"], delegated.TokenValidationParameters.ValidAlgorithms);
    }

    [Fact]
    public async Task A_delegated_token_in_the_query_string_is_ignored()
    {
        using var client = factory.CreateClient(accessToken: null);

        using var response = await PostAsync(client, $"?access_token={Token()}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/me")]
    [InlineData("GET", "/establishments")]
    [InlineData("GET", "/chat/quota")]
    // What confirms a proposal: the chat's own credential must never reach it (ADR 018).
    [InlineData("GET", "/pending-actions?conversationId=11111111-1111-4111-8111-111111111111")]
    [InlineData("POST", "/pending-actions/11111111-1111-4111-8111-111111111111/confirm")]
    [InlineData("POST", "/pending-actions/11111111-1111-4111-8111-111111111111/cancel")]
    [InlineData("GET", "/ai/conversations")]
    [InlineData("POST", "/ai/establishments/11111111-1111-4111-8111-111111111111/conversations")]
    [InlineData("POST", "/hubs/documents/negotiate?negotiateVersion=1")]
    [InlineData("GET", "/hubs/inspections")]
    [InlineData("GET", "/mcpx")]
    public async Task A_delegated_token_is_401_on_every_other_endpoint(string method, string path)
    {
        var token = Token();
        using var inHeader = factory.CreateClient(token);
        using var inQuery = factory.CreateClient(accessToken: null);
        var separator = path.Contains('?') ? '&' : '?';

        using var header = await inHeader.SendAsync(
            new HttpRequestMessage(new HttpMethod(method), path),
            Ct
        );
        using var query = await inQuery.SendAsync(
            new HttpRequestMessage(
                new HttpMethod(method),
                $"{path}{separator}access_token={token}"
            ),
            Ct
        );

        Assert.Equal(HttpStatusCode.Unauthorized, header.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, query.StatusCode);
    }

    /// <summary>
    /// The default scheme hands every request under <c>/mcp</c> to the delegated scheme, by path
    /// (<c>ForwardDefaultSelector</c>). So nothing but the MCP endpoint may answer there: an
    /// action mapped under <c>/mcp</c>, or a route whose first segment is a parameter or a
    /// catch-all and so matches it, would be authenticated by the chat's token.
    /// </summary>
    [Fact]
    public void No_other_endpoint_has_a_route_that_can_match_a_path_under_mcp()
    {
        var others = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint =>
                endpoint
                    .Metadata.GetOrderedMetadata<IAuthorizeData>()
                    .All(data => data.Policy != Policies.Mcp)
            )
            .ToArray();

        Assert.NotEmpty(others);
        Assert.All(others, endpoint =>
        {
            // A route with no segment is the root only.
            if (endpoint.RoutePattern.PathSegments is [var first, ..])
            {
                var literal = Assert.IsType<RoutePatternLiteralPart>(Assert.Single(first.Parts));
                Assert.NotEqual("mcp", literal.Content.ToLowerInvariant());
            }
        });
    }

    [Fact]
    public async Task The_endpoint_requires_the_Mcp_policy_which_names_the_delegated_scheme_only()
    {
        var endpoints = factory
            .Services.GetRequiredService<EndpointDataSource>()
            .Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint =>
                endpoint.RoutePattern.RawText!.StartsWith(
                    McpServerTests.Path,
                    StringComparison.Ordinal
                )
            )
            .ToArray();
        var policies = factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var mcp = await policies.GetPolicyAsync(Policies.Mcp);
        var tenant = await policies.GetPolicyAsync(Policies.Tenant);

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, endpoint =>
        {
            Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
            Assert.Equal(
                [Policies.Mcp],
                endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy)
            );
            Assert.All(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(), data =>
                Assert.Null(data.AuthenticationSchemes)
            );
        });
        Assert.Equal([DelegatedTokens.Scheme], mcp!.AuthenticationSchemes);
        Assert.Equal(tenant!.Requirements, mcp.Requirements);
        // No other endpoint names the scheme, so the token works nowhere else.
        Assert.Empty(tenant.AuthenticationSchemes);
        Assert.DoesNotContain(
            factory
                .Services.GetRequiredService<EndpointDataSource>()
                .Endpoints.Except(endpoints)
                .SelectMany(endpoint => endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()),
            data =>
                data.Policy == Policies.Mcp
                || data.AuthenticationSchemes?.Contains(DelegatedTokens.Scheme) == true
        );
    }

    [Fact]
    public void Every_tool_but_the_catalog_requires_its_mcp_permission_a_data_permission_and_the_scope()
    {
        var tools = typeof(Program)
            .Assembly.GetTypes()
            .SelectMany(type =>
                type.GetMethods(
                    BindingFlags.Public
                        | BindingFlags.NonPublic
                        | BindingFlags.Instance
                        | BindingFlags.Static
                        | BindingFlags.DeclaredOnly
                )
            )
            .Where(method => method.IsDefined(typeof(McpServerToolAttribute)))
            .ToArray();
        var registered = factory
            .Services.GetRequiredService<IOptions<McpServerOptions>>()
            .Value.ToolCollection!.Select(tool => tool.ProtocolTool.Name)
            .Order();

        // Every tool method is registered, so the checks below cover what the server offers.
        Assert.Equal(
            tools.Select(tool => tool.GetCustomAttribute<McpServerToolAttribute>()!.Name).Order(),
            registered
        );
        Assert.Contains("list_establishments", registered);
        Assert.Contains("start_inspection", registered);
        Assert.Subset(
            registered.ToHashSet(),
            new HashSet<string>
            {
                "set_document_expiry",
                "set_action_item_status",
                "review_finding",
            }
        );
        // The one exception, by name: the catalog tool, which needs the scope only.
        var catalog = Assert.Single(tools, tool =>
            tool.GetCustomAttribute<McpServerToolAttribute>()!.Name == CapabilityTools.Name
        );
        Assert.All(tools.Except([catalog]), tool =>
        {
            var name = $"{tool.DeclaringType!.Name}.{tool.Name}";
            // On the method itself: an attribute on the class would be easy to miss in review.
            var permission = tool.GetCustomAttribute<RequirePermissionAttribute>()?.Code;
            Assert.True(permission is not null, $"{name} has no [RequirePermission(code)].");
            Assert.Contains(permission, Permissions.All);
            Assert.Equal(Permissions.Mcp.Area, Permissions.AreaOf(permission));

            var data = tool.GetCustomAttributes<HasPermissionAttribute>()
                .SelectMany(attribute => attribute.AnyOf)
                .ToArray();
            Assert.True(data.Length > 0, $"{name} has no [HasPermission] for the data it uses.");
            Assert.All(data, permission =>
            {
                Assert.Contains(permission, Permissions.All);
                Assert.NotEqual(Permissions.Mcp.Area, Permissions.AreaOf(permission));
            });

            Assert.Contains(tool.GetCustomAttributes<RequireScopeAttribute>(), attribute =>
                attribute.Scope == McpServerTests.Scope
            );
            Assert.False(
                tool.IsDefined(typeof(AllowAnonymousAttribute))
                    || tool.DeclaringType.IsDefined(typeof(AllowAnonymousAttribute)),
                $"{name} is anonymous."
            );
        });
    }

    [Fact]
    public async Task A_tool_without_an_authorization_attribute_stops_the_API_at_startup()
    {
        await using var host = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddMcpServer().WithTools<UnmarkedTools>()
            )
        );

        var error = Assert.Throws<InvalidOperationException>(() => host.Services);

        Assert.Contains(UnmarkedTools.Name, error.Message);
        Assert.DoesNotContain("list_establishments", error.Message);
    }

    [Fact]
    public void The_catalog_tool_requires_the_scope_only_and_can_reach_no_data()
    {
        var tool = typeof(CapabilityTools).GetMethod(nameof(CapabilityTools.DescribeCapabilities))!;

        Assert.Equal(
            [McpServerTests.Scope],
            tool.GetCustomAttributes<RequireScopeAttribute>().Select(attribute => attribute.Scope)
        );
        // No permission of its own to grant, so nothing more may hang on it.
        Assert.Empty(tool.GetCustomAttributes<RequirePermissionAttribute>());
        Assert.Empty(tool.GetCustomAttributes<HasPermissionAttribute>());
        Assert.False(tool.IsDefined(typeof(AllowAnonymousAttribute)));
        // It is handed the authorization services and the request, and nothing that reads the
        // tenant's data: no dispatcher, repository or database context.
        Assert.All(
            typeof(CapabilityTools)
                .GetConstructors()
                .Single()
                .GetParameters()
                .Concat(tool.GetParameters())
                .Select(parameter => parameter.ParameterType),
            type =>
                Assert.DoesNotContain(
                    type.Assembly.GetName().Name,
                    new[]
                    {
                        "Normetry.Application",
                        "Normetry.Infrastructure",
                        "Normetry.BuildingBlocks",
                        "Normetry.Domain",
                    }
                )
        );
        Assert.All(typeof(Capability).GetProperties(), property =>
            Assert.Contains(property.PropertyType, new[] { typeof(string), typeof(bool) })
        );
    }

    [Fact]
    public void The_dev_realm_has_no_mcp_scope_and_keeps_the_built_in_ones()
    {
        // /mcp accepts only the core's delegated token (ADR 018), so the identity provider has
        // nothing to offer for it. The realm file still defines client scopes, which stops
        // Keycloak from creating its built-in ones: the six the clients use stay spelled out.
        using var realm = JsonDocument.Parse(
            File.ReadAllText(
                System.IO.Path.Combine(AppContext.BaseDirectory, "keycloak", "normetry-realm.json")
            )
        );
        static string[] Scopes(JsonElement client, string list) =>
            [.. client.GetProperty(list).EnumerateArray().Select(scope => scope.GetString()!)];
        string[] builtIn = ["basic", "profile", "email", "roles", "web-origins", "acr"];
        var clients = realm
            .RootElement.GetProperty("clients")
            .EnumerateArray()
            .ToDictionary(client => client.GetProperty("clientId").GetString()!);

        Assert.Equal(
            builtIn.Order(),
            realm
                .RootElement.GetProperty("clientScopes")
                .EnumerateArray()
                .Select(scope => scope.GetProperty("name").GetString()!)
                .Order()
        );
        Assert.DoesNotContain(McpServerTests.Scope, realm.RootElement.GetRawText());
        // Listed, and the optional ones empty: a missing list would get the realm's defaults.
        // "basic" is the scope that puts sub in the token.
        Assert.All(new[] { "normetry-web", "normetry-dev" }, clientId =>
        {
            Assert.Equal(builtIn, Scopes(clients[clientId], "defaultClientScopes"));
            Assert.Empty(Scopes(clients[clientId], "optionalClientScopes"));
        });
        // No realm-wide default either, which a client without its own lists would inherit.
        Assert.False(realm.RootElement.TryGetProperty("defaultDefaultClientScopes", out _));
        Assert.False(realm.RootElement.TryGetProperty("defaultOptionalClientScopes", out _));
    }

    [Fact]
    public void The_logger_factory_is_the_one_that_keeps_the_SDKs_payload_logs_off()
    {
        var loggers = factory.Services.GetRequiredService<ILoggerFactory>();
        var lines = new List<LogLevel>();
        loggers.AddProvider(new LevelsProvider(lines));

        var sdk = loggers.CreateLogger("ModelContextProtocol.Server.McpServer");
        sdk.LogTrace("payload");
        sdk.LogDebug("kept");

        Assert.Equal("McpPayloadLogGuard", loggers.GetType().Name);
        Assert.False(sdk.IsEnabled(LogLevel.Trace));
        Assert.DoesNotContain(LogLevel.Trace, lines);
    }

    private sealed class LevelsProvider(List<LogLevel> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => lines.Add(logLevel);

        public void Dispose() { }
    }

    private static Task<HttpResponseMessage> PostAsync(
        HttpClient client,
        string query = "",
        string path = McpServerTests.Path
    )
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path + query)
        {
            Content = new StringContent(Initialize, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        return client.SendAsync(request, Ct);
    }

    [McpServerToolType]
    public sealed class UnmarkedTools
    {
        public const string Name = "forgotten_tool";

        [McpServerTool(Name = Name)]
        public static string Forgotten() => "";
    }
}
