using System.ComponentModel;
using Lumen.Authorization.AspNetCore;
using Lumen.Mcp;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Normetry.Api.Auth;
using Normetry.Application.Establishments;
using Normetry.Application.Establishments.ListEstablishments;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Identity;

namespace Normetry.Api.Mcp;

/// <summary>
/// Every tool carries three attributes, and all must pass: its own <c>mcp.*</c> permission, the
/// permission of the data it reads (or of the action it proposes) and the <c>mcp:tools</c> scope. A caller who fails one does
/// not see the tool, and a direct call is refused before the method runs.
/// </summary>
[McpServerToolType]
internal sealed class EstablishmentTools(IDispatcher dispatcher)
{
    [McpServerTool(
        Name = "list_establishments",
        Title = "List establishments",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false
    )]
    [Description(
        "Lists the establishments of the user's organization: id, name, type and jurisdiction "
            + "(US, EU or BR), ordered by name."
    )]
    [RequirePermission(Permissions.Mcp.ListEstablishments)]
    [HasPermission(Permissions.Establishments.Read)]
    [RequireScope(McpSetup.ToolsScope)]
    public async Task<IReadOnlyList<EstablishmentResponse>> ListEstablishments(
        CancellationToken cancellationToken
    ) =>
        (
            await dispatcher.QueryAsync(new ListEstablishmentsQuery(), cancellationToken)
        ).ValueOrError();
}

internal static class ToolResults
{
    /// <summary>
    /// A failed result becomes a tool error carrying its code, and its message unless the failure
    /// is unexpected, like the HTTP API's problem responses.
    /// </summary>
    public static T ValueOrError<T>(this Result<T> result) =>
        result.IsSuccess ? result.Value
        : result.Error.Type == ErrorType.Unexpected ? throw new McpException(result.Error.Code)
        : throw new McpException($"{result.Error.Code}: {result.Error.Message}");
}
