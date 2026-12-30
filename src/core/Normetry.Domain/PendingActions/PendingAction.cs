namespace Normetry.Domain.PendingActions;

/// <summary>
/// An action the chat proposed and a person has yet to decide (ADR 018): it belongs to one user,
/// tenant, establishment and conversation, and nothing happens until that user confirms it. It
/// holds a fixed action code and the action's arguments, never text a model wrote. Expired is not
/// stored: a pending action past <see cref="ExpiresAt"/> is expired, and stays on record that way.
/// </summary>
public sealed class PendingAction
{
    public const int ActionMaxLength = 50;

    /// <summary>The arguments of an action that takes none.</summary>
    public const string NoArguments = "{}";

    private PendingAction(
        Guid id,
        Guid tenantId,
        string userSub,
        Guid establishmentId,
        Guid conversationId,
        string action,
        string arguments,
        PendingActionStatus status,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt
    )
    {
        Id = id;
        TenantId = tenantId;
        UserSub = userSub;
        EstablishmentId = establishmentId;
        ConversationId = conversationId;
        Action = action;
        Arguments = arguments;
        Status = status;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>The <c>sub</c> of the user the chat proposed it to: the only one who can decide it.</summary>
    public string UserSub { get; private set; }

    public Guid EstablishmentId { get; private set; }

    /// <summary>The chat conversation it was proposed in. The core does not own conversations.</summary>
    public Guid ConversationId { get; private set; }

    /// <summary>One of <see cref="PendingActionKinds"/>.</summary>
    public string Action { get; private set; }

    /// <summary>The action's arguments as a JSON object.</summary>
    public string Arguments { get; private set; }

    public PendingActionStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>When the user confirmed or cancelled it.</summary>
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>What the confirmed command created.</summary>
    public Guid? ResultId { get; private set; }

    /// <summary>
    /// A new pending action. The id is the caller's, so a refusal can be audited under it.
    /// <paramref name="arguments"/> is the JSON object the action's registry entry wrote, from
    /// values the core validated (<see cref="NoArguments"/> for an action that takes none).
    /// </summary>
    public static PendingAction Propose(
        Guid id,
        Guid tenantId,
        string userSub,
        Guid establishmentId,
        Guid conversationId,
        string action,
        string arguments,
        DateTimeOffset now,
        TimeSpan lifetime
    ) =>
        new(
            Names.RequiredId(id, nameof(id)),
            Names.RequiredId(tenantId, nameof(tenantId)),
            string.IsNullOrWhiteSpace(userSub)
                ? throw new ArgumentException("A user is required.", nameof(userSub))
                : userSub,
            Names.RequiredId(establishmentId, nameof(establishmentId)),
            Names.RequiredId(conversationId, nameof(conversationId)),
            Names.KnownCode(action, PendingActionKinds.All, nameof(action)),
            string.IsNullOrWhiteSpace(arguments)
                ? throw new ArgumentException("A JSON object is required.", nameof(arguments))
                : arguments,
            PendingActionStatus.Pending,
            now,
            lifetime > TimeSpan.Zero
                ? now + lifetime
                : throw new ArgumentOutOfRangeException(nameof(lifetime))
        );

    /// <summary>Still pending, but too late to decide.</summary>
    public bool IsExpiredAt(DateTimeOffset now) =>
        Status == PendingActionStatus.Pending && ExpiresAt <= now;

    /// <summary>The user confirmed it and its command took effect, creating <paramref name="resultId"/>.</summary>
    public void Confirm(DateTimeOffset now, Guid? resultId)
    {
        Decide(PendingActionStatus.Confirmed, now);
        ResultId = resultId;
    }

    public void Cancel(DateTimeOffset now) => Decide(PendingActionStatus.Cancelled, now);

    private void Decide(PendingActionStatus status, DateTimeOffset now)
    {
        if (Status != PendingActionStatus.Pending || IsExpiredAt(now))
        {
            throw new InvalidOperationException(
                "Only a pending action that has not expired is decided."
            );
        }
        Status = status;
        DecidedAt = now;
    }
}

// Values start at 1, so a missing field (0) is not a valid value.
public enum PendingActionStatus
{
    Pending = 1,
    Confirmed,
    Cancelled,
}

/// <summary>The actions the chat can propose, as fixed codes: the names of its write tools.</summary>
public static class PendingActionKinds
{
    public const string StartInspection = "start_inspection";
    public const string SetDocumentExpiry = "set_document_expiry";
    public const string SetActionItemStatus = "set_action_item_status";
    public const string ReviewFinding = "review_finding";

    public static readonly IReadOnlySet<string> All = new HashSet<string>
    {
        StartInspection,
        SetDocumentExpiry,
        SetActionItemStatus,
        ReviewFinding,
    };
}
