using System.Text.Json;
using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Auditing;

namespace Normetry.Application.PendingActions.ProposePendingAction;

/// <summary>
/// What a write tool of the MCP server does instead of its action (ADR 018): stores a pending
/// action for the caller and returns it. Nothing else changes until that user confirms it. The
/// establishment and the conversation are the delegated token's, <paramref name="Action"/> one of
/// <c>PendingActionKinds</c>. <paramref name="Arguments"/> is what the tool was called with, by
/// argument name: the handler validates it and accepts a target only when it is one of the
/// establishment's own records (<see cref="ProposedActions"/>). Refused over the user's cap of
/// pending ones.
/// </summary>
public sealed record ProposePendingActionCommand(
    string Action,
    Guid EstablishmentId,
    Guid ConversationId,
    IReadOnlyDictionary<string, JsonElement>? Arguments = null
) : ICommand<PendingActionResponse>, IAuditedCommand
{
    public AuditTarget? Target => new(AuditTargetKinds.PendingAction);

    Guid? IAuditedCommand.CreatedId(Result result) =>
        ((Result<PendingActionResponse>)result).Value.Id;
}
