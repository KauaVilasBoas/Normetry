using Normetry.BuildingBlocks.Cqrs;

namespace Normetry.Application.PendingActions.GetPendingAction;

/// <summary>One of the caller's own pending actions, with the command a confirmation runs.</summary>
public sealed record GetPendingActionQuery(Guid Id) : IQuery<FoundPendingAction>;

/// <summary><paramref name="Command"/> is built from the stored row (<see cref="ProposedActions"/>).</summary>
public sealed record FoundPendingAction(PendingActionResponse Action, object Command);
