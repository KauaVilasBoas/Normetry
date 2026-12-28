using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Normetry.Infrastructure.Persistence;

/// <summary>
/// Stops the API from starting on a role that can get around RLS: a superuser, a BYPASSRLS role,
/// or the owner of schema <c>core</c> or <c>Lumen</c> (the permission store, ADR 016) or of
/// anything in them (directly or by membership). Any of them would read every tenant or could
/// switch RLS off. Both runtime connection strings are
/// checked: <c>app_core</c> and the tenant list's <c>core_dispatcher</c>. The AI service runs the
/// same check on schema <c>ai</c>.
/// </summary>
public sealed class RuntimeRoleCheck(IConfiguration configuration) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await EnsureAsync(CoreDatabase.GetConnectionString(configuration), cancellationToken);
        await EnsureAsync(
            CoreDatabase.GetDispatcherConnectionString(configuration),
            cancellationToken,
            CoreDatabase.DispatcherConnectionStringName
        );
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Throws <see cref="InvalidOperationException"/> naming every problem found.</summary>
    public static async Task EnsureAsync(
        string connectionString,
        CancellationToken cancellationToken,
        string name = CoreDatabase.ConnectionStringName
    )
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT current_user::text, rolsuper, rolbypassrls,
                   EXISTS (SELECT FROM pg_namespace
                           WHERE nspname IN ('core', 'Lumen') AND pg_has_role(nspowner, 'MEMBER'))
                   OR EXISTS (SELECT FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                              WHERE n.nspname IN ('core', 'Lumen')
                                AND pg_has_role(c.relowner, 'MEMBER'))
            FROM pg_roles WHERE rolname = current_user
            """,
            connection
        );
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var user = reader.GetString(0);
        string[] problems =
        [
            .. new (string Reason, bool Found)[]
            {
                ("is a superuser", reader.GetBoolean(1)),
                ("has BYPASSRLS", reader.GetBoolean(2)),
                ("owns schema core or Lumen or objects in them", reader.GetBoolean(3)),
            }
                .Where(check => check.Found)
                .Select(check => check.Reason),
        ];
        if (problems.Length > 0)
        {
            throw new InvalidOperationException(
                $"ConnectionStrings:{name} connects as '{user}', which "
                    + $"{string.Join(" and ", problems)}. The API connects only as app_core and "
                    + "core_dispatcher."
            );
        }
    }
}
