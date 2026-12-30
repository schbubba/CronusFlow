using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StoryForge.Data;

namespace StoryForge.Organization.Data;

/// <summary>Reviewed current-schema validation for organization.db.</summary>
internal static class OrganizationSchemaObjects
{
    internal static readonly Dictionary<string, string[]> RequiredColumns = new(StringComparer.Ordinal)
    {
        ["organizations"] =
        [
            "organization_id",
            "display_name",
            "legal_name",
            "description",
            "organization_kind",
            "status",
            "timezone",
            "default_locale",
            "created_at",
            "updated_at",
            "row_version",
        ],
        ["organization_sync_outbox"] =
        [
            "sequence",
            "outbox_id",
            "organization_id",
            "direction",
            "event_type",
            "state",
            "attempts",
            "last_error",
            "occurred_at",
            "created_at",
            "processed_at",
        ],
        ["organization_units"] =
        [
            "unit_id",
            "organization_id",
            "parent_unit_id",
            "unit_type",
            "name",
            "name_normalized",
            "code",
            "description",
            "status",
            "effective_from",
            "effective_to",
            "source_template_version_id",
            "source_template_element_key",
            "created_at",
            "updated_at",
            "row_version",
        ],
        ["organization_unit_closure"] =
        [
            "organization_id",
            "ancestor_unit_id",
            "descendant_unit_id",
            "depth",
        ],
        ["organization_unit_history"] =
        [
            "history_id",
            "organization_id",
            "unit_id",
            "valid_from",
            "valid_to",
            "parent_unit_id",
            "unit_type",
            "name",
            "code",
            "status",
            "change_reason",
            "changed_by_principal_id",
            "recorded_at",
        ],
        ["organization_relationships"] =
        [
            "relationship_id",
            "source_organization_id",
            "target_organization_id",
            "relationship_type",
            "effective_from",
            "effective_to",
            "status",
            "notes",
            "created_at",
            "updated_at",
            "row_version",
        ],
        ["responsibility_definitions"] =
        [
            "responsibility_id", "organization_id", "code", "title", "description",
            "category", "status", "source_template_version_id",
            "source_template_element_key", "created_at", "updated_at", "row_version",
        ],
        ["organizational_roles"] =
        [
            "org_role_id", "organization_id", "code", "name", "description", "scope_kind",
            "status", "source_template_version_id", "source_template_element_key",
            "created_at", "updated_at", "row_version",
        ],
        ["approval_authorities"] =
        [
            "authority_id", "organization_id", "authority_code", "title", "description",
            "action_scope", "requires_human", "include_ancestor_unit_scopes", "status",
            "created_at", "updated_at", "row_version",
        ],
        ["organizational_role_authorities"] =
        [
            "org_role_id", "authority_id", "organization_id", "constraint_json", "created_at",
        ],
        ["organizational_role_responsibilities"] =
        [
            "org_role_id", "responsibility_id", "organization_id", "created_at",
        ],
        ["organizational_role_assignments"] =
        [
            "assignment_id", "organization_id", "org_role_id", "holder_kind",
            "human_member_id", "agent_id", "scope_kind", "scope_unit_id",
            "effective_from", "effective_to", "status", "assigned_by_principal_id",
            "notes", "created_at", "updated_at", "row_version",
        ],
        ["responsibility_assignments"] =
        [
            "assignment_id", "organization_id", "responsibility_id", "target_kind",
            "org_role_id", "scope_unit_id", "position_id", "human_member_id",
            "agent_id", "effective_from", "effective_to", "status", "source",
            "created_at", "updated_at", "row_version",
        ],
        ["organization_templates"] =
        [
            "template_id", "owner_organization_id", "key", "name", "description",
            "visibility", "status", "latest_published_version_no", "created_at",
            "updated_at", "row_version",
        ],
        ["organization_template_versions"] =
        [
            "template_version_id", "template_id", "version_no", "status", "changelog",
            "content_hash", "published_at", "published_by_principal_id", "created_at",
            "row_version",
        ],
        ["template_unit_definitions"] =
        [
            "template_unit_def_id", "template_version_id", "parent_template_unit_def_id",
            "element_key", "name", "unit_type", "sort_order", "is_required",
        ],
        ["template_job_definitions"] =
        [
            "template_job_def_id", "template_version_id", "element_key", "title",
            "level", "summary", "qualifications",
        ],
        ["template_job_definition_duties"] =
        [
            "template_job_def_id", "template_version_id", "sort_order", "description",
        ],
        ["template_position_definitions"] =
        [
            "template_position_def_id", "template_version_id", "template_unit_def_id",
            "template_job_def_id", "element_key", "title_override", "headcount",
            "reports_to_template_position_def_id", "is_required",
        ],
        ["template_role_definitions"] =
        [
            "template_role_def_id", "template_version_id", "element_key", "name",
            "scope_kind", "description",
        ],
        ["template_role_authorities"] =
        [
            "template_role_def_id", "template_version_id", "authority_code",
            "constraint_json",
        ],
        ["template_responsibility_definitions"] =
        [
            "template_responsibility_def_id", "template_version_id", "element_key",
            "title", "description", "category",
        ],
        ["template_unit_responsibilities"] =
        [
            "template_version_id", "template_unit_def_id",
            "template_responsibility_def_id",
        ],
        ["template_position_responsibilities"] =
        [
            "template_version_id", "template_position_def_id",
            "template_responsibility_def_id",
        ],
        ["template_role_responsibilities"] =
        [
            "template_version_id", "template_role_def_id",
            "template_responsibility_def_id",
        ],
        ["template_workforce_requirements"] =
        [
            "requirement_id", "template_version_id", "target_template_position_def_id",
            "holder_kind", "min_count", "max_count", "capability_or_qualification",
        ],
        ["template_policy_associations"] =
        [
            "association_id", "template_version_id", "policy_key",
            "target_template_unit_def_id", "target_template_role_def_id",
        ],
        ["template_workflow_associations"] =
        [
            "association_id", "template_version_id", "workflow_package_key",
            "target_template_unit_def_id", "target_template_position_def_id",
            "target_template_role_def_id",
        ],
        ["template_schedule_expectations"] =
        [
            "expectation_id", "template_version_id", "target_template_unit_def_id",
            "target_template_position_def_id", "target_template_role_def_id",
            "schedule_kind", "cadence", "description", "reporting_expectation",
        ],
        ["organization_template_adoptions"] =
        [
            "adoption_id", "organization_id", "template_version_id", "template_id",
            "adopted_at", "adopted_by_principal_id", "status", "row_version",
        ],
        ["template_instantiations"] =
        [
            "instantiation_id", "organization_id", "adoption_id", "template_version_id",
            "mode", "started_at", "completed_at", "status", "summary_json",
            "actor_principal_id",
        ],
        ["template_update_proposals"] =
        [
            "proposal_id", "organization_id", "adoption_id", "from_version_id",
            "to_version_id", "status", "diff_summary_json", "created_by_principal_id",
            "approved_by_principal_id", "created_at", "decided_at", "row_version",
        ],
    };

