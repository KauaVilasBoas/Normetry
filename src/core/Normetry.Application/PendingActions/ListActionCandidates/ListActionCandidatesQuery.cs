using System.Text.Json;
using Normetry.BuildingBlocks.Cqrs;

namespace Normetry.Application.PendingActions.ListActionCandidates;

/// <summary>
/// What a write tool answers when it was called without its target (ADR 019): the records of
/// the establishment the action could apply to, as ids and titles only. It stores nothing. The
/// tool's other arguments (<paramref name="Arguments"/>, by name) are validated here as they are
/// for a proposal, so a call that could never be proposed gets no list.
/// </summary>
public sealed record ListActionCandidatesQuery(
    string Action,
    Guid EstablishmentId,
    IReadOnlyDictionary<string, JsonElement> Arguments
) : IQuery<ActionCandidates>;

/// <summary>
/// <paramref name="NeedsTarget"/> is always true: it tells this answer from a pending action.
/// <paramref name="Argument"/> is the argument to call the tool again with, holding one of the
/// ids. At most <see cref="ProposedActions.MaxCandidates"/> candidates, in a stable order.
/// </summary>
public sealed record ActionCandidates(
    bool NeedsTarget,
    string Argument,
    IReadOnlyList<ActionCandidate> Candidates
);

/// <summary><paramref name="Title"/> is cut to <see cref="ProposedActions.CandidateTitleMaxLength"/> characters.</summary>
public sealed record ActionCandidate(Guid Id, string Title);
