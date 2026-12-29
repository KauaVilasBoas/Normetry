using Lumen.Authorization.Migrations.PostgreSQL;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Normetry.Migrations.Data
{
    /// <summary>
    /// The permission to read the audit trail (ADR 017), in a Lumen group of its own. The API's
    /// startup step gives it to every tenant's Owner; no other profile, existing or new, holds
    /// it until an administrator grants it.
    /// </summary>
    public partial class AddAuditReadPermission : Migration
    {
        private const string Area = "audit";
        private const string Code = "audit.read";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.SeedLumenPermissionGroup(Area, "Audit trail");
            migrationBuilder.SeedLumenPermission(Code, "See the audit trail", Area);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteLumenPermission(Code);
            migrationBuilder.DeleteLumenPermissionGroup(Area);
        }
    }
}
