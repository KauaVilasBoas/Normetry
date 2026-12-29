using Azure.Storage.Blobs;
using Lumen.Authorization;
using Lumen.Modularity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Normetry.Application.Abstractions;
using Normetry.Application.Auditing;
using Normetry.Application.Documents;
using Normetry.Application.Establishments;
using Normetry.Application.Identity;
using Normetry.Application.Inspections;
using Normetry.Application.PendingActions;
using Normetry.Application.Tenancy;
using Normetry.Application.Usage;
using Normetry.BuildingBlocks.Cqrs;
using Normetry.Infrastructure.Auditing;
using Normetry.Infrastructure.Authorization;
using Normetry.Infrastructure.Messaging;
using Normetry.Infrastructure.Persistence;
using Normetry.Infrastructure.Storage;
using Npgsql;

namespace Normetry.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// The core database as <c>app_core</c> (<c>ConnectionStrings:core</c>, required), scoped to
    /// the request's <see cref="ITenantContext"/>, plus the clock, the repositories, the transaction
    /// behavior, a startup check that the role cannot get around RLS, the outbox and its
    /// dispatcher to RabbitMQ (<c>ConnectionStrings:rabbitmq</c>, required) and the document blob
    /// store (<c>ConnectionStrings:blobs</c>, required). Call it after
    /// <c>AddDispatcher</c>: the behavior then runs inside logging and validation, so an invalid
    /// request opens no transaction.
    /// </summary>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        // The one clock of the handlers, the outbox and its dispatcher, and the inbox (daily
        // counts, due dates, timeouts). Tests replace it.
        services.AddSingleton(TimeProvider.System);
        AddCoreDatabase(services, configuration);
        AddPermissionStore(services, configuration);
        AddRepositories(services);
        AddDocumentBlobStore(services, configuration);
        AddBackgroundScopes(services);
        AddMessaging(services);
        return services;
    }

    /// <summary>
    /// Development only: creates the demo tenants of the local Keycloak realm and their demo
    /// establishments.
    /// </summary>
    public static IServiceCollection AddDemoTenantSeed(this IServiceCollection services) =>
        services.AddHostedService<DemoTenantSeed>();

    /// <summary>
    /// Development only: once the API has started, uploads the demo establishments' documents from
    /// <c>evals/establishments</c> through the upload commands.
    /// </summary>
    public static IServiceCollection AddDemoDocumentSeed(this IServiceCollection services) =>
        services.AddHostedService<DemoDocumentSeed>();

    /// <summary>
    /// The tenant-scoped context, the transaction every request runs in, and the role check, which
    /// is registered before the demo seed and the messaging services, so none of them runs on a
    /// privileged role.
    /// </summary>
    private static void AddCoreDatabase(IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = CoreDatabase.GetConnectionString(configuration);
        services.AddDbContext<CoreDbContext>(
            (provider, options) =>
                options.UseTenantScopedCoreDatabase(
                    connectionString,
                    provider.GetRequiredService<ITenantContext>()
                )
        );
        services.AddHostedService<RuntimeRoleCheck>();
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(TransactionBehavior<,>));
        services.AddScoped<AfterCommit>();
        // The audit trail (ADR 017): the behavior writes a row per audited command, and the
        // scope's origin says through which channel it came. One instance behind the three
        // types, so what a step of a chat proposal sets is what the row reads.
        services.AddScoped<CommandAudit>();
        services.AddScoped<AuditOrigin>();
        services.AddScoped<IAuditOrigin>(provider => provider.GetRequiredService<AuditOrigin>());
        services.AddScoped<IChatAuditOrigin>(provider =>
            provider.GetRequiredService<AuditOrigin>()
        );
        // The confirmation of a chat proposal (ADR 018) runs inside the confirmed command's own
        // transaction, so it is registered after the transaction behavior.
        services.AddScoped<PendingConfirmation>();
        services.AddScoped<IPendingConfirmation>(provider =>
            provider.GetRequiredService<PendingConfirmation>()
        );
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ConfirmationBehavior<,>));
    }

    /// <summary>
    /// Lumen.Authorization as the permission store (ADR 016), on the same <c>app_core</c>
    /// connection string. Only its core is registered: the migrations of schema <c>Lumen</c> run
    /// in the migration step as <c>core_owner</c>, never here. The event bus carries Lumen's cache
    /// invalidation. Registered after the role check and before the demo seed, so Owner is
    /// complete before anything else starts.
    /// </summary>
    private static void AddPermissionStore(
        IServiceCollection services,
        IConfiguration configuration
    )
    {
        LumenAuthorizationServiceCollectionExtensions.AddLumenAuthorization(
            services,
            // Same role, its own pool: a request holds its core transaction's connection while
            // Lumen takes another, and would otherwise wait on the pool it is itself filling.
            new NpgsqlConnectionStringBuilder(CoreDatabase.GetConnectionString(configuration))
            {
                ApplicationName = "normetry-lumen",
            }.ConnectionString,
            options =>
            {
                options.Provider = DatabaseProvider.PostgreSQL;
                options.ApplyMigrationsOnStartup = false;
            }
        );
        services.AddEventBus(typeof(LumenAuthorizationOptions).Assembly);
        services.AddSingleton<LumenCatalog>();
        services.AddScoped<LumenGateway>();
        services.AddHostedService<OwnerProfileReconciliation>();
    }

    private static void AddRepositories(IServiceCollection services)
    {
        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<IEstablishmentRepository, EstablishmentRepository>();
        services.AddScoped<IChatMessageCounter, ChatMessageCounter>();
        services.AddScoped<IInspectionStartCounter, InspectionStartCounter>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IProfileRepository, ProfileRepository>();
        services.AddScoped<IDocumentRepository, DocumentRepository>();
        services.AddScoped<IInspectionRepository, InspectionRepository>();
        services.AddScoped<IAuditEventRepository, AuditEventRepository>();
        services.AddScoped<IPendingActionRepository, PendingActionRepository>();
    }

    private static void AddDocumentBlobStore(
        IServiceCollection services,
        IConfiguration configuration
    )
    {
        var connectionString = configuration.GetConnectionString(
            BlobDocumentStore.ConnectionStringName
        )
            ?? throw new InvalidOperationException(
                $"Set ConnectionStrings:{BlobDocumentStore.ConnectionStringName} (the blob storage account)."
            );
        var container = configuration[BlobDocumentStore.ContainerSetting]
            ?? BlobDocumentStore.DefaultContainer;
        services.AddSingleton<IDocumentBlobStore>(_ => new BlobDocumentStore(
            new BlobContainerClient(connectionString, container)
        ));
    }

    /// <summary>
    /// Background services open one scope per tenant and set its tenant here first; the
    /// development document seed also sets the user it uploads as.
    /// </summary>
    private static void AddBackgroundScopes(IServiceCollection services)
    {
        services.AddScoped<BackgroundTenant>();
        services.AddScoped<BackgroundUser>();
    }

    /// <summary>
    /// The outbox and its dispatcher, the inbox, both status consumers and the timeout sweeper.
    /// </summary>
    private static void AddMessaging(IServiceCollection services)
    {
        services.AddScoped<IOutbox, Outbox>();
        services.AddSingleton<OutboxSignal>();
        services.AddSingleton<RabbitMqConnection>();
        services.AddSingleton<RabbitMqPublisher>();
        // The tenants the dispatcher and the sweeper visit, as core_dispatcher: its connection
        // string is read once, when the first of them starts.
        services.AddSingleton(provider => new OutboxTenantList(
            CoreDatabase.GetDispatcherConnectionString(
                provider.GetRequiredService<IConfiguration>()
            )
        ));
        services.AddHostedService<OutboxDispatcher>();
        services.AddScoped<IInbox, Inbox>();
        services.AddSingleton<DocumentStatusMessages>();
        services.AddHostedService<DocumentStatusConsumer>();
        services.AddSingleton<InspectionStatusMessages>();
        services.AddHostedService<InspectionStatusConsumer>();
        services.AddHostedService<TimeoutSweeper>();
    }
}
