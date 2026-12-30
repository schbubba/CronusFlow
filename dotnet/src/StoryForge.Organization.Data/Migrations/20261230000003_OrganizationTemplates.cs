using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Organization.Data.Migrations;

[DbContext(typeof(OrganizationDbContext))]
[Migration("20261230000003_OrganizationTemplates")]
public sealed class OrganizationTemplates : Migration
{
    public const string MigrationId = "20261230000003_OrganizationTemplates";

    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(OrganizationTemplatesSql.UpSql);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("StoryForge EF Core migrations are forward-only.");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // Runtime migrations execute the reviewed SQL above. The context model
        // is defined by OrganizationDbContext configurations.
    }
}

internal static class OrganizationTemplatesSql
{
    private static readonly string[] ContentTables =
    [
        "template_unit_definitions",
        "template_job_definitions",
        "template_job_definition_duties",
        "template_position_definitions",
        "template_role_definitions",
        "template_role_authorities",
        "template_responsibility_definitions",
        "template_unit_responsibilities",
        "template_position_responsibilities",
        "template_role_responsibilities",
        "template_workforce_requirements",
        "template_policy_associations",
        "template_workflow_associations",
        "template_schedule_expectations",
    ];

    internal static readonly string CreateTriggersSql = BuildCreateTriggersSql();

    internal static readonly string DropTriggersSql = BuildDropTriggersSql();

    internal static readonly string UpSql = BuildUpSql();

