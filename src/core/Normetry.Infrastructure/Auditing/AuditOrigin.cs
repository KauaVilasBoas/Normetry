using Normetry.Application.Auditing;
using Normetry.Domain;
using Normetry.Domain.Auditing;

namespace Normetry.Infrastructure.Auditing;

/// <summary>
/// <c>ui</c> until a step of a chat proposal calls <see cref="InChat"/> (ADR 018): the proposal
/// and the cancellation from their handlers, the confirmation from
/// <c>ConfirmationBehavior</c>, right before the proposed command runs. It is sticky: every
/// audited command the scope dispatches afterwards is recorded as chat, with this conversation
/// and this proposal, so such a scope dispatches nothing else audited. That scope is the
/// request's own, so the row's tenant and actor come from the same token.
/// </summary>
internal sealed class AuditOrigin : IAuditOrigin, IChatAuditOrigin
{
    public string Channel => ConversationId is null ? AuditChannels.Ui : AuditChannels.Chat;

    public Guid? ConversationId { get; private set; }

    public Guid? PendingActionId { get; private set; }

    public void InChat(Guid conversationId, Guid pendingActionId)
    {
        ConversationId = Names.RequiredId(conversationId, nameof(conversationId));
        PendingActionId = Names.RequiredId(pendingActionId, nameof(pendingActionId));
    }
}
