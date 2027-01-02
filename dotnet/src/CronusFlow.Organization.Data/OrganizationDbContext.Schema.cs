using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Organization.Data;

public sealed partial class OrganizationDbContext
{
    partial void ConfigureSchema(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<ApprovalAuthorityEntity>(entity =>
        {
            entity.Property(e => e.IncludeAncestorUnitScopes).HasDefaultValueSql("0");
            entity.Property(e => e.RequiresHuman).HasDefaultValueSql("0");
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("approval_authorities", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_approval_authorities_1", "length(authority_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_approval_authorities_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_approval_authorities_3", "length(trim(authority_code)) BETWEEN 1 AND 100");
                tableBuilder.HasCheckConstraint("ck_approval_authorities_4", "length(trim(title)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_approval_authorities_5", "description IS NULL OR length(description) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_approval_authorities_6", "length(trim(action_scope)) BETWEEN 1 AND 100");
                tableBuilder.HasCheckConstraint("ck_approval_authorities_7", "requires_human IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_approval_authorities_8", "include_ancestor_unit_scopes IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_approval_authorities_9", "status IN ('active', 'archived')");
                tableBuilder.HasCheckConstraint("ck_approval_authorities_10", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_approval_authorities_11", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.AuthorityId });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.AuthorityCode });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.Status }).HasDatabaseName("approval_authorities_org_status");
        });

        modelBuilder.Entity<OrganizationRelationshipEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("organization_relationships", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organization_relationships_1", "length(relationship_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_relationships_2", "length(source_organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_relationships_3", "length(target_organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_relationships_4", "relationship_type IN ('corporate_parent', 'affiliate', 'partner', 'supplier', 'customer', 'other')");
                tableBuilder.HasCheckConstraint("ck_organization_relationships_5", "status IN ('active', 'ended')");
                tableBuilder.HasCheckConstraint("ck_organization_relationships_6", "notes IS NULL OR length(notes) BETWEEN 1 AND 500");
                tableBuilder.HasCheckConstraint("ck_organization_relationships_7", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_organization_relationships_8", "source_organization_id <> target_organization_id");
                tableBuilder.HasCheckConstraint("ck_organization_relationships_9", "effective_to IS NULL OR effective_to > effective_from");
                tableBuilder.HasCheckConstraint("ck_organization_relationships_10", "updated_at >= created_at");
            });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.TargetOrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.TargetOrganizationId, e.RelationshipType }).HasDatabaseName("organization_relationships_active_unique").IsUnique().HasFilter("status = 'active'");
            entity.HasIndex(e => new { e.OrganizationId, e.Status }).HasDatabaseName("organization_relationships_source");
            entity.HasIndex(e => new { e.TargetOrganizationId, e.Status }).HasDatabaseName("organization_relationships_target");
            entity.HasIndex(e => e.RelationshipType).HasDatabaseName("organization_relationships_type");
        });

        modelBuilder.Entity<OrganizationSyncOutboxEntity>(entity =>
        {
            entity.Property(e => e.Attempts).HasDefaultValueSql("0");
            entity.Property(e => e.State).HasDefaultValueSql("'pending'");
            entity.ToTable("organization_sync_outbox", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organization_sync_outbox_1", "length(outbox_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_sync_outbox_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_sync_outbox_3", "direction IN ('security_to_organization', 'organization_to_security')");
                tableBuilder.HasCheckConstraint("ck_organization_sync_outbox_4", "(direction = 'security_to_organization' AND event_type IN ('profile', 'status', 'deleted')) OR (direction = 'organization_to_security' AND event_type = 'profile')");
                tableBuilder.HasCheckConstraint("ck_organization_sync_outbox_5", "state IN ('pending', 'processed')");
                tableBuilder.HasCheckConstraint("ck_organization_sync_outbox_6", "attempts >= 0");
                tableBuilder.HasCheckConstraint("ck_organization_sync_outbox_7", "last_error IS NULL OR length(last_error) BETWEEN 1 AND 500");
            });
            entity.HasAlternateKey(e => e.OutboxId);
            entity.HasIndex(e => new { e.OrganizationId, e.State }).HasDatabaseName("organization_sync_outbox_org");
            entity.HasIndex(e => new { e.State, e.Sequence }).HasDatabaseName("organization_sync_outbox_pending");
        });

        modelBuilder.Entity<OrganizationTemplateAdoptionEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("organization_template_adoptions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organization_template_adoptions_1", "length(adoption_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_template_adoptions_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_template_adoptions_3", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_template_adoptions_4", "length(template_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_template_adoptions_5", "length(adopted_by_principal_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_template_adoptions_6", "status IN ('active', 'superseded', 'withdrawn')");
                tableBuilder.HasCheckConstraint("ck_organization_template_adoptions_7", "row_version > 0");
            });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationTemplateEntity>().WithMany().HasForeignKey(e => e.TemplateId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.TemplateId }).HasDatabaseName("organization_template_adoptions_active").IsUnique().HasFilter("status = 'active'");
            entity.HasIndex(e => new { e.OrganizationId, e.Status }).HasDatabaseName("organization_template_adoptions_org");
        });

        modelBuilder.Entity<OrganizationTemplateVersionEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("organization_template_versions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organization_template_versions_1", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_template_versions_2", "length(template_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_template_versions_3", "version_no > 0");
                tableBuilder.HasCheckConstraint("ck_organization_template_versions_4", "status IN ('draft', 'published', 'deprecated')");
                tableBuilder.HasCheckConstraint("ck_organization_template_versions_5", "changelog IS NULL OR length(changelog) BETWEEN 1 AND 2000");
                tableBuilder.HasCheckConstraint("ck_organization_template_versions_6", "content_hash IS NULL OR (length(content_hash) = 64 AND content_hash NOT GLOB '*[^0-9a-f]*')");
                tableBuilder.HasCheckConstraint("ck_organization_template_versions_7", "published_by_principal_id IS NULL OR length(published_by_principal_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_template_versions_8", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_organization_template_versions_9", "(status = 'draft' AND content_hash IS NULL AND published_at IS NULL AND published_by_principal_id IS NULL) OR (status IN ('published', 'deprecated') AND content_hash IS NOT NULL AND published_at IS NOT NULL AND published_by_principal_id IS NOT NULL)");
            });
            entity.HasAlternateKey(e => new { e.TemplateId, e.VersionNo });
            entity.HasOne<OrganizationTemplateEntity>().WithMany().HasForeignKey(e => e.TemplateId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.TemplateId, e.Status }).HasDatabaseName("organization_template_versions_template_status");
        });

        modelBuilder.Entity<OrganizationTemplateEntity>(entity =>
        {
            entity.Property(e => e.LatestPublishedVersionNo).HasDefaultValueSql("0");
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("organization_templates", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organization_templates_1", "length(template_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_templates_2", "owner_organization_id IS NULL OR length(owner_organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_templates_3", "length(trim(key)) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_templates_4", "length(trim(name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_organization_templates_5", "description IS NULL OR length(description) BETWEEN 1 AND 2000");
                tableBuilder.HasCheckConstraint("ck_organization_templates_6", "visibility IN ('private', 'platform', 'shared_future')");
                tableBuilder.HasCheckConstraint("ck_organization_templates_7", "status IN ('active', 'deprecated')");
                tableBuilder.HasCheckConstraint("ck_organization_templates_8", "latest_published_version_no >= 0");
                tableBuilder.HasCheckConstraint("ck_organization_templates_9", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_organization_templates_10", "updated_at >= created_at");
                tableBuilder.HasCheckConstraint("ck_organization_templates_11_visibility_owner", "(visibility = 'platform' AND owner_organization_id IS NULL) OR (visibility IN ('private', 'shared_future') AND owner_organization_id IS NOT NULL)");
            });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OwnerOrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.Visibility, e.Status }).HasDatabaseName("organization_templates_visibility");
        });

        modelBuilder.Entity<OrganizationUnitClosureEntity>(entity =>
        {
            entity.ToTable("organization_unit_closure", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organization_unit_closure_1", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_unit_closure_2", "length(ancestor_unit_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_unit_closure_3", "length(descendant_unit_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_unit_closure_4", "depth >= 0");
                tableBuilder.HasCheckConstraint("ck_organization_unit_closure_5", "(ancestor_unit_id = descendant_unit_id AND depth = 0) OR (ancestor_unit_id <> descendant_unit_id AND depth > 0)");
                tableBuilder.HasCheckConstraint("ck_organization_unit_closure_6", "depth <= 19");
            });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationUnitEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.AncestorUnitId }).HasPrincipalKey(p => new { p.OrganizationId, p.UnitId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationUnitEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.DescendantUnitId }).HasPrincipalKey(p => new { p.OrganizationId, p.UnitId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.AncestorUnitId, e.Depth }).HasDatabaseName("organization_unit_closure_ancestor_depth");
            entity.HasIndex(e => new { e.OrganizationId, e.DescendantUnitId }).HasDatabaseName("organization_unit_closure_descendant");
        });

        modelBuilder.Entity<OrganizationUnitHistoryEntity>(entity =>
        {
            entity.ToTable("organization_unit_history", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organization_unit_history_1", "length(history_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_unit_history_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_unit_history_3", "length(unit_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_unit_history_4", "parent_unit_id IS NULL OR length(parent_unit_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_unit_history_5", "unit_type IN ('division', 'department', 'team', 'branch', 'business_unit', 'office', 'other')");
                tableBuilder.HasCheckConstraint("ck_organization_unit_history_6", "length(trim(name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_organization_unit_history_7", "code IS NULL OR length(code) BETWEEN 1 AND 40");
                tableBuilder.HasCheckConstraint("ck_organization_unit_history_8", "status IN ('active', 'archived')");
                tableBuilder.HasCheckConstraint("ck_organization_unit_history_9", "change_reason IS NULL OR length(change_reason) BETWEEN 1 AND 500");
                tableBuilder.HasCheckConstraint("ck_organization_unit_history_10", "length(changed_by_principal_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_unit_history_11", "valid_to IS NULL OR valid_to > valid_from");
            });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationUnitEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.UnitId }).HasPrincipalKey(p => new { p.OrganizationId, p.UnitId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationUnitEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.ParentUnitId }).HasPrincipalKey(p => new { p.OrganizationId, p.UnitId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => e.UnitId).HasDatabaseName("organization_unit_history_open").IsUnique().HasFilter("valid_to IS NULL");
            entity.HasIndex(e => new { e.OrganizationId, e.ParentUnitId }).HasDatabaseName("organization_unit_history_parent");
            entity.HasIndex(e => new { e.OrganizationId, e.UnitId, e.ValidFrom }).HasDatabaseName("organization_unit_history_unit_valid_from");
        });

        modelBuilder.Entity<OrganizationUnitEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("organization_units", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organization_units_1", "length(unit_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_units_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_units_3", "parent_unit_id IS NULL OR length(parent_unit_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_units_4", "unit_type IN ('division', 'department', 'team', 'branch', 'business_unit', 'office', 'other')");
                tableBuilder.HasCheckConstraint("ck_organization_units_5", "length(trim(name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_organization_units_6", "length(name_normalized) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_organization_units_7", "code IS NULL OR length(code) BETWEEN 1 AND 40");
                tableBuilder.HasCheckConstraint("ck_organization_units_8", "description IS NULL OR length(description) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_organization_units_9", "status IN ('active', 'archived')");
                tableBuilder.HasCheckConstraint("ck_organization_units_10", "source_template_version_id IS NULL OR length(source_template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_units_11", "source_template_element_key IS NULL OR length(source_template_element_key) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organization_units_12", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_organization_units_13", "parent_unit_id IS NULL OR parent_unit_id <> unit_id");
                tableBuilder.HasCheckConstraint("ck_organization_units_14", "effective_to IS NULL OR effective_to > effective_from");
                tableBuilder.HasCheckConstraint("ck_organization_units_15", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.UnitId });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationUnitEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.ParentUnitId }).HasPrincipalKey(p => new { p.OrganizationId, p.UnitId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.Code }).HasDatabaseName("organization_units_active_code").IsUnique().HasFilter("code IS NOT NULL AND status = 'active'");
            entity.HasIndex(e => new { e.OrganizationId, e.NameNormalized }).HasDatabaseName("organization_units_active_root_name").IsUnique().HasFilter("status = 'active' AND parent_unit_id IS NULL");
            entity.HasIndex(e => new { e.OrganizationId, e.ParentUnitId, e.NameNormalized }).HasDatabaseName("organization_units_active_sibling_name").IsUnique().HasFilter("status = 'active'");
            entity.HasIndex(e => new { e.OrganizationId, e.ParentUnitId }).HasDatabaseName("organization_units_parent");
        });

        modelBuilder.Entity<OrganizationalRoleAssignmentEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("organizational_role_assignments", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_1", "length(assignment_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_3", "length(org_role_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_4", "holder_kind IN ('human', 'agent')");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_5", "human_member_id IS NULL OR length(human_member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_6", "agent_id IS NULL OR length(agent_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_7", "scope_kind IN ('organization', 'unit')");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_8", "scope_unit_id IS NULL OR length(scope_unit_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_9", "status IN ('active', 'ended', 'superseded')");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_10", "length(assigned_by_principal_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_11", "notes IS NULL OR length(notes) BETWEEN 1 AND 500");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_12", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_13", "(holder_kind = 'human' AND human_member_id IS NOT NULL AND agent_id IS NULL) OR (holder_kind = 'agent' AND agent_id IS NOT NULL AND human_member_id IS NULL)");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_14", "(scope_kind = 'organization' AND scope_unit_id IS NULL) OR (scope_kind = 'unit' AND scope_unit_id IS NOT NULL)");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_15", "effective_to IS NULL OR effective_to > effective_from");
                tableBuilder.HasCheckConstraint("ck_organizational_role_assignments_16", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.AssignmentId });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationalRoleEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.OrgRoleId }).HasPrincipalKey(p => new { p.OrganizationId, p.OrgRoleId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationUnitEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.ScopeUnitId }).HasPrincipalKey(p => new { p.OrganizationId, p.UnitId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => e.AgentId).HasDatabaseName("org_role_assignments_agent");
            entity.HasIndex(e => e.HumanMemberId).HasDatabaseName("org_role_assignments_human");
            entity.HasIndex(e => new { e.OrganizationId, e.OrgRoleId }).HasDatabaseName("org_role_assignments_org_role");
            entity.HasIndex(e => new { e.OrganizationId, e.Status }).HasDatabaseName("org_role_assignments_org_status");
            entity.HasIndex(e => new { e.OrganizationId, e.ScopeUnitId }).HasDatabaseName("org_role_assignments_scope_unit");
        });

        modelBuilder.Entity<OrganizationalRoleAuthorityEntity>(entity =>
        {
            entity.ToTable("organizational_role_authorities", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organizational_role_authorities_1", "length(org_role_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_authorities_2", "length(authority_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_authorities_3", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_authorities_4", "constraint_json IS NULL OR length(constraint_json) BETWEEN 1 AND 1000");
            });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationalRoleEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.OrgRoleId }).HasPrincipalKey(p => new { p.OrganizationId, p.OrgRoleId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<ApprovalAuthorityEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.AuthorityId }).HasPrincipalKey(p => new { p.OrganizationId, p.AuthorityId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.AuthorityId }).HasDatabaseName("org_role_authorities_org");
        });

        modelBuilder.Entity<OrganizationalRoleResponsibilityEntity>(entity =>
        {
            entity.ToTable("organizational_role_responsibilities", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organizational_role_responsibilities_1", "length(org_role_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_responsibilities_2", "length(responsibility_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_role_responsibilities_3", "length(organization_id) BETWEEN 1 AND 128");
            });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationalRoleEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.OrgRoleId }).HasPrincipalKey(p => new { p.OrganizationId, p.OrgRoleId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<ResponsibilityDefinitionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.ResponsibilityId }).HasPrincipalKey(p => new { p.OrganizationId, p.ResponsibilityId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.ResponsibilityId }).HasDatabaseName("org_role_responsibilities_org");
        });

        modelBuilder.Entity<OrganizationalRoleEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("organizational_roles", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organizational_roles_1", "length(org_role_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_roles_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_roles_3", "length(trim(code)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_organizational_roles_4", "length(trim(name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_organizational_roles_5", "description IS NULL OR length(description) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_organizational_roles_6", "scope_kind IN ('organization', 'unit')");
                tableBuilder.HasCheckConstraint("ck_organizational_roles_7", "status IN ('active', 'archived')");
                tableBuilder.HasCheckConstraint("ck_organizational_roles_8", "source_template_version_id IS NULL OR length(source_template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_roles_9", "source_template_element_key IS NULL OR length(source_template_element_key) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizational_roles_10", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_organizational_roles_11", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.OrgRoleId });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.Code });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.Status }).HasDatabaseName("organizational_roles_org_status");
        });

        modelBuilder.Entity<OrganizationEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("organizations", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_organizations_1", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_organizations_2", "length(trim(display_name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_organizations_3", "legal_name IS NULL OR length(legal_name) BETWEEN 1 AND 300");
                tableBuilder.HasCheckConstraint("ck_organizations_4", "description IS NULL OR length(description) BETWEEN 1 AND 2000");
                tableBuilder.HasCheckConstraint("ck_organizations_5", "organization_kind IS NULL OR organization_kind IN ( 'company', 'department_of_group', 'nonprofit', 'sole_trader', 'other')");
                tableBuilder.HasCheckConstraint("ck_organizations_6", "status IN ('active', 'disabled', 'removed')");
                tableBuilder.HasCheckConstraint("ck_organizations_7", "timezone IS NULL OR length(timezone) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_organizations_8", "default_locale IS NULL OR length(default_locale) BETWEEN 2 AND 16");
                tableBuilder.HasCheckConstraint("ck_organizations_9", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_organizations_10", "updated_at >= created_at");
            });
            entity.HasIndex(e => e.Status).HasDatabaseName("organizations_status");
        });

        modelBuilder.Entity<ResponsibilityAssignmentEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("responsibility_assignments", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_1", "length(assignment_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_3", "length(responsibility_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_4", "target_kind IN ('org_role', 'unit', 'position', 'human_member', 'agent')");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_5", "org_role_id IS NULL OR length(org_role_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_6", "scope_unit_id IS NULL OR length(scope_unit_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_7", "position_id IS NULL OR length(position_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_8", "human_member_id IS NULL OR length(human_member_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_9", "agent_id IS NULL OR length(agent_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_10", "status IN ('active', 'ended')");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_11", "source IN ('direct', 'template')");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_12", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_13", "(target_kind = 'org_role' AND org_role_id IS NOT NULL AND scope_unit_id IS NULL AND position_id IS NULL AND human_member_id IS NULL AND agent_id IS NULL) OR (target_kind = 'unit' AND scope_unit_id IS NOT NULL AND org_role_id IS NULL AND position_id IS NULL AND human_member_id IS NULL AND agent_id IS NULL) OR (target_kind = 'position' AND position_id IS NOT NULL AND org_role_id IS NULL AND scope_unit_id IS NULL AND human_member_id IS NULL AND agent_id IS NULL) OR (target_kind = 'human_member' AND human_member_id IS NOT NULL AND org_role_id IS NULL AND scope_unit_id IS NULL AND position_id IS NULL AND agent_id IS NULL) OR (target_kind = 'agent' AND agent_id IS NOT NULL AND org_role_id IS NULL AND scope_unit_id IS NULL AND position_id IS NULL AND human_member_id IS NULL)");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_14", "effective_to IS NULL OR effective_to > effective_from");
                tableBuilder.HasCheckConstraint("ck_responsibility_assignments_15", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.AssignmentId });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<ResponsibilityDefinitionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.ResponsibilityId }).HasPrincipalKey(p => new { p.OrganizationId, p.ResponsibilityId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationalRoleEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.OrgRoleId }).HasPrincipalKey(p => new { p.OrganizationId, p.OrgRoleId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationUnitEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.ScopeUnitId }).HasPrincipalKey(p => new { p.OrganizationId, p.UnitId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.AgentId }).HasDatabaseName("responsibility_assignments_agent");
            entity.HasIndex(e => new { e.OrganizationId, e.HumanMemberId }).HasDatabaseName("responsibility_assignments_human");
            entity.HasIndex(e => new { e.OrganizationId, e.ResponsibilityId }).HasDatabaseName("responsibility_assignments_org_definition");
            entity.HasIndex(e => new { e.OrganizationId, e.OrgRoleId }).HasDatabaseName("responsibility_assignments_org_role");
            entity.HasIndex(e => new { e.OrganizationId, e.PositionId }).HasDatabaseName("responsibility_assignments_position");
            entity.HasIndex(e => new { e.OrganizationId, e.ScopeUnitId }).HasDatabaseName("responsibility_assignments_scope_unit");
        });

        modelBuilder.Entity<ResponsibilityDefinitionEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("responsibility_definitions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_responsibility_definitions_1", "length(responsibility_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_definitions_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_definitions_3", "length(trim(code)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_responsibility_definitions_4", "length(trim(title)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_responsibility_definitions_5", "description IS NULL OR length(description) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_responsibility_definitions_6", "category IN ('operational', 'managerial', 'financial', 'compliance', 'people', 'technical', 'other')");
                tableBuilder.HasCheckConstraint("ck_responsibility_definitions_7", "status IN ('active', 'archived')");
                tableBuilder.HasCheckConstraint("ck_responsibility_definitions_8", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_responsibility_definitions_9", "source_template_version_id IS NULL OR length(source_template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_definitions_10", "source_template_element_key IS NULL OR length(source_template_element_key) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_responsibility_definitions_11", "updated_at >= created_at");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.ResponsibilityId });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.Code });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.Status }).HasDatabaseName("responsibility_definitions_org_status");
        });

        modelBuilder.Entity<TemplateInstantiationEntity>(entity =>
        {
            entity.ToTable("template_instantiations", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_instantiations_1", "length(instantiation_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_instantiations_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_instantiations_3", "adoption_id IS NULL OR length(adoption_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_instantiations_4", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_instantiations_5", "mode IN ('initial', 'update_proposal')");
                tableBuilder.HasCheckConstraint("ck_template_instantiations_6", "status IN ('previewed', 'applied', 'failed', 'rejected')");
                tableBuilder.HasCheckConstraint("ck_template_instantiations_7", "summary_json IS NULL OR length(summary_json) BETWEEN 1 AND 20000");
                tableBuilder.HasCheckConstraint("ck_template_instantiations_8", "length(actor_principal_id) BETWEEN 1 AND 128");
            });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationTemplateAdoptionEntity>().WithMany().HasForeignKey(e => e.AdoptionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.TemplateVersionId, e.Status }).HasDatabaseName("template_instantiations_org_version");
        });

        modelBuilder.Entity<TemplateJobDefinitionDutyEntity>(entity =>
        {
            entity.ToTable("template_job_definition_duties", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_job_definition_duties_1", "length(template_job_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_job_definition_duties_2", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_job_definition_duties_3", "sort_order >= 0");
                tableBuilder.HasCheckConstraint("ck_template_job_definition_duties_4", "length(trim(description)) BETWEEN 1 AND 2000");
            });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateJobDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TemplateJobDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateJobDefId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<TemplateJobDefinitionEntity>(entity =>
        {
            entity.ToTable("template_job_definitions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_job_definitions_1", "length(template_job_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_job_definitions_2", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_job_definitions_3", "length(trim(element_key)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_template_job_definitions_4", "length(trim(title)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_template_job_definitions_5", "level IS NULL OR length(level) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_template_job_definitions_6", "summary IS NULL OR length(summary) BETWEEN 1 AND 2000");
                tableBuilder.HasCheckConstraint("ck_template_job_definitions_7", "qualifications IS NULL OR length(qualifications) BETWEEN 1 AND 2000");
            });
            entity.HasAlternateKey(e => new { e.TemplateVersionId, e.TemplateJobDefId });
            entity.HasAlternateKey(e => new { e.TemplateVersionId, e.ElementKey });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => e.TemplateVersionId).HasDatabaseName("template_job_definitions_version");
        });

        modelBuilder.Entity<TemplatePolicyAssociationEntity>(entity =>
        {
            entity.ToTable("template_policy_associations", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_policy_associations_1", "length(association_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_policy_associations_2", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_policy_associations_3", "length(trim(policy_key)) BETWEEN 1 AND 128");
            });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateUnitDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TargetTemplateUnitDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateUnitDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateRoleDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TargetTemplateRoleDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateRoleDefId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<TemplatePositionDefinitionEntity>(entity =>
        {
            entity.Property(e => e.IsRequired).HasDefaultValueSql("0");
            entity.ToTable("template_position_definitions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_position_definitions_1", "length(template_position_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_position_definitions_2", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_position_definitions_3", "length(template_unit_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_position_definitions_4", "length(template_job_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_position_definitions_5", "length(trim(element_key)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_template_position_definitions_6", "title_override IS NULL OR length(title_override) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_template_position_definitions_7", "headcount > 0");
                tableBuilder.HasCheckConstraint("ck_template_position_definitions_8", "is_required IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_template_position_definitions_9", "reports_to_template_position_def_id IS NULL OR reports_to_template_position_def_id <> template_position_def_id");
            });
            entity.HasAlternateKey(e => new { e.TemplateVersionId, e.TemplatePositionDefId });
            entity.HasAlternateKey(e => new { e.TemplateVersionId, e.ElementKey });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateUnitDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TemplateUnitDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateUnitDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateJobDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TemplateJobDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateJobDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplatePositionDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.ReportsToTemplatePositionDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplatePositionDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.TemplateVersionId, e.TemplateUnitDefId }).HasDatabaseName("template_position_definitions_version_unit");
        });

        modelBuilder.Entity<TemplatePositionResponsibilityEntity>(entity =>
        {
            entity.ToTable("template_position_responsibilities", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_position_responsibilities_1", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_position_responsibilities_2", "length(template_position_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_position_responsibilities_3", "length(template_responsibility_def_id) BETWEEN 1 AND 128");
            });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplatePositionDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TemplatePositionDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplatePositionDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateResponsibilityDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TemplateResponsibilityDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateResponsibilityDefId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<TemplateResponsibilityDefinitionEntity>(entity =>
        {
            entity.ToTable("template_responsibility_definitions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_responsibility_definitions_1", "length(template_responsibility_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_responsibility_definitions_2", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_responsibility_definitions_3", "length(trim(element_key)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_template_responsibility_definitions_4", "length(trim(title)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_template_responsibility_definitions_5", "description IS NULL OR length(description) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_template_responsibility_definitions_6", "category IN ('operational', 'managerial', 'financial', 'compliance', 'people', 'technical', 'other')");
            });
            entity.HasAlternateKey(e => new { e.TemplateVersionId, e.TemplateResponsibilityDefId });
            entity.HasAlternateKey(e => new { e.TemplateVersionId, e.ElementKey });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<TemplateRoleAuthorityEntity>(entity =>
        {
            entity.ToTable("template_role_authorities", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_role_authorities_1", "length(template_role_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_role_authorities_2", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_role_authorities_3", "length(trim(authority_code)) BETWEEN 1 AND 100");
                tableBuilder.HasCheckConstraint("ck_template_role_authorities_4", "constraint_json IS NULL OR length(constraint_json) BETWEEN 1 AND 1000");
            });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateRoleDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TemplateRoleDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateRoleDefId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<TemplateRoleDefinitionEntity>(entity =>
        {
            entity.ToTable("template_role_definitions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_role_definitions_1", "length(template_role_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_role_definitions_2", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_role_definitions_3", "length(trim(element_key)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_template_role_definitions_4", "length(trim(name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_template_role_definitions_5", "scope_kind IN ('organization', 'unit')");
                tableBuilder.HasCheckConstraint("ck_template_role_definitions_6", "description IS NULL OR length(description) BETWEEN 1 AND 1000");
            });
            entity.HasAlternateKey(e => new { e.TemplateVersionId, e.TemplateRoleDefId });
            entity.HasAlternateKey(e => new { e.TemplateVersionId, e.ElementKey });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<TemplateRoleResponsibilityEntity>(entity =>
        {
            entity.ToTable("template_role_responsibilities", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_role_responsibilities_1", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_role_responsibilities_2", "length(template_role_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_role_responsibilities_3", "length(template_responsibility_def_id) BETWEEN 1 AND 128");
            });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateRoleDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TemplateRoleDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateRoleDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateResponsibilityDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TemplateResponsibilityDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateResponsibilityDefId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<TemplateScheduleExpectationEntity>(entity =>
        {
            entity.ToTable("template_schedule_expectations", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_schedule_expectations_1", "length(expectation_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_schedule_expectations_2", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_schedule_expectations_3", "length(trim(schedule_kind)) BETWEEN 1 AND 100");
                tableBuilder.HasCheckConstraint("ck_template_schedule_expectations_4", "length(trim(cadence)) BETWEEN 1 AND 100");
                tableBuilder.HasCheckConstraint("ck_template_schedule_expectations_5", "description IS NULL OR length(description) BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_template_schedule_expectations_6", "reporting_expectation IS NULL OR length(reporting_expectation) BETWEEN 1 AND 500");
            });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateUnitDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TargetTemplateUnitDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateUnitDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplatePositionDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TargetTemplatePositionDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplatePositionDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateRoleDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TargetTemplateRoleDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateRoleDefId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<TemplateUnitDefinitionEntity>(entity =>
        {
            entity.Property(e => e.IsRequired).HasDefaultValueSql("0");
            entity.Property(e => e.SortOrder).HasDefaultValueSql("0");
            entity.ToTable("template_unit_definitions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_unit_definitions_1", "length(template_unit_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_unit_definitions_2", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_unit_definitions_3", "length(trim(element_key)) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_template_unit_definitions_4", "length(trim(name)) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_template_unit_definitions_5", "unit_type IN ('division', 'department', 'team', 'branch', 'business_unit', 'office', 'other')");
                tableBuilder.HasCheckConstraint("ck_template_unit_definitions_6", "sort_order >= 0");
                tableBuilder.HasCheckConstraint("ck_template_unit_definitions_7", "is_required IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_template_unit_definitions_8", "parent_template_unit_def_id IS NULL OR parent_template_unit_def_id <> template_unit_def_id");
            });
            entity.HasAlternateKey(e => new { e.TemplateVersionId, e.TemplateUnitDefId });
            entity.HasAlternateKey(e => new { e.TemplateVersionId, e.ElementKey });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateUnitDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.ParentTemplateUnitDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateUnitDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.TemplateVersionId, e.SortOrder }).HasDatabaseName("template_unit_definitions_version_sort");
        });

        modelBuilder.Entity<TemplateUnitResponsibilityEntity>(entity =>
        {
            entity.ToTable("template_unit_responsibilities", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_unit_responsibilities_1", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_unit_responsibilities_2", "length(template_unit_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_unit_responsibilities_3", "length(template_responsibility_def_id) BETWEEN 1 AND 128");
            });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateUnitDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TemplateUnitDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateUnitDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateResponsibilityDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TemplateResponsibilityDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateResponsibilityDefId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<TemplateUpdateProposalEntity>(entity =>
        {
            entity.Property(e => e.RowVersion).HasDefaultValueSql("1");
            entity.ToTable("template_update_proposals", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_update_proposals_1", "length(proposal_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_update_proposals_2", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_update_proposals_3", "length(adoption_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_update_proposals_4", "length(from_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_update_proposals_5", "length(to_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_update_proposals_6", "status IN ('draft', 'previewed', 'approved', 'applied', 'rejected', 'stale')");
                tableBuilder.HasCheckConstraint("ck_template_update_proposals_7", "diff_summary_json IS NULL OR length(diff_summary_json) BETWEEN 1 AND 20000");
                tableBuilder.HasCheckConstraint("ck_template_update_proposals_8", "length(created_by_principal_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_update_proposals_9", "approved_by_principal_id IS NULL OR length(approved_by_principal_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_update_proposals_10", "row_version > 0");
            });
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationTemplateAdoptionEntity>().WithMany().HasForeignKey(e => e.AdoptionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.FromVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.ToVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.Status }).HasDatabaseName("template_update_proposals_org_status");
        });

        modelBuilder.Entity<TemplateWorkflowAssociationEntity>(entity =>
        {
            entity.ToTable("template_workflow_associations", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_workflow_associations_1", "length(association_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_workflow_associations_2", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_workflow_associations_3", "length(trim(workflow_package_key)) BETWEEN 1 AND 128");
            });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateUnitDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TargetTemplateUnitDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateUnitDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplatePositionDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TargetTemplatePositionDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplatePositionDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplateRoleDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TargetTemplateRoleDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplateRoleDefId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<TemplateWorkforceRequirementEntity>(entity =>
        {
            entity.ToTable("template_workforce_requirements", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_template_workforce_requirements_1", "length(requirement_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_workforce_requirements_2", "length(template_version_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_workforce_requirements_3", "length(target_template_position_def_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_template_workforce_requirements_4", "holder_kind IN ('human', 'agent')");
                tableBuilder.HasCheckConstraint("ck_template_workforce_requirements_5", "min_count >= 0");
                tableBuilder.HasCheckConstraint("ck_template_workforce_requirements_6", "max_count IS NULL OR max_count >= 0");
                tableBuilder.HasCheckConstraint("ck_template_workforce_requirements_7", "capability_or_qualification IS NULL OR length(capability_or_qualification) BETWEEN 1 AND 500");
                tableBuilder.HasCheckConstraint("ck_template_workforce_requirements_8", "max_count IS NULL OR max_count >= min_count");
            });
            entity.HasOne<OrganizationTemplateVersionEntity>().WithMany().HasForeignKey(e => e.TemplateVersionId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<TemplatePositionDefinitionEntity>().WithMany().HasForeignKey(e => new { e.TemplateVersionId, e.TargetTemplatePositionDefId }).HasPrincipalKey(p => new { p.TemplateVersionId, p.TemplatePositionDefId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => e.TemplateVersionId).HasDatabaseName("template_workforce_requirements_version");
        });
    }

    internal static readonly string[] SqliteSchemaExtensions =
    [
        "CREATE UNIQUE INDEX org_role_assignments_active_unique\n    ON organizational_role_assignments (\n        organization_id, org_role_id, holder_kind,\n        COALESCE(human_member_id, agent_id), scope_kind,\n        COALESCE(scope_unit_id, ''))\n    WHERE status = 'active'",
        "CREATE UNIQUE INDEX organization_templates_owner_key\n    ON organization_templates (COALESCE(owner_organization_id, ''), key)",
        "CREATE TRIGGER organization_unit_history_close_only\nBEFORE UPDATE ON organization_unit_history\nWHEN OLD.valid_to IS NOT NULL\n    OR NEW.valid_to IS NULL\n    OR NEW.history_id IS NOT OLD.history_id\n    OR NEW.organization_id IS NOT OLD.organization_id\n    OR NEW.unit_id IS NOT OLD.unit_id\n    OR NEW.valid_from IS NOT OLD.valid_from\n    OR NEW.parent_unit_id IS NOT OLD.parent_unit_id\n    OR NEW.unit_type IS NOT OLD.unit_type\n    OR NEW.name IS NOT OLD.name\n    OR NEW.code IS NOT OLD.code\n    OR NEW.status IS NOT OLD.status\n    OR NEW.change_reason IS NOT OLD.change_reason\n    OR NEW.changed_by_principal_id IS NOT OLD.changed_by_principal_id\n    OR NEW.recorded_at IS NOT OLD.recorded_at\nBEGIN\n    SELECT RAISE(ABORT, 'organization_unit_history rows are append-only');\nEND",
        "CREATE TRIGGER organization_unit_history_no_delete\nBEFORE DELETE ON organization_unit_history\nBEGIN\n    SELECT RAISE(ABORT, 'organization_unit_history rows are append-only');\nEND",
        "CREATE TRIGGER trg_organization_template_adoptions_template_match\nBEFORE INSERT ON organization_template_adoptions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT template_id FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> NEW.template_id\nBEGIN\n    SELECT RAISE(ABORT, 'Adoption template_id must match the pinned version.');\nEND",
        "CREATE TRIGGER trg_organization_template_versions_published_delete\nBEFORE DELETE ON organization_template_versions\nFOR EACH ROW\nWHEN OLD.status <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_organization_template_versions_published_update\nBEFORE UPDATE ON organization_template_versions\nFOR EACH ROW\nWHEN OLD.status <> 'draft' AND (\n    NEW.template_id <> OLD.template_id\n    OR NEW.version_no <> OLD.version_no\n    OR COALESCE(NEW.changelog, '') <> COALESCE(OLD.changelog, '')\n    OR COALESCE(NEW.content_hash, '') <> COALESCE(OLD.content_hash, '')\n    OR COALESCE(NEW.published_at, '') <> COALESCE(OLD.published_at, '')\n    OR COALESCE(NEW.published_by_principal_id, '')\n        <> COALESCE(OLD.published_by_principal_id, '')\n    OR NEW.status NOT IN ('published', 'deprecated'))\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_job_definition_duties_draft_delete\nBEFORE DELETE ON template_job_definition_duties\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_job_definition_duties_draft_insert\nBEFORE INSERT ON template_job_definition_duties\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_job_definition_duties_draft_update\nBEFORE UPDATE ON template_job_definition_duties\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_job_definitions_draft_delete\nBEFORE DELETE ON template_job_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_job_definitions_draft_insert\nBEFORE INSERT ON template_job_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_job_definitions_draft_update\nBEFORE UPDATE ON template_job_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_policy_associations_draft_delete\nBEFORE DELETE ON template_policy_associations\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_policy_associations_draft_insert\nBEFORE INSERT ON template_policy_associations\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_policy_associations_draft_update\nBEFORE UPDATE ON template_policy_associations\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_position_definitions_draft_delete\nBEFORE DELETE ON template_position_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_position_definitions_draft_insert\nBEFORE INSERT ON template_position_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_position_definitions_draft_update\nBEFORE UPDATE ON template_position_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_position_responsibilities_draft_delete\nBEFORE DELETE ON template_position_responsibilities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_position_responsibilities_draft_insert\nBEFORE INSERT ON template_position_responsibilities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_position_responsibilities_draft_update\nBEFORE UPDATE ON template_position_responsibilities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_responsibility_definitions_draft_delete\nBEFORE DELETE ON template_responsibility_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_responsibility_definitions_draft_insert\nBEFORE INSERT ON template_responsibility_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_responsibility_definitions_draft_update\nBEFORE UPDATE ON template_responsibility_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_role_authorities_draft_delete\nBEFORE DELETE ON template_role_authorities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_role_authorities_draft_insert\nBEFORE INSERT ON template_role_authorities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_role_authorities_draft_update\nBEFORE UPDATE ON template_role_authorities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_role_definitions_draft_delete\nBEFORE DELETE ON template_role_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_role_definitions_draft_insert\nBEFORE INSERT ON template_role_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_role_definitions_draft_update\nBEFORE UPDATE ON template_role_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_role_responsibilities_draft_delete\nBEFORE DELETE ON template_role_responsibilities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_role_responsibilities_draft_insert\nBEFORE INSERT ON template_role_responsibilities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_role_responsibilities_draft_update\nBEFORE UPDATE ON template_role_responsibilities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_schedule_expectations_draft_delete\nBEFORE DELETE ON template_schedule_expectations\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_schedule_expectations_draft_insert\nBEFORE INSERT ON template_schedule_expectations\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_schedule_expectations_draft_update\nBEFORE UPDATE ON template_schedule_expectations\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_unit_definitions_draft_delete\nBEFORE DELETE ON template_unit_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_unit_definitions_draft_insert\nBEFORE INSERT ON template_unit_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_unit_definitions_draft_update\nBEFORE UPDATE ON template_unit_definitions\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_unit_responsibilities_draft_delete\nBEFORE DELETE ON template_unit_responsibilities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_unit_responsibilities_draft_insert\nBEFORE INSERT ON template_unit_responsibilities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_unit_responsibilities_draft_update\nBEFORE UPDATE ON template_unit_responsibilities\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_workflow_associations_draft_delete\nBEFORE DELETE ON template_workflow_associations\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_workflow_associations_draft_insert\nBEFORE INSERT ON template_workflow_associations\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_workflow_associations_draft_update\nBEFORE UPDATE ON template_workflow_associations\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_workforce_requirements_draft_delete\nBEFORE DELETE ON template_workforce_requirements\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_workforce_requirements_draft_insert\nBEFORE INSERT ON template_workforce_requirements\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
        "CREATE TRIGGER trg_template_workforce_requirements_draft_update\nBEFORE UPDATE ON template_workforce_requirements\nFOR EACH ROW\nWHEN COALESCE(\n    (SELECT status FROM organization_template_versions\n        WHERE template_version_id = OLD.template_version_id), '')\n    <> 'draft'\n    OR COALESCE(\n        (SELECT status FROM organization_template_versions\n            WHERE template_version_id = NEW.template_version_id), '')\n    <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'Published template versions are immutable.');\nEND",
    ];
}
