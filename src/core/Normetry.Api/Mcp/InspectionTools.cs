using System.ComponentModel;
using Lumen.Authorization.AspNetCore;
using Lumen.Mcp;
using ModelContextProtocol.Server;
using Normetry.Api.Auth;
using Normetry.Application.PendingActions;
using Normetry.Application.PendingActions.ProposePendingAction;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.Domain.Identity;
using Normetry.Domain.PendingActions;

namespace Normetry.Api.Mcp;

/// <summary>
/// The first tool that writes, and what it writes is a proposal (ADR 018). It never dispatches
/// the action's command: it stores a pending action for the token's user, establishment and
/// conversation and returns its id. The inspection starts only when that user confirms it with their
/// own sign-in, at <c>POST /pending-actions/{id}/confirm</c>, which no delegated token reaches.
/// Its data permission is the action's own (<c>inspections.run</c>), checked here and again at
/// the confirmation.
/// </summary>
[McpServerToolType]
internal sealed class InspectionTools(
    IDispatcher dispatcher,
    TokenEstablishment establishment,
    TokenConversation conversation
)
{
    [McpServerTool(
        Name = PendingActionKinds.StartInspection,
        Title = "Start a simulated inspection",
        ReadOnly = false,
        Destructive = false,
        Idempotent = false,
        OpenWorld = false
    )]
    [Description(
        "Proposes a simulated inspection of the establishment of the conversation against its "
            + "regulation. Nothing starts yet: the user sees a confirmation card and decides. "
            + "Use it only when the user asks to start, run or redo an inspection."
    )]
    [RequirePermission(Permissions.Mcp.StartInspection)]
    [HasPermission(Permissions.Inspections.Run)]
    [RequireScope(McpSetup.ToolsScope)]
    public async Task<ProposedAction> StartInspection(CancellationToken cancellationToken) =>
        (
            await dispatcher.SendAsync(
                new ProposePendingActionCommand(
                    PendingActionKinds.StartInspection,
                    establishment.Id,
                    conversation.Id
                ),
                cancellationToken
            )
        )
            .ValueOrError()
            .ToProposed();
}
