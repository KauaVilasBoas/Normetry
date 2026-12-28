using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Normetry.Migrations.Schema
{
    /// <summary>
    /// Lumen.Authorization becomes the permission store (ADR 016). Its tables (schema
    /// <c>Lumen</c>) exist already: the migration step applies Lumen's own migrations before
    /// these. The core's catalog, profiles and links go, rows included (no deployed data), and
    /// <c>core.tenant_profiles</c> records which tenant owns which Lumen profile. Users stay.
    /// </summary>
    public partial class StoreProfilesInLumen : Migration
    {
        private const string CurrentTenant =
            "(SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid)";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Dropping the tables drops their policies and grants.
            migrationBuilder.DropTable(name: "profile_permissions", schema: "core");
            migrationBuilder.DropTable(name: "user_profiles", schema: "core");
            migrationBuilder.DropTable(name: "profiles", schema: "core");
            migrationBuilder.DropTable(name: "permissions", schema: "core");

            migrationBuilder.CreateTable(
                name: "tenant_profiles",
                schema: "core",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    system_key = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tenant_profiles", x => new { x.tenant_id, x.id });
                    table.CheckConstraint(
                        "ck_tenant_profiles_system_key",
                        "system_key IN ('owner', 'manager', 'auditor')"
                    );
                    table.ForeignKey(
                        name: "fk_tenant_profiles_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "core",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "ix_tenant_profiles_id",
                schema: "core",
                table: "tenant_profiles",
                column: "id",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "ix_tenant_profiles_tenant_id_system_key",
                schema: "core",
                table: "tenant_profiles",
                columns: new[] { "tenant_id", "system_key" },
                unique: true,
                filter: "system_key IS NOT NULL"
            );

            // FORCE makes RLS bind the owner too. A session sees, claims and releases only its
            // own tenant's profiles.
            migrationBuilder.Sql("ALTER TABLE core.tenant_profiles ENABLE ROW LEVEL SECURITY");
            migrationBuilder.Sql("ALTER TABLE core.tenant_profiles FORCE ROW LEVEL SECURITY");
            migrationBuilder.Sql(
                $"""
                CREATE POLICY tenant_profiles_tenant ON core.tenant_profiles FOR ALL TO app_core
                    USING (tenant_id = {CurrentTenant})
                    WITH CHECK (tenant_id = {CurrentTenant})
                """
            );
            // A row is added with its profile and removed with it, never changed. UPDATE stays
            // all the same: the row is locked (SELECT ... FOR UPDATE) before its profile changes.

            // Schema Lumen has no default privileges: app_core gets exactly what the library
            // does at runtime. It reads the catalog, which only data migrations write, and it
            // adds and changes profiles, their permissions and their assignments. Lumen marks
            // rows deleted and never deletes one, so there is no DELETE. Its tables have no
            // tenant column and no RLS; its migrations history is left without any grant.
            migrationBuilder.Sql(
                """GRANT SELECT ON "Lumen"."Permission", "Lumen"."PermissionGroup" TO app_core"""
            );
            migrationBuilder.Sql(
                """
                GRANT SELECT, INSERT, UPDATE
                    ON "Lumen"."Profile", "Lumen"."PermissionProfile", "Lumen"."UserProfile"
                    TO app_core
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                REVOKE ALL ON "Lumen"."Permission", "Lumen"."PermissionGroup", "Lumen"."Profile",
                    "Lumen"."PermissionProfile", "Lumen"."UserProfile"
                    FROM app_core
                """
            );
            // Dropping the table drops its policy and grants.
            migrationBuilder.DropTable(name: "tenant_profiles", schema: "core");

            migrationBuilder.CreateTable(
                name: "permissions",
                schema: "core",
                columns: table => new
                {
                    name = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_permissions", x => x.name);
                }
            );

            migrationBuilder.CreateTable(
                name: "profiles",
                schema: "core",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                    system_key = table.Column<string>(
                        type: "character varying(20)",
                        maxLength: 20,
                        nullable: true
                    ),
                    grants_all = table.Column<bool>(type: "boolean", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_profiles", x => new { x.tenant_id, x.id });
                    table.CheckConstraint(
                        "ck_profiles_grants_all",
                        "grants_all = (coalesce(system_key, '') = 'owner')"
                    );
                    table.CheckConstraint(
                        "ck_profiles_system_key",
                        "system_key IN ('owner', 'manager', 'auditor')"
                    );
                    table.ForeignKey(
                        name: "fk_profiles_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "core",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "user_profiles",
                schema: "core",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_profiles", x => new
                    {
                        x.tenant_id,
                        x.user_id,
                        x.profile_id,
                    });
                    table.ForeignKey(
                        name: "fk_user_profiles_profiles_tenant_id_profile_id",
                        columns: x => new { x.tenant_id, x.profile_id },
                        principalSchema: "core",
                        principalTable: "profiles",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade
                    );
                    table.ForeignKey(
                        name: "fk_user_profiles_users_tenant_id_user_id",
                        columns: x => new { x.tenant_id, x.user_id },
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "profile_permissions",
                schema: "core",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    permission = table.Column<string>(
                        type: "character varying(100)",
                        maxLength: 100,
                        nullable: false
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_profile_permissions", x => new
                    {
                        x.tenant_id,
                        x.profile_id,
                        x.permission,
                    });
                    table.ForeignKey(
                        name: "fk_profile_permissions_permissions_permission",
                        column: x => x.permission,
                        principalSchema: "core",
                        principalTable: "permissions",
                        principalColumn: "name",
                        onDelete: ReferentialAction.Restrict
                    );
                    table.ForeignKey(
                        name: "fk_profile_permissions_profiles_tenant_id_profile_id",
                        columns: x => new { x.tenant_id, x.profile_id },
                        principalSchema: "core",
                        principalTable: "profiles",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "ix_profile_permissions_permission",
                schema: "core",
                table: "profile_permissions",
                column: "permission"
            );

            migrationBuilder.CreateIndex(
                name: "ix_user_profiles_tenant_id_profile_id",
                schema: "core",
                table: "user_profiles",
                columns: new[] { "tenant_id", "profile_id" }
            );

            migrationBuilder.CreateIndex(
                name: "ix_profiles_tenant_id_name",
                schema: "core",
                table: "profiles",
                columns: new[] { "tenant_id", "name" },
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "ix_profiles_tenant_id_system_key",
                schema: "core",
                table: "profiles",
                columns: new[] { "tenant_id", "system_key" },
                unique: true,
                filter: "system_key IS NOT NULL"
            );

            // As CreateUsersProfilesAndPermissions left them. The catalog comes back empty: its
            // rows are the earlier data migrations'.
            migrationBuilder.Sql("REVOKE INSERT, UPDATE, DELETE ON core.permissions FROM app_core");
            foreach (var table in new[] { "profiles", "profile_permissions", "user_profiles" })
            {
                migrationBuilder.Sql($"ALTER TABLE core.{table} ENABLE ROW LEVEL SECURITY");
                migrationBuilder.Sql($"ALTER TABLE core.{table} FORCE ROW LEVEL SECURITY");
                migrationBuilder.Sql(
                    $"""
                    CREATE POLICY {table}_tenant ON core.{table} FOR ALL TO app_core
                        USING (tenant_id = {CurrentTenant})
                        WITH CHECK (tenant_id = {CurrentTenant})
                    """
                );
            }
            migrationBuilder.Sql(
                "REVOKE UPDATE ON core.profile_permissions, core.user_profiles FROM app_core"
            );
        }
    }
}
