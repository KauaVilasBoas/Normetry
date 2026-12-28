using Lumen.Mcp;
using Lumen.Modularity;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace Normetry.Api.Mcp;

/// <summary>
/// The audit trail of the MCP server: one log line per <c>tools/call</c>, allowed, denied or
/// failed, with ids only. Arguments and results never reach it (<c>IncludeArgumentsInAudit</c>
/// stays off, and the arguments hash is left out). The tool name comes from the client, so a
/// name that is not a registered tool is not logged.
/// </summary>
internal sealed class ToolCallAuditLog(
    IOptions<McpServerOptions> server,
    ILogger<ToolCallAuditLog> logger
) : IIntegrationEventHandler<McpToolCallAuditedEvent>
{
    private const string UnknownTool = "(unknown)";

    public Task HandleAsync(
        McpToolCallAuditedEvent integrationEvent,
        CancellationToken cancellationToken = default
    )
    {
        var registered =
            server.Value.ToolCollection?.Any(tool =>
                tool.ProtocolTool.Name == integrationEvent.ToolName
            ) == true;
        logger.LogInformation(
            "MCP tool call {Tool} {Outcome}: tenant {TenantId}, subject {Subject}, client {ClientId}, {ElapsedMilliseconds} ms",
            registered ? integrationEvent.ToolName : UnknownTool,
            integrationEvent.Outcome,
            integrationEvent.ScopeId,
            integrationEvent.Subject,
            integrationEvent.ClientId,
            (long)integrationEvent.Duration.TotalMilliseconds
        );
        return Task.CompletedTask;
    }
}
