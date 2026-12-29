using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Organization.Data.Migrations;

[DbContext(typeof(OrganizationDbContext))]
[Migration("20261229000003_OrganizationStructure")]
public sealed class OrganizationStructure : Migration
{
    public const string MigrationId = "20261229000003_OrganizationStructure";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS organization_units (
                unit_id TEXT NOT NULL CHECK (
                    length(unit_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                parent_unit_id TEXT NULL CHECK (
                    parent_unit_id IS NULL OR length(parent_unit_id) BETWEEN 1 AND 128),
                unit_type TEXT NOT NULL CHECK (
                    unit_type IN ('division', 'department', 'team', 'branch',
                        'business_unit', 'office', 'other')),
                name TEXT NOT NULL CHECK (
                    length(trim(name)) BETWEEN 1 AND 200),
                name_normalized TEXT NOT NULL CHECK (
                    length(name_normalized) BETWEEN 1 AND 200),
                code TEXT NULL CHECK (
                    code IS NULL OR length(code) BETWEEN 1 AND 40),
                description TEXT NULL CHECK (
                    description IS NULL OR length(description) BETWEEN 1 AND 1000),
                status TEXT NOT NULL CHECK (
                    status IN ('active', 'archived')),
                effective_from TEXT NOT NULL,
                effective_to TEXT NULL,
                source_template_version_id TEXT NULL CHECK (
                    source_template_version_id IS NULL
                        OR length(source_template_version_id) BETWEEN 1 AND 128),
                source_template_element_key TEXT NULL CHECK (
                    source_template_element_key IS NULL
                        OR length(source_template_element_key) BETWEEN 1 AND 128),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_organization_units PRIMARY KEY (unit_id),
                CONSTRAINT uq_organization_units_org_unit
                    UNIQUE (organization_id, unit_id),
                CONSTRAINT fk_organization_units_org
                    FOREIGN KEY (organization_id)
                    REFERENCES organizations (organization_id),
                CONSTRAINT fk_organization_units_parent
                    FOREIGN KEY (organization_id, parent_unit_id)
                    REFERENCES organization_units (organization_id, unit_id),
                CHECK (parent_unit_id IS NULL OR parent_unit_id <> unit_id),
                CHECK (effective_to IS NULL OR effective_to > effective_from),
                CHECK (updated_at >= created_at)
            );

            CREATE INDEX IF NOT EXISTS organization_units_parent
                ON organization_units (organization_id, parent_unit_id);
            CREATE UNIQUE INDEX IF NOT EXISTS organization_units_active_sibling_name
                ON organization_units (organization_id, parent_unit_id, name_normalized)
                WHERE status = 'active';
            CREATE UNIQUE INDEX IF NOT EXISTS organization_units_active_root_name
                ON organization_units (organization_id, name_normalized)
                WHERE status = 'active' AND parent_unit_id IS NULL;
            CREATE UNIQUE INDEX IF NOT EXISTS organization_units_active_code
                ON organization_units (organization_id, code)
                WHERE code IS NOT NULL AND status = 'active';

            CREATE TABLE IF NOT EXISTS organization_unit_closure (
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                ancestor_unit_id TEXT NOT NULL CHECK (
                    length(ancestor_unit_id) BETWEEN 1 AND 128),
                descendant_unit_id TEXT NOT NULL CHECK (
                    length(descendant_unit_id) BETWEEN 1 AND 128),
                depth INTEGER NOT NULL CHECK (depth >= 0),
                CONSTRAINT pk_organization_unit_closure
                    PRIMARY KEY (ancestor_unit_id, descendant_unit_id),
                CONSTRAINT fk_organization_unit_closure_org
                    FOREIGN KEY (organization_id)
                    REFERENCES organizations (organization_id),
                CONSTRAINT fk_organization_unit_closure_ancestor
                    FOREIGN KEY (organization_id, ancestor_unit_id)
                    REFERENCES organization_units (organization_id, unit_id),
                CONSTRAINT fk_organization_unit_closure_descendant
                    FOREIGN KEY (organization_id, descendant_unit_id)
                    REFERENCES organization_units (organization_id, unit_id),
                CHECK (
                    (ancestor_unit_id = descendant_unit_id AND depth = 0)
                    OR (ancestor_unit_id <> descendant_unit_id AND depth > 0)),
                CHECK (depth <= 19)
            );

            CREATE INDEX IF NOT EXISTS organization_unit_closure_descendant
                ON organization_unit_closure (organization_id, descendant_unit_id);
            CREATE INDEX IF NOT EXISTS organization_unit_closure_ancestor_depth
                ON organization_unit_closure (organization_id, ancestor_unit_id, depth);

            CREATE TABLE IF NOT EXISTS organization_unit_history (
                history_id TEXT NOT NULL CHECK (
                    length(history_id) BETWEEN 1 AND 128),
                organization_id TEXT NOT NULL CHECK (
                    length(organization_id) BETWEEN 1 AND 128),
                unit_id TEXT NOT NULL CHECK (
                    length(unit_id) BETWEEN 1 AND 128),
                valid_from TEXT NOT NULL,
                valid_to TEXT NULL,
                parent_unit_id TEXT NULL CHECK (
                    parent_unit_id IS NULL OR length(parent_unit_id) BETWEEN 1 AND 128),
                unit_type TEXT NOT NULL CHECK (
                    unit_type IN ('division', 'department', 'team', 'branch',
                        'business_unit', 'office', 'other')),
                name TEXT NOT NULL CHECK (
                    length(trim(name)) BETWEEN 1 AND 200),
                code TEXT NULL CHECK (
                    code IS NULL OR length(code) BETWEEN 1 AND 40),
                status TEXT NOT NULL CHECK (
                    status IN ('active', 'archived')),
                change_reason TEXT NULL CHECK (
                    change_reason IS NULL OR length(change_reason) BETWEEN 1 AND 500),
                changed_by_principal_id TEXT NOT NULL CHECK (
                    length(changed_by_principal_id) BETWEEN 1 AND 128),
                recorded_at TEXT NOT NULL,
                CONSTRAINT pk_organization_unit_history PRIMARY KEY (history_id),
                CONSTRAINT fk_organization_unit_history_org
                    FOREIGN KEY (organization_id)
                    REFERENCES organizations (organization_id),
                CONSTRAINT fk_organization_unit_history_unit
                    FOREIGN KEY (organization_id, unit_id)
                    REFERENCES organization_units (organization_id, unit_id),
                CONSTRAINT fk_organization_unit_history_parent
                    FOREIGN KEY (organization_id, parent_unit_id)
                    REFERENCES organization_units (organization_id, unit_id),
                CHECK (valid_to IS NULL OR valid_to > valid_from)
            );

            CREATE INDEX IF NOT EXISTS organization_unit_history_unit_valid_from
                ON organization_unit_history (organization_id, unit_id, valid_from);
            CREATE INDEX IF NOT EXISTS organization_unit_history_parent
                ON organization_unit_history (organization_id, parent_unit_id);
            CREATE UNIQUE INDEX IF NOT EXISTS organization_unit_history_open
                ON organization_unit_history (unit_id)
                WHERE valid_to IS NULL;

            CREATE TRIGGER IF NOT EXISTS organization_unit_history_no_delete
            BEFORE DELETE ON organization_unit_history
            BEGIN
                SELECT RAISE(ABORT, 'organization_unit_history rows are append-only');
            END;

            CREATE TRIGGER IF NOT EXISTS organization_unit_history_close_only
            BEFORE UPDATE ON organization_unit_history
            WHEN OLD.valid_to IS NOT NULL
                OR NEW.valid_to IS NULL
                OR NEW.history_id IS NOT OLD.history_id
                OR NEW.organization_id IS NOT OLD.organization_id
                OR NEW.unit_id IS NOT OLD.unit_id
                OR NEW.valid_from IS NOT OLD.valid_from
                OR NEW.parent_unit_id IS NOT OLD.parent_unit_id
                OR NEW.unit_type IS NOT OLD.unit_type
                OR NEW.name IS NOT OLD.name
                OR NEW.code IS NOT OLD.code
                OR NEW.status IS NOT OLD.status
                OR NEW.change_reason IS NOT OLD.change_reason
                OR NEW.changed_by_principal_id IS NOT OLD.changed_by_principal_id
                OR NEW.recorded_at IS NOT OLD.recorded_at
            BEGIN
                SELECT RAISE(ABORT, 'organization_unit_history rows are append-only');
            END;

            CREATE TABLE IF NOT EXISTS organization_relationships (
                relationship_id TEXT NOT NULL CHECK (
                    length(relationship_id) BETWEEN 1 AND 128),
                source_organization_id TEXT NOT NULL CHECK (
                    length(source_organization_id) BETWEEN 1 AND 128),
                target_organization_id TEXT NOT NULL CHECK (
                    length(target_organization_id) BETWEEN 1 AND 128),
                relationship_type TEXT NOT NULL CHECK (
                    relationship_type IN ('corporate_parent', 'affiliate', 'partner',
                        'supplier', 'customer', 'other')),
                effective_from TEXT NOT NULL,
                effective_to TEXT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('active', 'ended')),
                notes TEXT NULL CHECK (
                    notes IS NULL OR length(notes) BETWEEN 1 AND 500),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                row_version INTEGER NOT NULL DEFAULT 1 CHECK (row_version > 0),
                CONSTRAINT pk_organization_relationships
                    PRIMARY KEY (relationship_id),
                CONSTRAINT fk_organization_relationships_source
                    FOREIGN KEY (source_organization_id)
                    REFERENCES organizations (organization_id),
                CONSTRAINT fk_organization_relationships_target
                    FOREIGN KEY (target_organization_id)
                    REFERENCES organizations (organization_id),
                CHECK (source_organization_id <> target_organization_id),
                CHECK (effective_to IS NULL OR effective_to > effective_from),
                CHECK (updated_at >= created_at)
            );

            CREATE UNIQUE INDEX IF NOT EXISTS organization_relationships_active_unique
                ON organization_relationships (
                    source_organization_id, target_organization_id, relationship_type)
                WHERE status = 'active';
            CREATE INDEX IF NOT EXISTS organization_relationships_source
                ON organization_relationships (source_organization_id, status);
            CREATE INDEX IF NOT EXISTS organization_relationships_target
                ON organization_relationships (target_organization_id, status);
            CREATE INDEX IF NOT EXISTS organization_relationships_type
                ON organization_relationships (relationship_type);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("StoryForge EF Core migrations are forward-only.");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // Runtime migrations execute the reviewed SQL above. The context model
        // is defined by OrganizationDbContext configurations.
    }
}
