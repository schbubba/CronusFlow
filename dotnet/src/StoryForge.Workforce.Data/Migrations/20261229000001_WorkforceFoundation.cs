using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Workforce.Data.Migrations;

[DbContext(typeof(WorkforceDbContext))]
[Migration("20261229000001_WorkforceFoundation")]
public sealed class WorkforceFoundation : Migration
{
    public const string MigrationId = "20261229000001_WorkforceFoundation";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS human_members (
                member_id TEXT NOT NULL CHECK (length(member_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                user_id TEXT NULL CHECK (user_id IS NULL OR length(user_id) BETWEEN 1 AND 128),
                given_name TEXT NOT NULL CHECK (length(trim(given_name)) BETWEEN 1 AND 200),
                family_name TEXT NULL CHECK (family_name IS NULL OR length(family_name) BETWEEN 1 AND 200),
                display_name TEXT NOT NULL CHECK (length(trim(display_name)) BETWEEN 1 AND 200),
                status TEXT NOT NULL CHECK (status IN ('pending', 'active', 'on_leave', 'ended')),
                primary_engagement_type TEXT NULL CHECK (
                    primary_engagement_type IS NULL
                    OR primary_engagement_type IN ('employee', 'contractor', 'intern', 'volunteer', 'consultant', 'other')),
                employment_start_date TEXT NULL,
                employment_end_date TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_human_members PRIMARY KEY (member_id),
                CONSTRAINT uq_human_members_org_member UNIQUE (organization_id, member_id),
                CHECK (employment_end_date IS NULL OR employment_start_date IS NULL
                    OR employment_end_date >= employment_start_date),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS human_members_org_status
                ON human_members (organization_id, status);
            CREATE UNIQUE INDEX IF NOT EXISTS human_members_active_user
                ON human_members (organization_id, user_id)
                WHERE user_id IS NOT NULL AND status <> 'ended';

            CREATE TABLE IF NOT EXISTS member_engagements (
                engagement_id TEXT NOT NULL CHECK (length(engagement_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                member_id TEXT NOT NULL CHECK (length(member_id) BETWEEN 1 AND 128),
                engagement_type TEXT NOT NULL CHECK (
                    engagement_type IN ('employee', 'contractor', 'intern', 'volunteer', 'consultant', 'other')),
                status TEXT NOT NULL CHECK (status IN ('future', 'active', 'ended', 'cancelled')),
                start_date TEXT NOT NULL,
                end_date TEXT NULL,
                job_title_text TEXT NULL CHECK (
                    job_title_text IS NULL OR length(job_title_text) BETWEEN 1 AND 200),
                reason_for_ending TEXT NULL CHECK (
                    reason_for_ending IS NULL OR length(reason_for_ending) BETWEEN 1 AND 500),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_member_engagements PRIMARY KEY (engagement_id),
                CONSTRAINT uq_member_engagements_org_engagement UNIQUE (organization_id, engagement_id),
                CONSTRAINT fk_member_engagements_member
                    FOREIGN KEY (organization_id, member_id)
                    REFERENCES human_members (organization_id, member_id),
                CHECK (end_date IS NULL OR end_date >= start_date),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS member_engagements_member_status
                ON member_engagements (organization_id, member_id, status);
            CREATE INDEX IF NOT EXISTS member_engagements_member_dates
                ON member_engagements (organization_id, member_id, start_date, end_date);

            CREATE TABLE IF NOT EXISTS member_contact_points (
                contact_point_id TEXT NOT NULL CHECK (length(contact_point_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                member_id TEXT NOT NULL CHECK (length(member_id) BETWEEN 1 AND 128),
                kind TEXT NOT NULL CHECK (
                    kind IN ('work_email', 'work_phone', 'mobile', 'address', 'other')),
                value TEXT NOT NULL CHECK (length(trim(value)) BETWEEN 1 AND 320),
                is_primary INTEGER NOT NULL DEFAULT 0 CHECK (is_primary IN (0, 1)),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                CONSTRAINT pk_member_contact_points PRIMARY KEY (contact_point_id),
                CONSTRAINT fk_member_contact_points_member
                    FOREIGN KEY (organization_id, member_id)
                    REFERENCES human_members (organization_id, member_id),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS member_contact_points_member
                ON member_contact_points (organization_id, member_id);
            CREATE UNIQUE INDEX IF NOT EXISTS member_contact_points_primary
                ON member_contact_points (organization_id, member_id, kind)
                WHERE is_primary = 1;

            CREATE TABLE IF NOT EXISTS agent_definitions (
                definition_id TEXT NOT NULL CHECK (length(definition_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                definition_key TEXT NOT NULL CHECK (length(trim(definition_key)) BETWEEN 1 AND 100),
                name TEXT NOT NULL CHECK (length(trim(name)) BETWEEN 1 AND 200),
                purpose TEXT NOT NULL CHECK (length(trim(purpose)) BETWEEN 1 AND 1000),
                definition_version TEXT NOT NULL CHECK (length(trim(definition_version)) BETWEEN 1 AND 40),
                status TEXT NOT NULL CHECK (status IN ('draft', 'published', 'deprecated')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_agent_definitions PRIMARY KEY (definition_id),
                CONSTRAINT uq_agent_definitions_org_definition UNIQUE (organization_id, definition_id),
                CONSTRAINT uq_agent_definitions_org_key_version
                    UNIQUE (organization_id, definition_key, definition_version),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS agent_definitions_key
                ON agent_definitions (organization_id, definition_key);

            CREATE TABLE IF NOT EXISTS workforce_agents (
                agent_id TEXT NOT NULL CHECK (length(agent_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                definition_id TEXT NOT NULL CHECK (length(definition_id) BETWEEN 1 AND 128),
                display_name TEXT NOT NULL CHECK (length(trim(display_name)) BETWEEN 1 AND 200),
                lifecycle TEXT NOT NULL CHECK (
                    lifecycle IN ('provisioned', 'active', 'suspended', 'retired')),
                configuration_revision INTEGER NOT NULL DEFAULT 1 CHECK (configuration_revision > 0),
                operational_status TEXT NOT NULL CHECK (
                    operational_status IN ('available', 'busy', 'degraded', 'offline', 'disabled')),
                suspended_reason TEXT NULL CHECK (
                    suspended_reason IS NULL OR length(suspended_reason) BETWEEN 1 AND 500),
                effective_from TEXT NULL,
                retired_at TEXT NULL,
                superseded_by_agent_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_workforce_agents PRIMARY KEY (agent_id),
                CONSTRAINT uq_workforce_agents_org_agent UNIQUE (organization_id, agent_id),
                CONSTRAINT fk_workforce_agents_definition
                    FOREIGN KEY (organization_id, definition_id)
                    REFERENCES agent_definitions (organization_id, definition_id),
                CONSTRAINT fk_workforce_agents_successor
                    FOREIGN KEY (organization_id, superseded_by_agent_id)
                    REFERENCES workforce_agents (organization_id, agent_id),
                CHECK (superseded_by_agent_id IS NULL OR superseded_by_agent_id <> agent_id),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS workforce_agents_definition
                ON workforce_agents (organization_id, definition_id);
            CREATE INDEX IF NOT EXISTS workforce_agents_lifecycle
                ON workforce_agents (organization_id, lifecycle);

            CREATE TABLE IF NOT EXISTS agent_capabilities (
                capability_id TEXT NOT NULL CHECK (length(capability_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                agent_id TEXT NOT NULL CHECK (length(agent_id) BETWEEN 1 AND 128),
                capability_code TEXT NOT NULL CHECK (length(trim(capability_code)) BETWEEN 1 AND 100),
                created_at TEXT NOT NULL,
                CONSTRAINT pk_agent_capabilities PRIMARY KEY (capability_id),
                CONSTRAINT fk_agent_capabilities_agent
                    FOREIGN KEY (organization_id, agent_id)
                    REFERENCES workforce_agents (organization_id, agent_id),
                CONSTRAINT uq_agent_capabilities_code
                    UNIQUE (organization_id, agent_id, capability_code)
            );

            CREATE INDEX IF NOT EXISTS agent_capabilities_agent
                ON agent_capabilities (organization_id, agent_id);

            CREATE TABLE IF NOT EXISTS agent_service_bindings (
                binding_id TEXT NOT NULL CHECK (length(binding_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                agent_id TEXT NOT NULL CHECK (length(agent_id) BETWEEN 1 AND 128),
                service_identity_id TEXT NOT NULL CHECK (length(service_identity_id) BETWEEN 1 AND 128),
                binding_role TEXT NOT NULL CHECK (binding_role IN ('execution', 'reporting', 'other')),
                bound_at TEXT NOT NULL,
                unbound_at TEXT NULL,
                bound_by TEXT NOT NULL CHECK (length(bound_by) BETWEEN 1 AND 128),
                CONSTRAINT pk_agent_service_bindings PRIMARY KEY (binding_id),
                CONSTRAINT fk_agent_service_bindings_agent
                    FOREIGN KEY (organization_id, agent_id)
                    REFERENCES workforce_agents (organization_id, agent_id),
                CHECK (unbound_at IS NULL OR unbound_at >= bound_at)
            );

            CREATE INDEX IF NOT EXISTS agent_service_bindings_agent
                ON agent_service_bindings (organization_id, agent_id);
            CREATE UNIQUE INDEX IF NOT EXISTS agent_service_bindings_active_service
                ON agent_service_bindings (service_identity_id)
                WHERE unbound_at IS NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS agent_service_bindings_active_role
                ON agent_service_bindings (organization_id, agent_id, binding_role)
                WHERE unbound_at IS NULL;

            CREATE TABLE IF NOT EXISTS agent_lifecycle_events (
                event_id TEXT NOT NULL CHECK (length(event_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                agent_id TEXT NOT NULL CHECK (length(agent_id) BETWEEN 1 AND 128),
                event_type TEXT NOT NULL CHECK (
                    event_type IN ('provisioned', 'activated', 'suspended', 'resumed',
                        'retired', 'replaced', 'configuration_changed', 'capability_changed')),
                reason TEXT NULL CHECK (reason IS NULL OR length(reason) BETWEEN 1 AND 500),
                actor_principal_id TEXT NOT NULL CHECK (length(actor_principal_id) BETWEEN 1 AND 128),
                occurred_at TEXT NOT NULL,
                CONSTRAINT pk_agent_lifecycle_events PRIMARY KEY (event_id),
                CONSTRAINT fk_agent_lifecycle_events_agent
                    FOREIGN KEY (organization_id, agent_id)
                    REFERENCES workforce_agents (organization_id, agent_id)
            );

            CREATE INDEX IF NOT EXISTS agent_lifecycle_events_agent
                ON agent_lifecycle_events (organization_id, agent_id, occurred_at);

            CREATE TRIGGER IF NOT EXISTS agent_lifecycle_events_no_update
                BEFORE UPDATE ON agent_lifecycle_events
                BEGIN
                    SELECT RAISE(ABORT, 'agent_lifecycle_events is append-only');
                END;
            CREATE TRIGGER IF NOT EXISTS agent_lifecycle_events_no_delete
                BEFORE DELETE ON agent_lifecycle_events
                BEGIN
                    SELECT RAISE(ABORT, 'agent_lifecycle_events is append-only');
                END;

            CREATE TABLE IF NOT EXISTS agent_assignments (
                agent_assignment_id TEXT NOT NULL CHECK (length(agent_assignment_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                agent_id TEXT NOT NULL CHECK (length(agent_id) BETWEEN 1 AND 128),
                target_kind TEXT NOT NULL CHECK (
                    target_kind IN ('position', 'unit', 'project', 'workflow')),
                target_id TEXT NOT NULL CHECK (length(target_id) BETWEEN 1 AND 128),
                effective_from TEXT NOT NULL,
                effective_to TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('active', 'ended', 'cancelled')),
                assigned_by TEXT NOT NULL CHECK (length(assigned_by) BETWEEN 1 AND 128),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_agent_assignments PRIMARY KEY (agent_assignment_id),
                CONSTRAINT uq_agent_assignments_org_assignment UNIQUE (organization_id, agent_assignment_id),
                CONSTRAINT fk_agent_assignments_agent
                    FOREIGN KEY (organization_id, agent_id)
                    REFERENCES workforce_agents (organization_id, agent_id),
                CHECK (effective_to IS NULL OR effective_to >= effective_from),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS agent_assignments_agent_status
                ON agent_assignments (organization_id, agent_id, status);

            CREATE TABLE IF NOT EXISTS job_definitions (
                job_definition_id TEXT NOT NULL CHECK (length(job_definition_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                code TEXT NOT NULL CHECK (length(trim(code)) BETWEEN 1 AND 64),
                job_family TEXT NULL CHECK (job_family IS NULL OR length(job_family) BETWEEN 1 AND 200),
                status TEXT NOT NULL CHECK (status IN ('active', 'archived')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_job_definitions PRIMARY KEY (job_definition_id),
                CONSTRAINT uq_job_definitions_org_definition UNIQUE (organization_id, job_definition_id),
                CONSTRAINT uq_job_definitions_org_code UNIQUE (organization_id, code),
                CHECK (updated_at >= created_at)
            );

            CREATE TABLE IF NOT EXISTS job_definition_versions (
                job_version_id TEXT NOT NULL CHECK (length(job_version_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                job_definition_id TEXT NOT NULL CHECK (length(job_definition_id) BETWEEN 1 AND 128),
                version_no INTEGER NOT NULL CHECK (version_no > 0),
                title TEXT NOT NULL CHECK (length(trim(title)) BETWEEN 1 AND 200),
                level TEXT NULL CHECK (level IS NULL OR length(level) BETWEEN 1 AND 200),
                summary TEXT NULL CHECK (summary IS NULL OR length(summary) BETWEEN 1 AND 1000),
                qualifications TEXT NULL CHECK (
                    qualifications IS NULL OR length(qualifications) BETWEEN 1 AND 1000),
                effective_from TEXT NOT NULL,
                effective_to TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('draft', 'active', 'retired')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_job_definition_versions PRIMARY KEY (job_version_id),
                CONSTRAINT uq_job_definition_versions_org_version UNIQUE (organization_id, job_version_id),
                CONSTRAINT fk_job_definition_versions_definition
                    FOREIGN KEY (organization_id, job_definition_id)
                    REFERENCES job_definitions (organization_id, job_definition_id),
                CONSTRAINT uq_job_definition_versions_number
                    UNIQUE (job_definition_id, version_no),
                CHECK (effective_to IS NULL OR effective_to >= effective_from),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS job_definition_versions_definition
                ON job_definition_versions (organization_id, job_definition_id, effective_from);
            CREATE UNIQUE INDEX IF NOT EXISTS job_definition_versions_open_active
                ON job_definition_versions (organization_id, job_definition_id)
                WHERE status = 'active' AND effective_to IS NULL;

            CREATE TABLE IF NOT EXISTS job_definition_duties (
                duty_id TEXT NOT NULL CHECK (length(duty_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                job_version_id TEXT NOT NULL CHECK (length(job_version_id) BETWEEN 1 AND 128),
                description TEXT NOT NULL CHECK (length(trim(description)) BETWEEN 1 AND 1000),
                sort_order INTEGER NOT NULL CHECK (sort_order >= 0),
                CONSTRAINT pk_job_definition_duties PRIMARY KEY (duty_id),
                CONSTRAINT fk_job_definition_duties_version
                    FOREIGN KEY (organization_id, job_version_id)
                    REFERENCES job_definition_versions (organization_id, job_version_id),
                CONSTRAINT uq_job_definition_duties_order
                    UNIQUE (job_version_id, sort_order)
            );

            CREATE TABLE IF NOT EXISTS workforce_bridge_runs (
                run_id TEXT NOT NULL CHECK (length(run_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                mode TEXT NOT NULL CHECK (mode IN ('preview', 'apply', 'revert')),
                status TEXT NOT NULL CHECK (status IN ('completed', 'failed')),
                actor_principal_id TEXT NOT NULL CHECK (length(actor_principal_id) BETWEEN 1 AND 128),
                started_at TEXT NOT NULL,
                completed_at TEXT NULL,
                summary_json TEXT NOT NULL DEFAULT '{}',
                CONSTRAINT pk_workforce_bridge_runs PRIMARY KEY (run_id)
            );

            CREATE TABLE IF NOT EXISTS workforce_bridge_records (
                record_id TEXT NOT NULL CHECK (length(record_id) BETWEEN 1 AND 128),
                run_id TEXT NOT NULL
                    REFERENCES workforce_bridge_runs (run_id),
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                entity_type TEXT NOT NULL CHECK (
                    entity_type IN ('human_member', 'workforce_agent', 'agent_definition', 'agent_service_binding')),
                entity_id TEXT NOT NULL CHECK (length(entity_id) BETWEEN 1 AND 128),
                source_kind TEXT NOT NULL CHECK (
                    source_kind IN ('security_user', 'security_agent', 'security_service_identity', 'legacy_import')),
                source_id TEXT NOT NULL CHECK (length(source_id) BETWEEN 1 AND 128),
                created_at TEXT NOT NULL,
                CONSTRAINT pk_workforce_bridge_records PRIMARY KEY (record_id),
                CONSTRAINT uq_workforce_bridge_records_entity UNIQUE (entity_type, entity_id),
                CONSTRAINT uq_workforce_bridge_records_source
                    UNIQUE (entity_type, source_kind, source_id)
            );

            CREATE INDEX IF NOT EXISTS workforce_bridge_records_run
                ON workforce_bridge_records (run_id);
            CREATE INDEX IF NOT EXISTS workforce_bridge_records_org
                ON workforce_bridge_records (organization_id, entity_type);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("StoryForge EF Core migrations are forward-only.");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // Runtime migrations execute the reviewed SQL above.
    }
}
