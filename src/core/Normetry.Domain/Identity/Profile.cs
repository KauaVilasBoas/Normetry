namespace Normetry.Domain.Identity;

/// <summary>
/// Which tenant owns a profile (<c>core.tenant_profiles</c>, ADR 016). The profile itself (its
/// name, what it grants and who holds it) is stored by Lumen.Authorization, whose profiles have no
/// tenant; this row is what makes one a tenant's own. Every tenant has three system profiles
/// (Owner, Manager, Auditor), created with the tenant, plus any it adds. System profiles keep
/// their name and are never deleted; Owner grants every permission and cannot be changed at all.
/// </summary>
public sealed class Profile
{
    public const int NameMaxLength = 100;

    private Profile(Guid tenantId, Guid id, string? systemKey)
    {
        TenantId = tenantId;
        Id = id;
        SystemKey = systemKey;
    }

    public Guid TenantId { get; private set; }

    /// <summary>The id Lumen gave the profile.</summary>
    public Guid Id { get; private set; }

    /// <summary>
    /// One of <see cref="SystemKeys"/> for a system profile, <c>null</c> for the tenant's own. It
    /// never changes, so clients and the seed find system profiles by it, not by name.
    /// </summary>
    public string? SystemKey { get; private set; }

    /// <summary>Created with the tenant: it keeps its name and cannot be deleted.</summary>
    public bool IsSystem => SystemKey is not null;

    /// <summary>Only Owner: it holds every permission of the catalog and cannot be changed.</summary>
    public bool GrantsAll => SystemKey == SystemKeys.Owner;

    /// <summary>
    /// Records that <paramref name="tenantId"/> owns the Lumen profile <paramref name="id"/>, as
    /// the system profile <paramref name="systemKey"/> or as one of its own.
    /// </summary>
    public static Profile Own(Guid tenantId, Guid id, string? systemKey = null)
    {
        if (systemKey is not null && !SystemKeys.All.Contains(systemKey))
        {
            throw new ArgumentOutOfRangeException(
                nameof(systemKey),
                systemKey,
                "Unknown system profile."
            );
        }
        return new(
            Names.RequiredId(tenantId, nameof(tenantId)),
            Names.RequiredId(id, nameof(id)),
            systemKey
        );
    }

    /// <summary>The fixed name of the system profile for <paramref name="systemKey"/>.</summary>
    public static string SystemName(string systemKey) =>
        systemKey switch
        {
            SystemKeys.Owner => "Owner",
            SystemKeys.Manager => "Manager",
            SystemKeys.Auditor => "Auditor",
            _ => throw new ArgumentOutOfRangeException(
                nameof(systemKey),
                systemKey,
                "Unknown system profile."
            ),
        };

    /// <summary>
    /// What the system profile for <paramref name="systemKey"/> grants when it is created: Owner
    /// the whole catalog (and a startup step adds what the catalog gains later), Manager every
    /// permission but <c>profiles.manage</c> and the <c>mcp</c> and <c>audit</c> areas, Auditor read and
    /// ask.
    /// </summary>
    public static IReadOnlyList<string> DefaultPermissions(string systemKey) =>
        systemKey switch
        {
            SystemKeys.Owner => Permissions.All,
            SystemKeys.Manager =>
            [
                .. Permissions.All.Where(name =>
                    name != Permissions.Profiles.Manage
                    && Permissions.AreaOf(name) != Permissions.Mcp.Area
                    && Permissions.AreaOf(name) != Permissions.Audit.Area
                ),
            ],
            SystemKeys.Auditor =>
            [
                Permissions.Establishments.Read,
                Permissions.Documents.Read,
                Permissions.Chat.Ask,
                Permissions.Inspections.Read,
                Permissions.Profiles.Read,
            ],
            _ => throw new ArgumentOutOfRangeException(
                nameof(systemKey),
                systemKey,
                "Unknown system profile."
            ),
        };

    /// <summary>
    /// <paramref name="names"/> plus the <c>area.read</c> each other permission implies, when the
    /// catalog has one: <c>documents.upload</c> brings <c>documents.read</c>. A name outside the
    /// catalog is refused.
    /// </summary>
    public static IReadOnlySet<string> WithImpliedReads(IEnumerable<string> names)
    {
        var result = names.ToHashSet(StringComparer.Ordinal);
        foreach (var name in result.ToArray())
        {
            if (!Permissions.All.Contains(name))
            {
                throw new ArgumentException(
                    $"'{name}' is not in the permission catalog.",
                    nameof(names)
                );
            }
            var read = Permissions.ReadOf(name);
            if (Permissions.All.Contains(read))
            {
                result.Add(read);
            }
        }
        return result;
    }

    /// <summary>The stable keys of the three system profiles.</summary>
    public static class SystemKeys
    {
        public const string Owner = "owner";
        public const string Manager = "manager";
        public const string Auditor = "auditor";

        public static readonly IReadOnlyList<string> All = [Owner, Manager, Auditor];
    }
}
