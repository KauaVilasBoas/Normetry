using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Normetry.Application.Documents;
using Normetry.Application.Documents.SetDocumentExpiry;
using Normetry.Application.Identity;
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
        string? ReadPermission,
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
    )
    {
        /// <summary>
        /// Everything the caller must hold, at the tool, at the confirmation and to see the
        /// card's current values: the action's permission, the tool's, and for an action on a
        /// record the read permission of that record's area (a profile saved through the API
        /// has it with the write, but nothing else guarantees that).
        /// </summary>
        public IReadOnlyList<string> Required =>
            ReadPermission is null
                ? [Permission, ToolPermission]
                : [Permission, ToolPermission, ReadPermission];

        /// <summary>
        /// A confirmation of it also spends from the rate limit of the button that starts an
        /// inspection, next to the confirmations' own.
        /// </summary>
        public bool SpendsInspectionStart { get; init; }
    }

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

    // Every key the core wrote must be there with its type, or the row is not read at all: a
    // missing or wrong-typed one throws, for the card and for the confirmation alike.
    private sealed record ExpiryArguments(
        [property: JsonRequired] Guid DocumentId,
        [property: JsonRequired] DateOnly? ExpiresOn
    );

    private sealed record StatusArguments(
        [property: JsonRequired] Guid ActionItemId,
        [property: JsonRequired] Guid InspectionId,
        [property: JsonRequired] bool Done
    );

    private sealed record ReviewArguments(
        [property: JsonRequired] Guid FindingId,
        [property: JsonRequired] Guid InspectionId,
        [property: JsonRequired] string Decision,
        string? Note
    )
    {
        /// <summary>Accept or reject, and nothing else: an unknown decision is never an acceptance.</summary>
        public bool Rejects =>
            Decision switch
            {
                Reject => true,
                Accept => false,
                _ => throw new InvalidOperationException("The stored decision is not known."),
            };
    }

    private const string Accept = "accept";
    private const string Reject = "reject";

    private static readonly Kind StartInspection = new(
        PendingActionKinds.StartInspection,
        Permissions.Mcp.StartInspection,
        Permissions.Inspections.Run,
        // Its card shows the establishment's name and regulation, which the chat's own route
        // already shows a chat.ask user, and no inspection data: no read permission on top.
        null,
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
    )
    {
        SpendsInspectionStart = true,
    };

    private static readonly Kind SetDocumentExpiry = new(
        PendingActionKinds.SetDocumentExpiry,
        Permissions.Mcp.SetDocumentExpiry,
        Permissions.Documents.Upload,
        Permissions.Documents.Read,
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
                arguments.ExpiresOn is { } date ? Day(date) : "Cleared"
            );
            return document is null
                ? [new("Document", Gone), changed]
                :
                [
                    new("Document", document.Title),
                    new(
                        "Current expiry",
                        document.ExpiresOn is { } current ? Day(current) : "None"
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
        Permissions.Inspections.Read,
        "Update an action item",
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
        Permissions.Inspections.Read,
        "Review a finding",
        action =>
        {
            var arguments = Read<ReviewArguments>(action);
            return new ReviewFindingCommand(
                action.EstablishmentId,
                arguments.InspectionId,
                arguments.FindingId,
                arguments.Rejects ? ReviewDecision.Reject : ReviewDecision.Accept,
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
            details.Add(new("Decision", arguments.Rejects ? "Reject" : "Accept"));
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
                await CandidatesAsync(targeting, reads, establishmentId, cancellationToken)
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

    /// <summary>
    /// The candidates a tool lists and the only targets a proposal accepts: the first
    /// <see cref="MaxCandidates"/> in the action's order.
    /// </summary>
    internal static async Task<IReadOnlyList<ActionTarget>> CandidatesAsync(
        Targeting targeting,
        ActionReads reads,
        Guid establishmentId,
        CancellationToken cancellationToken
    ) =>
        [
            .. (await targeting.Candidates(reads, establishmentId, cancellationToken)).Take(
                MaxCandidates
            ),
        ];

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

    /// <summary>A date as the card shows it, "Mar 31, 2027": the web app prints the core's text as it is.</summary>
    private static string Day(DateOnly date) =>
        date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture);

    /// <summary>A verdict or severity code as the web app names it: <c>non_compliant</c> is "Non-compliant".</summary>
    private static string Label(string code) =>
        code == Verdicts.NonCompliant
            ? "Non-compliant"
            : string.Concat(char.ToUpperInvariant(code[0]).ToString(), code[1..].Replace('_', ' '));
}

/// <summary>
/// What the registry reads to list an action's candidates and to write its card: the
/// establishment's documents and inspections, under RLS and with the establishment in every
/// query, and the caller's permissions as they are now. Made per handler call, so the cards of
/// one list share a read and nothing outlives the call.
/// </summary>
public sealed class ActionReads(
    IDocumentRepository documents,
    IInspectionRepository inspections,
    IProfileRepository profiles,
    string userSub
)
{
    private readonly Dictionary<Guid, IReadOnlyList<Document>> documentsOf = [];
    private readonly Dictionary<(Guid Establishment, Guid Id), Inspection?> inspectionsOf = [];
    private IReadOnlyList<string>? permissions;
    private bool blind;

    /// <summary>
    /// Reads that find nothing, for a card whose reader no longer holds what the action needs:
    /// every record then shows as gone, with none of its current values.
    /// </summary>
    internal ActionReads Blind() => new(documents, inspections, profiles, userSub) { blind = true };

    /// <summary>The caller holds every one of <paramref name="required"/> at this moment (Lumen's answer).</summary>
    public async Task<bool> HoldsAsync(
        IReadOnlyList<string> required,
        CancellationToken cancellationToken
    )
    {
        permissions ??= await profiles.GetPermissionsAsync(userSub, cancellationToken);
        return required.All(permissions.Contains);
    }

    /// <summary>The establishment's documents that are not deleted.</summary>
    public async Task<IReadOnlyList<Document>> DocumentsAsync(
        Guid establishmentId,
        CancellationToken cancellationToken
    ) =>
        blind ? []
        : documentsOf.TryGetValue(establishmentId, out var found) ? found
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
        blind ? null
        : inspectionsOf.TryGetValue((establishmentId, inspectionId), out var found) ? found
        : inspectionsOf[(establishmentId, inspectionId)] = await inspections.GetAsync(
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
