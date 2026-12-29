using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Normetry.Application.Abstractions;
using Normetry.Application.Auditing;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Auditing;
using Normetry.Infrastructure.Persistence;

namespace Normetry.Infrastructure.Auditing;

/// <summary>
/// Writes the audit row of a command that implements <see cref="IAuditedCommand"/> (ADR 017);
/// any other request leaves nothing. <c>TransactionBehavior</c> calls it: the row of a command
/// that succeeded joins the command's own unit of work, and the row of one that was refused or
/// threw is saved alone, after the rollback. A row holds ids and fixed names only.
/// </summary>
internal sealed class CommandAudit(
    CoreDbContext db,
    IServiceProvider services,
    TimeProvider clock,
    ILogger<CommandAudit> logger
)
{
    private const string CommandSuffix = "Command";

    /// <summary>
    /// Adds the row to the request's unit of work, so it commits with the change or not at all.
    /// </summary>
    public void Succeeded(object request, Result result)
    {
        if (request is IAuditedCommand command)
        {
            var target = command.Target;
            db.AuditEvents.Add(
                Event(
                    command,
                    target is { Id: null }
                        ? target with
                        {
                            Id = command.CreatedId(result),
                        }
                        : target,
                    AuditEvent.Succeeded
                )
            );
        }
    }

    /// <summary>
    /// Saves the row in a transaction of its own, once the command's transaction is gone.
    /// <paramref name="outcome"/> is the refusal's error code, or <see cref="AuditEvent.Unexpected"/>
    /// for an exception. Never throws: a row that cannot be written is logged with the command's
    /// type name and the error's, and the caller still gets the refusal it was about to get.
    /// </summary>
    public async Task RefusedAsync(object request, string outcome)
    {
        if (request is not IAuditedCommand command)
        {
            return;
        }
        AuditEvent? row = null;
        try
        {
            // Whatever the command tracked was rolled back and must not be saved with the row.
            db.ChangeTracker.Clear();
            // A new transaction on the same context, so the interceptor sets the tenant again.
            // Not the request's cancellation token: the refusal is recorded even when the caller
            // has gone.
            await using var transaction = await db.Database.BeginTransactionAsync(
                CancellationToken.None
            );
            row = Event(command, command.Target, outcome);
            db.AuditEvents.Add(row);
            await db.SaveChangesAsync(CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
        }
        catch (Exception error)
        {
            // The caller still gets the refusal or the exception it was about to get. Type
            // names only: neither the command's values nor the error's message reach the log.
            // Nothing here may throw.
            Forget(row);
            logger.LogWarning(
                "The audit row of a refused {Command} was not written ({Error})",
                command.GetType().Name,
                error.GetType().Name
            );
        }
    }

    /// <summary>
    /// Stops tracking a row that was not written, so a later command of the scope does not save
    /// it with its own change. Never throws.
    /// </summary>
    private void Forget(AuditEvent? row)
    {
        try
        {
            if (row is not null)
            {
                db.Entry(row).State = EntityState.Detached;
            }
        }
        catch (Exception)
        {
            // The caller's refusal or exception matters more than this row.
        }
    }

    private AuditEvent Event(IAuditedCommand command, AuditTarget? target, string outcome)
    {
        // Resolved here, not in the constructor: a background scope that only runs commands
        // left out of the trail has no user.
        var origin = services.GetRequiredService<IAuditOrigin>();
        return AuditEvent.Record(
            services.GetRequiredService<ITenantContext>().TenantId,
            clock.GetUtcNow(),
            services.GetRequiredService<ICurrentUser>().Sub,
            ActionOf(command.GetType()),
            outcome,
            target is null ? null : (target.Kind, target.Id),
            origin is { ConversationId: { } conversation, PendingActionId: { } pendingAction }
                ? (conversation, pendingAction)
                : null
        );
    }

    /// <summary>The command's type name without <c>Command</c>: <c>StartInspection</c>.</summary>
    internal static string ActionOf(Type command) =>
        command.Name.EndsWith(CommandSuffix, StringComparison.Ordinal)
            ? command.Name[..^CommandSuffix.Length]
            : command.Name;
}
