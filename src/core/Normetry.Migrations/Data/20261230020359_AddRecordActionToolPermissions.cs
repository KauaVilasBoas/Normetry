using Lumen.Authorization.Migrations.PostgreSQL;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Normetry.Migrations.Data
{
    /// <summary>
    /// The permissions of the chat's three write tools that act on a record (#278, ADR 019), in
    /// the existing <c>mcp</c> group. The API's startup step gives them to every tenant's Owner;
    /// no other profile, existing or new, holds one until an administrator grants it.
    /// </summary>
    public partial class AddRecordActionToolPermissions : Migration
    {
        private const string Area = "mcp";

        private static readonly (string Code, string Description)[] Added =
        [
            ("mcp.set_document_expiry", "Let the assistant propose a document's expiry date"),
            (
                "mcp.set_action_item_status",
                "Let the assistant propose marking an action item done or reopening it"
            ),
            ("mcp.review_finding", "Let the assistant propose accepting or rejecting a finding"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var (code, description) in Added)
            {
                migrationBuilder.SeedLumenPermission(code, description, Area);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (code, _) in Added)
            {
                migrationBuilder.DeleteLumenPermission(code);
            }
        }
    }
}
