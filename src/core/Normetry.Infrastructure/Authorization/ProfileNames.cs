using System.Buffers.Text;
using Normetry.Domain.Identity;

namespace Normetry.Infrastructure.Authorization;

/// <summary>
/// How a tenant's profile is written in Lumen, whose profile names are unique across the whole
/// database: the name carries the tenant's id in front, so two tenants can each have a "Kitchen",
/// and one name per tenant is Lumen's own unique index. The description says what the profile is
/// to Normetry; no user text goes there.
/// </summary>
internal static class ProfileNames
{
    private const char Separator = ':';

    // The tenant id as 22 characters of base64url instead of 32 of hex: with the separator, a
    // name of Profile.NameMaxLength (100) still fits Lumen's 128.
    private const int PrefixLength = 23;

    public const string CustomDescription = "custom";

    /// <summary>The description of every tenant's Owner, which the startup step looks for.</summary>
    public static readonly string OwnerDescription = SystemDescription(Profile.SystemKeys.Owner);

    public static string DescriptionOf(string? systemKey) =>
        systemKey is null ? CustomDescription : SystemDescription(systemKey);

    public static string Stored(Guid tenant, string name) =>
        $"{Base64Url.EncodeToString(tenant.ToByteArray())}{Separator}{name}";

    /// <summary>The name as the tenant wrote it; a name without a tenant's prefix as it is.</summary>
    public static string Display(string stored) =>
        TenantOf(stored) is null ? stored : stored[PrefixLength..];

    /// <summary>The tenant in front of a stored name, or none when it has no such prefix.</summary>
    public static Guid? TenantOf(string stored)
    {
        var bytes = new byte[16];
        return
            stored.Length >= PrefixLength
            && stored[PrefixLength - 1] == Separator
            && Base64Url.TryDecodeFromChars(stored.AsSpan(0, PrefixLength - 1), bytes, out var n)
            && n == bytes.Length
            ? new Guid(bytes)
            : null;
    }

    private static string SystemDescription(string systemKey) => $"system:{systemKey}";
}
