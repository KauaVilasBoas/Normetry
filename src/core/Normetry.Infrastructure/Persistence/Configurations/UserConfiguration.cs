using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Normetry.Domain.Identity;
using Normetry.Domain.Tenancy;

namespace Normetry.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");
        // (tenant_id, id), referenced by what a user uploads or reviews.
        builder.HasKey(user => new { user.TenantId, user.Id });
        builder.Property(user => user.Id).ValueGeneratedNever();
        builder.Property(user => user.Sub).HasMaxLength(User.SubMaxLength);
        // How a request finds its caller, and the conflict target of the first sign-in.
        builder.HasIndex(user => new { user.TenantId, user.Sub }).IsUnique();

        builder
            .HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(user => user.TenantId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
