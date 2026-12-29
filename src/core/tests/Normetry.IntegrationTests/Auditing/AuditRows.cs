using System.Text.Json;
using Normetry.IntegrationTests.Database;

namespace Normetry.IntegrationTests.Auditing;

/// <summary>A row of <c>core.audit_events</c>, read in SQL as app_core.</summary>
public sealed record AuditRow(
    Guid Id,
    Guid TenantId,
    DateTimeOffset OccurredAt,
    string ActorSub,
    string Action,
    string? TargetKind,
    Guid? TargetId,
    string Channel,
    string Outcome,
    Guid? ConversationId,
    Guid? PendingActionId
);

public static class AuditRows
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>The tenant's rows, oldest first.</summary>
    public static async Task<AuditRow[]> OfAsync(DatabaseFixture db, Guid tenant) =>
        [
            .. (await TextOfAsync(db, tenant)).Select(row =>
                JsonSerializer.Deserialize<AuditRow>(row, Json)!
            ),
        ];

    /// <summary>The tenant's rows as JSON text, every column included, oldest first.</summary>
    public static async Task<List<string>> TextOfAsync(DatabaseFixture db, Guid tenant)
    {
        await using var session = await Session.BeginAsync(db.ConnectionString("app_core"), tenant);
        return await session.ColumnAsync<string>(
            "SELECT row_to_json(a)::text FROM core.audit_events a ORDER BY occurred_at, id"
        );
    }
}