    private static string BuildUpSql()
    {
        var sql = new StringBuilder();
        sql.AppendLine(
            """
            CREATE TABLE IF NOT EXISTS organization_templates (
                template_id TEXT NOT NULL CHECK (length(template_id) BETWEEN 1 AND 128),
                owner_organization_id TEXT NULL CHECK (
                    owner_organization_id IS NULL OR length(owner_organization_id) BETWEEN 1 AND 128),
                key TEXT NOT NULL CHECK (length(trim(key)) BETWEEN 1 AND 128),
                name TEXT NOT NULL CHECK (length(trim(name)) BETWEEN 1 AND 200),
                description TEXT NULL CHECK (
                    description IS NULL OR length(description) BETWEEN 1 AND 2000),
                visibility TEXT NOT NULL CHECK (
                    visibility IN ('private', 'platform', 'shared_future')),
                status TEXT NOT NULL CHECK (status IN ('active', 'deprecated')),
                latest_published_version_no INTEGER NOT NULL DEFAULT 0 CHECK (
                    latest_published_version_no >= 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_organization_templates PRIMARY KEY (template_id),
                CONSTRAINT fk_organization_templates_owner
                    FOREIGN KEY (owner_organization_id) REFERENCES organizations (organization_id),
                CHECK (updated_at >= created_at)
            );

            CREATE UNIQUE INDEX IF NOT EXISTS organization_templates_owner_key
                ON organization_templates (COALESCE(owner_organization_id, ''), key);
            CREATE INDEX IF NOT EXISTS organization_templates_visibility
                ON organization_templates (visibility, status);

            CREATE TABLE IF NOT EXISTS organization_template_versions (
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                template_id TEXT NOT NULL CHECK (length(template_id) BETWEEN 1 AND 128),
                version_no INTEGER NOT NULL CHECK (version_no > 0),
                status TEXT NOT NULL CHECK (status IN ('draft', 'published', 'deprecated')),
                changelog TEXT NULL CHECK (
                    changelog IS NULL OR length(changelog) BETWEEN 1 AND 2000),
                content_hash TEXT NULL CHECK (
                    content_hash IS NULL OR (length(content_hash) = 64
                        AND content_hash NOT GLOB '*[^0-9a-f]*')),
                published_at TEXT NULL,
                published_by_principal_id TEXT NULL CHECK (
                    published_by_principal_id IS NULL
                        OR length(published_by_principal_id) BETWEEN 1 AND 128),
                created_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_organization_template_versions PRIMARY KEY (template_version_id),
                CONSTRAINT uq_organization_template_versions_no UNIQUE (template_id, version_no),
                CONSTRAINT fk_organization_template_versions_template
                    FOREIGN KEY (template_id) REFERENCES organization_templates (template_id),
                CHECK (
                    (status = 'draft' AND content_hash IS NULL
                        AND published_at IS NULL AND published_by_principal_id IS NULL)
                    OR (status IN ('published', 'deprecated') AND content_hash IS NOT NULL
                        AND published_at IS NOT NULL AND published_by_principal_id IS NOT NULL))
            );

            CREATE INDEX IF NOT EXISTS organization_template_versions_template_status
                ON organization_template_versions (template_id, status);

            CREATE TABLE IF NOT EXISTS template_unit_definitions (
                template_unit_def_id TEXT NOT NULL CHECK (
                    length(template_unit_def_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                parent_template_unit_def_id TEXT NULL,
                element_key TEXT NOT NULL CHECK (length(trim(element_key)) BETWEEN 1 AND 64),
                name TEXT NOT NULL CHECK (length(trim(name)) BETWEEN 1 AND 200),
                unit_type TEXT NOT NULL CHECK (
                    unit_type IN ('division', 'department', 'team', 'branch',
                        'business_unit', 'office', 'other')),
                sort_order INTEGER NOT NULL DEFAULT 0 CHECK (sort_order >= 0),
                is_required INTEGER NOT NULL DEFAULT 0 CHECK (is_required IN (0, 1)),
                CONSTRAINT pk_template_unit_definitions PRIMARY KEY (template_unit_def_id),
                CONSTRAINT uq_template_unit_definitions_id
                    UNIQUE (template_version_id, template_unit_def_id),
                CONSTRAINT uq_template_unit_definitions_key
                    UNIQUE (template_version_id, element_key),
                CONSTRAINT fk_template_unit_definitions_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_unit_definitions_parent
                    FOREIGN KEY (template_version_id, parent_template_unit_def_id)
                    REFERENCES template_unit_definitions (template_version_id, template_unit_def_id),
                CHECK (parent_template_unit_def_id IS NULL
                    OR parent_template_unit_def_id <> template_unit_def_id)
            );

            CREATE INDEX IF NOT EXISTS template_unit_definitions_version_sort
                ON template_unit_definitions (template_version_id, sort_order);

            CREATE TABLE IF NOT EXISTS template_job_definitions (
                template_job_def_id TEXT NOT NULL CHECK (
                    length(template_job_def_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                element_key TEXT NOT NULL CHECK (length(trim(element_key)) BETWEEN 1 AND 64),
                title TEXT NOT NULL CHECK (length(trim(title)) BETWEEN 1 AND 200),
                level TEXT NULL CHECK (level IS NULL OR length(level) BETWEEN 1 AND 200),
                summary TEXT NULL CHECK (summary IS NULL OR length(summary) BETWEEN 1 AND 2000),
                qualifications TEXT NULL CHECK (
                    qualifications IS NULL OR length(qualifications) BETWEEN 1 AND 2000),
                CONSTRAINT pk_template_job_definitions PRIMARY KEY (template_job_def_id),
                CONSTRAINT uq_template_job_definitions_id
                    UNIQUE (template_version_id, template_job_def_id),
                CONSTRAINT uq_template_job_definitions_key
                    UNIQUE (template_version_id, element_key),
                CONSTRAINT fk_template_job_definitions_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id)
            );

            CREATE INDEX IF NOT EXISTS template_job_definitions_version
                ON template_job_definitions (template_version_id);

            CREATE TABLE IF NOT EXISTS template_job_definition_duties (
                template_job_def_id TEXT NOT NULL CHECK (
                    length(template_job_def_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                sort_order INTEGER NOT NULL CHECK (sort_order >= 0),
                description TEXT NOT NULL CHECK (length(trim(description)) BETWEEN 1 AND 2000),
                CONSTRAINT pk_template_job_definition_duties
                    PRIMARY KEY (template_job_def_id, sort_order),
                CONSTRAINT fk_template_job_definition_duties_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_job_definition_duties_job
                    FOREIGN KEY (template_version_id, template_job_def_id)
                    REFERENCES template_job_definitions (template_version_id, template_job_def_id)
            );

            CREATE TABLE IF NOT EXISTS template_position_definitions (
                template_position_def_id TEXT NOT NULL CHECK (
                    length(template_position_def_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                template_unit_def_id TEXT NOT NULL CHECK (
                    length(template_unit_def_id) BETWEEN 1 AND 128),
                template_job_def_id TEXT NOT NULL CHECK (
                    length(template_job_def_id) BETWEEN 1 AND 128),
                element_key TEXT NOT NULL CHECK (length(trim(element_key)) BETWEEN 1 AND 64),
                title_override TEXT NULL CHECK (
                    title_override IS NULL OR length(title_override) BETWEEN 1 AND 200),
                headcount INTEGER NOT NULL CHECK (headcount > 0),
                reports_to_template_position_def_id TEXT NULL,
                is_required INTEGER NOT NULL DEFAULT 0 CHECK (is_required IN (0, 1)),
                CONSTRAINT pk_template_position_definitions PRIMARY KEY (template_position_def_id),
                CONSTRAINT uq_template_position_definitions_id
                    UNIQUE (template_version_id, template_position_def_id),
                CONSTRAINT uq_template_position_definitions_key
                    UNIQUE (template_version_id, element_key),
                CONSTRAINT fk_template_position_definitions_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_position_definitions_unit
                    FOREIGN KEY (template_version_id, template_unit_def_id)
                    REFERENCES template_unit_definitions (template_version_id, template_unit_def_id),
                CONSTRAINT fk_template_position_definitions_job
                    FOREIGN KEY (template_version_id, template_job_def_id)
                    REFERENCES template_job_definitions (template_version_id, template_job_def_id),
                CONSTRAINT fk_template_position_definitions_reports_to
                    FOREIGN KEY (template_version_id, reports_to_template_position_def_id)
                    REFERENCES template_position_definitions (template_version_id, template_position_def_id),
                CHECK (reports_to_template_position_def_id IS NULL
                    OR reports_to_template_position_def_id <> template_position_def_id)
            );

            CREATE INDEX IF NOT EXISTS template_position_definitions_version_unit
                ON template_position_definitions (template_version_id, template_unit_def_id);

            CREATE TABLE IF NOT EXISTS template_role_definitions (
                template_role_def_id TEXT NOT NULL CHECK (
                    length(template_role_def_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                element_key TEXT NOT NULL CHECK (length(trim(element_key)) BETWEEN 1 AND 64),
                name TEXT NOT NULL CHECK (length(trim(name)) BETWEEN 1 AND 200),
                scope_kind TEXT NOT NULL CHECK (scope_kind IN ('organization', 'unit')),
                description TEXT NULL CHECK (
                    description IS NULL OR length(description) BETWEEN 1 AND 1000),
                CONSTRAINT pk_template_role_definitions PRIMARY KEY (template_role_def_id),
                CONSTRAINT uq_template_role_definitions_id
                    UNIQUE (template_version_id, template_role_def_id),
                CONSTRAINT uq_template_role_definitions_key
                    UNIQUE (template_version_id, element_key),
                CONSTRAINT fk_template_role_definitions_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id)
            );

            CREATE TABLE IF NOT EXISTS template_role_authorities (
                template_role_def_id TEXT NOT NULL CHECK (
                    length(template_role_def_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                authority_code TEXT NOT NULL CHECK (
                    length(trim(authority_code)) BETWEEN 1 AND 100),
                constraint_json TEXT NULL CHECK (
                    constraint_json IS NULL OR length(constraint_json) BETWEEN 1 AND 1000),
                CONSTRAINT pk_template_role_authorities
                    PRIMARY KEY (template_role_def_id, authority_code),
                CONSTRAINT fk_template_role_authorities_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_role_authorities_role
                    FOREIGN KEY (template_version_id, template_role_def_id)
                    REFERENCES template_role_definitions (template_version_id, template_role_def_id)
            );

            CREATE TABLE IF NOT EXISTS template_responsibility_definitions (
                template_responsibility_def_id TEXT NOT NULL CHECK (
                    length(template_responsibility_def_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                element_key TEXT NOT NULL CHECK (length(trim(element_key)) BETWEEN 1 AND 64),
                title TEXT NOT NULL CHECK (length(trim(title)) BETWEEN 1 AND 200),
                description TEXT NULL CHECK (
                    description IS NULL OR length(description) BETWEEN 1 AND 1000),
                category TEXT NOT NULL CHECK (
                    category IN ('operational', 'managerial', 'financial', 'compliance',
                        'people', 'technical', 'other')),
                CONSTRAINT pk_template_responsibility_definitions
                    PRIMARY KEY (template_responsibility_def_id),
                CONSTRAINT uq_template_responsibility_definitions_id
                    UNIQUE (template_version_id, template_responsibility_def_id),
                CONSTRAINT uq_template_responsibility_definitions_key
                    UNIQUE (template_version_id, element_key),
                CONSTRAINT fk_template_responsibility_definitions_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id)
            );

            CREATE TABLE IF NOT EXISTS template_unit_responsibilities (
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                template_unit_def_id TEXT NOT NULL CHECK (
                    length(template_unit_def_id) BETWEEN 1 AND 128),
                template_responsibility_def_id TEXT NOT NULL CHECK (
                    length(template_responsibility_def_id) BETWEEN 1 AND 128),
                CONSTRAINT pk_template_unit_responsibilities
                    PRIMARY KEY (template_unit_def_id, template_responsibility_def_id),
                CONSTRAINT fk_template_unit_responsibilities_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_unit_responsibilities_unit
                    FOREIGN KEY (template_version_id, template_unit_def_id)
                    REFERENCES template_unit_definitions (template_version_id, template_unit_def_id),
                CONSTRAINT fk_template_unit_responsibilities_responsibility
                    FOREIGN KEY (template_version_id, template_responsibility_def_id)
                    REFERENCES template_responsibility_definitions (
                        template_version_id, template_responsibility_def_id)
            );

            CREATE TABLE IF NOT EXISTS template_position_responsibilities (
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                template_position_def_id TEXT NOT NULL CHECK (
                    length(template_position_def_id) BETWEEN 1 AND 128),
                template_responsibility_def_id TEXT NOT NULL CHECK (
                    length(template_responsibility_def_id) BETWEEN 1 AND 128),
                CONSTRAINT pk_template_position_responsibilities
                    PRIMARY KEY (template_position_def_id, template_responsibility_def_id),
                CONSTRAINT fk_template_position_responsibilities_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_position_responsibilities_position
                    FOREIGN KEY (template_version_id, template_position_def_id)
                    REFERENCES template_position_definitions (
                        template_version_id, template_position_def_id),
                CONSTRAINT fk_template_position_responsibilities_responsibility
                    FOREIGN KEY (template_version_id, template_responsibility_def_id)
                    REFERENCES template_responsibility_definitions (
                        template_version_id, template_responsibility_def_id)
            );

            CREATE TABLE IF NOT EXISTS template_role_responsibilities (
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                template_role_def_id TEXT NOT NULL CHECK (
                    length(template_role_def_id) BETWEEN 1 AND 128),
                template_responsibility_def_id TEXT NOT NULL CHECK (
                    length(template_responsibility_def_id) BETWEEN 1 AND 128),
                CONSTRAINT pk_template_role_responsibilities
                    PRIMARY KEY (template_role_def_id, template_responsibility_def_id),
                CONSTRAINT fk_template_role_responsibilities_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_role_responsibilities_role
                    FOREIGN KEY (template_version_id, template_role_def_id)
                    REFERENCES template_role_definitions (template_version_id, template_role_def_id),
                CONSTRAINT fk_template_role_responsibilities_responsibility
                    FOREIGN KEY (template_version_id, template_responsibility_def_id)
                    REFERENCES template_responsibility_definitions (
                        template_version_id, template_responsibility_def_id)
            );

            CREATE TABLE IF NOT EXISTS template_workforce_requirements (
                requirement_id TEXT NOT NULL CHECK (length(requirement_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                target_template_position_def_id TEXT NOT NULL CHECK (
                    length(target_template_position_def_id) BETWEEN 1 AND 128),
                holder_kind TEXT NOT NULL CHECK (holder_kind IN ('human', 'agent')),
                min_count INTEGER NOT NULL CHECK (min_count >= 0),
                max_count INTEGER NULL CHECK (max_count IS NULL OR max_count >= 0),
                capability_or_qualification TEXT NULL CHECK (
                    capability_or_qualification IS NULL
                        OR length(capability_or_qualification) BETWEEN 1 AND 500),
                CONSTRAINT pk_template_workforce_requirements
                    PRIMARY KEY (template_version_id, requirement_id),
                CONSTRAINT fk_template_workforce_requirements_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_workforce_requirements_position
                    FOREIGN KEY (template_version_id, target_template_position_def_id)
                    REFERENCES template_position_definitions (
                        template_version_id, template_position_def_id),
                CHECK (max_count IS NULL OR max_count >= min_count)
            );

            CREATE INDEX IF NOT EXISTS template_workforce_requirements_version
                ON template_workforce_requirements (template_version_id);

            CREATE TABLE IF NOT EXISTS template_policy_associations (
                association_id TEXT NOT NULL CHECK (length(association_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                policy_key TEXT NOT NULL CHECK (length(trim(policy_key)) BETWEEN 1 AND 128),
                target_template_unit_def_id TEXT NULL,
                target_template_role_def_id TEXT NULL,
                CONSTRAINT pk_template_policy_associations PRIMARY KEY (association_id),
                CONSTRAINT fk_template_policy_associations_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_policy_associations_unit
                    FOREIGN KEY (template_version_id, target_template_unit_def_id)
                    REFERENCES template_unit_definitions (template_version_id, template_unit_def_id),
                CONSTRAINT fk_template_policy_associations_role
                    FOREIGN KEY (template_version_id, target_template_role_def_id)
                    REFERENCES template_role_definitions (template_version_id, template_role_def_id)
            );

            CREATE TABLE IF NOT EXISTS template_workflow_associations (
                association_id TEXT NOT NULL CHECK (length(association_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                workflow_package_key TEXT NOT NULL CHECK (
                    length(trim(workflow_package_key)) BETWEEN 1 AND 128),
                target_template_unit_def_id TEXT NULL,
                target_template_position_def_id TEXT NULL,
                target_template_role_def_id TEXT NULL,
                CONSTRAINT pk_template_workflow_associations PRIMARY KEY (association_id),
                CONSTRAINT fk_template_workflow_associations_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_workflow_associations_unit
                    FOREIGN KEY (template_version_id, target_template_unit_def_id)
                    REFERENCES template_unit_definitions (template_version_id, template_unit_def_id),
                CONSTRAINT fk_template_workflow_associations_position
                    FOREIGN KEY (template_version_id, target_template_position_def_id)
                    REFERENCES template_position_definitions (
                        template_version_id, template_position_def_id),
                CONSTRAINT fk_template_workflow_associations_role
                    FOREIGN KEY (template_version_id, target_template_role_def_id)
                    REFERENCES template_role_definitions (template_version_id, template_role_def_id)
            );

            CREATE TABLE IF NOT EXISTS template_schedule_expectations (
                expectation_id TEXT NOT NULL CHECK (length(expectation_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                target_template_unit_def_id TEXT NULL,
                target_template_position_def_id TEXT NULL,
                target_template_role_def_id TEXT NULL,
                schedule_kind TEXT NOT NULL CHECK (
                    length(trim(schedule_kind)) BETWEEN 1 AND 100),
                cadence TEXT NOT NULL CHECK (length(trim(cadence)) BETWEEN 1 AND 100),
                description TEXT NULL CHECK (
                    description IS NULL OR length(description) BETWEEN 1 AND 1000),
                reporting_expectation TEXT NULL CHECK (
                    reporting_expectation IS NULL
                        OR length(reporting_expectation) BETWEEN 1 AND 500),
                CONSTRAINT pk_template_schedule_expectations PRIMARY KEY (expectation_id),
                CONSTRAINT fk_template_schedule_expectations_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_schedule_expectations_unit
                    FOREIGN KEY (template_version_id, target_template_unit_def_id)
                    REFERENCES template_unit_definitions (template_version_id, template_unit_def_id),
                CONSTRAINT fk_template_schedule_expectations_position
                    FOREIGN KEY (template_version_id, target_template_position_def_id)
                    REFERENCES template_position_definitions (
                        template_version_id, template_position_def_id),
                CONSTRAINT fk_template_schedule_expectations_role
                    FOREIGN KEY (template_version_id, target_template_role_def_id)
                    REFERENCES template_role_definitions (template_version_id, template_role_def_id)
            );

            CREATE TABLE IF NOT EXISTS organization_template_adoptions (
                adoption_id TEXT NOT NULL CHECK (length(adoption_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                template_id TEXT NOT NULL CHECK (length(template_id) BETWEEN 1 AND 128),
                adopted_at TEXT NOT NULL,
                adopted_by_principal_id TEXT NOT NULL CHECK (
                    length(adopted_by_principal_id) BETWEEN 1 AND 128),
                status TEXT NOT NULL CHECK (status IN ('active', 'superseded', 'withdrawn')),
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_organization_template_adoptions PRIMARY KEY (adoption_id),
                CONSTRAINT fk_organization_template_adoptions_org
                    FOREIGN KEY (organization_id) REFERENCES organizations (organization_id),
                CONSTRAINT fk_organization_template_adoptions_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_organization_template_adoptions_template
                    FOREIGN KEY (template_id) REFERENCES organization_templates (template_id)
            );

            CREATE UNIQUE INDEX IF NOT EXISTS organization_template_adoptions_active
                ON organization_template_adoptions (organization_id, template_id)
                WHERE status = 'active';
            CREATE INDEX IF NOT EXISTS organization_template_adoptions_org
                ON organization_template_adoptions (organization_id, status);

            CREATE TABLE IF NOT EXISTS template_instantiations (
                instantiation_id TEXT NOT NULL CHECK (
                    length(instantiation_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                adoption_id TEXT NULL CHECK (
                    adoption_id IS NULL OR length(adoption_id) BETWEEN 1 AND 128),
                template_version_id TEXT NOT NULL CHECK (
                    length(template_version_id) BETWEEN 1 AND 128),
                mode TEXT NOT NULL CHECK (mode IN ('initial', 'update_proposal')),
                started_at TEXT NOT NULL,
                completed_at TEXT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('previewed', 'applied', 'failed', 'rejected')),
                summary_json TEXT NULL CHECK (
                    summary_json IS NULL OR length(summary_json) BETWEEN 1 AND 20000),
                actor_principal_id TEXT NOT NULL CHECK (
                    length(actor_principal_id) BETWEEN 1 AND 128),
                CONSTRAINT pk_template_instantiations PRIMARY KEY (instantiation_id),
                CONSTRAINT fk_template_instantiations_org
                    FOREIGN KEY (organization_id) REFERENCES organizations (organization_id),
                CONSTRAINT fk_template_instantiations_adoption
                    FOREIGN KEY (adoption_id)
                    REFERENCES organization_template_adoptions (adoption_id),
                CONSTRAINT fk_template_instantiations_version
                    FOREIGN KEY (template_version_id)
                    REFERENCES organization_template_versions (template_version_id)
            );

            CREATE INDEX IF NOT EXISTS template_instantiations_org_version
                ON template_instantiations (organization_id, template_version_id, status);

            CREATE TABLE IF NOT EXISTS template_update_proposals (
                proposal_id TEXT NOT NULL CHECK (length(proposal_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                adoption_id TEXT NOT NULL CHECK (length(adoption_id) BETWEEN 1 AND 128),
                from_version_id TEXT NOT NULL CHECK (
                    length(from_version_id) BETWEEN 1 AND 128),
                to_version_id TEXT NOT NULL CHECK (length(to_version_id) BETWEEN 1 AND 128),
                status TEXT NOT NULL CHECK (
                    status IN ('draft', 'previewed', 'approved', 'applied', 'rejected', 'stale')),
                diff_summary_json TEXT NULL CHECK (
                    diff_summary_json IS NULL OR length(diff_summary_json) BETWEEN 1 AND 20000),
                created_by_principal_id TEXT NOT NULL CHECK (
                    length(created_by_principal_id) BETWEEN 1 AND 128),
                approved_by_principal_id TEXT NULL CHECK (
                    approved_by_principal_id IS NULL
                        OR length(approved_by_principal_id) BETWEEN 1 AND 128),
                created_at TEXT NOT NULL,
                decided_at TEXT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_template_update_proposals PRIMARY KEY (proposal_id),
                CONSTRAINT fk_template_update_proposals_org
                    FOREIGN KEY (organization_id) REFERENCES organizations (organization_id),
                CONSTRAINT fk_template_update_proposals_adoption
                    FOREIGN KEY (adoption_id)
                    REFERENCES organization_template_adoptions (adoption_id),
                CONSTRAINT fk_template_update_proposals_from
                    FOREIGN KEY (from_version_id)
                    REFERENCES organization_template_versions (template_version_id),
                CONSTRAINT fk_template_update_proposals_to
                    FOREIGN KEY (to_version_id)
                    REFERENCES organization_template_versions (template_version_id)
            );

            CREATE INDEX IF NOT EXISTS template_update_proposals_org_status
                ON template_update_proposals (organization_id, status);
            """);
        sql.AppendLine(CreateTriggersSql);
        return sql.ToString();
    }

