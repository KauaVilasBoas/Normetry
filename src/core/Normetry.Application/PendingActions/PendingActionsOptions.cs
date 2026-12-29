namespace Normetry.Application.PendingActions;

/// <summary>The <c>PendingActions</c> settings, validated when the API starts.</summary>
public sealed class PendingActionsOptions
{
    public const string Section = "PendingActions";

    /// <summary>How long a user has to confirm or cancel what the chat proposed.</summary>
    public TimeSpan Lifetime { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>The most proposals one user may have pending (and not expired) at once.</summary>
    public int MaxPendingPerUser { get; init; } = 5;

    public void Validate()
    {
        if (Lifetime <= TimeSpan.Zero)
        {
            throw new InvalidOperationException($"{Section}:{nameof(Lifetime)} must be positive.");
        }
        if (MaxPendingPerUser < 1)
        {
            throw new InvalidOperationException(
                $"{Section}:{nameof(MaxPendingPerUser)} must be at least 1."
            );
        }
    }
}
