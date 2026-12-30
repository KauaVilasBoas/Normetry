using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Normetry.Application.Documents;
using Normetry.Application.Documents.SetDocumentExpiry;
using Normetry.Application.Inspections;
using Normetry.Application.Inspections.ReviewFinding;
using Normetry.Application.Inspections.SetActionItemStatus;
using Normetry.Application.Inspections.StartInspection;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Auditing;
using Normetry.Domain.Documents;
using Normetry.Domain.Establishments;
using Normetry.Domain.Identity;
using Normetry.Domain.Inspections;
using Normetry.Domain.PendingActions;

namespace Normetry.Application.PendingActions;

/// <summary>
/// The registry of the chat's actions (ADR 018, ADR 019): what each
/// <see cref="PendingActionKinds"/> code means. One entry holds the permission of the tool that
/// proposes it, the permission the action itself needs (what the screen's button needs), the
/// command a confirmation runs (the button's, built from the stored row and nothing else), the
/// card's text and what the confirmed card links to. An action on a record also says how its
/// target is found (<see cref="Targeting"/>). A new chat action adds its entry here, and nothing
/// outside this file branches on an action code.
/// </summary>
public static class ProposedActions
{
    /// <summary>How many candidates a tool returns at most.</summary>
    public const int MaxCandidates = 100;

    /// <summary>A candidate's title is cut to this many characters.</summary>
    public const int CandidateTitleMaxLength = 200;

    /// <summary>What a card shows in place of a record that is gone (a deleted document).</summary>
    public const string Gone = "No longer available";

    /// <summary>The argument that carries a finding's or an action item's inspection in the stored row.</summary>
    private const string InspectionArgument = "inspectionId";

    public sealed record Kind(
        string Code,
        string ToolPermission,
        string Permission,
        string Title,
        Func<PendingAction, object> Command,
        Func<IDispatcher, object, CancellationToken, Task<Result>> Dispatch,
        Func<
            ActionReads,
            PendingAction,
            Establishment,
            CancellationToken,
            Task<IReadOnlyList<PendingActionDetail>>
        > Details,
        Func<PendingAction, PendingActionResult?> ResultOf,
        Targeting? Target = null
    );

    /// <summary>
    /// How an action on a record gets its target. <paramref name="Argument"/> is the tool
    /// argument that names it, <paramref name="NotFound"/> the record's own refusal,
    /// <paramref name="Rest"/> validates the tool's other arguments and returns them as they are
    /// stored, and <paramref name="Candidates"/> reads every record of the establishment the
    /// action applies to, under RLS, in a stable order. A target is accepted only when it is one
    /// of them.
    /// </summary>
    public sealed record Targeting(
        string Argument,
        Error NotFound,
        Func<IReadOnlyDictionary<string, JsonElement>, Result<JsonObject>> Rest,
        Func<ActionReads, Guid, CancellationToken, Task<IReadOnlyList<ActionTarget>>> Candidates
    );

    /// <summary>A record an action can apply to; a finding or an action item also names its inspection.</summary>
    public sealed record ActionTarget(Guid Id, string Title, Guid? InspectionId = null);

    private sealed record ExpiryArguments(Guid DocumentId, DateOnly? ExpiresOn);

    private sealed record StatusArguments(Guid ActionItemId, Guid InspectionId, bool Done);

    private sealed record ReviewArguments(
        Guid FindingId,
        Guid InspectionId,
        string Decision,
        string? Note
    );

    private const string Accept = "accept";
    private const string Reject = "reject";

    private static readonly Kind StartInspection = new(
        PendingActionKinds.StartInspection,
        Permissions.Mcp.StartInspection,
        Permissions.Inspections.Run,
        "Start a simulated inspection",
        action => new StartInspectionCommand(action.EstablishmentId),
        Send<StartedInspectionResponse>(),
        (_, _, establishment, _) =>
            Lines(
                new("Establishment", establishment.Name),
                new("Regulation", Regulations.Of(establishment.Jurisdiction))
            ),
        action =>
            action.ResultId is { } inspection
                ? new(AuditTargetKinds.Inspection, inspection, action.EstablishmentId)
                : null
    );

