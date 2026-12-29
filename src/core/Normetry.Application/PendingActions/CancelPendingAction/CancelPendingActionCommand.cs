using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.Domain.Auditing;

namespace Normetry.Application.PendingActions.CancelPendingAction;

/// <summary>
/// The user turns down what the chat proposed. Only their own pending action that has not
/// expired: an expired one stays on record as expired.
/// </summary>
public sealed record CancelPendingActionCommand(Guid Id)
    : ICommand<PendingActionResponse>,
        IAuditedCommand
{
    public AuditTarget? Target => new(AuditTargetKinds.PendingAction, Id);
}