    private static string BuildCreateTriggersSql()
    {
        var sql = new StringBuilder();
        sql.AppendLine(
            """
            CREATE TRIGGER IF NOT EXISTS trg_organization_template_versions_published_update
            BEFORE UPDATE ON organization_template_versions
            FOR EACH ROW
            WHEN OLD.status <> 'draft' AND (
                NEW.template_id <> OLD.template_id
                OR NEW.version_no <> OLD.version_no
                OR COALESCE(NEW.changelog, '') <> COALESCE(OLD.changelog, '')
                OR COALESCE(NEW.content_hash, '') <> COALESCE(OLD.content_hash, '')
                OR COALESCE(NEW.published_at, '') <> COALESCE(OLD.published_at, '')
                OR COALESCE(NEW.published_by_principal_id, '')
                    <> COALESCE(OLD.published_by_principal_id, '')
                OR NEW.status NOT IN ('published', 'deprecated'))
            BEGIN
                SELECT RAISE(ABORT, 'Published template versions are immutable.');
            END;

            CREATE TRIGGER IF NOT EXISTS trg_organization_template_versions_published_delete
            BEFORE DELETE ON organization_template_versions
            FOR EACH ROW
            WHEN OLD.status <> 'draft'
            BEGIN
                SELECT RAISE(ABORT, 'Published template versions are immutable.');
            END;

            CREATE TRIGGER IF NOT EXISTS trg_organization_template_adoptions_template_match
            BEFORE INSERT ON organization_template_adoptions
            FOR EACH ROW
            WHEN COALESCE(
                (SELECT template_id FROM organization_template_versions
                    WHERE template_version_id = NEW.template_version_id), '')
                <> NEW.template_id
            BEGIN
                SELECT RAISE(ABORT, 'Adoption template_id must match the pinned version.');
            END;
            """);
        foreach (var table in ContentTables)
        {
            sql.AppendLine(
                $"""
                CREATE TRIGGER IF NOT EXISTS trg_{table}_draft_insert
                BEFORE INSERT ON {table}
                FOR EACH ROW
                WHEN COALESCE(
                    (SELECT status FROM organization_template_versions
                        WHERE template_version_id = NEW.template_version_id), '')
                    <> 'draft'
                BEGIN
                    SELECT RAISE(ABORT, 'Published template versions are immutable.');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_{table}_draft_update
                BEFORE UPDATE ON {table}
                FOR EACH ROW
                WHEN COALESCE(
                    (SELECT status FROM organization_template_versions
                        WHERE template_version_id = OLD.template_version_id), '')
                    <> 'draft'
                    OR COALESCE(
                        (SELECT status FROM organization_template_versions
                            WHERE template_version_id = NEW.template_version_id), '')
                    <> 'draft'
                BEGIN
                    SELECT RAISE(ABORT, 'Published template versions are immutable.');
                END;

                CREATE TRIGGER IF NOT EXISTS trg_{table}_draft_delete
                BEFORE DELETE ON {table}
                FOR EACH ROW
                WHEN COALESCE(
                    (SELECT status FROM organization_template_versions
                        WHERE template_version_id = OLD.template_version_id), '')
                    <> 'draft'
                BEGIN
                    SELECT RAISE(ABORT, 'Published template versions are immutable.');
                END;
                """);
        }

        return sql.ToString();
    }

    private static string BuildDropTriggersSql()
    {
        var sql = new StringBuilder();
        sql.AppendLine(
            """
            DROP TRIGGER IF EXISTS trg_organization_template_versions_published_update;
            DROP TRIGGER IF EXISTS trg_organization_template_versions_published_delete;
            DROP TRIGGER IF EXISTS trg_organization_template_adoptions_template_match;
            """);
        foreach (var table in ContentTables)
        {
            sql.AppendLine($"DROP TRIGGER IF EXISTS trg_{table}_draft_insert;");
            sql.AppendLine($"DROP TRIGGER IF EXISTS trg_{table}_draft_update;");
            sql.AppendLine($"DROP TRIGGER IF EXISTS trg_{table}_draft_delete;");
        }

        return sql.ToString();
    }
}
