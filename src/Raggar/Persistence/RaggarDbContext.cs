using Microsoft.EntityFrameworkCore;
using Raggar.Domain;

namespace Raggar.Persistence;

/// <summary>
/// The application database.
/// </summary>
/// <remarks>
/// <para>
/// Tenant isolation lives here rather than in repositories, because a repository is easy to
/// bypass and a query filter is not: forgetting one <c>WHERE tenant_id</c> in one handler is a
/// data leak, and nobody notices a leak that returns results.
/// </para>
/// <para>
/// Writes are guarded separately in <see cref="SaveChangesAsync(CancellationToken)"/>: a filter
/// only protects reads, and a chunk written under another tenant's id would be invisible to its
/// owner forever.
/// </para>
/// </remarks>
public sealed class RaggarDbContext(DbContextOptions<RaggarDbContext> options) : DbContext(options)
{
    /// <summary>Set by <see cref="RaggarDbContextScopedFactory"/> whenever a pooled context is rented.</summary>
    public TenantScope Scope { get; set; } = null!;

    public DbSet<Tenant> Tenants => Set<Tenant>();

    public DbSet<Space> Spaces => Set<Space>();

    public DbSet<Document> Documents => Set<Document>();

    public DbSet<Chunk> Chunks => Set<Chunk>();

    public DbSet<Job> Jobs => Set<Job>();

    public DbSet<QueryLog> QueryLogs => Set<QueryLog>();

    public DbSet<Conversation> Conversations => Set<Conversation>();

    public DbSet<ConversationMessage> ConversationMessages => Set<ConversationMessage>();

    public DbSet<Models.ModelConfig> ModelConfigs => Set<Models.ModelConfig>();

    /// <summary>
    /// Empty when no tenant is established. That makes the filter match everything, which is only
    /// correct for startup seeding — every request path and every job sets a tenant first.
    /// </summary>
    private string CurrentTenantId => Scope?.TenantId ?? string.Empty;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("vector");

        modelBuilder.Entity<Tenant>(entity =>
        {
            entity.ToTable("tenants");
            entity.HasKey(tenant => tenant.Id);
            entity.Property(tenant => tenant.Id).HasMaxLength(64);
            entity.Property(tenant => tenant.Name).HasMaxLength(200);
        });

