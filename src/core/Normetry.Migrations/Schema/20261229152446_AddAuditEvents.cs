using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Normetry.Migrations.Schema
{
    /// <summary>
    /// The tenant-owned core.audit_events (ADR 017): one row per attempted command, with RLS
    /// forced (the rls-table skill). It is append-only for app_core, twice over: the role keeps
    /// only INSERT and SELECT, and no policy covers an UPDATE or a DELETE. No foreign key: a row
    /// outlives its target and its user.
    /// </summary>
    public partial class AddAuditEvents : Migration
    {
        private const string CurrentTenant =
            "(SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "audit_events",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    actor_sub = table.Column<string>(
                        type: "character varying(255)",
                        maxLength: 255,
                        nullable: false
                    ),
                    action = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    target_kind = table.Column<string>(type: "text", nullable: true),
                    target_id = table.Column<Guid>(type: "uuid", nullable: true),
                    channel = table.Column<string>(type: "text", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    pending_action_id = table.Column<Guid>(type: "uuid", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_events", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_audit_events_channel", "channel IN ('chat', 'ui')");
                    table.CheckConstraint(
                        "ck_audit_events_chat",
                        "(channel = 'chat') = (conversation_id IS NOT NULL) AND (channel = 'chat') = (pending_action_id IS NOT NULL)"
                    );
                    table.CheckConstraint(
                        "ck_audit_events_target",
                        "target_id IS NULL OR target_kind IS NOT NULL"
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_tenant_id_occurred_at_id",
                schema: "core",
                table: "audit_events",
                columns: new[] { "tenant_id", "occurred_at", "id" },
                descending: new[] { false, true, true }
            );

            migrationBuilder.Sql("ALTER TABLE core.audit_events ENABLE ROW LEVEL SECURITY");
            migrationBuilder.Sql("ALTER TABLE core.audit_events FORCE ROW LEVEL SECURITY");
            migrationBuilder.Sql(
                $"""
                CREATE POLICY audit_events_select ON core.audit_events
                    FOR SELECT TO app_core
                    USING (tenant_id = {CurrentTenant})
                """
            );
            migrationBuilder.Sql(
                $"""
                CREATE POLICY audit_events_insert ON core.audit_events
                    FOR INSERT TO app_core
                    WITH CHECK (tenant_id = {CurrentTenant})
                """
            );
            // The default privileges give app_core all four; the trail keeps only the two.
            migrationBuilder.Sql("REVOKE UPDATE, DELETE ON core.audit_events FROM app_core");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dropping the table drops its policies and grants.
            migrationBuilder.DropTable(name: "audit_events", schema: "core");
        }
    }
}
