using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Auditing;

namespace Normetry.Application.PendingActions.CancelPendingAction;

/// <summary>
/// The user turns down what the chat proposed. Only their own pending action that has not
/// expired: an expired one stays on record as expired. <paramref name="Id"/> is what the client
/// sent, so it is not the audit target: a row names the action only once the handler found the
/// caller's own, through the result or the scope's chat origin.
/// </summary>
public sealed record CancelPendingActionCommand(Guid Id)
    : ICommand<PendingActionResponse>,
        IAuditedCommand
{
    public AuditTarget? Target => new(AuditTargetKinds.PendingAction);

    Guid? IAuditedCommand.CreatedId(Result result) =>
        ((Result<PendingActionResponse>)result).Value.Id;
}