    private static readonly Kind SetDocumentExpiry = new(
        PendingActionKinds.SetDocumentExpiry,
        Permissions.Mcp.SetDocumentExpiry,
        Permissions.Documents.Upload,
        "Set a document's expiry date",
        action =>
        {
            var arguments = Read<ExpiryArguments>(action);
            return new SetDocumentExpiryCommand(
                action.EstablishmentId,
                arguments.DocumentId,
                arguments.ExpiresOn
            );
        },
        async (dispatcher, command, cancellationToken) =>
            await dispatcher.SendAsync((ICommand)command, cancellationToken),
        async (reads, action, _, cancellationToken) =>
        {
            var arguments = Read<ExpiryArguments>(action);
            var document = (
                await reads.DocumentsAsync(action.EstablishmentId, cancellationToken)
            ).FirstOrDefault(candidate => candidate.Id == arguments.DocumentId);
            PendingActionDetail changed = new(
                "New expiry",
                arguments.ExpiresOn is { } date ? Iso(date) : "Cleared"
            );
            return document is null
                ? [new("Document", Gone), changed]
                :
                [
                    new("Document", document.Title),
                    new(
                        "Current expiry",
                        document.ExpiresOn is { } current ? Iso(current) : "None"
                    ),
                    changed,
                ];
        },
        action =>
            Confirmed(action, () =>
                new(
                    AuditTargetKinds.Document,
                    Read<ExpiryArguments>(action).DocumentId,
                    action.EstablishmentId
                )
            ),
        new Targeting(
            "documentId",
            DocumentErrors.NotFound,
            given =>
                given.TryGetValue("expiresOn", out var value)
                && (
                    value.ValueKind == JsonValueKind.Null
                    || value.ValueKind == JsonValueKind.String
                        && DateOnly.TryParseExact(
                            value.GetString(),
                            "yyyy-MM-dd",
                            CultureInfo.InvariantCulture,
                            DateTimeStyles.None,
                            out _
                        )
                )
                    ? new JsonObject { ["expiresOn"] = value.GetString() }
                    : Invalid(
                        "expiresOn",
                        "Give the date as YYYY-MM-DD, or null to clear it. It is required."
                    ),
            async (reads, establishment, cancellationToken) =>
                [
                    .. (await reads.DocumentsAsync(establishment, cancellationToken))
                        .OrderBy(document => document.Title, StringComparer.Ordinal)
                        .ThenBy(document => document.Id)
                        .Select(document => new ActionTarget(document.Id, document.Title)),
                ]
        )
    );

    private static readonly Kind SetActionItemStatus = new(
        PendingActionKinds.SetActionItemStatus,
        Permissions.Mcp.SetActionItemStatus,
        Permissions.Inspections.Review,
        "Change an action item's status",
        action =>
        {
            var arguments = Read<StatusArguments>(action);
            return new SetActionItemStatusCommand(
                action.EstablishmentId,
                arguments.InspectionId,
                arguments.ActionItemId,
                StatusOf(arguments.Done)
            );
        },
        Send<FindingResponse>(),
        async (reads, action, _, cancellationToken) =>
        {
            var arguments = Read<StatusArguments>(action);
            var item = (
                await reads.InspectionAsync(
                    action.EstablishmentId,
                    arguments.InspectionId,
                    cancellationToken
                )
            )
                ?.Findings.Select(finding => finding.ActionItem)
                .FirstOrDefault(candidate => candidate?.Id == arguments.ActionItemId);
            PendingActionDetail changed = new("New status", StatusOf(arguments.Done).ToString());
            return item is null
                ? [new("Action", Gone), changed]
                :
                [
                    new("Action", item.Text),
                    new("Current status", item.Status.ToString()),
                    changed,
                ];
        },
        action => Confirmed(action, () =>
            {
                var arguments = Read<StatusArguments>(action);
                return new(
                    AuditTargetKinds.ActionItem,
                    arguments.ActionItemId,
                    action.EstablishmentId,
                    arguments.InspectionId
                );
            }),
        new Targeting(
            "actionItemId",
            InspectionErrors.ActionItemNotFound,
            given =>
                given.TryGetValue("done", out var value)
                && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? new JsonObject { ["done"] = value.GetBoolean() }
                    : Invalid("done", "Give true to mark the action done, false to reopen it."),
            async (reads, establishment, cancellationToken) =>
                [
                    .. (await reads.LatestFindingsAsync(establishment, cancellationToken))
                        .Where(finding => finding.ActionItem is not null)
                        .Select(finding => new ActionTarget(
                            finding.ActionItem!.Id,
                            finding.ActionItem.Text,
                            finding.InspectionId
                        )),
                ]
        )
    );

