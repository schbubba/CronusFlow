using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Platform.Data;

public sealed partial class PlatformDbContext : StoryForgeModuleDbContext
{
    public PlatformDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal DbSet<DataRegionEntity> DataRegions => Set<DataRegionEntity>();

    internal DbSet<PlatformOperatorEntity> Operators => Set<PlatformOperatorEntity>();

    internal DbSet<PlatformRoleAssignmentEntity> PlatformRoleAssignments => Set<PlatformRoleAssignmentEntity>();

    internal DbSet<CustomerAccountEntity> CustomerAccounts => Set<CustomerAccountEntity>();

    internal DbSet<AccountMemberEntity> AccountMembers => Set<AccountMemberEntity>();

    internal DbSet<AccountRoleAssignmentEntity> AccountRoleAssignments => Set<AccountRoleAssignmentEntity>();

    internal DbSet<AccountOrganizationEntity> AccountOrganizations => Set<AccountOrganizationEntity>();

    internal DbSet<AccountOwnershipTransferEntity> OwnershipTransfers => Set<AccountOwnershipTransferEntity>();

    internal DbSet<ProvisioningJobEntity> ProvisioningJobs => Set<ProvisioningJobEntity>();

    internal DbSet<TenantLifecycleEventEntity> LifecycleEvents => Set<TenantLifecycleEventEntity>();

    internal DbSet<SupportAccessGrantEntity> SupportAccessGrants => Set<SupportAccessGrantEntity>();

    internal DbSet<DataExportJobEntity> DataExportJobs => Set<DataExportJobEntity>();

    internal DbSet<DeletionJobEntity> DeletionJobs => Set<DeletionJobEntity>();

    internal DbSet<PlatformAuditEventEntity> PlatformAuditEvents => Set<PlatformAuditEventEntity>();

    partial void ConfigureSchema(ModelBuilder modelBuilder);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ConfigureSchema(modelBuilder);
        base.OnModelCreating(modelBuilder);
    }
}
