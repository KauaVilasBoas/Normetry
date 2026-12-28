using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Normetry.Domain.Identity;
using Normetry.Domain.Tenancy;

namespace Normetry.Infrastructure.Persistence.Configurations;

/// <summary>
/// <c>core.tenant_profiles</c>: which tenant owns which Lumen profile (ADR 016). Lumen's own
/// tables have no tenant and no RLS, so this table, under RLS, is what scopes a profile.
/// </summary>
internal sealed class ProfileConfiguration : IEntityTypeConfiguration<Profile>
{
    public void Configure(EntityTypeBuilder<Profile> builder)
    {
        builder.ToTable("tenant_profiles", table =>
            table.HasCheckConstraint(
                "ck_tenant_profiles_system_key",
                $"system_key IN ({SqlLiterals.List(Profile.SystemKeys.All)})"
            )
        );
        // The key leads with tenant_id like every tenant-scoped lookup (the RLS predicate
        // included).
        builder.HasKey(profile => new { profile.TenantId, profile.Id });
        builder.Property(profile => profile.Id).ValueGeneratedNever();
        builder.Property(profile => profile.SystemKey).HasMaxLength(20);
        builder.Ignore(profile => profile.IsSystem);
        builder.Ignore(profile => profile.GrantsAll);
        // A Lumen profile has one owner. Across tenants: RLS hides another tenant's row from a
        // check, never from this index.
        builder.HasIndex(profile => profile.Id).IsUnique();
        // One profile per system key and tenant, so a tenant has exactly one Owner.
        builder
            .HasIndex(profile => new { profile.TenantId, profile.SystemKey })
            .IsUnique()
            .HasFilter("system_key IS NOT NULL");

        builder
            .HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(profile => profile.TenantId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
