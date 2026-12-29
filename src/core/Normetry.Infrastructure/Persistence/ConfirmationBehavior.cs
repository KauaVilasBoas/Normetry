using Microsoft.Extensions.DependencyInjection;
using Normetry.Application.Abstractions;
using Normetry.Application.Auditing;
using Normetry.Application.Identity;
using Normetry.Application.PendingActions;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;

namespace Normetry.Infrastructure.Persistence;

/// <summary>
/// The pending action the scope is confirming and the command that confirmation dispatches.
/// Empty for every other request.
/// </summary>
internal sealed class PendingConfirmation : IPendingConfirmation
{
    public Guid Id { get; private set; }

    public object? Command { get; private set; }

    public void Arm(Guid pendingActionId, object command) =>
        (Id, Command) = (pendingActionId, command);
}

/// <summary>
/// The confirmation of a chat proposal (ADR 018), as a step inside the confirmed command's own
/// transaction: it is registered after <see cref="TransactionBehavior{TRequest, TResult}"/>, and
/// does nothing for any request but the one command instance <see cref="PendingConfirmation"/>
/// holds. For that one it locks the pending action, checks it again (the caller's own, still
/// pending, not expired, the action's and the tool's permissions still held, and the command still the one the
/// stored row stands for), makes the scope's audit rows chat rows, runs the command, and marks
/// the pending action confirmed only when the command succeeded. One transaction, one row lock:
/// the command and the mark commit together or not at all, a second confirmation waits for the
/// lock and is refused, and a refusal, the command's or this step's, rolls back and leaves the
/// command's audit row with the channel <c>chat</c>.
/// </summary>
internal sealed class ConfirmationBehavior<TRequest, TResult>(
    PendingConfirmation confirmation,
    IServiceProvider services,
    TimeProvider clock
) : IPipelineBehavior<TRequest, TResult>
    where TRequest : IRequest<TResult>
    where TResult : Result, IFailureFactory<TResult>
{
    public async Task<TResult> HandleAsync(
        TRequest request,
        Func<Task<TResult>> next,
        CancellationToken cancellationToken
    )
    {
        if (!ReferenceEquals(confirmation.Command, request))
        {
            return await next();
        }
        var user = services.GetRequiredService<ICurrentUser>().Sub;
        var action = await services
            .GetRequiredService<IPendingActionRepository>()
            .GetForUpdateAsync(confirmation.Id, user, cancellationToken);
        if (action is null)
        {
            return TResult.Failure(PendingActionErrors.NotFound);
        }
        // From here on the attempt is on record as the chat's, whatever its outcome.
        services.GetRequiredService<IChatAuditOrigin>().InChat(action.ConversationId, action.Id);
        var now = clock.GetUtcNow();
        if (PendingActionErrors.Undecidable(action, now) is { } undecidable)
        {
            return TResult.Failure(undecidable);
        }
        var kind = ProposedActions.Of(action.Action);
        // Lumen's cached answer, which a profile or assignment change drops: the permissions are
        // the ones of this moment, not of the proposal's. Both, as for the proposal: taking the
        // chat's actions from a profile stops what the chat already proposed.
        var permissions = await services
            .GetRequiredService<IProfileRepository>()
            .GetPermissionsAsync(user, cancellationToken);
        foreach (var permission in new[] { kind.Permission, kind.ToolPermission })
        {
            if (!permissions.Contains(permission))
            {
                return TResult.Failure(PendingActionErrors.PermissionDenied(permission));
            }
        }
        // Commands are records: equal means the same type with the same stored arguments.
        if (!kind.Command(action).Equals(request))
        {
            throw new InvalidOperationException(
                "The command is not the one the pending action stands for."
            );
        }

        var result = await next();
        if (result.IsSuccess)
        {
            action.Confirm(now, (request as IAuditedCommand)?.CreatedId(result));
        }
        return result;
    }
}
