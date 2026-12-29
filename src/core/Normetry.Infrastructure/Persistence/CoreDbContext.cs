using Microsoft.EntityFrameworkCore;
using Normetry.Domain.Auditing;
using Normetry.Domain.Documents;
using Normetry.Domain.Establishments;
using Normetry.Domain.Identity;
using Normetry.Domain.Inspections;
using Normetry.Domain.PendingActions;
using Normetry.Domain.Tenancy;
using Normetry.Domain.Usage;
using Normetry.Infrastructure.Messaging;

namespace Normetry.Infrastructure.Persistence;

/// <summary>
/// Schema <c>core</c>. At runtime it connects as <c>app_core</c> and is built with
/// <see cref="CoreDatabase.UseTenantScopedCoreDatabase"/>; only the migrations use it without a
/// tenant, as <c>core_owner</c>.
/// </summary>
public sealed class CoreDbContext(DbContextOptions<CoreDbContext> options) : DbContext(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();

    public DbSet<Establishment> Establishments => Set<Establishment>();

    public DbSet<ChatMessageCount> ChatMessageCounts => Set<ChatMessageCount>();

    public DbSet<Profile> Profiles => Set<Profile>();

    public DbSet<User> Users => Set<User>();

    public DbSet<Document> Documents => Set<Document>();

    public DbSet<DocumentVersion> DocumentVersions => Set<DocumentVersion>();

    public DbSet<Inspection> Inspections => Set<Inspection>();

    public DbSet<Finding> Findings => Set<Finding>();

    public DbSet<ActionItem> ActionItems => Set<ActionItem>();

    public DbSet<InspectionCount> InspectionCounts => Set<InspectionCount>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<PendingAction> PendingActions => Set<PendingAction>();

    internal DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    internal DbSet<OutboxTenant> OutboxTenants => Set<OutboxTenant>();

    internal DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(CoreDatabase.Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CoreDbContext).Assembly);
    }
}
