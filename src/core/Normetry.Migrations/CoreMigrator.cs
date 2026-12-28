using Lumen.Authorization;
using Lumen.Authorization.Migrations.PostgreSQL;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Normetry.Infrastructure;
using Normetry.Infrastructure.Persistence;
using Npgsql;

namespace Normetry.Migrations;

public static class CoreMigrator
{
    /// <summary>The only setting: the <c>core_owner</c> connection string.</summary>
    public static readonly string ConnectionStringVariable = HostingKeys.ConnectionStringVariableOf(
        HostingKeys.MigrationsConnectionString
    );

    /// <summary>
    /// Applies Lumen.Authorization's migrations (schema <c>Lumen</c>, ADR 016), then every
    /// pending migration in <c>Schema/</c> and <c>Data/</c> (one history), all as the owner role.
    /// Lumen's go first: the core's grant on its tables and seed its catalog. EF Core refuses to
    /// run when the model has changes no migration covers.
    /// </summary>
    public static async Task RunAsync(
        string connectionString,
        TextWriter output,
        CancellationToken cancellationToken
    )
    {
        await MigrateLumenAsync(connectionString, cancellationToken);
        await output.WriteLineAsync("The Lumen schema is up to date.");

        await using var db = CreateDbContext(connectionString);
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToArray();
        foreach (var migration in pending)
        {
            await output.WriteLineAsync($"Applying {migration}");
        }

        await db.Database.MigrateAsync(cancellationToken);
        await output.WriteLineAsync(
            pending.Length == 0
                ? "The core schema is up to date."
                : $"Applied {pending.Length} migration(s)."
        );
    }

    /// <summary>
    /// Lumen applies its own migrations from a hosted service the API never registers: no
    /// running service holds the owner's credentials. Its context is internal and names no
    /// history table, so EF Core's default, without a schema, would land in <c>public</c>, where
    /// nobody may create anything. The search path puts it in schema <c>Lumen</c>, which the
    /// database bootstrap creates for <c>core_owner</c>.
    /// </summary>
    private static async Task MigrateLumenAsync(
        string connectionString,
        CancellationToken cancellationToken
    )
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLumenAuthorization(
            new NpgsqlConnectionStringBuilder(connectionString)
            {
                SearchPath = $"\"{LumenSchema.Name}\"",
            }.ConnectionString,
            options => options.Provider = DatabaseProvider.PostgreSQL
        );
        services.AddLumenAuthorizationPostgresMigrations();
        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<IHostedService>().StartAsync(cancellationToken);
    }

    // No tenant interceptor: migrations run DDL outside tenant transactions.
    internal static CoreDbContext CreateDbContext(string connectionString) =>
        new(new DbContextOptionsBuilder<CoreDbContext>().UseCoreDatabase(connectionString).Options);
}
