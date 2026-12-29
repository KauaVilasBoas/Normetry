using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Normetry.Domain.Auditing;
using Normetry.Domain.Identity;

namespace Normetry.Infrastructure.Persistence.Configurations;

internal sealed class AuditEventConfiguration : IEntityTypeConfiguration<AuditEvent>
{
    public void Configure(EntityTypeBuilder<AuditEvent> builder)
    {
        var chat = SqlLiterals.Quote(AuditChannels.Chat);
        builder.ToTable("audit_events", table =>
        {
            table.HasCheckConstraint(
                "ck_audit_events_channel",
                $"channel IN ({SqlLiterals.List(AuditChannels.All.Order(StringComparer.Ordinal))})"
            );
            // The conversation and the confirmed proposal come with the chat channel, and
            // only with it.
            table.HasCheckConstraint(
                "ck_audit_events_chat",
                $"(channel = {chat}) = (conversation_id IS NOT NULL) AND (channel = {chat}) = (pending_action_id IS NOT NULL)"
            );
            table.HasCheckConstraint(
                "ck_audit_events_target",
                "target_id IS NULL OR target_kind IS NOT NULL"
            );
        });
        // No foreign key, not even to the tenant: a row outlives its target and its user.
        builder.HasKey(audit => new { audit.TenantId, audit.Id });
        builder.Property(audit => audit.Id).ValueGeneratedNever();
        builder.Property(audit => audit.ActorSub).HasMaxLength(User.SubMaxLength);
        builder.Property(audit => audit.Action).HasMaxLength(AuditEvent.ActionMaxLength);
        // The list: one tenant's rows, newest first, a page at a time by keyset.
        builder
            .HasIndex(audit => new
            {
                audit.TenantId,
                audit.OccurredAt,
                audit.Id,
            })
            .IsDescending(false, true, true);
    }
}
