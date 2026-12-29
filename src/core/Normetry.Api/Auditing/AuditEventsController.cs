using Microsoft.AspNetCore.Mvc;
using Normetry.Api.Auth;
using Normetry.Application.Auditing.ListAuditEvents;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.Domain.Identity;

namespace Normetry.Api.Auditing;

[ApiController]
[Route("audit-events")]
public sealed class AuditEventsController(IDispatcher dispatcher) : ControllerBase
{
    /// <summary>
    /// The tenant's audit trail, newest first (ADR 017). <c>userId</c> is the actor's <c>sub</c>,
    /// <c>from</c> is inclusive and <c>to</c> exclusive, <c>before</c> is the <c>next</c> of the
    /// previous page and <c>limit</c> is 1 to 100.
    /// </summary>
    [HttpGet]
    [HasPermission(Permissions.Audit.Read)]
    public async Task<IActionResult> List(
        CancellationToken cancellationToken,
        [FromQuery] string? userId = null,
        // "action" alone would bind the route's action name.
        [FromQuery(Name = "action")] string? actionName = null,
        [FromQuery] string? channel = null,
        [FromQuery] DateTimeOffset? from = null,
        [FromQuery] DateTimeOffset? to = null,
        [FromQuery] string? before = null,
        [FromQuery] int limit = ListAuditEventsQuery.DefaultLimit
    )
    {
        var result = await dispatcher.QueryAsync(
            new ListAuditEventsQuery(userId, actionName, channel, from, to, before, limit),
            cancellationToken
        );
        return result.IsSuccess ? Ok(result.Value) : result.ToActionResult();
    }
}
