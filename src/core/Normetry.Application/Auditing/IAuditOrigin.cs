namespace Normetry.Application.Auditing;

/// <summary>
/// The channel the scope's commands came through, for their audit rows. The system decides it:
/// <c>ui</c> unless the scope handles a chat proposal (<see cref="IChatAuditOrigin"/>). Nothing a
/// client sends (header, body, query string) reaches it.
/// </summary>
public interface IAuditOrigin
{
    /// <summary>One of <c>AuditChannels</c>.</summary>
    string Channel { get; }

    /// <summary>Only for the chat channel.</summary>
    Guid? ConversationId { get; }

    /// <summary>The chat's proposal. Only for the chat channel.</summary>
    Guid? PendingActionId { get; }
}

/// <summary>
/// Makes the scope's audit rows <c>chat</c> rows of one proposal (ADR 018). Only the three steps
/// of a chat proposal call it, each with ids the core holds: proposing it (the conversation of
/// the delegated token and the new id), cancelling it and confirming it (both from the stored
/// row). It is sticky, so such a scope dispatches no other audited command.
/// </summary>
public interface IChatAuditOrigin
{
    void InChat(Guid conversationId, Guid pendingActionId);
}
