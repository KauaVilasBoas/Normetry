using Normetry.Application.Inspections.StartInspection;
using Normetry.Domain.Auditing;
using Normetry.Domain.Establishments;
using Normetry.Domain.Identity;
using Normetry.Domain.PendingActions;

namespace Normetry.Application.PendingActions;

/// <summary>
/// What each <see cref="PendingActionKinds"/> code means: the permission of the tool that
/// proposes it, the permission the action itself needs (what the screen's button needs), the
/// command a confirmation runs (the button's), and the
/// card's text. A new chat action adds its case here.
/// </summary>
public static class ProposedActions
{
    public sealed record Kind(
        string ToolPermission,
        string Permission,
        string Title,
        string ResultKind,
        Func<Establishment, IReadOnlyList<PendingActionDetail>> Details,
        Func<PendingAction, object> Command
    );

    private static readonly Kind StartInspection = new(
        Permissions.Mcp.StartInspection,
        Permissions.Inspections.Run,
        "Start a simulated inspection",
        AuditTargetKinds.Inspection,
        establishment =>
            [
                new("Establishment", establishment.Name),
                new("Regulation", Regulations.Of(establishment.Jurisdiction)),
            ],
        action => new StartInspectionCommand(action.EstablishmentId)
    );

    public static Kind Of(string action) =>
        action switch
        {
            PendingActionKinds.StartInspection => StartInspection,
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };
}
