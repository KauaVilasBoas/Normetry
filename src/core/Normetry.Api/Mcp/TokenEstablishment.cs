using Normetry.Api.Auth;

namespace Normetry.Api.Mcp;

/// <summary>
/// The establishment an MCP tool reads: the one of the chat conversation, from the delegated
/// token (<see cref="DelegatedTokens"/>), which the gateway minted after it loaded that
/// establishment under RLS. A tool never takes it from an argument (ADR 018).
/// </summary>
internal sealed class TokenEstablishment(IHttpContextAccessor accessor)
{
    public Guid Id =>
        accessor.HttpContext?.User.TryGetEstablishmentId(out var id) == true
            ? id
            : throw new InvalidOperationException(
                "The request has no establishment: only a delegated token carries one."
            );
}
