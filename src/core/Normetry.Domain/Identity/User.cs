namespace Normetry.Domain.Identity;

/// <summary>
/// A person of one tenant, identified by the identity provider's <c>sub</c>. The display name and
/// email come from the token's claims, only so that the tenant's administrators can tell users
/// apart; nothing authorizes on them. What the user may do comes from the profiles Lumen holds for
/// their <c>sub</c> in this tenant (ADR 016).
/// </summary>
public sealed class User
{
    /// <summary>The OpenID Connect limit for a <c>sub</c> claim.</summary>
    public const int SubMaxLength = 255;

    private User(Guid id, Guid tenantId, string sub, string? displayName, string? email)
    {
        Id = id;
        TenantId = tenantId;
        Sub = sub;
        DisplayName = displayName;
        Email = email;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public string Sub { get; private set; }

    public string? DisplayName { get; private set; }

    public string? Email { get; private set; }

    /// <summary>A new user with an id generated here (UUIDv7).</summary>
    public static User Create(Guid tenantId, string sub, string? displayName, string? email) =>
        new(
            Guid.CreateVersion7(),
            Names.RequiredId(tenantId, nameof(tenantId)),
            Names.Required(sub, SubMaxLength, nameof(sub)),
            string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            string.IsNullOrWhiteSpace(email) ? null : email.Trim()
        );
}
