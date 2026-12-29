using Normetry.BuildingBlocks.Results;

namespace Normetry.Application.Auditing;

/// <summary>
/// A command that leaves a row in the audit trail (ADR 017): one per attempt, written by
/// <c>TransactionBehavior</c>, never by the handler. Every command implements this or carries
/// <see cref="NotAuditedAttribute"/>; an architecture test fails on one with neither or both.
/// </summary>
public interface IAuditedCommand
{
    /// <summary>
    /// What the command is done to, from its own ids. A command that creates its target names
    /// the kind only and gives the id through <see cref="CreatedId"/>. Never a value a user typed.
    /// </summary>
    AuditTarget? Target { get; }

    /// <summary>
    /// The id of what the command created, read from its successful result. The default covers a
    /// command that returns the id itself.
    /// </summary>
    Guid? CreatedId(Result result) => (result as Result<Guid>)?.Value;
}

/// <summary>A target's kind (one of <c>AuditTargetKinds</c>) and its id.</summary>
public sealed record AuditTarget(string Kind, Guid? Id = null);

/// <summary>
/// Leaves a command out of the audit trail, with the reason: bookkeeping no person decided, or
/// progress of work whose start is audited.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class NotAuditedAttribute(string reason) : Attribute
{
    public string Reason { get; } = reason;
}
