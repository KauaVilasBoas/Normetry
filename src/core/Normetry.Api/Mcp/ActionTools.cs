using System.ComponentModel;
using System.Text.Json;
using Lumen.Authorization.AspNetCore;
using Lumen.Mcp;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Normetry.Api.Auth;
using Normetry.Application.PendingActions;
using Normetry.Application.PendingActions.ListActionCandidates;
using Normetry.Application.PendingActions.ProposePendingAction;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.Domain.Identity;
using Normetry.Domain.PendingActions;

namespace Normetry.Api.Mcp;

/// <summary>
/// The write tools that act on one record (ADR 019). Like <see cref="InspectionTools"/>, none
/// dispatches its action's command: each stores a pending action the user confirms (ADR 018).
/// Called without its target, a tool stores nothing and answers the establishment's candidates
/// (ids and titles) under <c>needsTarget</c>; called with it, the core accepts the id only when
/// it is one of those candidates. The establishment and the conversation are the token's, and a
/// finding's or an action item's inspection is resolved by the core, never an argument. The
/// parameters declare each tool's schema; the values are read from the call's own arguments
/// (<see cref="ProposedActions"/> validates them), which also tells a missing argument from a
/// null one. Every parameter has a default so that a missing one reaches that validation and is
/// answered with the <c>validation</c> code, not with the SDK's binding error.
/// </summary>
[McpServerToolType]
internal sealed class ActionTools(
    IDispatcher dispatcher,
    TokenEstablishment establishment,
    TokenConversation conversation
)
{
    private const string TwoCalls =
        "Nothing changes yet: the user sees a confirmation card and decides. Call it first "
        + "without the id to get the candidates (id and title), then again with one of those ids.";

    [McpServerTool(
        Name = PendingActionKinds.SetDocumentExpiry,
        Title = "Set a document's expiry date",
        ReadOnly = false,
        Destructive = false,
        Idempotent = false,
        OpenWorld = false
    )]
    [Description(
        "Proposes setting or clearing the expiry date of a document of the establishment of the "
            + "conversation. "
            + TwoCalls
            + " Use it only when the user asks to set, change or remove a document's expiry date."
    )]
    [RequirePermission(Permissions.Mcp.SetDocumentExpiry)]
    [HasPermission(Permissions.Documents.Upload)]
    [RequireScope(McpSetup.ToolsScope)]
    public Task<object> SetDocumentExpiry(
        RequestContext<CallToolRequestParams> context,
        [Description("The new last valid day as YYYY-MM-DD, or null to clear the date. Required.")]
            string? expiresOn = null,
        [Description("One of the candidate ids. Leave it out to get the candidates.")]
            string? documentId = null,
        CancellationToken cancellationToken = default
    ) => ProposeAsync(PendingActionKinds.SetDocumentExpiry, context, cancellationToken);

    [McpServerTool(
        Name = PendingActionKinds.SetActionItemStatus,
        Title = "Mark an action item done or reopen it",
        ReadOnly = false,
        Destructive = false,
        Idempotent = false,
        OpenWorld = false
    )]
    [Description(
        "Proposes marking an action item of the establishment's latest completed inspection done, "
            + "or reopening it. "
            + TwoCalls
            + " Use it only when the user asks to mark an action done or to reopen one."
    )]
    [RequirePermission(Permissions.Mcp.SetActionItemStatus)]
    [HasPermission(Permissions.Inspections.Review)]
    [RequireScope(McpSetup.ToolsScope)]
    public Task<object> SetActionItemStatus(
        RequestContext<CallToolRequestParams> context,
        [Description("true to mark the action done, false to reopen it. Required.")]
            bool? done = null,
        [Description("One of the candidate ids. Leave it out to get the candidates.")]
            string? actionItemId = null,
        CancellationToken cancellationToken = default
    ) => ProposeAsync(PendingActionKinds.SetActionItemStatus, context, cancellationToken);

    [McpServerTool(
        Name = PendingActionKinds.ReviewFinding,
        Title = "Accept or reject a finding",
        ReadOnly = false,
        Destructive = false,
        Idempotent = false,
        OpenWorld = false
    )]
    [Description(
        "Proposes accepting or rejecting a finding of the establishment's latest completed "
            + "inspection. A rejection needs the reason the user gave. "
            + TwoCalls
            + " Use it only when the user asks to accept or reject a finding."
    )]
    [RequirePermission(Permissions.Mcp.ReviewFinding)]
    [HasPermission(Permissions.Inspections.Review)]
    [RequireScope(McpSetup.ToolsScope)]
    public Task<object> ReviewFinding(
        RequestContext<CallToolRequestParams> context,
        [Description("accept or reject. Required.")] string? decision = null,
        [Description(
            "The user's reason for a rejection, at most 1000 characters. Required to reject."
        )]
            string? note = null,
        [Description("One of the candidate ids. Leave it out to get the candidates.")]
            string? findingId = null,
        CancellationToken cancellationToken = default
    ) => ProposeAsync(PendingActionKinds.ReviewFinding, context, cancellationToken);

    /// <summary>
    /// The candidates when the call names no target, otherwise the stored proposal. Either way
    /// the other arguments are validated first, and a failed result is the tool's error.
    /// </summary>
    private async Task<object> ProposeAsync(
        string action,
        RequestContext<CallToolRequestParams> context,
        CancellationToken cancellationToken
    )
    {
        IReadOnlyDictionary<string, JsonElement> arguments = new Dictionary<string, JsonElement>(
            context.Params?.Arguments ?? new Dictionary<string, JsonElement>()
        );
        var target = ProposedActions.Of(action).Target!.Argument;
        return arguments.TryGetValue(target, out var id) && id.ValueKind != JsonValueKind.Null
            ? (
                await dispatcher.SendAsync(
                    new ProposePendingActionCommand(
                        action,
                        establishment.Id,
                        conversation.Id,
                        arguments
                    ),
                    cancellationToken
                )
            ).ValueOrError()
            : (
                await dispatcher.QueryAsync(
                    new ListActionCandidatesQuery(action, establishment.Id, arguments),
                    cancellationToken
                )
            ).ValueOrError();
    }
}
