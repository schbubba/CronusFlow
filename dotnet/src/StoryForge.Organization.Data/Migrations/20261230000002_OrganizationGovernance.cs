using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Organization.Data.Migrations;

[DbContext(typeof(OrganizationDbContext))]
[Migration("20261230000002_OrganizationGovernance")]
public sealed class OrganizationGovernance : Migration
{
    public const string MigrationId = "20261230000002_OrganizationGovernance";

    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(OrganizationGovernanceSql.UpSql);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("StoryForge EF Core migrations are forward-only.");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // Runtime migrations execute the reviewed SQL above. The context model
        // is defined by OrganizationDbContext configurations.
    }
}

/// <summary>Governance schema SQL for the organization module database.</summary>
internal static class OrganizationGovernanceSql
{
    internal const string UpSql = """
            CREATE TABLE IF NOT EXISTS responsibility_definitions (
                responsibility_id TEXT NOT NULL CHECK (
                    length(responsibility_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                code TEXT NOT NULL CHECK (length(trim(code)) BETWEEN 1 AND 64),
                title TEXT NOT NULL CHECK (length(trim(title)) BETWEEN 1 AND 200),
                description TEXT NULL CHECK (
                    description IS NULL OR length(description) BETWEEN 1 AND 1000),
                category TEXT NOT NULL CHECK (
                    category IN ('operational', 'managerial', 'financial', 'compliance',
                        'people', 'technical', 'other')),
                status TEXT NOT NULL CHECK (status IN ('active', 'archived')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_responsibility_definitions PRIMARY KEY (responsibility_id),
                CONSTRAINT uq_responsibility_definitions_org_id
                    UNIQUE (organization_id, responsibility_id),
                CONSTRAINT uq_responsibility_definitions_org_code
                    UNIQUE (organization_id, code),
                CONSTRAINT fk_responsibility_definitions_org
                    FOREIGN KEY (organization_id) REFERENCES organizations (organization_id),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS responsibility_definitions_org_status
                ON responsibility_definitions (organization_id, status);

            CREATE TABLE IF NOT EXISTS organizational_roles (
                org_role_id TEXT NOT NULL CHECK (length(org_role_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                code TEXT NOT NULL CHECK (length(trim(code)) BETWEEN 1 AND 64),
                name TEXT NOT NULL CHECK (length(trim(name)) BETWEEN 1 AND 200),
                description TEXT NULL CHECK (
                    description IS NULL OR length(description) BETWEEN 1 AND 1000),
                scope_kind TEXT NOT NULL CHECK (scope_kind IN ('organization', 'unit')),
                status TEXT NOT NULL CHECK (status IN ('active', 'archived')),
                source_template_version_id TEXT NULL CHECK (
                    source_template_version_id IS NULL
                        OR length(source_template_version_id) BETWEEN 1 AND 128),
                source_template_element_key TEXT NULL CHECK (
                    source_template_element_key IS NULL
                        OR length(source_template_element_key) BETWEEN 1 AND 128),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_organizational_roles PRIMARY KEY (org_role_id),
                CONSTRAINT uq_organizational_roles_org_id
                    UNIQUE (organization_id, org_role_id),
                CONSTRAINT uq_organizational_roles_org_code
                    UNIQUE (organization_id, code),
                CONSTRAINT fk_organizational_roles_org
                    FOREIGN KEY (organization_id) REFERENCES organizations (organization_id),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS organizational_roles_org_status
                ON organizational_roles (organization_id, status);

            CREATE TABLE IF NOT EXISTS approval_authorities (
                authority_id TEXT NOT NULL CHECK (length(authority_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                authority_code TEXT NOT NULL CHECK (
                    length(trim(authority_code)) BETWEEN 1 AND 100),
                title TEXT NOT NULL CHECK (length(trim(title)) BETWEEN 1 AND 200),
                description TEXT NULL CHECK (
                    description IS NULL OR length(description) BETWEEN 1 AND 1000),
                action_scope TEXT NOT NULL CHECK (
                    length(trim(action_scope)) BETWEEN 1 AND 100),
                requires_human INTEGER NOT NULL DEFAULT 0 CHECK (requires_human IN (0, 1)),
                include_ancestor_unit_scopes INTEGER NOT NULL DEFAULT 0 CHECK (
                    include_ancestor_unit_scopes IN (0, 1)),
                status TEXT NOT NULL CHECK (status IN ('active', 'archived')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_approval_authorities PRIMARY KEY (authority_id),
                CONSTRAINT uq_approval_authorities_org_id
                    UNIQUE (organization_id, authority_id),
                CONSTRAINT uq_approval_authorities_org_code
                    UNIQUE (organization_id, authority_code),
                CONSTRAINT fk_approval_authorities_org
                    FOREIGN KEY (organization_id) REFERENCES organizations (organization_id),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS approval_authorities_org_status
                ON approval_authorities (organization_id, status);

            CREATE TABLE IF NOT EXISTS organizational_role_authorities (
                org_role_id TEXT NOT NULL CHECK (length(org_role_id) BETWEEN 1 AND 128),
                authority_id TEXT NOT NULL CHECK (length(authority_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                constraint_json TEXT NULL CHECK (
                    constraint_json IS NULL OR length(constraint_json) BETWEEN 1 AND 1000),
                created_at TEXT NOT NULL,
                CONSTRAINT pk_organizational_role_authorities
                    PRIMARY KEY (org_role_id, authority_id),
                CONSTRAINT fk_org_role_authorities_org
                    FOREIGN KEY (organization_id) REFERENCES organizations (organization_id),
                CONSTRAINT fk_org_role_authorities_role
                    FOREIGN KEY (organization_id, org_role_id)
                    REFERENCES organizational_roles (organization_id, org_role_id),
                CONSTRAINT fk_org_role_authorities_authority
                    FOREIGN KEY (organization_id, authority_id)
                    REFERENCES approval_authorities (organization_id, authority_id)
            );

            CREATE INDEX IF NOT EXISTS org_role_authorities_org
                ON organizational_role_authorities (organization_id, authority_id);

            CREATE TABLE IF NOT EXISTS organizational_role_responsibilities (
                org_role_id TEXT NOT NULL CHECK (length(org_role_id) BETWEEN 1 AND 128),
                responsibility_id TEXT NOT NULL CHECK (
                    length(responsibility_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                created_at TEXT NOT NULL,
                CONSTRAINT pk_organizational_role_responsibilities
                    PRIMARY KEY (org_role_id, responsibility_id),
                CONSTRAINT fk_org_role_responsibilities_org
                    FOREIGN KEY (organization_id) REFERENCES organizations (organization_id),
                CONSTRAINT fk_org_role_responsibilities_role
                    FOREIGN KEY (organization_id, org_role_id)
                    REFERENCES organizational_roles (organization_id, org_role_id),
                CONSTRAINT fk_org_role_responsibilities_responsibility
                    FOREIGN KEY (organization_id, responsibility_id)
                    REFERENCES responsibility_definitions (organization_id, responsibility_id)
            );

            CREATE INDEX IF NOT EXISTS org_role_responsibilities_org
                ON organizational_role_responsibilities (organization_id, responsibility_id);

            CREATE TABLE IF NOT EXISTS organizational_role_assignments (
                assignment_id TEXT NOT NULL CHECK (length(assignment_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                org_role_id TEXT NOT NULL CHECK (length(org_role_id) BETWEEN 1 AND 128),
                holder_kind TEXT NOT NULL CHECK (holder_kind IN ('human', 'agent')),
                human_member_id TEXT NULL CHECK (
                    human_member_id IS NULL OR length(human_member_id) BETWEEN 1 AND 128),
                agent_id TEXT NULL CHECK (
                    agent_id IS NULL OR length(agent_id) BETWEEN 1 AND 128),
                scope_kind TEXT NOT NULL CHECK (scope_kind IN ('organization', 'unit')),
                scope_unit_id TEXT NULL CHECK (
                    scope_unit_id IS NULL OR length(scope_unit_id) BETWEEN 1 AND 128),
                effective_from TEXT NOT NULL,
                effective_to TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'ended', 'superseded')),
                assigned_by_principal_id TEXT NOT NULL CHECK (
                    length(assigned_by_principal_id) BETWEEN 1 AND 128),
                notes TEXT NULL CHECK (
                    notes IS NULL OR length(notes) BETWEEN 1 AND 500),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_organizational_role_assignments PRIMARY KEY (assignment_id),
                CONSTRAINT uq_org_role_assignments_org_id
                    UNIQUE (organization_id, assignment_id),
                CONSTRAINT fk_org_role_assignments_org
                    FOREIGN KEY (organization_id) REFERENCES organizations (organization_id),
                CONSTRAINT fk_org_role_assignments_role
                    FOREIGN KEY (organization_id, org_role_id)
                    REFERENCES organizational_roles (organization_id, org_role_id),
                CONSTRAINT fk_org_role_assignments_unit
                    FOREIGN KEY (organization_id, scope_unit_id)
                    REFERENCES organization_units (organization_id, unit_id),
                CHECK (
                    (holder_kind = 'human' AND human_member_id IS NOT NULL
                        AND agent_id IS NULL)
                    OR (holder_kind = 'agent' AND agent_id IS NOT NULL
                        AND human_member_id IS NULL)),
                CHECK (
                    (scope_kind = 'organization' AND scope_unit_id IS NULL)
                    OR (scope_kind = 'unit' AND scope_unit_id IS NOT NULL)),
                CHECK (effective_to IS NULL OR effective_to > effective_from),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS org_role_assignments_org_role
                ON organizational_role_assignments (organization_id, org_role_id);
            CREATE INDEX IF NOT EXISTS org_role_assignments_scope_unit
                ON organizational_role_assignments (organization_id, scope_unit_id);
            CREATE INDEX IF NOT EXISTS org_role_assignments_human
                ON organizational_role_assignments (human_member_id);
            CREATE INDEX IF NOT EXISTS org_role_assignments_agent
                ON organizational_role_assignments (agent_id);
            CREATE INDEX IF NOT EXISTS org_role_assignments_org_status
                ON organizational_role_assignments (organization_id, status);
            CREATE UNIQUE INDEX IF NOT EXISTS org_role_assignments_active_unique
                ON organizational_role_assignments (
                    organization_id, org_role_id, holder_kind,
                    COALESCE(human_member_id, agent_id), scope_kind,
                    COALESCE(scope_unit_id, ''))
                WHERE status = 'active';

            CREATE TABLE IF NOT EXISTS responsibility_assignments (
                assignment_id TEXT NOT NULL CHECK (length(assignment_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                responsibility_id TEXT NOT NULL CHECK (
                    length(responsibility_id) BETWEEN 1 AND 128),
                target_kind TEXT NOT NULL CHECK (
                    target_kind IN ('org_role', 'unit', 'position', 'human_member', 'agent')),
                org_role_id TEXT NULL CHECK (
                    org_role_id IS NULL OR length(org_role_id) BETWEEN 1 AND 128),
                scope_unit_id TEXT NULL CHECK (
                    scope_unit_id IS NULL OR length(scope_unit_id) BETWEEN 1 AND 128),
                position_id TEXT NULL CHECK (
                    position_id IS NULL OR length(position_id) BETWEEN 1 AND 128),
                human_member_id TEXT NULL CHECK (
                    human_member_id IS NULL OR length(human_member_id) BETWEEN 1 AND 128),
                agent_id TEXT NULL CHECK (
                    agent_id IS NULL OR length(agent_id) BETWEEN 1 AND 128),
                effective_from TEXT NOT NULL,
                effective_to TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'ended')),
                source TEXT NOT NULL CHECK (source IN ('direct', 'template')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_responsibility_assignments PRIMARY KEY (assignment_id),
                CONSTRAINT uq_responsibility_assignments_org_id
                    UNIQUE (organization_id, assignment_id),
                CONSTRAINT fk_responsibility_assignments_org
                    FOREIGN KEY (organization_id) REFERENCES organizations (organization_id),
                CONSTRAINT fk_responsibility_assignments_definition
                    FOREIGN KEY (organization_id, responsibility_id)
                    REFERENCES responsibility_definitions (organization_id, responsibility_id),
                CONSTRAINT fk_responsibility_assignments_role
                    FOREIGN KEY (organization_id, org_role_id)
                    REFERENCES organizational_roles (organization_id, org_role_id),
                CONSTRAINT fk_responsibility_assignments_unit
                    FOREIGN KEY (organization_id, scope_unit_id)
                    REFERENCES organization_units (organization_id, unit_id),
                CHECK (
                    (target_kind = 'org_role' AND org_role_id IS NOT NULL
                        AND scope_unit_id IS NULL AND position_id IS NULL
                        AND human_member_id IS NULL AND agent_id IS NULL)
                    OR (target_kind = 'unit' AND scope_unit_id IS NOT NULL
                        AND org_role_id IS NULL AND position_id IS NULL
                        AND human_member_id IS NULL AND agent_id IS NULL)
                    OR (target_kind = 'position' AND position_id IS NOT NULL
                        AND org_role_id IS NULL AND scope_unit_id IS NULL
                        AND human_member_id IS NULL AND agent_id IS NULL)
                    OR (target_kind = 'human_member' AND human_member_id IS NOT NULL
                        AND org_role_id IS NULL AND scope_unit_id IS NULL
                        AND position_id IS NULL AND agent_id IS NULL)
                    OR (target_kind = 'agent' AND agent_id IS NOT NULL
                        AND org_role_id IS NULL AND scope_unit_id IS NULL
                        AND position_id IS NULL AND human_member_id IS NULL)),
                CHECK (effective_to IS NULL OR effective_to > effective_from),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS responsibility_assignments_org_definition
                ON responsibility_assignments (organization_id, responsibility_id);
            CREATE INDEX IF NOT EXISTS responsibility_assignments_org_role
                ON responsibility_assignments (organization_id, org_role_id);
            CREATE INDEX IF NOT EXISTS responsibility_assignments_scope_unit
                ON responsibility_assignments (organization_id, scope_unit_id);
            CREATE INDEX IF NOT EXISTS responsibility_assignments_position
                ON responsibility_assignments (organization_id, position_id);
            CREATE INDEX IF NOT EXISTS responsibility_assignments_human
                ON responsibility_assignments (organization_id, human_member_id);
            CREATE INDEX IF NOT EXISTS responsibility_assignments_agent
                ON responsibility_assignments (organization_id, agent_id);
            """;
}
