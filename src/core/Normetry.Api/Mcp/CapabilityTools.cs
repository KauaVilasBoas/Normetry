using System.ComponentModel;
using System.Security.Claims;
using Lumen.Mcp;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Normetry.Api.Mcp;

/// <summary>One tool of the server and whether the caller may use it.</summary>
internal sealed record Capability(
    string Name,
    string? Title,
    string? Description,
    bool ReadOnly,
    bool Allowed
);

/// <summary>
/// The catalog the chat needs to tell "no such tool" from "your profile does not allow it"
/// (ADR 018). <c>tools/list</c> hides what the caller may not use; this tool names every
/// registered tool and says which of them the caller may use. It needs the scope only and reads
/// nothing of the tenant: tool names and descriptions are in the public repository.
/// </summary>
[McpServerToolType]
internal sealed class CapabilityTools(
    IAuthorizationPolicyProvider policies,
    IAuthorizationService authorization
)
{
    public const string Name = "describe_capabilities";

    [McpServerTool(
        Name = Name,
        Title = "Describe capabilities",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false
    )]
    [Description(
        "Lists every tool of this server (name, title, description, whether it only reads) and "
            + "whether the user's profiles allow it. It returns none of the organization's data."
    )]
    [RequireScope(McpSetup.ToolsScope)]
    public async Task<IReadOnlyList<Capability>> DescribeCapabilities(
        RequestContext<CallToolRequestParams> context
    )
    {
        var capabilities = new List<Capability>();
        foreach (
            var tool in (context.Server.ServerOptions.ToolCollection ?? []).OrderBy(
                tool => tool.ProtocolTool.Name,
                StringComparer.Ordinal
            )
        )
        {
            var protocol = tool.ProtocolTool;
            if (protocol.Name != Name)
            {
                capabilities.Add(
                    new Capability(
                        protocol.Name,
                        protocol.Title,
                        protocol.Description,
                        protocol.Annotations?.ReadOnlyHint == true,
                        await IsAllowedAsync(tool.Metadata, context)
                    )
                );
            }
        }
        return capabilities;
    }

    /// <summary>
    /// What the SDK's authorization filter decides for <c>tools/list</c> and <c>tools/call</c>
    /// (<c>AuthorizationFilterSetup</c> in ModelContextProtocol.AspNetCore, which is internal):
    /// the tool's authorization metadata combined into one policy, checked for the request's
    /// user. <c>McpServerTests</c> holds the answer to what <c>tools/list</c> shows each caller.
    /// </summary>
    private async Task<bool> IsAllowedAsync(
        IReadOnlyList<object> metadata,
        RequestContext<CallToolRequestParams> context
    )
    {
        if (metadata.Any(item => item is IAllowAnonymous))
        {
            return true;
        }

        var builder = new AuthorizationPolicyBuilder();
        if (
            await AuthorizationPolicy.CombineAsync(
                policies,
                metadata.OfType<IAuthorizeData>(),
                metadata.OfType<AuthorizationPolicy>()
            ) is
            { } declared
        )
        {
            builder.Combine(declared);
        }
        builder.AddRequirements([
            .. metadata
                .OfType<IAuthorizationRequirementData>()
                .SelectMany(data => data.GetRequirements()),
        ]);
        if (builder.Requirements.Count == 0)
        {
            return true;
        }

        var user = context.User ?? new ClaimsPrincipal(new ClaimsIdentity());
        return (await authorization.AuthorizeAsync(user, context, builder.Build())).Succeeded;
    }
}
