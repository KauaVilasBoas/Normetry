using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using Normetry.Api.Auth;
using Normetry.Api.RateLimiting;
using Normetry.Application.PendingActions;
using Normetry.Application.PendingActions.CancelPendingAction;
using Normetry.Application.PendingActions.GetPendingAction;
using Normetry.Application.PendingActions.ListPendingActions;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.BuildingBlocks.Time;
using Normetry.Domain.Identity;

namespace Normetry.Api.PendingActions;

/// <summary>
/// What the chat proposed to the caller, and the caller's decision (ADR 018). Only the user's own
/// sign-in reaches these: the chat's delegated token is a 401 here, so no model can confirm. The
/// actions need <c>chat.ask</c>; a confirmation also needs the proposed action's own permission,
/// checked when it runs. Another user's or tenant's id answers 404 <c>pending_action.not_found</c>.
/// </summary>
[ApiController]
[Route("pending-actions")]
public sealed class PendingActionsController(
    IDispatcher dispatcher,
    PendingActionConfirmer confirmer,
    InspectionStartLimiter starts,
    TimeProvider clock
) : ControllerBase
{
    /// <summary>The caller's proposals of one conversation, oldest first, with their status now.</summary>
    [HttpGet]
    [HasPermission(Permissions.Chat.Ask)]
    public async Task<IActionResult> List(
        [FromQuery, BindRequired] Guid conversationId,
        CancellationToken cancellationToken
    )
    {
        var result = await dispatcher.QueryAsync(
            new ListPendingActionsQuery(conversationId),
            cancellationToken
        );
        return result.IsSuccess ? Ok(result.Value) : result.ToActionResult();
    }

    /// <summary>
    /// Runs the proposed action as its screen would, once, and answers the pending action with
    /// its <c>result</c>. 409 <c>pending_action.already_decided</c> or
    /// <c>pending_action.expired</c>, 403 <c>permission.denied</c> when the caller no longer
    /// holds the action's permission or its tool's, or the action's own refusal, after which it
    /// is still pending: for an inspection 409 <c>inspection_running</c>,
    /// <c>no_indexed_documents</c>, <c>inspection_capacity</c> and 429 <c>inspection_quota</c>
    /// with <c>Retry-After</c>; for a document's expiry 404 <c>document.not_found</c>; for an
    /// action item or a finding 404 <c>action_item.not_found</c> or <c>finding.not_found</c> and
    /// 409 <c>inspection_not_completed</c>.
    /// </summary>
    [HttpPost("{id:guid}/confirm")]
    [HasPermission(Permissions.Chat.Ask)]
    [EnableRateLimiting(RateLimitPolicies.Confirm)]
    public async Task<IActionResult> Confirm(Guid id, CancellationToken cancellationToken)
    {
        // Read first: which action it is decides whether the confirmation also spends one of the
        // starts the button's limit allows. An id the caller cannot see spends nothing.
        var found = await dispatcher.QueryAsync(new GetPendingActionQuery(id), cancellationToken);
        if (!found.IsSuccess)
        {
            return found.ToActionResult();
        }
        if (
            ProposedActions.Of(found.Value.Action.Action).SpendsInspectionStart
            && !starts.TryAcquire(User, out var retryAfter)
        )
        {
            if (retryAfter is { } wait)
            {
                Response.SetRetryAfter(wait);
            }
            return Result.Failure(RateLimitingSetup.RateLimited).ToActionResult();
        }
        var result = await confirmer.ConfirmAsync(id, cancellationToken);
        if (result.IsSuccess)
        {
            return Ok(result.Value);
        }
        if (result.Error.Type == ErrorType.RateLimited)
        {
            var now = clock.GetUtcNow();
            Response.SetRetryAfter(now.NextUtcMidnight() - now);
        }
        return result.ToActionResult();
    }

    /// <summary>
    /// Turns the proposal down; nothing runs. 409 <c>pending_action.already_decided</c> or
    /// <c>pending_action.expired</c>. Like a confirmation, it reads the action first: an id the
    /// caller cannot see is a 404 before any command, so it leaves no audit row.
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    [HasPermission(Permissions.Chat.Ask)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken cancellationToken)
    {
        var found = await dispatcher.QueryAsync(new GetPendingActionQuery(id), cancellationToken);
        if (!found.IsSuccess)
        {
            return found.ToActionResult();
        }
        var result = await dispatcher.SendAsync(
            new CancelPendingActionCommand(id),
            cancellationToken
        );
        return result.IsSuccess ? Ok(result.Value) : result.ToActionResult();
    }
}