    private static readonly Kind ReviewFinding = new(
        PendingActionKinds.ReviewFinding,
        Permissions.Mcp.ReviewFinding,
        Permissions.Inspections.Review,
        "Review a finding",
        action =>
        {
            var arguments = Read<ReviewArguments>(action);
            return new ReviewFindingCommand(
                action.EstablishmentId,
                arguments.InspectionId,
                arguments.FindingId,
                arguments.Decision == Reject ? ReviewDecision.Reject : ReviewDecision.Accept,
                arguments.Note
            );
        },
        Send<FindingResponse>(),
        async (reads, action, _, cancellationToken) =>
        {
            var arguments = Read<ReviewArguments>(action);
            var finding = (
                await reads.InspectionAsync(
                    action.EstablishmentId,
                    arguments.InspectionId,
                    cancellationToken
                )
            )?.Findings.FirstOrDefault(candidate => candidate.Id == arguments.FindingId);
            List<PendingActionDetail> details = finding is null
                ? [new("Finding", Gone)]
                :
                [
                    new("Finding", finding.Title),
                    new("Verdict", Label(finding.Verdict)),
                    new("Severity", Label(finding.Severity)),
                ];
            details.Add(new("Decision", arguments.Decision == Reject ? "Reject" : "Accept"));
            if (arguments.Note is { } note)
            {
                details.Add(new("Reason", note));
            }
            return details;
        },
        action => Confirmed(action, () =>
            {
                var arguments = Read<ReviewArguments>(action);
                return new(
                    AuditTargetKinds.Finding,
                    arguments.FindingId,
                    action.EstablishmentId,
                    arguments.InspectionId
                );
            }),
        new Targeting(
            "findingId",
            InspectionErrors.FindingNotFound,
            given =>
            {
                var decision =
                    given.TryGetValue("decision", out var value)
                    && value.ValueKind == JsonValueKind.String
                        ? value.GetString()
                        : null;
                if (decision is not (Accept or Reject))
                {
                    return Invalid("decision", $"Use {Accept} or {Reject}.");
                }
                if (decision == Accept)
                {
                    return new JsonObject { ["decision"] = Accept };
                }
                // Stored as the finding will keep it: trimmed, like Finding.Reject does.
                var note =
                    given.TryGetValue("note", out var text)
                    && text.ValueKind == JsonValueKind.String
                        ? text.GetString()!.Trim()
                        : "";
                return note.Length is 0 or > Finding.ReviewNoteMaxLength
                    ? Invalid(
                        "note",
                        $"A rejection needs the reason, at most {Finding.ReviewNoteMaxLength} characters."
                    )
                    : new JsonObject { ["decision"] = Reject, ["note"] = note };
            },
            async (reads, establishment, cancellationToken) =>
                [
                    .. (await reads.LatestFindingsAsync(establishment, cancellationToken)).Select(
                        finding => new ActionTarget(finding.Id, finding.Title, finding.InspectionId)
                    ),
                ]
        )
    );

    private static readonly IReadOnlyDictionary<string, Kind> Kinds = new[]
    {
        StartInspection,
        SetDocumentExpiry,
        SetActionItemStatus,
        ReviewFinding,
    }.ToDictionary(kind => kind.Code);

    public static Kind Of(string action) =>
        Kinds.TryGetValue(action, out var kind)
            ? kind
            : throw new ArgumentOutOfRangeException(nameof(action), action, null);

    /// <summary>
    /// What a proposal stores in <c>arguments</c>, or why there is none: the tool's other
    /// arguments as <see cref="Targeting.Rest"/> validated them, then the target, which must be
    /// one of the establishment's candidates (so another establishment's or tenant's id, or one
    /// that is no id at all, is the record's own not-found), with its inspection as the core
    /// resolved it. An action without a target stores <see cref="PendingAction.NoArguments"/>.
    /// </summary>
    internal static async Task<Result<string>> ArgumentsAsync(
        Kind kind,
        ActionReads reads,
        Guid establishmentId,
        IReadOnlyDictionary<string, JsonElement>? given,
        CancellationToken cancellationToken
    )
    {
        if (kind.Target is not { } targeting)
        {
            return PendingAction.NoArguments;
        }
        given ??= new Dictionary<string, JsonElement>();
        var rest = targeting.Rest(given);
        if (!rest.IsSuccess)
        {
            return rest.Error;
        }
        if (
            !given.TryGetValue(targeting.Argument, out var value)
            || value.ValueKind != JsonValueKind.String
            || !Guid.TryParse(value.GetString(), out var id)
            || (
                await targeting.Candidates(reads, establishmentId, cancellationToken)
            ).FirstOrDefault(candidate => candidate.Id == id)
                is not { } target
        )
        {
            return targeting.NotFound;
        }
        var stored = rest.Value;
        stored[targeting.Argument] = target.Id;
        if (target.InspectionId is { } inspection)
        {
            stored[InspectionArgument] = inspection;
        }
        return stored.ToJsonString();
    }

