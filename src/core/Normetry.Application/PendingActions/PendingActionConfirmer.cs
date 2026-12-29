using Normetry.Application.Inspections.StartInspection;
using Normetry.Application.PendingActions.GetPendingAction;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;

namespace Normetry.Application.PendingActions;

/// <summary>
/// Confirms a pending action for the request's user: reads it (another user's or tenant's is not
/// found), then dispatches the command it stands for, the one the screen's button dispatches,
/// tied to the confirmation (<see cref="IPendingConfirmation"/>). So the command goes through the
/// whole pipeline as itself: its transaction, its refusals, its audit row. A refusal changes
/// nothing and comes back as it is; the pending action stays pending.
/// </summary>
public sealed class PendingActionConfirmer(
    IDispatcher dispatcher,
    IPendingConfirmation confirmation
)
{
    public async Task<Result<PendingActionResponse>> ConfirmAsync(
        Guid id,
        CancellationToken cancellationToken
    )
    {
        var found = await dispatcher.QueryAsync(new GetPendingActionQuery(id), cancellationToken);
        if (!found.IsSuccess)
        {
            return found.Error;
        }
        var command = found.Value.Command;
        confirmation.Arm(id, command);
        Result outcome = command switch
        {
            StartInspectionCommand start => await dispatcher.SendAsync(start, cancellationToken),
            _ => throw new InvalidOperationException($"No dispatch for {command.GetType().Name}."),
        };
        if (!outcome.IsSuccess)
        {
            return outcome.Error;
        }
        var confirmed = await dispatcher.QueryAsync(
            new GetPendingActionQuery(id),
            cancellationToken
        );
        return confirmed.IsSuccess ? confirmed.Value.Action : confirmed.Error;
    }
}
