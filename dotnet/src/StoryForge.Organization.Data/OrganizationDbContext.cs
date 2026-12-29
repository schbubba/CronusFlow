using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Organization.Data;

public sealed class OrganizationDbContext : StoryForgeModuleDbContext
{
    public OrganizationDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal DbSet<OrganizationEntity> Organizations => Set<OrganizationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<OrganizationEntity>(entity =>
        {
            entity.ToTable("organizations");
            entity.HasKey(item => item.OrganizationId);
            entity.Property(item => item.OrganizationId)
                .HasColumnName("organization_id")
                .IsRequired();
            entity.Property(item => item.DisplayName)
                .HasColumnName("display_name")
                .IsRequired();
            entity.Property(item => item.LegalName).HasColumnName("legal_name");
            entity.Property(item => item.Description).HasColumnName("description");
            entity.Property(item => item.OrganizationKind).HasColumnName("organization_kind");
            entity.Property(item => item.Status)
                .HasColumnName("status")
                .IsRequired();
            entity.Property(item => item.TimeZone).HasColumnName("timezone");
            entity.Property(item => item.DefaultLocale).HasColumnName("default_locale");
            entity.Property(item => item.CreatedAt)
                .HasColumnName("created_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.UpdatedAt)
                .HasColumnName("updated_at")
                .HasUtcTimestampConversion()
                .IsRequired();
            entity.Property(item => item.RowVersion)
                .HasColumnName("row_version")
                .IsConcurrencyToken()
                .ValueGeneratedNever();
        });

        StoryForgeQueryFilters.ApplyOrganizationScope<OrganizationEntity>(
            modelBuilder,
            this,
            entity => entity.OrganizationId);

        base.OnModelCreating(modelBuilder);
    }
}

internal sealed class OrganizationEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? LegalName { get; set; }
    public string? Description { get; set; }
    public string? OrganizationKind { get; set; }
    public string Status { get; set; } = string.Empty;
    public string? TimeZone { get; set; }
    public string? DefaultLocale { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}
