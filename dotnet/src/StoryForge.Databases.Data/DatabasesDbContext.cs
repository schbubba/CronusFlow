using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Databases.Data;

public sealed class DatabasesDbContext : StoryForgeModuleDbContext
{
    public DatabasesDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal DbSet<DatabaseConnectionEntity> Connections => Set<DatabaseConnectionEntity>();

    internal DbSet<DatabaseSavedQueryEntity> SavedQueries => Set<DatabaseSavedQueryEntity>();

    internal DbSet<DatabaseSavedQueryVersionEntity> QueryVersions => Set<DatabaseSavedQueryVersionEntity>();

    internal DbSet<DatabaseIdempotencyEntity> IdempotencyKeys => Set<DatabaseIdempotencyEntity>();

    internal DbSet<DatabaseMigrationEntity> Migrations => Set<DatabaseMigrationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<DatabaseConnectionEntity>(entity =>
        {
            entity.ToTable("database_connections");
            entity.HasKey(item => new { item.OrganizationId, item.ConnectionId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.Engine).HasColumnName("engine").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.ConfigJson).HasColumnName("config_json").IsRequired();
            entity.Property(item => item.SecretReference).HasColumnName("secret_reference");
            entity.Property(item => item.Version)
                .HasColumnName("version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
            entity.Property(item => item.VerifiedAt)
                .HasColumnName("verified_at")
                .HasUtcTimestampConversion();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.DeletedAt)
                .HasColumnName("deleted_at")
                .HasUtcTimestampConversion();
        });

        modelBuilder.Entity<DatabaseSavedQueryEntity>(entity =>
        {
            entity.ToTable("database_saved_queries");
            entity.HasKey(item => new { item.OrganizationId, item.QueryId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.QueryId).HasColumnName("query_id").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.PublishedVersion)
                .HasColumnName("published_version")
                .ValueGeneratedNever();
            entity.Property(item => item.ProjectId).HasColumnName("project_id");
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.DeletedAt)
                .HasColumnName("deleted_at")
                .HasUtcTimestampConversion();
        });

        modelBuilder.Entity<DatabaseSavedQueryVersionEntity>(entity =>
        {
            entity.ToTable("database_saved_query_versions");
            entity.HasKey(item => new { item.OrganizationId, item.QueryId, item.Version });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.QueryId).HasColumnName("query_id").IsRequired();
            entity.Property(item => item.Version)
                .HasColumnName("version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired().IsConcurrencyToken();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id");
            entity.Property(item => item.DescriptorHash).HasColumnName("descriptor_hash").IsRequired();
            entity.Property(item => item.SqlText).HasColumnName("sql_text").IsRequired();
            entity.Property(item => item.ParametersJson).HasColumnName("parameters_json").IsRequired();
            entity.Property(item => item.ColumnsJson).HasColumnName("columns_json").IsRequired();
            entity.Property(item => item.AllowedUsesJson).HasColumnName("allowed_uses_json").IsRequired();
            entity.Property(item => item.DefaultRowLimit)
                .HasColumnName("default_row_limit")
                .ValueGeneratedNever();
            entity.Property(item => item.MaxRowLimit)
                .HasColumnName("max_row_limit")
                .ValueGeneratedNever();
            entity.Property(item => item.TimeoutSeconds)
                .HasColumnName("timeout_seconds")
                .ValueGeneratedNever();
            entity.Property(item => item.CreatedBy).HasColumnName("created_by");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.PublishedAt)
                .HasColumnName("published_at")
                .HasUtcTimestampConversion();
            entity.Property(item => item.ArchivedAt)
                .HasColumnName("archived_at")
                .HasUtcTimestampConversion();
        });

        modelBuilder.Entity<DatabaseIdempotencyEntity>(entity =>
        {
            entity.ToTable("database_idempotency_keys");
            entity.HasKey(item => new { item.OrganizationId, item.IdempotencyKey });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.IdempotencyKey).HasColumnName("idempotency_key").IsRequired();
            entity.Property(item => item.RequestFingerprint).HasColumnName("request_fingerprint").IsRequired();
            entity.Property(item => item.ResponseStatus)
                .HasColumnName("response_status")
                .ValueGeneratedNever();
            entity.Property(item => item.ResponseContentType)
                .HasColumnName("response_content_type")
                .IsRequired();
            entity.Property(item => item.ResponseLocation).HasColumnName("response_location");
            entity.Property(item => item.ResponseBody).HasColumnName("response_body");
            entity.Property(item => item.ResourceId).HasColumnName("resource_id");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
        });

        modelBuilder.Entity<DatabaseMigrationEntity>(entity =>
        {
            entity.ToTable("schema_migrations");
            entity.HasKey(item => item.Version);
            entity.Property(item => item.Version)
                .HasColumnName("version")
                .ValueGeneratedNever();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.AppliedAt)
                .HasColumnName("applied_at")
                .HasUtcTimestampConversion()
                .IsRequired();
        });

        StoryForgeQueryFilters.ApplyOrganizationScope<DatabaseConnectionEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<DatabaseSavedQueryEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<DatabaseSavedQueryVersionEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<DatabaseIdempotencyEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId);

        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class DatabaseConnectionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Engine { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string ConfigJson { get; set; } = string.Empty;
    public string? SecretReference { get; set; }
    public int Version { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

internal sealed class DatabaseSavedQueryEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string QueryId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int? PublishedVersion { get; set; }
    public string? ProjectId { get; set; }
    public int RowVersion { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

internal sealed class DatabaseSavedQueryVersionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string QueryId { get; set; } = string.Empty;
    public int Version { get; set; }
    public string Status { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string? ProjectId { get; set; }
    public string DescriptorHash { get; set; } = string.Empty;
    public string SqlText { get; set; } = string.Empty;
    public string ParametersJson { get; set; } = string.Empty;
    public string ColumnsJson { get; set; } = string.Empty;
    public string AllowedUsesJson { get; set; } = string.Empty;
    public int DefaultRowLimit { get; set; }
    public int MaxRowLimit { get; set; }
    public int TimeoutSeconds { get; set; }
    public string? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
}

internal sealed class DatabaseIdempotencyEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string RequestFingerprint { get; set; } = string.Empty;
    public int ResponseStatus { get; set; }
    public string ResponseContentType { get; set; } = string.Empty;
    public string? ResponseLocation { get; set; }
    public string? ResponseBody { get; set; }
    public string? ResourceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class DatabaseMigrationEntity
{
    public int Version { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset AppliedAt { get; set; }
}
