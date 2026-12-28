using Lumen.Authorization.Migrations.PostgreSQL;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Normetry.Migrations.Data
{
    /// <summary>
    /// The permission catalog as Lumen permissions (ADR 016): the same <c>area.action</c> codes
    /// the core's own catalog held, one Lumen group per area. Lumen seeds nothing itself. A new
    /// permission is a new data migration; the API's startup step then gives it to every
    /// tenant's Owner, and no other profile holds it until an administrator grants it.
    /// </summary>
    public partial class SeedLumenPermissionCatalog : Migration
    {
        private static readonly (
            string Area,
            string Description,
            (string Code, string Name)[]
        )[] Groups =
        [
            (
                "establishments",
                "Establishments",
                [
                    ("establishments.read", "See establishments"),
                    ("establishments.manage", "Add establishments"),
                ]
            ),
            (
                "documents",
                "Documents",
                [
                    ("documents.read", "See documents"),
                    ("documents.upload", "Upload documents and new versions"),
                    ("documents.delete", "Delete documents"),
                ]
            ),
            ("chat", "Ask the Regulation", [("chat.ask", "Ask the regulation")]),
            (
                "inspections",
                "Simulated inspections",
                [
                    ("inspections.read", "See inspections and their progress"),
                    ("inspections.run", "Start inspections"),
                    ("inspections.review", "Review findings and action items"),
                ]
            ),
            (
                "profiles",
                "Profiles and users",
                [
                    ("profiles.read", "See profiles and users"),
                    ("profiles.manage", "Manage profiles and assign them to users"),
                ]
            ),
            (
                "mcp",
                "AI agents (MCP tools)",
                [("mcp.list_establishments", "Let an AI agent list establishments")]
            ),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var (area, description, permissions) in Groups)
            {
                migrationBuilder.SeedLumenPermissionGroup(area, description);
                foreach (var (code, name) in permissions)
                {
                    migrationBuilder.SeedLumenPermission(code, name, area);
                }
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (area, _, permissions) in Groups)
            {
                foreach (var (code, _) in permissions)
                {
                    migrationBuilder.DeleteLumenPermission(code);
                }
                migrationBuilder.DeleteLumenPermissionGroup(area);
            }
        }
    }
}