    internal static readonly Dictionary<string, string[]> RequiredTableFragments =
        new(StringComparer.Ordinal)
        {
            ["organizations"] =
            [
                "PRIMARY KEY (organization_id)",
                "length(organization_id) BETWEEN 1 AND 128",
                "length(trim(display_name)) BETWEEN 1 AND 200",
                "legal_name IS NULL OR length(legal_name) BETWEEN 1 AND 300",
                "description IS NULL OR length(description) BETWEEN 1 AND 2000",
                "organization_kind IS NULL OR organization_kind IN ('company', 'department_of_group', 'nonprofit', 'sole_trader', 'other')",
                "status IN ('active', 'disabled', 'removed')",
                "timezone IS NULL OR length(timezone) BETWEEN 1 AND 64",
                "default_locale IS NULL OR length(default_locale) BETWEEN 2 AND 16",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
                "updated_at >= created_at",
            ],
            ["organization_sync_outbox"] =
            [
                "sequence INTEGER PRIMARY KEY AUTOINCREMENT",
                "outbox_id TEXT NOT NULL UNIQUE CHECK (length(outbox_id) BETWEEN 1 AND 128)",
                "organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128)",
                "direction IN ('security_to_organization', 'organization_to_security')",
                "(direction = 'security_to_organization' AND event_type IN ('profile', 'status', 'deleted')) OR (direction = 'organization_to_security' AND event_type = 'profile')",
                "state IN ('pending', 'processed')",
                "attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0)",
                "last_error IS NULL OR length(last_error) BETWEEN 1 AND 500",
            ],
            ["organization_units"] =
            [
                "PRIMARY KEY (unit_id)",
                "UNIQUE (organization_id, unit_id)",
                "FOREIGN KEY (organization_id) REFERENCES organizations (organization_id)",
                "FOREIGN KEY (organization_id, parent_unit_id) REFERENCES organization_units (organization_id, unit_id)",
                "parent_unit_id IS NULL OR parent_unit_id <> unit_id",
                "unit_type IN ('division', 'department', 'team', 'branch', 'business_unit', 'office', 'other')",
                "status IN ('active', 'archived')",
                "effective_to IS NULL OR effective_to > effective_from",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
                "updated_at >= created_at",
            ],
            ["organization_unit_closure"] =
            [
                "PRIMARY KEY (ancestor_unit_id, descendant_unit_id)",
                "FOREIGN KEY (organization_id, ancestor_unit_id) REFERENCES organization_units (organization_id, unit_id)",
                "FOREIGN KEY (organization_id, descendant_unit_id) REFERENCES organization_units (organization_id, unit_id)",
                "depth >= 0",
                "(ancestor_unit_id = descendant_unit_id AND depth = 0) OR (ancestor_unit_id <> descendant_unit_id AND depth > 0)",
                "depth <= 19",
            ],
            ["organization_unit_history"] =
            [
                "PRIMARY KEY (history_id)",
                "FOREIGN KEY (organization_id, unit_id) REFERENCES organization_units (organization_id, unit_id)",
                "FOREIGN KEY (organization_id, parent_unit_id) REFERENCES organization_units (organization_id, unit_id)",
                "valid_to IS NULL OR valid_to > valid_from",
            ],
            ["organization_relationships"] =
            [
                "PRIMARY KEY (relationship_id)",
                "FOREIGN KEY (source_organization_id) REFERENCES organizations (organization_id)",
                "FOREIGN KEY (target_organization_id) REFERENCES organizations (organization_id)",
                "source_organization_id <> target_organization_id",
                "relationship_type IN ('corporate_parent', 'affiliate', 'partner', 'supplier', 'customer', 'other')",
                "effective_to IS NULL OR effective_to > effective_from",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
                "updated_at >= created_at",
            ],
            ["responsibility_definitions"] =
            [
                "PRIMARY KEY (responsibility_id)",
                "UNIQUE (organization_id, responsibility_id)",
                "UNIQUE (organization_id, code)",
                "FOREIGN KEY (organization_id) REFERENCES organizations (organization_id)",
                "category IN ('operational', 'managerial', 'financial', 'compliance', 'people', 'technical', 'other')",
                "status IN ('active', 'archived')",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["organizational_roles"] =
            [
                "PRIMARY KEY (org_role_id)",
                "UNIQUE (organization_id, org_role_id)",
                "UNIQUE (organization_id, code)",
                "FOREIGN KEY (organization_id) REFERENCES organizations (organization_id)",
                "scope_kind IN ('organization', 'unit')",
                "status IN ('active', 'archived')",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["approval_authorities"] =
            [
                "PRIMARY KEY (authority_id)",
                "UNIQUE (organization_id, authority_id)",
                "UNIQUE (organization_id, authority_code)",
                "FOREIGN KEY (organization_id) REFERENCES organizations (organization_id)",
                "requires_human INTEGER NOT NULL DEFAULT 0 CHECK (requires_human IN (0, 1))",
                "include_ancestor_unit_scopes INTEGER NOT NULL DEFAULT 0 CHECK (include_ancestor_unit_scopes IN (0, 1))",
                "status IN ('active', 'archived')",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["organizational_role_authorities"] =
            [
                "PRIMARY KEY (org_role_id, authority_id)",
                "FOREIGN KEY (organization_id, org_role_id) REFERENCES organizational_roles (organization_id, org_role_id)",
                "FOREIGN KEY (organization_id, authority_id) REFERENCES approval_authorities (organization_id, authority_id)",
            ],
            ["organizational_role_responsibilities"] =
            [
                "PRIMARY KEY (org_role_id, responsibility_id)",
                "FOREIGN KEY (organization_id, org_role_id) REFERENCES organizational_roles (organization_id, org_role_id)",
                "FOREIGN KEY (organization_id, responsibility_id) REFERENCES responsibility_definitions (organization_id, responsibility_id)",
            ],
            ["organizational_role_assignments"] =
            [
                "PRIMARY KEY (assignment_id)",
                "UNIQUE (organization_id, assignment_id)",
                "FOREIGN KEY (organization_id, org_role_id) REFERENCES organizational_roles (organization_id, org_role_id)",
                "FOREIGN KEY (organization_id, scope_unit_id) REFERENCES organization_units (organization_id, unit_id)",
                "holder_kind = 'human' AND human_member_id IS NOT NULL AND agent_id IS NULL",
                "scope_kind = 'organization' AND scope_unit_id IS NULL",
                "holder_kind IN ('human', 'agent')",
                "scope_kind IN ('organization', 'unit')",
                "status IN ('active', 'ended', 'superseded')",
                "effective_to IS NULL OR effective_to > effective_from",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["responsibility_assignments"] =
            [
                "PRIMARY KEY (assignment_id)",
                "UNIQUE (organization_id, assignment_id)",
                "FOREIGN KEY (organization_id, responsibility_id) REFERENCES responsibility_definitions (organization_id, responsibility_id)",
                "FOREIGN KEY (organization_id, org_role_id) REFERENCES organizational_roles (organization_id, org_role_id)",
                "FOREIGN KEY (organization_id, scope_unit_id) REFERENCES organization_units (organization_id, unit_id)",
                "target_kind IN ('org_role', 'unit', 'position', 'human_member', 'agent')",
                "status IN ('active', 'ended')",
                "source IN ('direct', 'template')",
                "effective_to IS NULL OR effective_to > effective_from",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["organization_templates"] =
            [
                "PRIMARY KEY (template_id)",
                "FOREIGN KEY (owner_organization_id) REFERENCES organizations (organization_id)",
                "visibility IN ('private', 'platform', 'shared_future')",
                "status IN ('active', 'deprecated')",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["organization_template_versions"] =
            [
                "PRIMARY KEY (template_version_id)",
                "UNIQUE (template_id, version_no)",
                "FOREIGN KEY (template_id) REFERENCES organization_templates (template_id)",
                "status IN ('draft', 'published', 'deprecated')",
                "row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0)",
            ],
            ["template_unit_definitions"] =
            [
                "PRIMARY KEY (template_unit_def_id)",
                "UNIQUE (template_version_id, template_unit_def_id)",
                "UNIQUE (template_version_id, element_key)",
                "FOREIGN KEY (template_version_id) REFERENCES organization_template_versions (template_version_id)",
                "FOREIGN KEY (template_version_id, parent_template_unit_def_id) REFERENCES template_unit_definitions (template_version_id, template_unit_def_id)",
                "parent_template_unit_def_id IS NULL OR parent_template_unit_def_id <> template_unit_def_id",
            ],
            ["template_job_definitions"] =
            [
                "PRIMARY KEY (template_job_def_id)",
                "UNIQUE (template_version_id, template_job_def_id)",
                "UNIQUE (template_version_id, element_key)",
                "FOREIGN KEY (template_version_id) REFERENCES organization_template_versions (template_version_id)",
            ],
            ["template_job_definition_duties"] =
            [
                "PRIMARY KEY (template_job_def_id, sort_order)",
                "FOREIGN KEY (template_version_id, template_job_def_id) REFERENCES template_job_definitions (template_version_id, template_job_def_id)",
            ],
            ["template_position_definitions"] =
            [
                "PRIMARY KEY (template_position_def_id)",
                "UNIQUE (template_version_id, template_position_def_id)",
                "UNIQUE (template_version_id, element_key)",
                "FOREIGN KEY (template_version_id, template_unit_def_id) REFERENCES template_unit_definitions (template_version_id, template_unit_def_id)",
                "FOREIGN KEY (template_version_id, template_job_def_id) REFERENCES template_job_definitions (template_version_id, template_job_def_id)",
                "FOREIGN KEY (template_version_id, reports_to_template_position_def_id) REFERENCES template_position_definitions (template_version_id, template_position_def_id)",
                "headcount INTEGER NOT NULL CHECK (headcount > 0)",
            ],
            ["template_role_definitions"] =
            [
                "PRIMARY KEY (template_role_def_id)",
                "UNIQUE (template_version_id, template_role_def_id)",
                "UNIQUE (template_version_id, element_key)",
                "scope_kind IN ('organization', 'unit')",
            ],
            ["template_role_authorities"] =
            [
                "PRIMARY KEY (template_role_def_id, authority_code)",
                "FOREIGN KEY (template_version_id, template_role_def_id) REFERENCES template_role_definitions (template_version_id, template_role_def_id)",
            ],
            ["template_responsibility_definitions"] =
            [
                "PRIMARY KEY (template_responsibility_def_id)",
                "UNIQUE (template_version_id, template_responsibility_def_id)",
                "UNIQUE (template_version_id, element_key)",
            ],
            ["template_unit_responsibilities"] =
            [
                "PRIMARY KEY (template_unit_def_id, template_responsibility_def_id)",
                "FOREIGN KEY (template_version_id, template_unit_def_id) REFERENCES template_unit_definitions (template_version_id, template_unit_def_id)",
                "FOREIGN KEY (template_version_id, template_responsibility_def_id) REFERENCES template_responsibility_definitions (template_version_id, template_responsibility_def_id)",
            ],
            ["template_position_responsibilities"] =
            [
                "PRIMARY KEY (template_position_def_id, template_responsibility_def_id)",
                "FOREIGN KEY (template_version_id, template_position_def_id) REFERENCES template_position_definitions (template_version_id, template_position_def_id)",
                "FOREIGN KEY (template_version_id, template_responsibility_def_id) REFERENCES template_responsibility_definitions (template_version_id, template_responsibility_def_id)",
            ],
            ["template_role_responsibilities"] =
            [
                "PRIMARY KEY (template_role_def_id, template_responsibility_def_id)",
                "FOREIGN KEY (template_version_id, template_role_def_id) REFERENCES template_role_definitions (template_version_id, template_role_def_id)",
                "FOREIGN KEY (template_version_id, template_responsibility_def_id) REFERENCES template_responsibility_definitions (template_version_id, template_responsibility_def_id)",
            ],
            ["template_workforce_requirements"] =
            [
                "PRIMARY KEY (template_version_id, requirement_id)",
                "holder_kind IN ('human', 'agent')",
                "min_count INTEGER NOT NULL CHECK (min_count >= 0)",
                "max_count IS NULL OR max_count >= min_count",
                "FOREIGN KEY (template_version_id, target_template_position_def_id) REFERENCES template_position_definitions (template_version_id, template_position_def_id)",
            ],
            ["template_policy_associations"] =
            [
                "PRIMARY KEY (association_id)",
                "FOREIGN KEY (template_version_id, target_template_unit_def_id) REFERENCES template_unit_definitions (template_version_id, template_unit_def_id)",
                "FOREIGN KEY (template_version_id, target_template_role_def_id) REFERENCES template_role_definitions (template_version_id, template_role_def_id)",
            ],
            ["template_workflow_associations"] =
            [
                "PRIMARY KEY (association_id)",
                "FOREIGN KEY (template_version_id, target_template_position_def_id) REFERENCES template_position_definitions (template_version_id, template_position_def_id)",
            ],
            ["template_schedule_expectations"] =
            [
                "PRIMARY KEY (expectation_id)",
                "FOREIGN KEY (template_version_id, target_template_unit_def_id) REFERENCES template_unit_definitions (template_version_id, template_unit_def_id)",
            ],
            ["organization_template_adoptions"] =
            [
                "PRIMARY KEY (adoption_id)",
                "FOREIGN KEY (organization_id) REFERENCES organizations (organization_id)",
                "FOREIGN KEY (template_version_id) REFERENCES organization_template_versions (template_version_id)",
                "FOREIGN KEY (template_id) REFERENCES organization_templates (template_id)",
                "status IN ('active', 'superseded', 'withdrawn')",
            ],
            ["template_instantiations"] =
            [
                "PRIMARY KEY (instantiation_id)",
                "FOREIGN KEY (organization_id) REFERENCES organizations (organization_id)",
                "mode IN ('initial', 'update_proposal')",
                "status IN ('previewed', 'applied', 'failed', 'rejected')",
            ],
            ["template_update_proposals"] =
            [
                "PRIMARY KEY (proposal_id)",
                "FOREIGN KEY (organization_id) REFERENCES organizations (organization_id)",
                "FOREIGN KEY (adoption_id) REFERENCES organization_template_adoptions (adoption_id)",
                "FOREIGN KEY (from_version_id) REFERENCES organization_template_versions (template_version_id)",
                "FOREIGN KEY (to_version_id) REFERENCES organization_template_versions (template_version_id)",
                "status IN ('draft', 'previewed', 'approved', 'applied', 'rejected', 'stale')",
            ],
        };

    internal static readonly Dictionary<string, string[]> RequiredIndexes = new(StringComparer.Ordinal)
    {
        ["organizations_status"] = ["ON organizations (status)"],
        ["organization_sync_outbox_pending"] =
            ["ON organization_sync_outbox (state, sequence)"],
        ["organization_sync_outbox_org"] =
            ["ON organization_sync_outbox (organization_id, state)"],
        ["organization_units_parent"] =
            ["ON organization_units (organization_id, parent_unit_id)"],
        ["organization_units_active_sibling_name"] =
            ["ON organization_units (organization_id, parent_unit_id, name_normalized)", "WHERE status = 'active'"],
        ["organization_units_active_root_name"] =
            ["ON organization_units (organization_id, name_normalized)", "WHERE status = 'active' AND parent_unit_id IS NULL"],
        ["organization_units_active_code"] =
            ["ON organization_units (organization_id, code)", "WHERE code IS NOT NULL AND status = 'active'"],
        ["organization_unit_closure_descendant"] =
            ["ON organization_unit_closure (organization_id, descendant_unit_id)"],
        ["organization_unit_closure_ancestor_depth"] =
            ["ON organization_unit_closure (organization_id, ancestor_unit_id, depth)"],
        ["organization_unit_history_unit_valid_from"] =
            ["ON organization_unit_history (organization_id, unit_id, valid_from)"],
        ["organization_unit_history_parent"] =
            ["ON organization_unit_history (organization_id, parent_unit_id)"],
        ["organization_unit_history_open"] =
            ["ON organization_unit_history (unit_id)", "WHERE valid_to IS NULL"],
        ["organization_relationships_active_unique"] =
            ["ON organization_relationships (source_organization_id, target_organization_id, relationship_type)", "WHERE status = 'active'"],
        ["organization_relationships_source"] =
            ["ON organization_relationships (source_organization_id, status)"],
        ["organization_relationships_target"] =
            ["ON organization_relationships (target_organization_id, status)"],
        ["organization_relationships_type"] =
            ["ON organization_relationships (relationship_type)"],
        ["responsibility_definitions_org_status"] =
            ["ON responsibility_definitions (organization_id, status)"],
        ["organizational_roles_org_status"] =
            ["ON organizational_roles (organization_id, status)"],
        ["approval_authorities_org_status"] =
            ["ON approval_authorities (organization_id, status)"],
        ["org_role_authorities_org"] =
            ["ON organizational_role_authorities (organization_id, authority_id)"],
        ["org_role_responsibilities_org"] =
            ["ON organizational_role_responsibilities (organization_id, responsibility_id)"],
        ["org_role_assignments_org_role"] =
            ["ON organizational_role_assignments (organization_id, org_role_id)"],
        ["org_role_assignments_scope_unit"] =
            ["ON organizational_role_assignments (organization_id, scope_unit_id)"],
        ["org_role_assignments_human"] =
            ["ON organizational_role_assignments (human_member_id)"],
        ["org_role_assignments_agent"] =
            ["ON organizational_role_assignments (agent_id)"],
        ["org_role_assignments_org_status"] =
            ["ON organizational_role_assignments (organization_id, status)"],
        ["org_role_assignments_active_unique"] =
            [
                "ON organizational_role_assignments (organization_id, org_role_id, holder_kind, COALESCE(human_member_id, agent_id), scope_kind, COALESCE(scope_unit_id, ''))",
                "WHERE status = 'active'",
            ],
        ["responsibility_assignments_org_definition"] =
            ["ON responsibility_assignments (organization_id, responsibility_id)"],
        ["responsibility_assignments_org_role"] =
            ["ON responsibility_assignments (organization_id, org_role_id)"],
        ["responsibility_assignments_scope_unit"] =
            ["ON responsibility_assignments (organization_id, scope_unit_id)"],
        ["responsibility_assignments_position"] =
            ["ON responsibility_assignments (organization_id, position_id)"],
        ["responsibility_assignments_human"] =
            ["ON responsibility_assignments (organization_id, human_member_id)"],
        ["responsibility_assignments_agent"] =
            ["ON responsibility_assignments (organization_id, agent_id)"],
        ["organization_templates_owner_key"] =
            ["ON organization_templates (COALESCE(owner_organization_id, ''), key)"],
        ["organization_templates_visibility"] =
            ["ON organization_templates (visibility, status)"],
        ["organization_template_versions_template_status"] =
            ["ON organization_template_versions (template_id, status)"],
        ["template_unit_definitions_version_sort"] =
            ["ON template_unit_definitions (template_version_id, sort_order)"],
        ["template_job_definitions_version"] =
            ["ON template_job_definitions (template_version_id)"],
        ["template_position_definitions_version_unit"] =
            ["ON template_position_definitions (template_version_id, template_unit_def_id)"],
        ["template_workforce_requirements_version"] =
            ["ON template_workforce_requirements (template_version_id)"],
        ["organization_template_adoptions_active"] =
            ["ON organization_template_adoptions (organization_id, template_id)", "WHERE status = 'active'"],
        ["organization_template_adoptions_org"] =
            ["ON organization_template_adoptions (organization_id, status)"],
        ["template_instantiations_org_version"] =
            ["ON template_instantiations (organization_id, template_version_id, status)"],
        ["template_update_proposals_org_status"] =
            ["ON template_update_proposals (organization_id, status)"],
    };

    internal static async Task<StoryForgeLegacyBaselineCheck> ValidateAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            foreach (var (table, columns) in RequiredColumns)
            {
                if (!await ExistsAsync(connection, "table", table, cancellationToken).ConfigureAwait(false))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"A required table is missing: {table}.");
                }

                var actualColumns = new HashSet<string>(StringComparer.Ordinal);
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = $"PRAGMA table_info(\"{table}\");";
                    using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        actualColumns.Add(reader.GetString(1));
                    }
                }

                foreach (var column in columns)
                {
                    if (!actualColumns.Contains(column))
                    {
                        return StoryForgeLegacyBaselineCheck.Fail(
                            $"A required column is missing: {table}.{column}.");
                    }
                }

                var tableSql = await ReadSqlAsync(connection, "table", table, cancellationToken)
                    .ConfigureAwait(false);
                if (tableSql is null
                    || !ContainsFragments(tableSql, RequiredTableFragments[table]))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"A required table constraint is missing or changed: {table}.");
                }
            }