    private static Func<IDispatcher, object, CancellationToken, Task<Result>> Send<TValue>() =>
        async (dispatcher, command, cancellationToken) =>
            await dispatcher.SendAsync((ICommand<TValue>)command, cancellationToken);

    private static T Read<T>(PendingAction action) =>
        JsonSerializer.Deserialize<T>(action.Arguments, JsonSerializerOptions.Web)
        ?? throw new InvalidOperationException("The pending action has no arguments.");

    /// <summary>A confirmed action links to the record it changed; any other status to nothing.</summary>
    private static PendingActionResult? Confirmed(
        PendingAction action,
        Func<PendingActionResult> result
    ) => action.Status == PendingActionStatus.Confirmed ? result() : null;

    private static Task<IReadOnlyList<PendingActionDetail>> Lines(
        params PendingActionDetail[] details
    ) => Task.FromResult<IReadOnlyList<PendingActionDetail>>(details);

    private static Error Invalid(string argument, string message) =>
        Error.Validation(new Dictionary<string, string[]> { [argument] = [message] });

    private static ActionItemStatus StatusOf(bool done) =>
        done ? ActionItemStatus.Done : ActionItemStatus.Open;

    private static string Iso(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A verdict or severity code as the web app names it: <c>non_compliant</c> is "Non-compliant".</summary>
    private static string Label(string code) =>
        code == Verdicts.NonCompliant
            ? "Non-compliant"
            : string.Concat(char.ToUpperInvariant(code[0]).ToString(), code[1..].Replace('_', ' '));
}

/// <summary>
/// What the registry reads to list an action's candidates and to write its card: the
/// establishment's documents and inspections, under RLS and with the establishment in every
/// query. Made per handler call, so the cards of one list share a read and nothing outlives the
/// call.
/// </summary>
public sealed class ActionReads(IDocumentRepository documents, IInspectionRepository inspections)
{
    private readonly Dictionary<Guid, IReadOnlyList<Document>> documentsOf = [];
    private readonly Dictionary<Guid, Inspection?> inspectionsById = [];

    /// <summary>The establishment's documents that are not deleted.</summary>
    public async Task<IReadOnlyList<Document>> DocumentsAsync(
        Guid establishmentId,
        CancellationToken cancellationToken
    ) =>
        documentsOf.TryGetValue(establishmentId, out var found)
            ? found
            : documentsOf[establishmentId] = await documents.ListAsync(
                establishmentId,
                cancellationToken
            );

    /// <summary>The establishment's inspection with its findings and their actions, or null.</summary>
    public async Task<Inspection?> InspectionAsync(
        Guid establishmentId,
        Guid inspectionId,
        CancellationToken cancellationToken
    ) =>
        inspectionsById.TryGetValue(inspectionId, out var found)
            ? found
            : inspectionsById[inspectionId] = await inspections.GetAsync(
                establishmentId,
                inspectionId,
                cancellationToken
            );

    /// <summary>
    /// The findings of the establishment's latest completed inspection (the Overview's), in
    /// checklist order; none before the first one completes.
    /// </summary>
    public async Task<IReadOnlyList<Finding>> LatestFindingsAsync(
        Guid establishmentId,
        CancellationToken cancellationToken
    )
    {
        var latest = await inspections.ListCompletedAsync(establishmentId, 1, cancellationToken);
        if (
            latest.Count == 0
            || await InspectionAsync(establishmentId, latest[0].Id, cancellationToken)
                is not { } inspection
        )
        {
            return [];
        }
        return
        [
            .. inspection
                .Findings.OrderBy(finding => finding.ItemId, StringComparer.Ordinal)
                .ThenBy(finding => finding.Id),
        ];
    }
}
