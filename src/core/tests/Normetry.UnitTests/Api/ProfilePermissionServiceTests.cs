using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Normetry.Api.Mcp;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Identity;
using Xunit;

namespace Normetry.UnitTests.Api;

/// <summary>
/// Lumen asks about a user id and a scope it read from the request itself. The service answers
/// only for the request's own caller in the token's tenant, and loads nothing for anyone else.
/// </summary>
public sealed class ProfilePermissionServiceTests
{
    private static readonly Guid Caller = Guid.NewGuid();
    private static readonly Guid Tenant = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_requests_caller_in_the_tokens_tenant_gets_their_permissions()
    {
        var (service, dispatcher) = Service(Caller.ToString());

        var permissions = await service.GetPermissionsAsync(Caller, Tenant, Ct);

        Assert.Equal([Permissions.Mcp.ListEstablishments], permissions);
        Assert.True(
            await service.HasPermissionAsync(Caller, Permissions.Mcp.ListEstablishments, Tenant, Ct)
        );
        Assert.False(
            await service.HasPermissionAsync(Caller, Permissions.Establishments.Read, Tenant, Ct)
        );
        // One load for the three questions of this request.
        Assert.Equal(1, dispatcher.Queries);
    }

    [Fact]
    public async Task Another_user_another_tenant_or_no_tenant_gets_nothing_and_loads_nothing()
    {
        var (service, dispatcher) = Service(Caller.ToString());

        Assert.Empty(await service.GetPermissionsAsync(Guid.NewGuid(), Tenant, Ct));
        Assert.Empty(await service.GetPermissionsAsync(Caller, Guid.NewGuid(), Ct));
        Assert.Empty(await service.GetPermissionsAsync(Caller, null, Ct));
        Assert.False(
            await service.HasPermissionAsync(
                Guid.NewGuid(),
                Permissions.Mcp.ListEstablishments,
                Tenant,
                Ct
            )
        );
        Assert.Equal(0, dispatcher.Queries);
    }

    [Theory]
    [InlineData("bistro.owner")]
    [InlineData("")]
    public async Task A_sub_that_is_no_UUID_gets_nothing(string sub)
    {
        var (service, dispatcher) = Service(sub);

        Assert.Empty(await service.GetPermissionsAsync(Caller, Tenant, Ct));
        Assert.Empty(await service.GetPermissionsAsync(Guid.Empty, Tenant, Ct));
        Assert.Equal(0, dispatcher.Queries);
    }

    [Fact]
    public async Task Outside_a_request_nobody_gets_anything()
    {
        var dispatcher = new CountingDispatcher();
        var service = new ProfilePermissionService(
            new HttpContextAccessor { HttpContext = null },
            new RequestPermissions(dispatcher)
        );

        Assert.Empty(await service.GetPermissionsAsync(Caller, Tenant, Ct));
        Assert.Equal(0, dispatcher.Queries);
    }

    /// <summary>A request whose validated principal is <paramref name="sub"/> in <see cref="Tenant"/>.</summary>
    private static (ProfilePermissionService, CountingDispatcher) Service(string sub)
    {
        var dispatcher = new CountingDispatcher();
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [new Claim("sub", sub), new Claim("tenant_id", Tenant.ToString())],
                    "Bearer"
                )
            ),
        };
        return (
            new ProfilePermissionService(
                new HttpContextAccessor { HttpContext = http },
                new RequestPermissions(dispatcher)
            ),
            dispatcher
        );
    }

    /// <summary>Answers the one query the service sends and counts it.</summary>
    private sealed class CountingDispatcher : IDispatcher
    {
        public int Queries { get; private set; }

        public Task<Result<TValue>> QueryAsync<TValue>(
            IQuery<TValue> query,
            CancellationToken cancellationToken
        )
        {
            Queries++;
            IReadOnlyList<string> granted = [Permissions.Mcp.ListEstablishments];
            return Task.FromResult(Result<TValue>.Success((TValue)granted));
        }

        public Task<Result> SendAsync(ICommand command, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<TValue>> SendAsync<TValue>(
            ICommand<TValue> command,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();
    }
}
