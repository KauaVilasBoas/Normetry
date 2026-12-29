using Normetry.BuildingBlocks.Cqrs;

namespace Normetry.Application.PendingActions.ListPendingActions;

/// <summary>
/// The caller's own pending actions of one conversation, oldest first, each with its status now:
/// what a reopened chat shows on its cards.
/// </summary>
public sealed record ListPendingActionsQuery(Guid ConversationId)
    : IQuery<IReadOnlyList<PendingActionResponse>>;
