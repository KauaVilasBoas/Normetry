using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Normetry.Application.PendingActions;
using Xunit;

namespace Normetry.IntegrationTests.PendingActions;

/// <summary>The pending action settings are validated at startup: a bad one stops the API.</summary>
public sealed class PendingActionConfigurationTests
{
    [Fact]
    public void The_shipped_settings_give_ten_minutes_and_five_pending_per_user()
    {
        using var factory = new ApiFactory();

        var options = factory.Services.GetRequiredService<PendingActionsOptions>();

        Assert.Equal((TimeSpan.FromMinutes(10), 5), (options.Lifetime, options.MaxPendingPerUser));
    }

    [Theory]
    [InlineData("PendingActions:Lifetime", "00:00:00")]
    [InlineData("PendingActions:MaxPendingPerUser", "0")]
    public void The_API_refuses_to_start_on_an_invalid_pending_action_setting(
        string key,
        string value
    )
    {
        using var factory = new ApiFactory().WithWebHostBuilder(host =>
            host.UseSetting(key, value)
        );

        var error = Assert.Throws<InvalidOperationException>(() => factory.Services);

        Assert.Contains(key, error.Message);
    }
}
