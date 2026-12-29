using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Normetry.Migrations.Schema
{
    /// <summary>
    /// The tenant-owned core.pending_actions (ADR 018): what the chat proposed and a user has
    /// yet to confirm, with RLS forced (the rls-table skill). app_core inserts a proposal and
    /// updates its status, and never deletes one: a decided or expired proposal stays on record.
    /// </summary>
    public partial class CreatePendingActions : Migration
    {
        private const string CurrentTenant =
            "(SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "pending_actions",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_sub = table.Column<string>(
                        type: "character varying(255)",
                        maxLength: 255,
                        nullable: false
                    ),
                    establishment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(
                        type: "character varying(50)",
                        maxLength: 50,
                        nullable: false
                    ),
                    arguments = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: false
                    ),
                    created_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    expires_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    decided_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    result_id = table.Column<Guid>(type: "uuid", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_pending_actions", x => new { x.tenant_id, x.id });
                    table.CheckConstraint(
                        "ck_pending_actions_action",
                        "action IN ('start_inspection')"
                    );
                    table.CheckConstraint(
                        "ck_pending_actions_decided",
                        "(status = 'Pending') = (decided_at IS NULL)"
                    );
                    table.CheckConstraint(
                        "ck_pending_actions_result",
                        "result_id IS NULL OR status = 'Confirmed'"
                    );
                    table.CheckConstraint(
                        "ck_pending_actions_status",
                        "status IN ('Pending', 'Confirmed', 'Cancelled')"
                    );
                    table.ForeignKey(
                        name: "fk_pending_actions_establishments_tenant_id_establishment_id",
                        columns: x => new { x.tenant_id, x.establishment_id },
                        principalSchema: "core",
                        principalTable: "establishments",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "ix_pending_actions_tenant_id_establishment_id",
                schema: "core",
                table: "pending_actions",
                columns: new[] { "tenant_id", "establishment_id" }
            );

            migrationBuilder.CreateIndex(
                name: "ix_pending_actions_tenant_id_user_sub_conversation_id_created_",
                schema: "core",
                table: "pending_actions",
                columns: new[] { "tenant_id", "user_sub", "conversation_id", "created_at" }
            );

            migrationBuilder.CreateIndex(
                name: "ix_pending_actions_tenant_id_user_sub_expires_at",
                schema: "core",
                table: "pending_actions",
                columns: new[] { "tenant_id", "user_sub", "expires_at" },
                filter: "status = 'Pending'"
            );

            migrationBuilder.Sql("ALTER TABLE core.pending_actions ENABLE ROW LEVEL SECURITY");
            migrationBuilder.Sql("ALTER TABLE core.pending_actions FORCE ROW LEVEL SECURITY");
            migrationBuilder.Sql(
                $"""
                CREATE POLICY pending_actions_tenant ON core.pending_actions FOR ALL TO app_core
                    USING (tenant_id = {CurrentTenant})
                    WITH CHECK (tenant_id = {CurrentTenant})
                """
            );
            // The default privileges give app_core all four.
            migrationBuilder.Sql("REVOKE DELETE ON core.pending_actions FROM app_core");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dropping the table drops its policy and grants.
            migrationBuilder.DropTable(name: "pending_actions", schema: "core");
        }
    }
}
