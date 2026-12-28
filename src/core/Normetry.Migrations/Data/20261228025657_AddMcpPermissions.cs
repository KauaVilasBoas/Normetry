using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Normetry.Migrations.Data
{
    /// <summary>
    /// The first MCP tool permission. Owner gets it through <c>grants_all</c>; no other profile,
    /// existing or new, holds it until an administrator of the tenant grants it.
    /// </summary>
    public partial class AddMcpPermissions : Migration
    {
        private const string Name = "mcp.list_establishments";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "permissions",
                schema: "core",
                column: "name",
                value: Name
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "permissions",
                schema: "core",
                keyColumn: "name",
                keyValue: Name
            );
        }
    }
}
