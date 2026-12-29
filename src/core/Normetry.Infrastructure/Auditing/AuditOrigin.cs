using Normetry.Application.Auditing;
using Normetry.Domain;
using Normetry.Domain.Auditing;

namespace Normetry.Infrastructure.Auditing;

/// <summary>
/// <c>ui</c> until the confirmation of a chat proposal calls <see cref="ConfirmedInChat"/> (#277),
/// before it dispatches the proposed command in the same scope.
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
