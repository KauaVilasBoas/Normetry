using FluentValidation;
using Normetry.Domain.Auditing;
using Normetry.Domain.Identity;

namespace Normetry.Application.Auditing.ListAuditEvents;

internal sealed class ListAuditEventsValidator : AbstractValidator<ListAuditEventsQuery>
{
    public ListAuditEventsValidator()
    {
        RuleFor(query => query.Limit).InclusiveBetween(1, ListAuditEventsQuery.MaxLimit);
        RuleFor(query => query.UserId).MaximumLength(User.SubMaxLength);
        RuleFor(query => query.Action).MaximumLength(AuditEvent.ActionMaxLength);
        RuleFor(query => query.Channel)
            .Must(AuditChannels.All.Contains!)
            .WithMessage("The channel is ui or chat.")
            .When(query => query.Channel is not null);
        RuleFor(query => query.Before)
            .Must(before => AuditCursor.TryParse(before) is not null)
            .WithMessage("Send the cursor a previous page returned.")
            .When(query => query.Before is not null);
    }
}
