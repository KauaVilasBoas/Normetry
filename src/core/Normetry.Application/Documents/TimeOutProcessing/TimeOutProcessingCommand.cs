using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Cqrs;

namespace Normetry.Application.Documents.TimeOutProcessing;

/// <summary>
/// Fails the current tenant's versions that have been Processing for longer than
/// <c>Documents:ProcessingTimeout</c>, with <c>timed_out</c>. Returns the changes.
/// </summary>
[NotAudited("The sweeper's timeout of an upload, which is audited; the status is on the version.")]
public sealed record TimeOutProcessingCommand : ICommand<IReadOnlyList<DocumentStatusChange>>;
