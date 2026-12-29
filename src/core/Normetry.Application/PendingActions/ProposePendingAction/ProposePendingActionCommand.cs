using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Auditing;

namespace Normetry.Application.PendingActions.ProposePendingAction;

/// <summary>
/// What a write tool of the MCP server does instead of its action (ADR 018): stores a pending
/// action for the caller and returns it. Nothing else changes until that user confirms it. The
/// establishment and the conversation are the delegated token's, <paramref name="Action"/> one of
/// <c>PendingActionKinds</c>. Refused over the user's cap of pending ones.
/// </summary>
public sealed record ProposePendingActionCommand(
    string Action,
    Guid EstablishmentId,
    Guid ConversationId
) : ICommand<PendingActionResponse>, IAuditedCommand
{
    public AuditTarget? Target => new(AuditTargetKinds.PendingAction);

    Guid? IAuditedCommand.CreatedId(Result result) =>
        ((Result<PendingActionResponse>)result).Value.Id;
}
