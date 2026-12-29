using Microsoft.EntityFrameworkCore;
using Normetry.Application.Inspections;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.BuildingBlocks.Results;
using Normetry.Domain.Auditing;
using Normetry.Infrastructure.Auditing;
using Normetry.Infrastructure.Persistence.Configurations;
using Npgsql;

namespace Normetry.Infrastructure.Persistence;

/// <summary>
/// Runs every request, queries included, in one transaction, which the interceptor scopes to the
/// request's tenant. A successful command saves its changes and commits; a failed result or an
/// exception rolls back, and a query never commits. A unique index that refuses the save in a
/// race the handler's own check cannot see (two concurrent requests) becomes that index's
/// refusal instead of a 500. After the commit it runs the scope's <see cref="AfterCommit"/> work.
/// It also leaves the command's audit row (<see cref="CommandAudit"/>, ADR 017): with the change
/// when it succeeded, and alone, after the rollback, when it was refused or threw.
/// </summary>
internal sealed class TransactionBehavior<TRequest, TResult>(
    CoreDbContext db,
    AfterCommit afterCommit,
    CommandAudit audit
) : IPipelineBehavior<TRequest, TResult>
    where TRequest : IRequest<TResult>
    where TResult : Result, IFailureFactory<TResult>
{
    // Unique indexes whose violation is an expected refusal, by name.
    private static readonly Dictionary<string, Error> UniqueRefusals = new()
    {
        [InspectionConfiguration.InFlightIndex] = InspectionErrors.Running,
    };

    private static readonly bool IsQuery = typeof(TRequest)
        .GetInterfaces()
        .Any(contract =>
            contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IQuery<>)
        );

    public async Task<TResult> HandleAsync(
        TRequest request,
        Func<Task<TResult>> next,
        CancellationToken cancellationToken
    )
    {
        TResult result;
        try
        {
            result = await RunAsync(request, next, cancellationToken);
        }
        catch
        {
            await audit.RefusedAsync(request, AuditEvent.Unexpected);
            throw;
        }
        if (!result.IsSuccess)
        {
            await audit.RefusedAsync(request, result.Error.Code);
        }
        else if (!IsQuery)
        {
            afterCommit.Run();
        }
        return result;
    }

    // The transaction is gone when this returns or throws: committed, or rolled back by its
    // disposal, so the audit row of a refusal gets a transaction of its own.
    private async Task<TResult> RunAsync(
        TRequest request,
        Func<Task<TResult>> next,
        CancellationToken cancellationToken
    )
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var result = await next();
        if (result.IsSuccess && !IsQuery)
        {
            audit.Succeeded(request, result);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException error)
                when (error.InnerException
                        is PostgresException
                        {
                            SqlState: PostgresErrorCodes.UniqueViolation,
                            ConstraintName: { } constraint,
                        }
                    && UniqueRefusals.TryGetValue(constraint, out var refusal)
                )
            {
                // The transaction is aborted; disposing it rolls back.
                return TResult.Failure(refusal);
            }
            await transaction.CommitAsync(cancellationToken);
        }
        return result;
    }
}
