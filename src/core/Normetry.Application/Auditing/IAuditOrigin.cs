namespace Normetry.Application.Auditing;

/// <summary>
/// The channel the scope's commands came through, for their audit rows. The system decides it:
/// <c>ui</c> unless a chat proposal's confirmation says otherwise (#277). Nothing a client sends
/// (header, body, query string) reaches it.
/// </summary>
public interface IAuditOrigin
{
    /// <summary>One of <c>AuditChannels</c>.</summary>
    string Channel { get; }

    /// <summary>Only for the chat channel.</summary>
    Guid? ConversationId { get; }

    /// <summary>The confirmed proposal. Only for the chat channel.</summary>
    Guid? PendingActionId { get; }
}
