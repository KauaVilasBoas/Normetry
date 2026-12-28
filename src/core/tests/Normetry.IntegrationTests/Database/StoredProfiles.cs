namespace Normetry.IntegrationTests.Database;

/// <summary>
/// What Lumen holds for the session's tenant, read in SQL as app_core: the tenant's rows of
/// <c>core.tenant_profiles</c> (RLS) joined to Lumen's tables, which have no tenant. A stored
/// name carries the tenant's 23-character prefix; Lumen marks rows deleted instead of deleting.
/// </summary>
public static class StoredProfiles
{
    /// <summary><c>{system key} {name}</c> of each system profile, by key.</summary>
    public const string SystemNames = """
        SELECT tp.system_key || ' ' || substr(p."Name", 24) FROM core.tenant_profiles tp
        JOIN "Lumen"."Profile" p ON p."Id" = tp.id AND NOT p."IsDeleted"
        WHERE tp.system_key IS NOT NULL ORDER BY tp.system_key
        """;

    /// <summary><c>{system key} {permission}</c> of what each system profile grants.</summary>
    public const string SystemGrants = """
        SELECT tp.system_key || ' ' || pm."Code" FROM core.tenant_profiles tp
        JOIN "Lumen"."PermissionProfile" pp ON pp."ProfileId" = tp.id AND NOT pp."IsDeleted"
        JOIN "Lumen"."Permission" pm ON pm."Id" = pp."PermissionId"
        WHERE tp.system_key IS NOT NULL ORDER BY (tp.system_key || ' ' || pm."Code") COLLATE "C"
        """;

    /// <summary><c>{sub} {profile name}</c> of what each of the subs ($1) holds in the tenant.</summary>
    public const string HeldBy = """
        SELECT u.sub || ' ' || substr(p."Name", 24) FROM core.users u
        JOIN "Lumen"."UserProfile" up
            ON up."UserId"::text = u.sub AND up."ScopeId" = u.tenant_id AND NOT up."IsDeleted"
        JOIN core.tenant_profiles tp ON tp.id = up."ProfileId"
        JOIN "Lumen"."Profile" p ON p."Id" = tp.id
        WHERE u.sub = ANY($1) ORDER BY u.sub, p."Name"
        """;

    /// <summary>How many users hold the profile ($1) in any tenant.</summary>
    public const string HolderCount = """
        SELECT count(*) FROM "Lumen"."UserProfile" WHERE "ProfileId" = $1 AND NOT "IsDeleted"
        """;
}
