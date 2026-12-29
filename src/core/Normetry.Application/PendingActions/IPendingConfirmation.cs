namespace Normetry.Application.PendingActions;

/// <summary>
/// Ties the scope's next dispatch of <c>command</c> to the confirmation of one pending action:
/// inside that command's own transaction the row is locked and checked again, the command runs
/// under the audit channel <c>chat</c>, and the row is marked confirmed only when it succeeded
/// (the confirmation step in Infrastructure, ADR 018). Only <see cref="PendingActionConfirmer"/>
/// calls it.
/// </summary>
public interface IPendingConfirmation
{
    void Arm(Guid pendingActionId, object command);
}