        modelBuilder.Entity<Space>(entity =>
        {
            entity.ToTable("spaces");
            entity.HasKey(space => space.Id);
            entity.Property(space => space.TenantId).HasMaxLength(64);
            entity.Property(space => space.Name).HasMaxLength(200);
            entity.Property(space => space.EmbeddingModel).HasMaxLength(100);
            entity.HasIndex(space => new { space.TenantId, space.Name }).IsUnique();
            entity.HasQueryFilter(space => CurrentTenantId == "" || space.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<Document>(entity =>
        {
            entity.ToTable("documents");
            entity.HasKey(document => document.Id);
            entity.Property(document => document.TenantId).HasMaxLength(64);
            entity.Property(document => document.Name).HasMaxLength(400);
            entity.Property(document => document.ContentHash).HasMaxLength(64);
            entity.Property(document => document.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(document => document.AclTags).HasColumnType("text[]");
            entity.HasIndex(document => new { document.SpaceId, document.ContentHash }).IsUnique();
            entity.HasIndex(document => new { document.TenantId, document.Status });
            entity.HasQueryFilter(document => CurrentTenantId == "" || document.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<Chunk>(entity =>
        {
            entity.ToTable("chunks");
            entity.HasKey(chunk => chunk.Id);
            entity.Property(chunk => chunk.TenantId).HasMaxLength(64);
            entity.Property(chunk => chunk.Kind).HasConversion<string>().HasMaxLength(20);
            entity.Property(chunk => chunk.AclTags).HasColumnType("text[]");
            entity.Property(chunk => chunk.EmbeddingModel).HasMaxLength(100);
            entity.Property(chunk => chunk.Parser).HasMaxLength(40);

            // The vector column and the generated tsvector are deliberately out of the model:
            // pgvector has no supported .NET type on Npgsql 11 (see docs/platform-design.md 9.3.1),
            // so the vector is written and searched as SQL. SearchTerms stays mapped — it is the
            // plain text the database turns into tsv.

            entity.HasOne<Document>()
                .WithMany()
                .HasForeignKey(chunk => chunk.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(chunk => new { chunk.TenantId, chunk.SpaceId });
            entity.HasIndex(chunk => chunk.DocumentId);
            entity.HasQueryFilter(chunk => CurrentTenantId == "" || chunk.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<Models.ModelConfig>(entity =>
        {
            entity.ToTable("model_configs");
            entity.HasKey(config => config.Id);
            entity.Property(config => config.Kind).HasMaxLength(20);
            entity.Property(config => config.Provider).HasMaxLength(40);
            entity.Property(config => config.BaseUrl).HasMaxLength(400);
            entity.Property(config => config.Model).HasMaxLength(200);
            entity.Ignore(config => config.Fingerprint);
            entity.HasIndex(config => new { config.Kind, config.Enabled });
            // No query filter: the catalog describes the deployment, not one tenant's data.
        });

        modelBuilder.Entity<Conversation>(entity =>
        {
            entity.ToTable("conversations");
            entity.HasKey(conversation => conversation.Id);
            entity.Property(conversation => conversation.TenantId).HasMaxLength(64);
            entity.HasIndex(conversation => new { conversation.TenantId, conversation.SpaceId, conversation.UpdatedAt });
            entity.HasQueryFilter(conversation => CurrentTenantId == "" || conversation.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<ConversationMessage>(entity =>
        {
            entity.ToTable("conversation_messages");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.TenantId).HasMaxLength(64);
            entity.Property(message => message.Role).HasMaxLength(20);
            entity.HasIndex(message => new { message.ConversationId, message.Seq }).IsUnique();

            // Without this the model has no dependency edge between the two inserts, and a
            // conversation created in the same SaveChanges as its first messages can be inserted
            // after them: 23503 foreign key violation, exactly once, on the first turn of every
            // new conversation.
            entity.HasOne<Conversation>()
                .WithMany()
                .HasForeignKey(message => message.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasQueryFilter(message => CurrentTenantId == "" || message.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<QueryLog>(entity =>
        {
            entity.ToTable("query_logs");
            entity.HasKey(log => log.Id);
            entity.Property(log => log.TenantId).HasMaxLength(64);
            entity.Property(log => log.Rewritten).HasMaxLength(1000);
            entity.Property(log => log.HitKeys).HasColumnType("jsonb");
            entity.Property(log => log.RerankScores).HasColumnType("jsonb");
            // Explicit, because the convention would produce latency_milliseconds and the script
            // says latency_ms; a mismatch like that only shows up as a failed INSERT at runtime.
            entity.Property(log => log.LatencyMilliseconds).HasColumnName("latency_ms");
            entity.HasIndex(log => new { log.TenantId, log.SpaceId, log.CreatedAt });
            entity.HasQueryFilter(log => CurrentTenantId == "" || log.TenantId == CurrentTenantId);
        });

        modelBuilder.Entity<Job>(entity =>
        {
            entity.ToTable("jobs");
            entity.HasKey(job => job.Id);
            entity.Property(job => job.TenantId).HasMaxLength(64);
            entity.Property(job => job.Kind).HasMaxLength(40);
            entity.Property(job => job.Status).HasMaxLength(20);
            entity.Property(job => job.Payload).HasColumnType("jsonb");
            entity.Property(job => job.Progress).HasColumnType("jsonb");
            entity.HasIndex(job => new { job.Status, job.CreatedAt });
            entity.HasQueryFilter(job => CurrentTenantId == "" || job.TenantId == CurrentTenantId);
        });
    }

    public override int SaveChanges() => throw new NotSupportedException(
        "RaggarDbContext writes asynchronously only; the tenant guard runs in SaveChangesAsync.");

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        GuardTenantBoundary();
        return await base.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private void GuardTenantBoundary()
    {
        if (!Scope.IsSet)
        {
            // Without a tenant, nothing that belongs to one may be written. Seeding and jobs call
            // TenantScope.Assume first; a request path always has a claim.
            var stray = ChangeTracker.Entries<ITenantOwned>()
                .FirstOrDefault(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);
            if (stray is not null)
            {
                throw new InvalidOperationException(
                    $"Refusing to write {stray.Entity.GetType().Name} without a tenant scope. "
                    + "Call TenantScope.Assume(tenantId) for background work, or authenticate the request.");
            }

            return;
        }

        var tenantId = Scope.TenantId;
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            if (!string.Equals(entry.Entity.TenantId, tenantId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Refusing to write {entry.Entity.GetType().Name} for tenant '{entry.Entity.TenantId}' "
                    + $"while the scope is '{tenantId}'.");
            }
        }
    }
}