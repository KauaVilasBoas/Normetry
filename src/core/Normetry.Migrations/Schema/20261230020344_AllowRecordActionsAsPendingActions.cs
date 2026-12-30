using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Normetry.Migrations.Schema
{
    /// <summary>
    /// The chat's three actions on a record (#278, ADR 019) join the codes
    /// core.pending_actions accepts. Their arguments go in the existing <c>arguments</c> column.
    /// </summary>
    public partial class AllowRecordActionsAsPendingActions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_pending_actions_action",
                schema: "core",
                table: "pending_actions"
            );

            migrationBuilder.AddCheckConstraint(
                name: "ck_pending_actions_action",
                schema: "core",
                table: "pending_actions",
                sql: "action IN ('review_finding', 'set_action_item_status', 'set_document_expiry', 'start_inspection')"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Fails once a row holds one of the new codes: a schema migration deletes no rows,
            // so those pending actions have to be dealt with by hand before going back.
            migrationBuilder.DropCheckConstraint(
                name: "ck_pending_actions_action",
                schema: "core",
                table: "pending_actions"
            );

            migrationBuilder.AddCheckConstraint(
                name: "ck_pending_actions_action",
                schema: "core",
                table: "pending_actions",
                sql: "action IN ('start_inspection')"
            );
        }
    }
}
