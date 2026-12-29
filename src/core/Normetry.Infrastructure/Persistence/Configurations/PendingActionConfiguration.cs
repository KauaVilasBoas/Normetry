using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Normetry.Domain.Establishments;
using Normetry.Domain.Identity;
using Normetry.Domain.PendingActions;

namespace Normetry.Infrastructure.Persistence.Configurations;

internal sealed class PendingActionConfiguration : IEntityTypeConfiguration<PendingAction>
{
    public void Configure(EntityTypeBuilder<PendingAction> builder)
    {
        var pending = SqlLiterals.Quote(nameof(PendingActionStatus.Pending));
        var confirmed = SqlLiterals.Quote(nameof(PendingActionStatus.Confirmed));
        builder.ToTable("pending_actions", table =>
        {
            table.HasCheckConstraint(
                "ck_pending_actions_status",
                $"status IN ({SqlLiterals.List<PendingActionStatus>()})"
            );
            table.HasCheckConstraint(
                "ck_pending_actions_action",
                $"action IN ({SqlLiterals.List(PendingActionKinds.All.Order(StringComparer.Ordinal))})"
            );
            // Decided exactly when it left Pending, and only a confirmed one has a result.
            table.HasCheckConstraint(
                "ck_pending_actions_decided",
                $"(status = {pending}) = (decided_at IS NULL)"
            );
            table.HasCheckConstraint(
                "ck_pending_actions_result",
                $"result_id IS NULL OR status = {confirmed}"
            );
        });
        builder.HasKey(action => new { action.TenantId, action.Id });
        builder.Property(action => action.Id).ValueGeneratedNever();
        builder.Property(action => action.UserSub).HasMaxLength(User.SubMaxLength);
        builder.Property(action => action.Action).HasMaxLength(PendingAction.ActionMaxLength);
        builder.Property(action => action.Arguments).HasColumnType("jsonb");
        builder.Property(action => action.Status).HasConversion<string>().HasMaxLength(20);

        // The composite key keeps a pending action of one tenant from pointing at another
        // tenant's establishment even by id: foreign key checks do not go through RLS. No key to
        // the conversation, which the AI service owns, or to the user, who is a sub.
        builder
            .HasOne<Establishment>()
            .WithMany()
            .HasForeignKey(action => new { action.TenantId, action.EstablishmentId })
            .HasPrincipalKey(establishment => new { establishment.TenantId, establishment.Id })
            .OnDelete(DeleteBehavior.Restrict);

        // A user's cards of one conversation, oldest first.
        builder.HasIndex(action => new
        {
            action.TenantId,
            action.UserSub,
            action.ConversationId,
            action.CreatedAt,
        });
        // The count of a user's pending ones that have not expired, taken under the proposal
        // lock on every proposal: decided rows, which only pile up, stay out of it.
        builder
            .HasIndex(action => new
            {
                action.TenantId,
                action.UserSub,
                action.ExpiresAt,
            })
            .HasFilter($"status = {pending}");
    }
}
