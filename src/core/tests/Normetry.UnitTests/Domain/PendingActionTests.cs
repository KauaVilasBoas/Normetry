using Normetry.Domain.PendingActions;
using Xunit;

namespace Normetry.UnitTests.Domain;

public sealed class PendingActionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private static PendingAction Proposed(string action = PendingActionKinds.StartInspection) =>
        PendingAction.Propose(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "sub-1",
            Guid.NewGuid(),
            Guid.NewGuid(),
            action,
            PendingAction.NoArguments,
            Now,
            Lifetime
        );

    [Fact]
    public void A_proposal_is_pending_until_its_lifetime_is_over()
    {
        var action = Proposed();

        Assert.Equal(
            (PendingActionStatus.Pending, Now + Lifetime, null, null, "{}"),
            (action.Status, action.ExpiresAt, action.DecidedAt, action.ResultId, action.Arguments)
        );
        Assert.False(action.IsExpiredAt(Now + Lifetime - TimeSpan.FromTicks(1)));
        Assert.True(action.IsExpiredAt(Now + Lifetime));
    }

    [Fact]
    public void Only_a_known_action_is_proposed()
    {
        Assert.Throws<ArgumentException>(() => Proposed("delete_everything"));
    }

    [Fact]
    public void A_confirmation_keeps_what_the_command_created()
    {
        var action = Proposed();
        var created = Guid.NewGuid();

        action.Confirm(Now.AddMinutes(1), created);

        Assert.Equal(
            (PendingActionStatus.Confirmed, Now.AddMinutes(1), created),
            (action.Status, action.DecidedAt, action.ResultId)
        );
        // Decided once: not expired later, and never decided again.
        Assert.False(action.IsExpiredAt(Now.AddDays(1)));
        Assert.Throws<InvalidOperationException>(() => action.Cancel(Now.AddMinutes(2)));
        Assert.Throws<InvalidOperationException>(() => action.Confirm(Now.AddMinutes(2), null));
    }

    [Fact]
    public void A_cancellation_has_no_result()
    {
        var action = Proposed();

        action.Cancel(Now);

        Assert.Equal((PendingActionStatus.Cancelled, null), (action.Status, action.ResultId));
        Assert.Throws<InvalidOperationException>(() => action.Confirm(Now, Guid.NewGuid()));
    }

    [Fact]
    public void An_expired_proposal_is_neither_confirmed_nor_cancelled()
    {
        var action = Proposed();

        Assert.Throws<InvalidOperationException>(() => action.Confirm(Now + Lifetime, null));
        Assert.Throws<InvalidOperationException>(() => action.Cancel(Now + Lifetime));
        Assert.Equal(PendingActionStatus.Pending, action.Status);
    }
}
