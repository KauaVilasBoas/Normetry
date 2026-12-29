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

/// <summary>
/// The chat conversation a write tool proposes its action in, from the delegated token like
/// <see cref="TokenEstablishment"/>. The core does not own conversations: the id says where the
/// confirmation card belongs and goes to the audit trail, and authorizes nothing.
/// </summary>
internal sealed class TokenConversation(IHttpContextAccessor accessor)
{
    public Guid Id =>
        accessor.HttpContext?.User.TryGetConversationId(out var id) == true
            ? id
            : throw new InvalidOperationException(
                "The request has no conversation: only a delegated token carries one."
            );
}
