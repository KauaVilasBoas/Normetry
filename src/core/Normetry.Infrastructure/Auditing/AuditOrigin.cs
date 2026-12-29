using Normetry.Application.Auditing;
using Normetry.Domain;
using Normetry.Domain.Auditing;

namespace Normetry.Infrastructure.Auditing;

/// <summary>
/// <c>ui</c> until the confirmation of a chat proposal calls <see cref="ConfirmedInChat"/> (#277),
/// before it dispatches the proposed command in the same scope. It is sticky: every audited
/// command the scope dispatches afterwards is recorded as chat, with this conversation and this
/// proposal. So the confirmation calls it right before the one proposed command and dispatches
/// nothing else audited in that scope, and that scope is the confirming request's own, so the
/// row's tenant and actor come from the same token as the confirmation.
/// </summary>
internal sealed class AuditOrigin : IAuditOrigin
{
    public string Channel => ConversationId is null ? AuditChannels.Ui : AuditChannels.Chat;

    public Guid? ConversationId { get; private set; }

    public Guid? PendingActionId { get; private set; }

    public void ConfirmedInChat(Guid conversationId, Guid pendingActionId)
    {
        ConversationId = Names.RequiredId(conversationId, nameof(conversationId));
        PendingActionId = Names.RequiredId(pendingActionId, nameof(pendingActionId));
    }
}
