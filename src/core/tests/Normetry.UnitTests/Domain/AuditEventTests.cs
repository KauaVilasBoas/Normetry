using Normetry.Domain.Auditing;
using Xunit;

namespace Normetry.UnitTests.Domain;

public sealed class AuditEventTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_event_keeps_what_it_is_given_and_is_ui_without_a_chat_confirmation()
    {
        var target = Guid.NewGuid();

        var audit = AuditEvent.Record(
            Tenant,
            Now,
            "sub-1",
            "DeleteDocument",
            AuditEvent.Succeeded,
            (AuditTargetKinds.Document, target)
        );

        Assert.Equal(7, audit.Id.Version);
        Assert.Equal(
            (Tenant, Now, "sub-1", "DeleteDocument", "succeeded"),
            (audit.TenantId, audit.OccurredAt, audit.ActorSub, audit.Action, audit.Outcome)
        );
        Assert.Equal(("document", target), (audit.TargetKind, audit.TargetId));
        Assert.Equal("ui", audit.Channel);
        Assert.Null(audit.ConversationId);
        Assert.Null(audit.PendingActionId);
    }

    [Fact]
    public void A_chat_confirmation_makes_the_event_chat_with_both_ids()
    {
        var (conversation, pendingAction) = (Guid.NewGuid(), Guid.NewGuid());

        var audit = AuditEvent.Record(
            Tenant,
            Now,
            "sub-1",
            "StartInspection",
            "inspection_running",
            (AuditTargetKinds.Inspection, null),
            (conversation, pendingAction)
        );

        Assert.Equal("chat", audit.Channel);
        Assert.Equal((conversation, pendingAction), (audit.ConversationId, audit.PendingActionId));
        Assert.Equal(("inspection", null), (audit.TargetKind, audit.TargetId));
        Assert.Equal("inspection_running", audit.Outcome);
    }

    [Fact]
    public void An_event_without_a_target_has_neither_kind_nor_id()
    {
        var audit = AuditEvent.Record(Tenant, Now, "sub-1", "Anything", AuditEvent.Unexpected);

        Assert.Null(audit.TargetKind);
        Assert.Null(audit.TargetId);
    }

    [Fact]
    public void An_event_refuses_what_is_missing_or_not_a_fixed_name()
    {
        Assert.Throws<ArgumentException>(() =>
            AuditEvent.Record(Guid.Empty, Now, "sub", "Action", "ok")
        );
        Assert.Throws<ArgumentException>(() => AuditEvent.Record(Tenant, Now, " ", "Action", "ok"));
        Assert.Throws<ArgumentException>(() => AuditEvent.Record(Tenant, Now, "sub", "", "ok"));
        Assert.Throws<ArgumentException>(() =>
            AuditEvent.Record(
                Tenant,
                Now,
                "sub",
                new string('a', AuditEvent.ActionMaxLength + 1),
                "ok"
            )
        );
        Assert.Throws<ArgumentException>(() => AuditEvent.Record(Tenant, Now, "sub", "Action", ""));
        // A kind outside the fixed list could be a user's text.
        Assert.Throws<ArgumentException>(() =>
            AuditEvent.Record(Tenant, Now, "sub", "Action", "ok", ("My kitchen", Guid.NewGuid()))
        );
        Assert.Throws<ArgumentException>(() =>
            AuditEvent.Record(
                Tenant,
                Now,
                "sub",
                "Action",
                "ok",
                chat: (Guid.Empty, Guid.NewGuid())
            )
        );
    }

    [Fact]
    public void Nothing_changes_an_event_after_it_is_written()
    {
        Assert.DoesNotContain(typeof(AuditEvent).GetProperties(), property =>
            property.SetMethod is { IsPublic: true }
        );
        // Only the factory, the property getters and what every object has.
        Assert.Equal(
            [nameof(AuditEvent.Record)],
            typeof(AuditEvent)
                .GetMethods()
                .Where(method =>
                    method.DeclaringType == typeof(AuditEvent) && !method.IsSpecialName
                )
                .Select(method => method.Name)
        );
    }
}
