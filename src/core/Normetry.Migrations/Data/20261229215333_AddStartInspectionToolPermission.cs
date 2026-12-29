using Lumen.Authorization.Migrations.PostgreSQL;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Normetry.Migrations.Data
{
    /// <summary>
    /// The permission of the chat's first write tool, <c>start_inspection</c> (ADR 018), in the
    /// existing <c>mcp</c> group. The API's startup step gives it to every tenant's Owner; no
    /// other profile, existing or new, holds it until an administrator grants it.
    /// </summary>
    public partial class AddStartInspectionToolPermission : Migration
    {
        private const string Area = "mcp";
        private const string Code = "mcp.start_inspection";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SeedLumenPermission(
                Code,
                "Let the assistant propose starting an inspection",
                Area
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteLumenPermission(Code);
        }
    }
}
