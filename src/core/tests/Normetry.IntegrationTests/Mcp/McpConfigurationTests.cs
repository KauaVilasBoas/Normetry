using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Lumen.Authorization.AspNetCore;
using Lumen.Mcp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using Normetry.Api.Auth;
using Normetry.Domain.Identity;
using Xunit;

namespace Normetry.IntegrationTests.Mcp;

/// <summary>
/// How <c>/mcp</c> is protected before any permission is read: the endpoint's policy, what every
/// tool must declare and the startup check. No database is needed.
/// </summary>
public sealed class McpConfigurationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private const string Initialize = """
        {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_a_token_the_endpoint_answers_401_and_without_a_tenant_403()
    {
        using var anonymous = factory.CreateClient(accessToken: null);
        using var withoutTenant = factory.CreateClient(
            ApiFactory.CreateToken(token =>
            {
                token.Claims.Remove("tenant_id");
                token.Claims["scope"] = McpServerTests.Scope;
            })
        );

        using var unauthorized = await PostAsync(anonymous);
        using var forbidden = await PostAsync(withoutTenant);

        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public void The_endpoint_requires_the_Tenant_policy()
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

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, endpoint =>
        {
            Assert.Null(endpoint.Metadata.GetMetadata<IAllowAnonymous>());
            Assert.Contains(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(), data =>
                data.Policy == Policies.Tenant
            );
        });
    }

    [Fact]
    public void Every_tool_requires_its_mcp_permission_a_data_permission_and_the_scope()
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
        Assert.All(tools, tool =>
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
    public void The_dev_realm_offers_the_scope_to_normetry_dev_only_and_only_when_asked()
    {
        // Until #222 this is what keeps the web app's tokens away from the tools: the server
        // accepts any accepted client's token that carries the scope.
        using var realm = JsonDocument.Parse(
            File.ReadAllText(
                System.IO.Path.Combine(AppContext.BaseDirectory, "keycloak", "normetry-realm.json")
            )
        );
        static string[] Scopes(JsonElement client, string list) =>
            client.TryGetProperty(list, out var scopes)
                ? [.. scopes.EnumerateArray().Select(scope => scope.GetString()!)]
                : [];
        var clients = realm
            .RootElement.GetProperty("clients")
            .EnumerateArray()
            .ToDictionary(client => client.GetProperty("clientId").GetString()!);

        Assert.Contains(realm.RootElement.GetProperty("clientScopes").EnumerateArray(), scope =>
            scope.GetProperty("name").GetString() == McpServerTests.Scope
        );
        Assert.Equal(
            [McpServerTests.Scope],
            Scopes(clients["normetry-dev"], "optionalClientScopes")
        );
        // Listed, and empty: a missing list would get the realm's defaults.
        Assert.True(clients["normetry-web"].TryGetProperty("optionalClientScopes", out _));
        Assert.True(clients["normetry-web"].TryGetProperty("defaultClientScopes", out _));
        Assert.All(clients, client =>
        {
            Assert.DoesNotContain(
                McpServerTests.Scope,
                Scopes(client.Value, "defaultClientScopes")
            );
            if (client.Key != "normetry-dev")
            {
                Assert.DoesNotContain(
                    McpServerTests.Scope,
                    Scopes(client.Value, "optionalClientScopes")
                );
            }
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

    private static Task<HttpResponseMessage> PostAsync(HttpClient client)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, McpServerTests.Path)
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
