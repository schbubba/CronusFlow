using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StoryForge.Data;

namespace StoryForge.Platform.Data;

public sealed partial class PlatformDbContext
{
    public static IReadOnlyList<string> SqliteSchemaExtensions { get; } =
    [
        "INSERT OR IGNORE INTO data_regions (region_id, provider, location, status, residency_label, is_default) VALUES ('us-east-1', 'storyforge', 'us-east-1', 'active', 'us', 1)",
        "INSERT OR IGNORE INTO data_regions (region_id, provider, location, status, residency_label, is_default) VALUES ('eu-west-1', 'storyforge', 'eu-west-1', 'active', 'eu', 0)",
    ];

    partial void ConfigureSchema(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<DataRegionEntity>(entity =>
        {
            entity.ToTable("data_regions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_data_regions_1", "length(region_id) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_data_regions_2", "length(trim(provider)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_data_regions_3", "length(trim(location)) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_data_regions_4", "status IN ('active', 'disabled')");
                tableBuilder.HasCheckConstraint("ck_data_regions_5", "length(trim(residency_label)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_data_regions_6", "is_default IN (0, 1)");
            });
            entity.HasKey(item => item.RegionId);
            entity.Property(item => item.RegionId).HasColumnName("region_id").IsRequired();
            entity.Property(item => item.Provider).HasColumnName("provider").IsRequired();
            entity.Property(item => item.Location).HasColumnName("location").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.ResidencyLabel).HasColumnName("residency_label").IsRequired();
            entity.Property(item => item.IsDefault).HasColumnName("is_default").HasDefaultValueSql("0");
            entity.HasIndex(item => new { item.Provider, item.Location })
                .HasDatabaseName("data_regions_provider_location_unique").IsUnique();
            entity.HasIndex(item => item.IsDefault)
                .HasDatabaseName("data_regions_single_default").IsUnique().HasFilter("is_default = 1");
        });

        modelBuilder.Entity<PlatformOperatorEntity>(entity =>
        {
            entity.ToTable("platform_operators", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_operators_1", "length(operator_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_platform_operators_2", "length(trim(issuer)) BETWEEN 1 AND 256");
                tableBuilder.HasCheckConstraint("ck_platform_operators_3", "length(trim(subject)) BETWEEN 1 AND 512");
                tableBuilder.HasCheckConstraint("ck_platform_operators_4", "length(trim(display_name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_platform_operators_5", "length(trim(email)) BETWEEN 3 AND 320");
                tableBuilder.HasCheckConstraint("ck_platform_operators_6", "status IN ('active', 'suspended', 'disabled')");
                tableBuilder.HasCheckConstraint("ck_platform_operators_7", "mfa_required = 1");
                tableBuilder.HasCheckConstraint("ck_platform_operators_8", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_platform_operators_9", "updated_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_platform_operators_10", "last_seen_at IS NULL OR last_seen_at >= created_at");
            });
            entity.HasKey(item => item.OperatorId);
            entity.Property(item => item.OperatorId).HasColumnName("operator_id").IsRequired();
            entity.Property(item => item.Issuer).HasColumnName("issuer").IsRequired();
            entity.Property(item => item.Subject).HasColumnName("subject").IsRequired();
            entity.Property(item => item.DisplayName).HasColumnName("display_name").IsRequired();
            entity.Property(item => item.Email).HasColumnName("email").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.MfaRequired).HasColumnName("mfa_required").HasDefaultValueSql("1");
            MapRequiredTime(entity.Property(item => item.CreatedAt), "created_at");
            MapRequiredTime(entity.Property(item => item.UpdatedAt), "updated_at");
            MapOptionalTime(entity.Property(item => item.LastSeenAt), "last_seen_at");
            entity.Property(item => item.RowVersion).HasColumnName("row_version")
                .HasDefaultValueSql("1").IsConcurrencyToken().ValueGeneratedNever();
            entity.HasIndex(item => new { item.Issuer, item.Subject })
                .HasDatabaseName("platform_operators_issuer_subject_unique").IsUnique();
            entity.HasIndex(item => item.Status).HasDatabaseName("platform_operators_status");
        });

        modelBuilder.Entity<PlatformRoleAssignmentEntity>(entity =>
        {
            entity.ToTable("platform_role_assignments", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_role_assignments_1", "length(assignment_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_platform_role_assignments_2", "length(operator_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_platform_role_assignments_3", "role IN ('platform_owner', 'platform_admin', 'platform_support', 'platform_billing', 'platform_readonly')");
                tableBuilder.HasCheckConstraint("ck_platform_role_assignments_4", "length(granted_by_operator_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_platform_role_assignments_5", "revoked_at IS NULL OR revoked_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_platform_role_assignments_6", "reason IS NULL OR length(reason) BETWEEN 1 AND 1000");
            });
            entity.HasKey(item => item.AssignmentId);
            entity.Property(item => item.AssignmentId).HasColumnName("assignment_id").IsRequired();
            entity.Property(item => item.OperatorId).HasColumnName("operator_id").IsRequired();
            entity.Property(item => item.Role).HasColumnName("role").IsRequired();
            entity.Property(item => item.GrantedByOperatorId).HasColumnName("granted_by_operator_id").IsRequired();
            MapRequiredTime(entity.Property(item => item.CreatedAt), "created_at");
            MapOptionalTime(entity.Property(item => item.RevokedAt), "revoked_at");
            entity.Property(item => item.Reason).HasColumnName("reason");
            entity.HasOne<PlatformOperatorEntity>().WithMany()
                .HasForeignKey(item => item.OperatorId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<PlatformOperatorEntity>().WithMany()
                .HasForeignKey(item => item.GrantedByOperatorId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(item => new { item.OperatorId, item.Role })
                .HasDatabaseName("platform_role_assignments_active_unique").IsUnique().HasFilter("revoked_at IS NULL");
            entity.HasIndex(item => item.OperatorId).HasDatabaseName("platform_role_assignments_operator");
        });

        modelBuilder.Entity<CustomerAccountEntity>(entity =>
        {
            entity.ToTable("customer_accounts", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_customer_accounts_1", "length(account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_customer_accounts_2", "length(trim(display_name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_customer_accounts_3", "legal_name IS NULL OR length(legal_name) BETWEEN 1 AND 300");
                tableBuilder.HasCheckConstraint("ck_customer_accounts_4", "length(slug) BETWEEN 3 AND 63 AND slug NOT GLOB '*[^a-z0-9-]*' AND substr(slug, 1, 1) <> '-' AND substr(slug, -1, 1) <> '-'");
                tableBuilder.HasCheckConstraint("ck_customer_accounts_5", "status IN ('pending', 'active', 'grace', 'suspended', 'terminating', 'terminated', 'deleted')");
                tableBuilder.HasCheckConstraint("ck_customer_accounts_6", "isolation_tier IN ('pooled', 'database_per_organization', 'dedicated')");
                tableBuilder.HasCheckConstraint("ck_customer_accounts_7", "length(trim(data_region)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_customer_accounts_8", "length(trim(billing_contact_email)) BETWEEN 3 AND 320");
                tableBuilder.HasCheckConstraint("ck_customer_accounts_9", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_customer_accounts_10", "updated_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_customer_accounts_11", "activated_at IS NULL OR activated_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_customer_accounts_12", "terminated_at IS NULL OR terminated_at >= created_at");
            });
            entity.HasKey(item => item.AccountId);
            entity.Property(item => item.AccountId).HasColumnName("account_id").IsRequired();
            entity.Property(item => item.DisplayName).HasColumnName("display_name").IsRequired();
            entity.Property(item => item.LegalName).HasColumnName("legal_name");
            entity.Property(item => item.Slug).HasColumnName("slug").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.IsolationTier).HasColumnName("isolation_tier").IsRequired();
            entity.Property(item => item.DataRegion).HasColumnName("data_region").IsRequired();
            entity.Property(item => item.BillingContactEmail).HasColumnName("billing_contact_email").IsRequired();
            MapRequiredTime(entity.Property(item => item.CreatedAt), "created_at");
            MapOptionalTime(entity.Property(item => item.ActivatedAt), "activated_at");
            MapRequiredTime(entity.Property(item => item.UpdatedAt), "updated_at");
            MapOptionalTime(entity.Property(item => item.TerminatedAt), "terminated_at");
            entity.Property(item => item.RowVersion).HasColumnName("row_version")
                .HasDefaultValueSql("1").IsConcurrencyToken().ValueGeneratedNever();
            entity.HasOne<DataRegionEntity>().WithMany()
                .HasForeignKey(item => item.DataRegion).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(item => item.Slug).HasDatabaseName("customer_accounts_slug_unique").IsUnique();
            entity.HasIndex(item => item.Status).HasDatabaseName("customer_accounts_status");
            entity.HasIndex(item => item.DataRegion).HasDatabaseName("customer_accounts_region");
        });

        modelBuilder.Entity<AccountMemberEntity>(entity =>
        {
            entity.ToTable("account_members", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_account_members_1", "length(account_member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_members_2", "length(account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_members_3", "length(user_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_members_4", "status IN ('invited', 'active', 'suspended', 'removed')");
                tableBuilder.HasCheckConstraint("ck_account_members_5", "updated_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_account_members_6", "accepted_at IS NULL OR accepted_at >= created_at");
            });
            entity.HasKey(item => item.AccountMemberId);
            entity.Property(item => item.AccountMemberId).HasColumnName("account_member_id").IsRequired();
            entity.Property(item => item.AccountId).HasColumnName("account_id").IsRequired();
            entity.Property(item => item.UserId).HasColumnName("user_id").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            MapRequiredTime(entity.Property(item => item.CreatedAt), "created_at");
            MapOptionalTime(entity.Property(item => item.AcceptedAt), "accepted_at");
            MapRequiredTime(entity.Property(item => item.UpdatedAt), "updated_at");
            entity.HasOne<CustomerAccountEntity>().WithMany()
                .HasForeignKey(item => item.AccountId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(item => new { item.AccountId, item.UserId })
                .HasDatabaseName("account_members_active_unique").IsUnique().HasFilter("status <> 'removed'");
            entity.HasIndex(item => new { item.AccountId, item.Status })
                .HasDatabaseName("account_members_account_status");
        });

        modelBuilder.Entity<AccountRoleAssignmentEntity>(entity =>
        {
            entity.ToTable("account_role_assignments", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_account_role_assignments_1", "length(assignment_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_role_assignments_2", "length(account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_role_assignments_3", "length(account_member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_role_assignments_4", "role IN ('account_owner', 'account_admin', 'account_billing', 'account_member')");
                tableBuilder.HasCheckConstraint("ck_account_role_assignments_5", "granted_by_account_member_id IS NULL OR length(granted_by_account_member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_role_assignments_6", "revoked_at IS NULL OR revoked_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_account_role_assignments_7", "reason IS NULL OR length(reason) BETWEEN 1 AND 1000");
            });
            entity.HasKey(item => item.AssignmentId);
            entity.Property(item => item.AssignmentId).HasColumnName("assignment_id").IsRequired();
            entity.Property(item => item.AccountId).HasColumnName("account_id").IsRequired();
            entity.Property(item => item.AccountMemberId).HasColumnName("account_member_id").IsRequired();
            entity.Property(item => item.Role).HasColumnName("role").IsRequired();
            entity.Property(item => item.GrantedByAccountMemberId).HasColumnName("granted_by_account_member_id");
            MapRequiredTime(entity.Property(item => item.CreatedAt), "created_at");
            MapOptionalTime(entity.Property(item => item.RevokedAt), "revoked_at");
            entity.Property(item => item.Reason).HasColumnName("reason");
            entity.HasOne<CustomerAccountEntity>().WithMany()
                .HasForeignKey(item => item.AccountId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<AccountMemberEntity>().WithMany()
                .HasForeignKey(item => item.AccountMemberId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<AccountMemberEntity>().WithMany()
                .HasForeignKey(item => item.GrantedByAccountMemberId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(item => new { item.AccountMemberId, item.Role })
                .HasDatabaseName("account_role_assignments_active_unique").IsUnique().HasFilter("revoked_at IS NULL");
            entity.HasIndex(item => new { item.AccountId, item.AccountMemberId })
                .HasDatabaseName("account_role_assignments_member");
            entity.HasIndex(item => new { item.AccountId, item.Role })
                .HasDatabaseName("account_role_assignments_org_role");
        });

        modelBuilder.Entity<AccountOrganizationEntity>(entity =>
        {
            entity.ToTable("account_organizations", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_account_organizations_1", "length(account_organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_organizations_2", "length(account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_organizations_3", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_organizations_4", "relationship IN ('primary', 'subordinate')");
                tableBuilder.HasCheckConstraint("ck_account_organizations_5", "status IN ('active', 'disabled', 'removed')");
                tableBuilder.HasCheckConstraint("ck_account_organizations_6", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_account_organizations_7", "updated_at >= created_at");
            });
            entity.HasKey(item => item.AccountOrganizationId);
            entity.Property(item => item.AccountOrganizationId).HasColumnName("account_organization_id").IsRequired();
            entity.Property(item => item.AccountId).HasColumnName("account_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Relationship).HasColumnName("relationship").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            MapRequiredTime(entity.Property(item => item.CreatedAt), "created_at");
            MapRequiredTime(entity.Property(item => item.UpdatedAt), "updated_at");
            entity.Property(item => item.RowVersion).HasColumnName("row_version")
                .HasDefaultValueSql("1").IsConcurrencyToken().ValueGeneratedNever();
            entity.HasOne<CustomerAccountEntity>().WithMany()
                .HasForeignKey(item => item.AccountId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(item => new { item.AccountId, item.OrganizationId })
                .HasDatabaseName("account_organizations_active_pair_unique").IsUnique().HasFilter("status = 'active'");
            entity.HasIndex(item => item.AccountId)
                .HasDatabaseName("account_organizations_active_primary_unique").IsUnique()
                .HasFilter("relationship = 'primary' AND status = 'active'");
            entity.HasIndex(item => item.OrganizationId)
                .HasDatabaseName("account_organizations_active_org_unique").IsUnique().HasFilter("status = 'active'");
            entity.HasIndex(item => new { item.AccountId, item.Status })
                .HasDatabaseName("account_organizations_account_status");
            entity.HasIndex(item => new { item.OrganizationId, item.Status })
                .HasDatabaseName("account_organizations_org_status");
        });

        modelBuilder.Entity<AccountOwnershipTransferEntity>(entity =>
        {
            entity.ToTable("account_ownership_transfers", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_1", "length(transfer_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_2", "length(account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_3", "kind IN ('account_owner', 'organization_move')");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_4", "status IN ('requested', 'consented', 'approved', 'completed', 'cancelled', 'rejected')");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_5", "organization_id IS NULL OR length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_6", "target_account_id IS NULL OR length(target_account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_7", "requested_by_actor_type IN ('customer', 'platform_operator', 'system')");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_8", "length(requested_by_actor_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_9", "current_owner_member_id IS NULL OR length(current_owner_member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_10", "proposed_new_owner_user_id IS NULL OR length(proposed_new_owner_user_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_11", "proposed_new_owner_member_id IS NULL OR length(proposed_new_owner_member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_12", "approved_by_operator_id IS NULL OR length(approved_by_operator_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_13", "reason IS NULL OR length(reason) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_14", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_15", "updated_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_16", "completed_at IS NULL OR completed_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_17", "(kind = 'account_owner' AND organization_id IS NULL AND target_account_id IS NULL AND proposed_new_owner_user_id IS NOT NULL AND proposed_new_owner_member_id IS NOT NULL) OR (kind = 'organization_move' AND organization_id IS NOT NULL AND target_account_id IS NOT NULL AND proposed_new_owner_user_id IS NULL AND proposed_new_owner_member_id IS NULL)");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_18", "target_account_id IS NULL OR target_account_id <> account_id");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_19", "status NOT IN ('approved', 'completed') OR approved_by_operator_id IS NOT NULL");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_20", "status <> 'completed' OR (completed_at IS NOT NULL AND current_owner_consent_at IS NOT NULL AND (proposed_owner_consent_at IS NOT NULL OR (organization_owner_consent_at IS NOT NULL AND target_account_owner_consent_at IS NOT NULL)))");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_21", "organization_owner_member_id IS NULL OR length(organization_owner_member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_account_ownership_transfers_22", "(kind = 'account_owner' AND organization_owner_member_id IS NULL) OR (kind = 'organization_move' AND organization_owner_member_id IS NOT NULL)");
            });
            entity.HasKey(item => item.TransferId);
            entity.Property(item => item.TransferId).HasColumnName("transfer_id").IsRequired();
            entity.Property(item => item.AccountId).HasColumnName("account_id").IsRequired();
            entity.Property(item => item.Kind).HasColumnName("kind").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.TargetAccountId).HasColumnName("target_account_id");
            entity.Property(item => item.RequestedByActorType).HasColumnName("requested_by_actor_type").IsRequired();
            entity.Property(item => item.RequestedByActorId).HasColumnName("requested_by_actor_id").IsRequired();
            entity.Property(item => item.CurrentOwnerMemberId).HasColumnName("current_owner_member_id");
            entity.Property(item => item.ProposedNewOwnerUserId).HasColumnName("proposed_new_owner_user_id");
            entity.Property(item => item.ProposedNewOwnerMemberId).HasColumnName("proposed_new_owner_member_id");
            entity.Property(item => item.OrganizationOwnerMemberId).HasColumnName("organization_owner_member_id");
            MapOptionalTime(entity.Property(item => item.CurrentOwnerConsentAt), "current_owner_consent_at");
            MapOptionalTime(entity.Property(item => item.ProposedOwnerConsentAt), "proposed_owner_consent_at");
            MapOptionalTime(entity.Property(item => item.OrganizationOwnerConsentAt), "organization_owner_consent_at");
            MapOptionalTime(entity.Property(item => item.TargetAccountOwnerConsentAt), "target_account_owner_consent_at");
            entity.Property(item => item.ApprovedByOperatorId).HasColumnName("approved_by_operator_id");
            entity.Property(item => item.Reason).HasColumnName("reason");
            MapRequiredTime(entity.Property(item => item.CreatedAt), "created_at");
            MapRequiredTime(entity.Property(item => item.UpdatedAt), "updated_at");
            MapOptionalTime(entity.Property(item => item.CompletedAt), "completed_at");
            entity.Property(item => item.RowVersion).HasColumnName("row_version")
                .HasDefaultValueSql("1").IsConcurrencyToken().ValueGeneratedNever();
            entity.HasOne<CustomerAccountEntity>().WithMany()
                .HasForeignKey(item => item.AccountId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<CustomerAccountEntity>().WithMany()
                .HasForeignKey(item => item.TargetAccountId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<AccountMemberEntity>().WithMany()
                .HasForeignKey(item => item.CurrentOwnerMemberId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<AccountMemberEntity>().WithMany()
                .HasForeignKey(item => item.ProposedNewOwnerMemberId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<PlatformOperatorEntity>().WithMany()
                .HasForeignKey(item => item.ApprovedByOperatorId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(item => new { item.AccountId, item.Status })
                .HasDatabaseName("account_ownership_transfers_account");
            entity.HasIndex(item => new { item.OrganizationId, item.Status })
                .HasDatabaseName("account_ownership_transfers_org");
        });

        modelBuilder.Entity<ProvisioningJobEntity>(entity =>
        {
            entity.ToTable("provisioning_jobs", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_1", "length(job_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_2", "length(idempotency_key) BETWEEN 8 AND 128");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_3", "account_id IS NULL OR length(account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_4", "organization_id IS NULL OR length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_5", "organization_display_name IS NULL OR length(trim(organization_display_name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_6", "kind IN ('create_account', 'create_organization', 'suspend', 'resume', 'terminate')");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_7", "status IN ('pending', 'running', 'succeeded', 'failed', 'cancelled')");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_8", "attempt >= 0");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_9", "requested_by_operator_id IS NULL OR length(requested_by_operator_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_10", "requested_by_user_id IS NULL OR length(requested_by_user_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_11", "requested_by_operator_id IS NULL OR requested_by_user_id IS NULL");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_12", "current_step IS NULL OR length(current_step) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_13", "error_code IS NULL OR length(error_code) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_14", "error_summary IS NULL OR length(error_summary) BETWEEN 1 AND 500");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_15", "(lease_owner IS NULL AND lease_expires_at IS NULL) OR (lease_owner IS NOT NULL AND lease_expires_at IS NOT NULL)");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_16", "lease_owner IS NULL OR length(lease_owner) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_17", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_18", "started_at IS NULL OR started_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_provisioning_jobs_19", "finished_at IS NULL OR finished_at >= created_at");
            });
            entity.HasKey(item => item.JobId);
            entity.Property(item => item.JobId).HasColumnName("job_id").IsRequired();
            entity.Property(item => item.IdempotencyKey).HasColumnName("idempotency_key").IsRequired();
            entity.Property(item => item.AccountId).HasColumnName("account_id");
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.OrganizationDisplayName).HasColumnName("organization_display_name");
            entity.Property(item => item.Kind).HasColumnName("kind").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").HasDefaultValueSql("'pending'").IsRequired();
            entity.Property(item => item.Attempt).HasColumnName("attempt").HasDefaultValueSql("0");
            entity.Property(item => item.RequestedByOperatorId).HasColumnName("requested_by_operator_id");
            entity.Property(item => item.RequestedByUserId).HasColumnName("requested_by_user_id");
            entity.Property(item => item.CurrentStep).HasColumnName("current_step");
            entity.Property(item => item.ErrorCode).HasColumnName("error_code");
            entity.Property(item => item.ErrorSummary).HasColumnName("error_summary");
            entity.Property(item => item.LeaseOwner).HasColumnName("lease_owner");
            MapOptionalTime(entity.Property(item => item.LeaseExpiresAt), "lease_expires_at");
            MapOptionalTime(entity.Property(item => item.AvailableAt), "available_at");
            MapRequiredTime(entity.Property(item => item.CreatedAt), "created_at");
            MapOptionalTime(entity.Property(item => item.StartedAt), "started_at");
            MapOptionalTime(entity.Property(item => item.FinishedAt), "finished_at");
            entity.Property(item => item.RowVersion).HasColumnName("row_version")
                .HasDefaultValueSql("1").IsConcurrencyToken().ValueGeneratedNever();
            entity.HasOne<CustomerAccountEntity>().WithMany()
                .HasForeignKey(item => item.AccountId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<PlatformOperatorEntity>().WithMany()
                .HasForeignKey(item => item.RequestedByOperatorId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(item => item.IdempotencyKey)
                .HasDatabaseName("provisioning_jobs_idempotency_unique").IsUnique();
            entity.HasIndex(item => new { item.Status, item.AvailableAt, item.LeaseExpiresAt })
                .HasDatabaseName("provisioning_jobs_claim");
            entity.HasIndex(item => item.AccountId).HasDatabaseName("provisioning_jobs_account");
            entity.HasIndex(item => item.OrganizationId).HasDatabaseName("provisioning_jobs_organization");
        });

        modelBuilder.Entity<TenantLifecycleEventEntity>(entity =>
        {
            entity.ToTable("tenant_lifecycle_events", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_tenant_lifecycle_events_1", "length(event_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_tenant_lifecycle_events_2", "length(account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_tenant_lifecycle_events_3", "organization_id IS NULL OR length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_tenant_lifecycle_events_4", "length(event_type) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_tenant_lifecycle_events_5", "length(from_status) BETWEEN 1 AND 32");
                tableBuilder.HasCheckConstraint("ck_tenant_lifecycle_events_6", "length(to_status) BETWEEN 1 AND 32");
                tableBuilder.HasCheckConstraint("ck_tenant_lifecycle_events_7", "actor_type IN ('customer', 'platform_operator', 'system')");
                tableBuilder.HasCheckConstraint("ck_tenant_lifecycle_events_8", "length(actor_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_tenant_lifecycle_events_9", "reason IS NULL OR length(reason) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_tenant_lifecycle_events_10", "metadata_json IS NULL OR length(metadata_json) BETWEEN 1 AND 4000");
            });
            entity.HasKey(item => item.EventId);
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.AccountId).HasColumnName("account_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.EventType).HasColumnName("event_type").IsRequired();
            entity.Property(item => item.FromStatus).HasColumnName("from_status").IsRequired();
            entity.Property(item => item.ToStatus).HasColumnName("to_status").IsRequired();
            entity.Property(item => item.ActorType).HasColumnName("actor_type").IsRequired();
            entity.Property(item => item.ActorId).HasColumnName("actor_id").IsRequired();
            entity.Property(item => item.Reason).HasColumnName("reason");
            MapRequiredTime(entity.Property(item => item.OccurredAt), "occurred_at");
            entity.Property(item => item.MetadataJson).HasColumnName("metadata_json");
            entity.HasOne<CustomerAccountEntity>().WithMany()
                .HasForeignKey(item => item.AccountId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(item => new { item.AccountId, item.OccurredAt })
                .HasDatabaseName("tenant_lifecycle_events_account");
            entity.HasIndex(item => new { item.OrganizationId, item.OccurredAt })
                .HasDatabaseName("tenant_lifecycle_events_org");
            entity.HasIndex(item => item.OccurredAt).HasDatabaseName("tenant_lifecycle_events_occurred");
        });

        modelBuilder.Entity<SupportAccessGrantEntity>(entity =>
        {
            entity.ToTable("support_access_grants", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_support_access_grants_1", "length(grant_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_2", "length(account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_3", "organization_id IS NULL OR length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_4", "scope IN ('account_metadata', 'organization_read', 'organization_write', 'diagnostic_bundle')");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_5", "length(trim(reason)) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_6", "length(requested_by_operator_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_7", "approved_by_operator_id IS NULL OR length(approved_by_operator_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_8", "customer_consent_by_user_id IS NULL OR length(customer_consent_by_user_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_9", "consent_reference IS NULL OR length(consent_reference) BETWEEN 1 AND 256");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_10", "status IN ('requested', 'approved', 'active', 'expired', 'revoked', 'denied')");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_11", "expires_at IS NULL OR starts_at IS NULL OR expires_at > starts_at");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_12", "revoked_at IS NULL OR revoked_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_13", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_14", "(scope IN ('account_metadata', 'diagnostic_bundle') AND organization_id IS NULL) OR (scope IN ('organization_read', 'organization_write') AND organization_id IS NOT NULL)");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_15", "scope <> 'organization_write' OR (customer_consent_by_user_id IS NOT NULL AND consent_reference IS NOT NULL)");
                tableBuilder.HasCheckConstraint("ck_support_access_grants_16", "status NOT IN ('approved', 'active') OR approved_by_operator_id IS NOT NULL");
            });
            entity.HasKey(item => item.GrantId);
            entity.Property(item => item.GrantId).HasColumnName("grant_id").IsRequired();
            entity.Property(item => item.AccountId).HasColumnName("account_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.Scope).HasColumnName("scope").IsRequired();
            entity.Property(item => item.Reason).HasColumnName("reason").IsRequired();
            entity.Property(item => item.RequestedByOperatorId).HasColumnName("requested_by_operator_id").IsRequired();
            entity.Property(item => item.ApprovedByOperatorId).HasColumnName("approved_by_operator_id");
            entity.Property(item => item.CustomerConsentByUserId).HasColumnName("customer_consent_by_user_id");
            entity.Property(item => item.ConsentReference).HasColumnName("consent_reference");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            MapOptionalTime(entity.Property(item => item.StartsAt), "starts_at");
            MapOptionalTime(entity.Property(item => item.ExpiresAt), "expires_at");
            MapRequiredTime(entity.Property(item => item.CreatedAt), "created_at");
            MapOptionalTime(entity.Property(item => item.RevokedAt), "revoked_at");
            entity.Property(item => item.RowVersion).HasColumnName("row_version")
                .HasDefaultValueSql("1").IsConcurrencyToken().ValueGeneratedNever();
            entity.HasOne<CustomerAccountEntity>().WithMany()
                .HasForeignKey(item => item.AccountId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<PlatformOperatorEntity>().WithMany()
                .HasForeignKey(item => item.RequestedByOperatorId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<PlatformOperatorEntity>().WithMany()
                .HasForeignKey(item => item.ApprovedByOperatorId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(item => new { item.RequestedByOperatorId, item.AccountId, item.OrganizationId, item.Scope })
                .HasDatabaseName("support_access_grants_active_org_unique").IsUnique()
                .HasFilter("status = 'active' AND organization_id IS NOT NULL");
            entity.HasIndex(item => new { item.RequestedByOperatorId, item.AccountId, item.Scope })
                .HasDatabaseName("support_access_grants_active_account_unique").IsUnique()
                .HasFilter("status = 'active' AND organization_id IS NULL");
            entity.HasIndex(item => new { item.AccountId, item.Status })
                .HasDatabaseName("support_access_grants_account");
            entity.HasIndex(item => new { item.OrganizationId, item.Status })
                .HasDatabaseName("support_access_grants_org");
        });

        modelBuilder.Entity<DataExportJobEntity>(entity =>
        {
            entity.ToTable("data_export_jobs", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_1", "length(export_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_2", "length(account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_3", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_4", "requested_by_user_id IS NULL OR length(requested_by_user_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_5", "requested_by_operator_id IS NULL OR length(requested_by_operator_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_6", "support_grant_id IS NULL OR length(support_grant_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_7", "((requested_by_user_id IS NOT NULL AND requested_by_operator_id IS NULL) OR (requested_by_user_id IS NULL AND requested_by_operator_id IS NOT NULL))");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_8", "status IN ('queued', 'running', 'ready', 'failed', 'expired', 'cancelled')");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_9", "format_version BETWEEN 1 AND 16");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_10", "object_key IS NULL OR length(object_key) BETWEEN 1 AND 512");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_11", "size_bytes IS NULL OR size_bytes >= 0");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_12", "sha256 IS NULL OR (length(sha256) = 64 AND sha256 NOT GLOB '*[^0-9a-f]*')");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_13", "encryption_key_ref IS NULL OR length(encryption_key_ref) BETWEEN 1 AND 256");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_14", "error_code IS NULL OR length(error_code) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_15", "created_at IS NOT NULL");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_16", "completed_at IS NULL OR completed_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_17", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_data_export_jobs_18", "status <> 'ready' OR (object_key IS NOT NULL AND size_bytes IS NOT NULL AND sha256 IS NOT NULL AND expires_at IS NOT NULL)");
            });
            entity.HasKey(item => item.ExportId);
            entity.Property(item => item.ExportId).HasColumnName("export_id").IsRequired();
            entity.Property(item => item.AccountId).HasColumnName("account_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.RequestedByUserId).HasColumnName("requested_by_user_id");
            entity.Property(item => item.RequestedByOperatorId).HasColumnName("requested_by_operator_id");
            entity.Property(item => item.SupportGrantId).HasColumnName("support_grant_id");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.FormatVersion).HasColumnName("format_version").HasDefaultValueSql("1");
            entity.Property(item => item.ObjectKey).HasColumnName("object_key");
            entity.Property(item => item.SizeBytes).HasColumnName("size_bytes");
            entity.Property(item => item.Sha256).HasColumnName("sha256");
            entity.Property(item => item.EncryptionKeyRef).HasColumnName("encryption_key_ref");
            MapOptionalTime(entity.Property(item => item.ExpiresAt), "expires_at");
            MapRequiredTime(entity.Property(item => item.CreatedAt), "created_at");
            MapOptionalTime(entity.Property(item => item.StartedAt), "started_at");
            MapOptionalTime(entity.Property(item => item.CompletedAt), "completed_at");
            entity.Property(item => item.ErrorCode).HasColumnName("error_code");
            entity.Property(item => item.RowVersion).HasColumnName("row_version")
                .HasDefaultValueSql("1").IsConcurrencyToken().ValueGeneratedNever();
            entity.HasOne<CustomerAccountEntity>().WithMany()
                .HasForeignKey(item => item.AccountId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<PlatformOperatorEntity>().WithMany()
                .HasForeignKey(item => item.RequestedByOperatorId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<SupportAccessGrantEntity>().WithMany()
                .HasForeignKey(item => item.SupportGrantId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(item => new { item.AccountId, item.Status }).HasDatabaseName("data_export_jobs_account");
            entity.HasIndex(item => new { item.OrganizationId, item.Status }).HasDatabaseName("data_export_jobs_org");
            entity.HasIndex(item => item.Status).HasDatabaseName("data_export_jobs_status");
        });

        modelBuilder.Entity<DeletionJobEntity>(entity =>
        {
            entity.ToTable("deletion_jobs", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_1", "length(deletion_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_2", "length(account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_3", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_4", "kind IN ('organization_hard_delete', 'account_delete', 'retention_purge')");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_5", "status IN ('queued', 'running', 'verifying', 'succeeded', 'failed')");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_6", "requested_by_actor_type IN ('customer', 'platform_operator', 'system')");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_7", "length(requested_by_actor_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_8", "certificate_object_key IS NULL OR length(certificate_object_key) BETWEEN 1 AND 512");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_9", "certificate_sha256 IS NULL OR (length(certificate_sha256) = 64 AND certificate_sha256 NOT GLOB '*[^0-9a-f]*')");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_10", "error_code IS NULL OR length(error_code) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_11", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_12", "started_at IS NULL OR started_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_13", "completed_at IS NULL OR completed_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_deletion_jobs_14", "status <> 'succeeded' OR (certificate_object_key IS NOT NULL AND certificate_sha256 IS NOT NULL)");
            });
            entity.HasKey(item => item.DeletionId);
            entity.Property(item => item.DeletionId).HasColumnName("deletion_id").IsRequired();
            entity.Property(item => item.AccountId).HasColumnName("account_id").IsRequired();
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.Kind).HasColumnName("kind").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.RequestedByActorType).HasColumnName("requested_by_actor_type").IsRequired();
            entity.Property(item => item.RequestedByActorId).HasColumnName("requested_by_actor_id").IsRequired();
            MapOptionalTime(entity.Property(item => item.ScheduledFor), "scheduled_for");
            MapOptionalTime(entity.Property(item => item.StartedAt), "started_at");
            MapOptionalTime(entity.Property(item => item.CompletedAt), "completed_at");
            entity.Property(item => item.CertificateObjectKey).HasColumnName("certificate_object_key");
            entity.Property(item => item.CertificateSha256).HasColumnName("certificate_sha256");
            entity.Property(item => item.ErrorCode).HasColumnName("error_code");
            MapRequiredTime(entity.Property(item => item.CreatedAt), "created_at");
            entity.Property(item => item.RowVersion).HasColumnName("row_version")
                .HasDefaultValueSql("1").IsConcurrencyToken().ValueGeneratedNever();
            entity.HasOne<CustomerAccountEntity>().WithMany()
                .HasForeignKey(item => item.AccountId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(item => new { item.AccountId, item.Status }).HasDatabaseName("deletion_jobs_account");
            entity.HasIndex(item => new { item.OrganizationId, item.Status }).HasDatabaseName("deletion_jobs_org");
            entity.HasIndex(item => item.Status).HasDatabaseName("deletion_jobs_status");
        });

        modelBuilder.Entity<PlatformAuditEventEntity>(entity =>
        {
            entity.ToTable("platform_audit_events", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_audit_events_1", "length(audit_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_platform_audit_events_2", "actor_type IN ('customer', 'platform_operator', 'system')");
                tableBuilder.HasCheckConstraint("ck_platform_audit_events_3", "length(actor_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_platform_audit_events_4", "length(action) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_platform_audit_events_5", "account_id IS NULL OR length(account_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_platform_audit_events_6", "organization_id IS NULL OR length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_platform_audit_events_7", "length(target_type) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_platform_audit_events_8", "length(target_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_platform_audit_events_9", "outcome IN ('succeeded', 'denied', 'failed')");
                tableBuilder.HasCheckConstraint("ck_platform_audit_events_10", "reason IS NULL OR length(reason) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_platform_audit_events_11", "metadata_json IS NULL OR length(metadata_json) BETWEEN 1 AND 4000");
            });
            entity.HasKey(item => item.AuditId);
            entity.Property(item => item.AuditId).HasColumnName("audit_id").IsRequired();
            MapRequiredTime(entity.Property(item => item.OccurredAt), "occurred_at");
            entity.Property(item => item.ActorType).HasColumnName("actor_type").IsRequired();
            entity.Property(item => item.ActorId).HasColumnName("actor_id").IsRequired();
            entity.Property(item => item.Action).HasColumnName("action").IsRequired();
            entity.Property(item => item.AccountId).HasColumnName("account_id");
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.TargetType).HasColumnName("target_type").IsRequired();
            entity.Property(item => item.TargetId).HasColumnName("target_id").IsRequired();
            entity.Property(item => item.Outcome).HasColumnName("outcome").IsRequired();
            entity.Property(item => item.Reason).HasColumnName("reason");
            entity.Property(item => item.MetadataJson).HasColumnName("metadata_json");
            entity.HasIndex(item => item.OccurredAt).HasDatabaseName("platform_audit_events_occurred");
            entity.HasIndex(item => item.AccountId).HasDatabaseName("platform_audit_events_account");
            entity.HasIndex(item => item.OrganizationId).HasDatabaseName("platform_audit_events_org");
            entity.HasIndex(item => item.Action).HasDatabaseName("platform_audit_events_action");
        });
    }

    private static void MapRequiredTime(PropertyBuilder<DateTimeOffset> property, string column) =>
        property.HasColumnName(column).HasUtcTimestampConversion().IsRequired();

    private static void MapOptionalTime(PropertyBuilder<DateTimeOffset?> property, string column) =>
        property.HasColumnName(column).HasUtcTimestampConversion();
}