            foreach (var (index, fragments) in RequiredIndexes)
            {
                var sql = await ReadSqlAsync(connection, "index", index, cancellationToken)
                    .ConfigureAwait(false);
                if (sql is null || !ContainsFragments(sql, fragments))
                {
                    return StoryForgeLegacyBaselineCheck.Fail(
                        $"A required index is missing or changed: {index}.");
                }
            }

            return StoryForgeLegacyBaselineCheck.Pass();
        }
        catch (SqliteException)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The database schema could not be read.");
        }
    }

    private static bool ContainsFragments(string sql, IEnumerable<string> fragments)
    {
        var normalized = Normalize(sql);
        return fragments.All(fragment =>
            normalized.Contains(Normalize(fragment), StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string sql)
    {
        var collapsed = Regex.Replace(sql, @"\s+", " ").Trim();
        collapsed = Regex.Replace(collapsed, @"\(\s+", "(");
        return Regex.Replace(collapsed, @"\s+\)", ")");
    }

    private static async Task<bool> ExistsAsync(
        SqliteConnection connection,
        string type,
        string name,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = $type AND name = $name;";
        command.Parameters.AddWithValue("$type", type);
        command.Parameters.AddWithValue("$name", name);
        var count = Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        return count > 0;
    }

    private static async Task<string?> ReadSqlAsync(
        SqliteConnection connection,
        string type,
        string name,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = $type AND name = $name;";
        command.Parameters.AddWithValue("$type", type);
        command.Parameters.AddWithValue("$name", name);
        return (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))?.ToString();
    }
}
