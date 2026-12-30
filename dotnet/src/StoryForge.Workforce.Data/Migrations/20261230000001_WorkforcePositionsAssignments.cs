using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Workforce.Data.Migrations;

[DbContext(typeof(WorkforceDbContext))]
[Migration("20261230000001_WorkforcePositionsAssignments")]
public sealed class WorkforcePositionsAssignments : Migration
{
    public const string MigrationId = "20261230000001_WorkforcePositionsAssignments";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            CREATE TABLE IF NOT EXISTS positions (
                position_id TEXT NOT NULL CHECK (length(position_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                unit_id TEXT NOT NULL CHECK (length(unit_id) BETWEEN 1 AND 128),
                job_definition_id TEXT NOT NULL CHECK (length(job_definition_id) BETWEEN 1 AND 128),
                job_version_id TEXT NOT NULL CHECK (length(job_version_id) BETWEEN 1 AND 128),
                code TEXT NOT NULL CHECK (length(trim(code)) BETWEEN 1 AND 64),
                title_override TEXT NULL CHECK (
                    title_override IS NULL OR length(title_override) BETWEEN 1 AND 200),
                level_override TEXT NULL CHECK (
                    level_override IS NULL OR length(level_override) BETWEEN 1 AND 200),
                headcount INTEGER NOT NULL CHECK (headcount >= 1),
                engagement_types_allowed TEXT NULL CHECK (
                    engagement_types_allowed IS NULL
                    OR length(engagement_types_allowed) BETWEEN 1 AND 200),
                status TEXT NOT NULL CHECK (
                    status IN ('approved', 'active', 'frozen', 'closed')),
                effective_from TEXT NOT NULL,
                effective_to TEXT NULL,
                closed_at TEXT NULL,
                supersedes_position_id TEXT NULL CHECK (
                    supersedes_position_id IS NULL
                    OR length(supersedes_position_id) BETWEEN 1 AND 128),
                source_template_version_id TEXT NULL CHECK (
                    source_template_version_id IS NULL
                    OR length(source_template_version_id) BETWEEN 1 AND 128),
                source_template_element_key TEXT NULL CHECK (
                    source_template_element_key IS NULL
                    OR length(source_template_element_key) BETWEEN 1 AND 128),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_positions PRIMARY KEY (position_id),
                CONSTRAINT uq_positions_org_position UNIQUE (organization_id, position_id),
                CONSTRAINT fk_positions_job_definition
                    FOREIGN KEY (organization_id, job_definition_id)
                    REFERENCES job_definitions (organization_id, job_definition_id),
                CONSTRAINT fk_positions_job_version
                    FOREIGN KEY (organization_id, job_version_id)
                    REFERENCES job_definition_versions (organization_id, job_version_id),
                CONSTRAINT fk_positions_supersedes
                    FOREIGN KEY (organization_id, supersedes_position_id)
                    REFERENCES positions (organization_id, position_id),
                CHECK (supersedes_position_id IS NULL OR supersedes_position_id <> position_id),
                CHECK (effective_to IS NULL OR effective_to > effective_from),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS positions_unit
                ON positions (organization_id, unit_id);
            CREATE INDEX IF NOT EXISTS positions_status
                ON positions (organization_id, status);
            CREATE INDEX IF NOT EXISTS positions_supersedes
                ON positions (organization_id, supersedes_position_id);
            CREATE UNIQUE INDEX IF NOT EXISTS positions_open_code
                ON positions (organization_id, code)
                WHERE status IN ('approved', 'active', 'frozen');

            CREATE TABLE IF NOT EXISTS position_responsibilities (
                position_responsibility_id TEXT NOT NULL CHECK (
                    length(position_responsibility_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                position_id TEXT NOT NULL CHECK (length(position_id) BETWEEN 1 AND 128),
                responsibility_id TEXT NOT NULL CHECK (
                    length(responsibility_id) BETWEEN 1 AND 128),
                weight INTEGER NULL CHECK (weight IS NULL OR weight >= 0),
                effective_from TEXT NOT NULL,
                effective_to TEXT NULL,
                created_at TEXT NOT NULL,
                CONSTRAINT pk_position_responsibilities
                    PRIMARY KEY (position_responsibility_id),
                CONSTRAINT uq_position_responsibilities_org_responsibility
                    UNIQUE (organization_id, position_responsibility_id),
                CONSTRAINT fk_position_responsibilities_position
                    FOREIGN KEY (organization_id, position_id)
                    REFERENCES positions (organization_id, position_id),
                CHECK (effective_to IS NULL OR effective_to > effective_from)
            );

            CREATE INDEX IF NOT EXISTS position_responsibilities_responsibility
                ON position_responsibilities (organization_id, responsibility_id);
            CREATE UNIQUE INDEX IF NOT EXISTS position_responsibilities_open
                ON position_responsibilities (position_id, responsibility_id)
                WHERE effective_to IS NULL;

            CREATE TABLE IF NOT EXISTS position_reporting_relationships (
                position_reporting_id TEXT NOT NULL CHECK (
                    length(position_reporting_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                position_id TEXT NOT NULL CHECK (length(position_id) BETWEEN 1 AND 128),
                reports_to_position_id TEXT NOT NULL CHECK (
                    length(reports_to_position_id) BETWEEN 1 AND 128),
                relationship_type TEXT NOT NULL CHECK (
                    relationship_type IN ('administrative', 'functional', 'dotted')),
                effective_from TEXT NOT NULL,
                effective_to TEXT NULL,
                created_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_position_reporting_relationships
                    PRIMARY KEY (position_reporting_id),
                CONSTRAINT uq_position_reporting_relationships_org_reporting
                    UNIQUE (organization_id, position_reporting_id),
                CONSTRAINT fk_position_reporting_relationships_position
                    FOREIGN KEY (organization_id, position_id)
                    REFERENCES positions (organization_id, position_id),
                CONSTRAINT fk_position_reporting_relationships_manager
                    FOREIGN KEY (organization_id, reports_to_position_id)
                    REFERENCES positions (organization_id, position_id),
                CHECK (position_id <> reports_to_position_id),
                CHECK (effective_to IS NULL OR effective_to > effective_from)
            );

            CREATE INDEX IF NOT EXISTS position_reporting_relationships_position
                ON position_reporting_relationships (organization_id, position_id);
            CREATE UNIQUE INDEX IF NOT EXISTS position_reporting_relationships_open_admin
                ON position_reporting_relationships (organization_id, position_id)
                WHERE relationship_type = 'administrative' AND effective_to IS NULL;

            CREATE TABLE IF NOT EXISTS position_assignments (
                assignment_id TEXT NOT NULL CHECK (length(assignment_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                position_id TEXT NOT NULL CHECK (length(position_id) BETWEEN 1 AND 128),
                holder_kind TEXT NOT NULL CHECK (holder_kind IN ('human', 'agent')),
                human_member_id TEXT NULL CHECK (
                    human_member_id IS NULL OR length(human_member_id) BETWEEN 1 AND 128),
                agent_id TEXT NULL CHECK (
                    agent_id IS NULL OR length(agent_id) BETWEEN 1 AND 128),
                assignment_type TEXT NOT NULL CHECK (
                    assignment_type IN ('primary', 'temporary', 'acting', 'concurrent', 'deputy')),
                start_date TEXT NOT NULL,
                end_date TEXT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('planned', 'active', 'ended', 'cancelled')),
                source TEXT NOT NULL CHECK (source IN ('direct', 'template')),
                assigned_by_principal_id TEXT NOT NULL CHECK (
                    length(assigned_by_principal_id) BETWEEN 1 AND 128),
                notes TEXT NULL CHECK (notes IS NULL OR length(notes) BETWEEN 1 AND 500),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_position_assignments PRIMARY KEY (assignment_id),
                CONSTRAINT uq_position_assignments_org_assignment
                    UNIQUE (organization_id, assignment_id),
                CONSTRAINT fk_position_assignments_position
                    FOREIGN KEY (organization_id, position_id)
                    REFERENCES positions (organization_id, position_id),
                CHECK (
                    (holder_kind = 'human' AND human_member_id IS NOT NULL AND agent_id IS NULL)
                    OR (holder_kind = 'agent' AND agent_id IS NOT NULL AND human_member_id IS NULL)),
                CHECK (end_date IS NULL OR end_date >= start_date),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS position_assignments_position_status
                ON position_assignments (organization_id, position_id, status);
            CREATE INDEX IF NOT EXISTS position_assignments_human
                ON position_assignments (organization_id, human_member_id);
            CREATE INDEX IF NOT EXISTS position_assignments_agent
                ON position_assignments (organization_id, agent_id);
            CREATE INDEX IF NOT EXISTS position_assignments_type_status
                ON position_assignments (organization_id, assignment_type, status);

            CREATE TABLE IF NOT EXISTS member_reporting_lines (
                reporting_line_id TEXT NOT NULL CHECK (length(reporting_line_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                reports_kind TEXT NOT NULL CHECK (reports_kind IN ('human', 'agent')),
                reports_human_member_id TEXT NULL CHECK (
                    reports_human_member_id IS NULL
                    OR length(reports_human_member_id) BETWEEN 1 AND 128),
                reports_agent_id TEXT NULL CHECK (
                    reports_agent_id IS NULL OR length(reports_agent_id) BETWEEN 1 AND 128),
                manager_kind TEXT NOT NULL CHECK (
                    manager_kind IN ('human', 'agent', 'position')),
                manager_human_member_id TEXT NULL CHECK (
                    manager_human_member_id IS NULL
                    OR length(manager_human_member_id) BETWEEN 1 AND 128),
                manager_agent_id TEXT NULL CHECK (
                    manager_agent_id IS NULL OR length(manager_agent_id) BETWEEN 1 AND 128),
                manager_position_id TEXT NULL CHECK (
                    manager_position_id IS NULL
                    OR length(manager_position_id) BETWEEN 1 AND 128),
                relationship_type TEXT NOT NULL CHECK (
                    relationship_type IN ('administrative', 'functional', 'dotted')),
                effective_from TEXT NOT NULL,
                effective_to TEXT NULL,
                notes TEXT NULL CHECK (notes IS NULL OR length(notes) BETWEEN 1 AND 500),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_member_reporting_lines PRIMARY KEY (reporting_line_id),
                CONSTRAINT uq_member_reporting_lines_org_line
                    UNIQUE (organization_id, reporting_line_id),
                CHECK (
                    (reports_kind = 'human' AND reports_human_member_id IS NOT NULL
                        AND reports_agent_id IS NULL)
                    OR (reports_kind = 'agent' AND reports_agent_id IS NOT NULL
                        AND reports_human_member_id IS NULL)),
                CHECK (
                    (manager_kind = 'human' AND manager_human_member_id IS NOT NULL
                        AND manager_agent_id IS NULL AND manager_position_id IS NULL)
                    OR (manager_kind = 'agent' AND manager_agent_id IS NOT NULL
                        AND manager_human_member_id IS NULL AND manager_position_id IS NULL)
                    OR (manager_kind = 'position' AND manager_position_id IS NOT NULL
                        AND manager_human_member_id IS NULL AND manager_agent_id IS NULL)),
                CHECK (NOT (reports_kind = 'human' AND manager_kind = 'human'
                    AND reports_human_member_id = manager_human_member_id)),
                CHECK (NOT (reports_kind = 'agent' AND manager_kind = 'agent'
                    AND reports_agent_id = manager_agent_id)),
                CHECK (effective_to IS NULL OR effective_to > effective_from),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS member_reporting_lines_reports_human
                ON member_reporting_lines (organization_id, reports_human_member_id);
            CREATE INDEX IF NOT EXISTS member_reporting_lines_reports_agent
                ON member_reporting_lines (organization_id, reports_agent_id);
            CREATE UNIQUE INDEX IF NOT EXISTS member_reporting_lines_open_admin_human
                ON member_reporting_lines (organization_id, reports_human_member_id)
                WHERE reports_kind = 'human'
                    AND relationship_type = 'administrative'
                    AND effective_to IS NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS member_reporting_lines_open_admin_agent
                ON member_reporting_lines (organization_id, reports_agent_id)
                WHERE reports_kind = 'agent'
                    AND relationship_type = 'administrative'
                    AND effective_to IS NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("StoryForge EF Core migrations are forward-only.");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // Runtime migrations execute the reviewed SQL above.
    }
}
