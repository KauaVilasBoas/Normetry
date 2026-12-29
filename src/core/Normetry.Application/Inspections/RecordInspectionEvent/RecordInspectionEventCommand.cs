using Normetry.Application.Abstractions;
using Normetry.Application.Auditing;

namespace Normetry.Application.Inspections.RecordInspectionEvent;

/// <summary>
/// Applies one of the AI service's inspection events to its inspection, once per message id.
/// Returns the change, or null when the event changed nothing (a redelivery, a late or lower
/// progress, an unknown inspection or ids that do not belong together). Runs in a scope whose
/// tenant is the message's.
/// </summary>
[NotAudited("Progress of an inspection whose start is audited; the status is on the inspection.")]
public sealed record RecordInspectionEventCommand(
    Guid MessageId,
    string MessageType,
    IInspectionEvent Event
) : IInboxCommand<InspectionChange>;
