using Normetry.Application.PendingActions;

namespace Normetry.Api.PendingActions;

internal static class PendingActionsSetup
{
    /// <summary>
    /// The <c>PendingActions</c> settings, validated now: the API refuses to start on a lifetime
    /// that is not positive or a cap below 1. Also the confirmation of
    /// <see cref="PendingActionsController"/>.
    /// </summary>
    public static WebApplicationBuilder AddPendingActions(this WebApplicationBuilder builder)
    {
        builder.BindValidated<PendingActionsOptions>(PendingActionsOptions.Section, options =>
            options.Validate()
        );
        builder.Services.AddScoped<PendingActionConfirmer>();
        return builder;
    }
}
