namespace Normetry.Domain.Auditing;

/// <summary>
/// One fact about one attempted command: who, what, on what, when, through which channel and how
/// it ended. It holds ids and fixed names only, never a value a user typed, and nothing changes it
/// after it is written (ADR 017).
/// </summary>
public sealed class AuditEvent
{
    public const int ActionMaxLength = 100;

    /// <summary>The outcome of a command that took effect.</summary>
    public const string Succeeded = "succeeded";

    /// <summary>The outcome of a command that threw: the error's message is never kept.</summary>
    public const string Unexpected = "unexpected";

    private AuditEvent(
        Guid id,
        Guid tenantId,
        DateTimeOffset occurredAt,
        string actorSub,
        string action,
        string? targetKind,
        Guid? targetId,
        string channel,
        string outcome,
        Guid? conversationId,
        Guid? pendingActionId
    )
    {
        Id = id;
        TenantId = tenantId;
        OccurredAt = occurredAt;
        ActorSub = actorSub;
        Action = action;
        TargetKind = targetKind;
        TargetId = targetId;
        Channel = channel;
        Outcome = outcome;
        ConversationId = conversationId;
        PendingActionId = pendingActionId;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>The caller's <c>sub</c>.</summary>
    public string ActorSub { get; private set; }

    /// <summary>The command's type name without <c>Command</c>.</summary>
    public string Action { get; private set; }

    /// <summary>One of <see cref="AuditTargetKinds"/>, or none for a command without a target.</summary>
    public string? TargetKind { get; private set; }

    /// <summary>None when the command has no single target, or was refused before it made one.</summary>
    public Guid? TargetId { get; private set; }

    /// <summary>One of <see cref="AuditChannels"/>.</summary>
    public string Channel { get; private set; }

    /// <summary><see cref="Succeeded"/>, a refusal's error code, or <see cref="Unexpected"/>.</summary>
    public string Outcome { get; private set; }

    /// <summary>Only for <see cref="AuditChannels.Chat"/>.</summary>
    public Guid? ConversationId { get; private set; }

    /// <summary>The chat's proposal. Only for <see cref="AuditChannels.Chat"/>.</summary>
    public Guid? PendingActionId { get; private set; }

    /// <summary>
    /// A new event with an id generated here (UUIDv7). <paramref name="outcome"/> is
    /// <see cref="Succeeded"/>, an error code or <see cref="Unexpected"/>. The channel is chat
    /// exactly when <paramref name="chat"/> names the conversation and the proposal.
    /// </summary>
    public static AuditEvent Record(
        Guid tenantId,
        DateTimeOffset occurredAt,
        string actorSub,
        string action,
        string outcome,
        (string Kind, Guid? Id)? target = null,
        (Guid ConversationId, Guid PendingActionId)? chat = null
    ) =>
        new(
            Guid.CreateVersion7(),
            Names.RequiredId(tenantId, nameof(tenantId)),
            occurredAt,
            Required(actorSub, nameof(actorSub)),
            Names.Required(action, ActionMaxLength, nameof(action)),
            target is { } named
                ? Names.KnownCode(named.Kind, AuditTargetKinds.All, nameof(target))
                : null,
            target?.Id,
            chat is null ? AuditChannels.Ui : AuditChannels.Chat,
            Required(outcome, nameof(outcome)),
            chat is { } confirmed ? Names.RequiredId(confirmed.ConversationId, nameof(chat)) : null,
            chat is { } proposal ? Names.RequiredId(proposal.PendingActionId, nameof(chat)) : null
        );

    private static string Required(string value, string paramName) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new ArgumentException("A value is required.", paramName)
            : value;
}

/// <summary>How a command reached the system. The system decides it, never the client.</summary>
public static class AuditChannels
{
    public const string Ui = "ui";

    /// <summary>A proposal of the chat: made, cancelled, or confirmed by the user (#277).</summary>
    public const string Chat = "chat";

    public static readonly IReadOnlySet<string> All = new HashSet<string> { Ui, Chat };
}

/// <summary>What a command can be done to.</summary>
public static class AuditTargetKinds
{
    public const string Document = "document";
    public const string Establishment = "establishment";
    public const string Profile = "profile";
    public const string User = "user";
    public const string Inspection = "inspection";
    public const string Finding = "finding";
    public const string ActionItem = "action_item";

    /// <summary>An action the chat proposed (#277).</summary>
    public const string PendingAction = "pending_action";

    public static readonly IReadOnlySet<string> All = new HashSet<string>
    {
        Document,
        Establishment,
        Profile,
        User,
        Inspection,
        Finding,
        ActionItem,
        PendingAction,
    };
}
