using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;

namespace Normetry.Application.Inspections.TimeOutInspections;

/// <summary>
/// Fails the current tenant's inspections that have been Running, or still Requested, for longer
/// than <c>Inspections:RunningTimeout</c>, with <c>timed_out</c>. Returns the changes.
/// </summary>
[NotAudited(
    "The sweeper's timeout of an inspection whose start is audited; the status is on the inspection."
)]
public sealed record TimeOutInspectionsCommand : ICommand<IReadOnlyList<InspectionChange>>;
