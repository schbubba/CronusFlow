using Microsoft.Data.SqlClient;
using CronusFlow.Data;
using CronusFlow.Organization.Data.SqlServer;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationSqlServerTests
{
    private const string Timestamp = "2026-01-01T00:00:00.0000000+00:00";
    private const string PublishedTimestamp = "2026-01-02T00:00:00.0000000+00:00";
    private const string ContentHash =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string DraftTemplateId = "tpl_trigger";
    private const string DraftVersionId = "tv_trigger";
    private const string PlatformOrganizationId =
        OrganizationSqlServerSchemaObjects.PlatformOrganizationId;

    [OrganizationSqlServerFact]
    public async Task Fresh_database_initializes_from_the_organization_model_and_validates()
    {
        await using var scope = await OrganizationSqlServerTestScope.CreateAsync();
        var created = await OrganizationSqlServerModuleDatabase.InitializeAsync(
            scope.Options,
            CancellationToken.None);
        Assert.Equal(CronusFlowSchemaInitializationKind.Created, created.Kind);

        var validation = await OrganizationSqlServerModuleDatabase.ValidateCurrentSchemaAsync(
            scope.Options,
            CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);

        var current = await OrganizationSqlServerModuleDatabase.InitializeAsync(
            scope.Options,
            CancellationToken.None);
        Assert.Equal(CronusFlowSchemaInitializationKind.Current, current.Kind);
    }

    [OrganizationSqlServerFact]
    public async Task All_42_template_child_triggers_block_published_mutations()
    {
        await using var scope = await CreateInitializedScopeAsync();
        await using var connection = await OpenAsync(scope);
        await SetTenantContextAsync(connection, PlatformOrganizationId);

        var triggerCount = await ScalarIntAsync(
            connection,
            """
            SELECT COUNT(*)
            FROM sys.triggers AS tr
            JOIN sys.tables AS t ON t.object_id = tr.parent_id
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            WHERE s.name = 'dbo' AND t.is_ms_shipped = 0 AND tr.parent_class = 1;
            """);
        Assert.Equal(47, triggerCount);
        Assert.Equal(47, OrganizationSqlServerSchemaObjects.Triggers.Count);

        await SeedDraftTemplateGraphAsync(connection);
        await ExecuteAsync(
            connection,
            "UPDATE dbo.template_job_definitions SET title = N'Job Leaf' WHERE template_job_def_id = N'job_leaf';");
        await PublishVersionAsync(connection);

        var cases = TemplateChildTriggerCases();
        Assert.Equal(14, cases.Count);
        var covered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in cases)
        {
            var insertTrigger = $"trg_{item.Table}_draft_insert";
            var insertError = await ExpectErrorAsync(
                connection,
                item.InsertSql,
                50004,
                ("@versionId", DraftVersionId),
                ("@org", PlatformOrganizationId));
            Assert.Contains("Published template versions are immutable", insertError.Message);
            covered.Add(insertTrigger);

            var updateTrigger = $"trg_{item.Table}_draft_update";
            var updateError = await ExpectErrorAsync(
                connection,
                item.UpdateSql,
                50004,
                ("@versionId", DraftVersionId));
            Assert.Contains("Published template versions are immutable", updateError.Message);
            covered.Add(updateTrigger);

            var deleteTrigger = $"trg_{item.Table}_draft_delete";
            var deleteError = await ExpectErrorAsync(
                connection,
                item.DeleteSql,
                50004,
                ("@versionId", DraftVersionId));
            Assert.Contains("Published template versions are immutable", deleteError.Message);
            covered.Add(deleteTrigger);
        }

        Assert.Equal(42, covered.Count);
        foreach (var trigger in OrganizationSqlServerSchemaObjects.Triggers
                     .Where(item => item.Name.StartsWith("trg_template_", StringComparison.Ordinal)))
        {
            Assert.Contains(trigger.Name, covered);
        }
    }

    [OrganizationSqlServerFact]
    public async Task History_adoption_and_published_version_triggers_are_enforced()
    {
        await using var scope = await CreateInitializedScopeAsync();
        await using var connection = await OpenAsync(scope);

        // organization_unit_history append-only and close-only triggers.
        await SetTenantContextAsync(connection, "org_trigger");
        await InsertOrganizationAsync(connection, "org_trigger");
        await InsertUnitAsync(connection, "org_trigger", "unit_history");
        await InsertUnitAsync(connection, "org_trigger", "unit_history_2");
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_unit_history
                (history_id, organization_id, unit_id, valid_from, valid_to, parent_unit_id,
                 unit_type, name, code, status, change_reason, changed_by_principal_id, recorded_at)
            VALUES
                (N'hist_1', N'org_trigger', N'unit_history', N'2026-01-01', NULL, NULL,
                 N'department', N'Unit History', NULL, N'active', NULL, N'principal_history', @timestamp),
                (N'hist_2', N'org_trigger', N'unit_history_2', N'2026-01-01', NULL, NULL,
                 N'department', N'Unit History 2', NULL, N'active', NULL, N'principal_history', @timestamp);
            """,
            ("@timestamp", Timestamp));

        var deleteHistory = await ExpectErrorAsync(
            connection,
            "DELETE FROM dbo.organization_unit_history WHERE history_id = N'hist_1';",
            50001);
        Assert.Contains("append-only", deleteHistory.Message);
        Assert.Equal(
            0,
            await ExecuteAsync(
                connection,
                "DELETE FROM dbo.organization_unit_history WHERE history_id = N'does_not_exist';"));

        await ExecuteAsync(
            connection,
            "UPDATE dbo.organization_unit_history SET valid_to = @closedAt WHERE history_id = N'hist_1';",
            ("@closedAt", "2026-01-02"));
        var closed = await ScalarStringAsync(
            connection,
            "SELECT valid_to FROM dbo.organization_unit_history WHERE history_id = N'hist_1';");
        Assert.Equal("2026-01-02", closed);

        var closedUpdate = await ExpectErrorAsync(
            connection,
            "UPDATE dbo.organization_unit_history SET valid_to = @closedAt WHERE history_id = N'hist_1';",
            50002,
            ("@closedAt", "2026-01-01"));
        Assert.Contains("append-only", closedUpdate.Message);

        var immutableUpdate = await ExpectErrorAsync(
            connection,
            "UPDATE dbo.organization_unit_history SET name = N'Changed' WHERE history_id = N'hist_2';",
            50002);
        Assert.Contains("append-only", immutableUpdate.Message);

        // Adoption template match trigger.
        await SeedTemplateAndVersionAsync(connection, "org_trigger", "tpl_adopt", "tv_adopt", published: false);
        await InsertTemplateAsync(connection, "tpl_adopt_other", "org_trigger", "key-adopt-other", "private");
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_template_adoptions
                (adoption_id, organization_id, template_version_id, template_id, adopted_at,
                 adopted_by_principal_id, status, row_version)
            VALUES
                (N'adopt_ok', N'org_trigger', N'tv_adopt', N'tpl_adopt', @timestamp,
                 N'principal_adopt', N'active', 1);
            """,
            ("@timestamp", Timestamp));
        var adoptionError = await ExpectErrorAsync(
            connection,
            """
            INSERT INTO dbo.organization_template_adoptions
                (adoption_id, organization_id, template_version_id, template_id, adopted_at,
                 adopted_by_principal_id, status, row_version)
            VALUES
                (N'adopt_bad', N'org_trigger', N'tv_adopt', N'tpl_adopt_other', @timestamp,
                 N'principal_adopt', N'active', 1);
            """,
            50003,
            ("@timestamp", Timestamp));
        Assert.Contains("template_id must match", adoptionError.Message);

        // Published template version update and delete triggers.
        await SeedTemplateAndVersionAsync(connection, "org_trigger", "tpl_pub", "tv_pub", published: true);
        var publishedUpdate = await ExpectErrorAsync(
            connection,
            """
            UPDATE dbo.organization_template_versions
            SET content_hash = @newHash
            WHERE template_version_id = N'tv_pub';
            """,
            50004,
            ("@newHash", new string('b', 64)));
        Assert.Contains("Published template versions are immutable", publishedUpdate.Message);

        var publishedDelete = await ExpectErrorAsync(
            connection,
            "DELETE FROM dbo.organization_template_versions WHERE template_version_id = N'tv_pub';",
            50004);
        Assert.Contains("Published template versions are immutable", publishedDelete.Message);

        // Moving a draft child row into a published version is blocked by the update trigger.
        await SeedTemplateAndVersionAsync(connection, "org_trigger", "tpl_move_draft", "tv_move_draft", published: false);
        await SeedTemplateAndVersionAsync(connection, "org_trigger", "tpl_move_pub", "tv_move_pub", published: true);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.template_job_definitions
                (template_job_def_id, template_version_id, organization_id, element_key, title, level, summary, qualifications)
            VALUES (N'job_move', N'tv_move_draft', N'org_trigger', N'job-move', N'Job Move', NULL, NULL, NULL);
            """);
        var moveError = await ExpectErrorAsync(
            connection,
            """
            UPDATE dbo.template_job_definitions
            SET template_version_id = N'tv_move_pub'
            WHERE template_job_def_id = N'job_move';
            """,
            50004);
        Assert.Contains("Published template versions are immutable", moveError.Message);
    }

    [OrganizationSqlServerFact]
    public async Task Expression_and_filtered_indexes_are_created_and_enforced()
    {
        await using var scope = await CreateInitializedScopeAsync();
        await using var connection = await OpenAsync(scope);

        var filteredIndexes = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT i.name
                FROM sys.indexes AS i
                JOIN sys.tables AS t ON t.object_id = i.object_id
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                WHERE s.name = 'dbo' AND t.is_ms_shipped = 0 AND i.has_filter = 1;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                filteredIndexes.Add(reader.GetString(0));
            }
        }

        Assert.Equal(
            new[]
            {
                "org_role_assignments_active_unique",
                "organization_relationships_active_unique",
                "organization_template_adoptions_active",
                "organization_unit_history_open",
                "organization_units_active_code",
                "organization_units_active_root_name",
                "organization_units_active_sibling_name",
            }.OrderBy(name => name, StringComparer.Ordinal),
            filteredIndexes.OrderBy(name => name, StringComparer.Ordinal));

        await SetTenantContextAsync(connection, PlatformOrganizationId);
        await InsertTemplateAsync(connection, "tpl_platform_1", null, "dup", "platform");
        await ExpectUniqueViolationAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, organization_id, [key], name, description, visibility, status,
                 latest_published_version_no, created_at, updated_at, row_version)
            VALUES
                (N'tpl_platform_2', NULL, @platformOrganizationId, N'dup', N'Duplicate Platform', NULL, N'platform', N'active',
                 0, @timestamp, @timestamp, 1);
            """,
            ("@platformOrganizationId", PlatformOrganizationId),
            ("@timestamp", Timestamp));

        await SetTenantContextAsync(connection, "org_idx_a");
        await InsertOrganizationAsync(connection, "org_idx_a");
        await InsertTemplateAsync(connection, "tpl_org_a_1", "org_idx_a", "dup", "private");
        await ExpectUniqueViolationAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, organization_id, [key], name, description, visibility, status,
                 latest_published_version_no, created_at, updated_at, row_version)
            VALUES
                (N'tpl_org_a_2', N'org_idx_a', N'org_idx_a', N'dup', N'Duplicate Org', NULL, N'private', N'active',
                 0, @timestamp, @timestamp, 1);
            """,
            ("@timestamp", Timestamp));
        await SetTenantContextAsync(connection, "org_idx_b");
        await InsertOrganizationAsync(connection, "org_idx_b");
        await InsertTemplateAsync(connection, "tpl_org_b_1", "org_idx_b", "dup", "private");

        await SetTenantContextAsync(connection, "org_idx_a");
        await InsertRoleAsync(connection, "org_idx_a", "role_idx");
        await InsertRoleAssignmentAsync(connection, "org_idx_a", "role_idx", "asg_1", "human", "human_1", null, "active");
        await ExpectUniqueViolationAsync(
            connection,
            """
            INSERT INTO dbo.organizational_role_assignments
                (assignment_id, organization_id, org_role_id, holder_kind, human_member_id, agent_id,
                 scope_kind, scope_unit_id, effective_from, effective_to, status,
                 assigned_by_principal_id, notes, created_at, updated_at, row_version)
            VALUES
                (N'asg_2', N'org_idx_a', N'role_idx', N'human', N'human_1', NULL,
                 N'organization', NULL, N'2026-01-01', NULL, N'active',
                 N'principal_assign', NULL, @timestamp, @timestamp, 1);
            """,
            ("@timestamp", Timestamp));
        await InsertRoleAssignmentAsync(connection, "org_idx_a", "role_idx", "asg_3", "human", "human_1", null, "ended");
        await InsertRoleAssignmentAsync(connection, "org_idx_a", "role_idx", "asg_4", "agent", null, "agent_1", "active");
        await SetTenantContextAsync(connection, null);
    }

    [OrganizationSqlServerFact]
    public async Task Base_tenant_isolation_policy_filters_and_blocks_direct_tenant_tables()
    {
        await using var scope = await CreateInitializedScopeAsync();
        await using var connection = await OpenAsync(scope);

        await SetTenantContextAsync(connection, "org_rls_a");
        await InsertOrganizationAsync(connection, "org_rls_a");
        await Assert.ThrowsAsync<SqlException>(() => InsertOrganizationAsync(connection, "org_rls_b"));
        Assert.Equal(1, await CountOrganizationsAsync(connection));
        Assert.Equal("org_rls_a", await ScalarStringAsync(
            connection,
            "SELECT organization_id FROM dbo.organizations;"));

        await SetTenantContextAsync(connection, "org_rls_b");
        await InsertOrganizationAsync(connection, "org_rls_b");
        Assert.Equal(1, await CountOrganizationsAsync(connection));
        Assert.Equal("org_rls_b", await ScalarStringAsync(
            connection,
            "SELECT organization_id FROM dbo.organizations;"));

        await InsertUnitAsync(connection, "org_rls_b", "unit_rls_b");
        await SetTenantContextAsync(connection, "org_rls_a");
        await InsertUnitAsync(connection, "org_rls_a", "unit_rls_a");
        await Assert.ThrowsAsync<SqlException>(
            () => InsertUnitAsync(connection, "org_rls_b", "unit_rls_b_blocked"));
        Assert.Equal(
            1,
            await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.organization_units;"));
        await SetTenantContextAsync(connection, "org_rls_b");
        Assert.Equal(
            1,
            await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.organization_units;"));

        await SetTenantContextAsync(connection, null);
        Assert.Equal(0, await CountOrganizationsAsync(connection));
    }

    [OrganizationSqlServerFact]
    public async Task Validation_fails_closed_for_missing_extra_or_changed_objects()
    {
        var cases = new (string Name, string MutationSql, string ExpectedReason)[]
        {
            (
                "missing table",
                """
                ALTER SECURITY POLICY dbo.TenantIsolationPolicy
                    DROP FILTER PREDICATE ON dbo.template_schedule_expectations;
                ALTER SECURITY POLICY dbo.TenantIsolationPolicy
                    DROP BLOCK PREDICATE ON dbo.template_schedule_expectations AFTER INSERT;
                ALTER SECURITY POLICY dbo.TenantIsolationPolicy
                    DROP BLOCK PREDICATE ON dbo.template_schedule_expectations AFTER UPDATE;
                DROP TABLE dbo.template_schedule_expectations;
                """,
                "table set does not match"),
            (
                "extra table",
                "CREATE TABLE dbo.extra_object (id int NOT NULL PRIMARY KEY);",
                "table set does not match"),
            (
                "extra table in another schema",
                """
                EXEC(N'CREATE SCHEMA extra_schema;');
                EXEC(N'CREATE TABLE extra_schema.extra_object (id int NOT NULL);');
                """,
                "table set does not match"),
            (
                "missing default constraint",
                """
                DECLARE @constraintName sysname = (
                    SELECT dc.name
                    FROM sys.default_constraints AS dc
                    JOIN sys.columns AS c
                        ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
                    WHERE dc.parent_object_id = OBJECT_ID(N'dbo.organizations') AND c.name = N'row_version');
                DECLARE @sql nvarchar(max) = N'ALTER TABLE dbo.organizations DROP CONSTRAINT '
                    + QUOTENAME(@constraintName) + N';';
                EXEC sp_executesql @sql;
                """,
                "default constraint is missing or changed"),
            (
                "changed default constraint",
                """
                DECLARE @constraintName sysname = (
                    SELECT dc.name
                    FROM sys.default_constraints AS dc
                    JOIN sys.columns AS c
                        ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
                    WHERE dc.parent_object_id = OBJECT_ID(N'dbo.organizations') AND c.name = N'row_version');
                DECLARE @sql nvarchar(max) = N'ALTER TABLE dbo.organizations DROP CONSTRAINT '
                    + QUOTENAME(@constraintName) + N';';
                EXEC sp_executesql @sql;
                ALTER TABLE dbo.organizations ADD CONSTRAINT DF_organizations_row_version_changed
                    DEFAULT (2) FOR row_version;
                """,
                "default constraint is missing or changed"),
            (
                "extra default constraint",
                "ALTER TABLE dbo.organizations ADD CONSTRAINT DF_organizations_display_name_default DEFAULT (N'x') FOR display_name;",
                "default constraint set does not match"),
            (
                "changed column collation",
                """
                ALTER TABLE dbo.organizations DROP CONSTRAINT ck_organizations_2;
                DECLARE @type nvarchar(100) = (
                    SELECT ty.name + CASE
                        WHEN ty.name IN (N'nvarchar', N'nchar') AND c.max_length = -1 THEN N'(max)'
                        WHEN ty.name IN (N'nvarchar', N'nchar') THEN N'(' + CAST(c.max_length / 2 AS nvarchar(10)) + N')'
                        WHEN ty.name IN (N'varchar', N'char') AND c.max_length = -1 THEN N'(max)'
                        WHEN ty.name IN (N'varchar', N'char') THEN N'(' + CAST(c.max_length AS nvarchar(10)) + N')'
                        ELSE N''
                    END
                    FROM sys.columns AS c
                    JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
                    WHERE c.object_id = OBJECT_ID(N'dbo.organizations') AND c.name = N'display_name');
                DECLARE @sql nvarchar(max) = N'ALTER TABLE dbo.organizations ALTER COLUMN display_name '
                    + @type + N' COLLATE Latin1_General_BIN2 NOT NULL;';
                EXEC sp_executesql @sql;
                """,
                "column collation is missing or changed"),
            (
                "changed index sort order",
                """
                DROP INDEX organization_templates_visibility ON dbo.organization_templates;
                CREATE INDEX organization_templates_visibility
                    ON dbo.organization_templates(visibility DESC, status);
                """,
                "required index is missing or changed"),
            (
                "changed index included columns",
                """
                DROP INDEX organization_templates_visibility ON dbo.organization_templates;
                CREATE INDEX organization_templates_visibility
                    ON dbo.organization_templates(visibility, status) INCLUDE (name);
                """,
                "required index is missing or changed"),
            (
                "changed foreign key update action",
                """
                DECLARE @constraintName sysname = (
                    SELECT fk.name
                    FROM sys.foreign_keys AS fk
                    JOIN sys.foreign_key_columns AS fkc ON fkc.constraint_object_id = fk.object_id
                    JOIN sys.columns AS pc
                        ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
                    WHERE fk.parent_object_id = OBJECT_ID(N'dbo.organization_templates')
                      AND pc.name = N'owner_organization_id');
                DECLARE @dropSql nvarchar(max) = N'ALTER TABLE dbo.organization_templates DROP CONSTRAINT '
                    + QUOTENAME(@constraintName) + N';';
                EXEC sp_executesql @dropSql;
                DECLARE @addSql nvarchar(max) = N'ALTER TABLE dbo.organization_templates ADD CONSTRAINT '
                    + QUOTENAME(@constraintName)
                    + N' FOREIGN KEY (owner_organization_id) REFERENCES dbo.organizations(organization_id)'
                    + N' ON DELETE NO ACTION ON UPDATE CASCADE;';
                EXEC sp_executesql @addSql;
                """,
                "required foreign key is missing or changed"),
            (
                "changed column type",
                """
                ALTER TABLE dbo.organizations DROP CONSTRAINT ck_organizations_2;
                ALTER TABLE dbo.organizations ALTER COLUMN display_name nvarchar(100) NOT NULL;
                """,
                "column type is missing or changed"),
            (
                "extra index",
                "CREATE INDEX ix_extra ON dbo.organizations(status);",
                "index set does not match"),
            (
                "missing alternate key",
                """
                DECLARE @constraintName sysname = (
                    SELECT kc.name
                    FROM sys.key_constraints AS kc
                    WHERE kc.parent_object_id = OBJECT_ID(N'dbo.organization_sync_outbox')
                      AND kc.type = 'UQ');
                DECLARE @dropSql nvarchar(max) = N'ALTER TABLE dbo.organization_sync_outbox DROP CONSTRAINT '
                    + QUOTENAME(@constraintName) + N';';
                EXEC sp_executesql @dropSql;
                DECLARE @indexSql nvarchar(max) = N'CREATE UNIQUE INDEX ' + QUOTENAME(@constraintName)
                    + N' ON dbo.organization_sync_outbox(outbox_id) WHERE state = N''processed'';';
                EXEC sp_executesql @indexSql;
                """,
                "required unique key is missing or changed"),
            (
                "missing foreign key",
                """
                DECLARE @constraintName sysname = (
                    SELECT TOP (1) fk.name
                    FROM sys.foreign_keys AS fk
                    WHERE fk.parent_object_id = OBJECT_ID(N'dbo.organization_templates')
                    ORDER BY fk.name);
                DECLARE @dropSql nvarchar(max) = N'ALTER TABLE dbo.organization_templates DROP CONSTRAINT '
                    + QUOTENAME(@constraintName) + N';';
                EXEC sp_executesql @dropSql;
                """,
                "required foreign key is missing or changed"),
            (
                "changed filtered index",
                """
                DROP INDEX organization_relationships_active_unique ON dbo.organization_relationships;
                CREATE UNIQUE INDEX organization_relationships_active_unique
                    ON dbo.organization_relationships(organization_id, target_organization_id, relationship_type)
                    WHERE status = N'ended';
                """,
                "required index is missing or changed"),
            (
                "changed check constraint",
                """
                ALTER TABLE dbo.organizations DROP CONSTRAINT ck_organizations_6;
                ALTER TABLE dbo.organizations ADD CONSTRAINT ck_organizations_6
                    CHECK (status IN (N'active', N'disabled'));
                """,
                "required check constraint is missing or changed"),
            (
                "missing trigger",
                "DROP TRIGGER dbo.trg_template_job_definition_duties_draft_delete;",
                "trigger set does not match"),
            (
                "changed trigger",
                """
                CREATE OR ALTER TRIGGER dbo.trg_template_job_definition_duties_draft_delete
                ON dbo.template_job_definition_duties
                AFTER DELETE
                AS
                BEGIN
                    SET NOCOUNT ON;
                END;
                """,
                "required trigger is missing or changed"),
            (
                "extra trigger",
                """
                CREATE TRIGGER dbo.trg_extra
                ON dbo.organization_templates
                AFTER INSERT
                AS
                BEGIN
                    SET NOCOUNT ON;
                END;
                """,
                "trigger set does not match"),
            (
                "extra RLS predicate",
                """
                ALTER SECURITY POLICY dbo.TenantIsolationPolicy
                    ADD BLOCK PREDICATE dbo.fn_cronusflow_tenant_predicate([organization_id])
                    ON dbo.organizations BEFORE DELETE;
                """,
                "tenant isolation policy predicate"),
            (
                "missing RLS predicate on template table",
                """
                ALTER SECURITY POLICY dbo.TenantIsolationPolicy
                    DROP FILTER PREDICATE ON dbo.template_job_definitions;
                ALTER SECURITY POLICY dbo.TenantIsolationPolicy
                    DROP BLOCK PREDICATE ON dbo.template_job_definitions AFTER INSERT;
                ALTER SECURITY POLICY dbo.TenantIsolationPolicy
                    DROP BLOCK PREDICATE ON dbo.template_job_definitions AFTER UPDATE;
                """,
                "tenant isolation policy predicate set does not match"),
            (
                "changed RLS predicate function",
                """
                DROP SECURITY POLICY dbo.TenantIsolationPolicy;
                EXEC(N'CREATE OR ALTER FUNCTION dbo.fn_cronusflow_tenant_predicate
                    (@organization_id nvarchar(450))
                RETURNS TABLE
                WITH SCHEMABINDING
                AS
                RETURN (
                    SELECT 1 AS [allowed]
                    WHERE @organization_id IS NOT NULL
                );');
                """,
                "schema-bound tenant predicate function is missing or changed"),
            (
                "disabled RLS policy",
                "ALTER SECURITY POLICY dbo.TenantIsolationPolicy WITH (STATE = OFF);",
                "security policy is missing or disabled"),
        };

        foreach (var item in cases)
        {
            await using var scope = await CreateInitializedScopeAsync();
            await using var connection = await OpenAsync(scope);
            await ExecuteAsync(connection, item.MutationSql);

            var validation = await OrganizationSqlServerModuleDatabase.ValidateCurrentSchemaAsync(
                scope.Options,
                CancellationToken.None);
            Assert.False(validation.Valid, $"{item.Name} should fail schema validation.");
            Assert.Contains(item.ExpectedReason, validation.Reason ?? string.Empty, StringComparison.Ordinal);

            var exception = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
                OrganizationSqlServerModuleDatabase.InitializeAsync(scope.Options, CancellationToken.None));
            Assert.Equal("schema_invalid", exception.Code);
        }
    }

    [OrganizationSqlServerFact]
    public async Task Concurrent_initialization_is_serialized_and_follows_the_lock_timeout()
    {
        await using var scope = await OrganizationSqlServerTestScope.CreateAsync();

        var results = await Task.WhenAll(
            OrganizationSqlServerModuleDatabase.InitializeAsync(scope.Options, CancellationToken.None),
            OrganizationSqlServerModuleDatabase.InitializeAsync(scope.Options, CancellationToken.None));
        Assert.Equal(1, results.Count(item => item.Kind == CronusFlowSchemaInitializationKind.Created));
        Assert.Equal(1, results.Count(item => item.Kind == CronusFlowSchemaInitializationKind.Current));

        var validation = await OrganizationSqlServerModuleDatabase.ValidateCurrentSchemaAsync(
            scope.Options,
            CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);

        await using (var lockedScope = await OrganizationSqlServerTestScope.CreateAsync())
        await using (var lockConnection = await OpenAsync(lockedScope))
        {
            var lockResult = await ScalarIntAsync(
                lockConnection,
                """
                DECLARE @result int;
                EXEC @result = sp_getapplock
                    @Resource = @resource,
                    @LockMode = 'Exclusive',
                    @LockOwner = 'Session',
                    @LockTimeout = 0;
                SELECT @result;
                """,
                ("@resource", OrganizationSqlServerSchemaRunner.LockResource));
            Assert.True(lockResult >= 0, $"Could not acquire the test lock (result {lockResult}).");

            var exception = await Assert.ThrowsAsync<CronusFlowSchemaException>(() =>
                OrganizationSqlServerModuleDatabase.InitializeAsync(
                    lockedScope.Options,
                    CancellationToken.None));
            Assert.Equal("schema_lock_busy", exception.Code);
            Assert.Equal(
                0,
                await ScalarIntAsync(
                    lockConnection,
                    "SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0;"));
        }
    }

    internal static async Task<OrganizationSqlServerTestScope> CreateInitializedScopeAsync()
    {
        var scope = await OrganizationSqlServerTestScope.CreateAsync();
        var result = await OrganizationSqlServerModuleDatabase.InitializeAsync(
            scope.Options,
            CancellationToken.None);
        Assert.Equal(CronusFlowSchemaInitializationKind.Created, result.Kind);
        return scope;
    }

    internal static async Task<SqlConnection> OpenAsync(OrganizationSqlServerTestScope scope)
    {
        var connection = new SqlConnection(scope.Options.CreateConnectionString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, "SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON;");
        return connection;
    }

    internal static async Task<int> ExecuteAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<SqlException> ExpectErrorAsync(
        SqlConnection connection,
        string sql,
        int number,
        params (string Name, object? Value)[] parameters)
    {
        var exception = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(connection, sql, parameters));
        Assert.Equal(number, exception.Number);
        return exception;
    }

    internal static async Task ExpectUniqueViolationAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        var exception = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(connection, sql, parameters));
        Assert.Contains(exception.Number, new[] { 2601, 2627 });
    }

    internal static async Task<int> ScalarIntAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt32(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<string> ScalarStringAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync();
        return Convert.ToString(result, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    internal static Task SetTenantContextAsync(SqlConnection connection, string? organizationId) =>
        ExecuteAsync(
            connection,
            "EXEC sp_set_session_context @key = N'organization_id', @value = @value;",
            ("@value", organizationId));

    private static Task InsertOrganizationAsync(SqlConnection connection, string organizationId) =>
        ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organizations
                (organization_id, display_name, legal_name, description, organization_kind,
                 status, timezone, default_locale, created_at, updated_at, row_version)
            VALUES
                (@organizationId, N'Organization', NULL, NULL, N'company',
                 N'active', NULL, NULL, @timestamp, @timestamp, 1);
            """,
            ("@organizationId", organizationId),
            ("@timestamp", Timestamp));

    private static Task<int> CountOrganizationsAsync(SqlConnection connection) =>
        ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.organizations;");

    private static Task InsertUnitAsync(SqlConnection connection, string organizationId, string unitId)
    {
        var name = $"Unit {unitId}";
        return ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_units
                (unit_id, organization_id, parent_unit_id, unit_type, name, name_normalized,
                 code, description, status, effective_from, effective_to, source_template_version_id,
                 source_template_element_key, created_at, updated_at, row_version)
            VALUES
                (@unitId, @organizationId, NULL, N'department', @name, @normalizedName,
                 NULL, NULL, N'active', N'2026-01-01', NULL, NULL,
                 NULL, @timestamp, @timestamp, 1);
            """,
            ("@unitId", unitId),
            ("@organizationId", organizationId),
            ("@name", name),
            ("@normalizedName", name.ToLowerInvariant()),
            ("@timestamp", Timestamp));
    }

    private static Task InsertTemplateAsync(
        SqlConnection connection,
        string templateId,
        string? ownerOrganizationId,
        string key,
        string visibility) =>
        ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, organization_id, [key], name, description, visibility, status,
                 latest_published_version_no, created_at, updated_at, row_version)
            VALUES
                (@templateId, @owner, @organizationId, @key, N'Template', NULL, @visibility, N'active',
                 0, @timestamp, @timestamp, 1);
            """,
            ("@templateId", templateId),
            ("@owner", ownerOrganizationId),
            ("@organizationId", ownerOrganizationId ?? PlatformOrganizationId),
            ("@key", key),
            ("@visibility", visibility),
            ("@timestamp", Timestamp));

    private static async Task InsertRoleAsync(SqlConnection connection, string organizationId, string roleId)
    {
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organizational_roles
                (org_role_id, organization_id, code, name, description, scope_kind, status,
                 source_template_version_id, source_template_element_key, created_at, updated_at,
                 row_version)
            VALUES
                (@roleId, @organizationId, N'role_idx', N'Role Index', NULL, N'organization',
                 N'active', NULL, NULL, @timestamp, @timestamp, 1);
            """,
            ("@roleId", roleId),
            ("@organizationId", organizationId),
            ("@timestamp", Timestamp));
    }

    private static Task InsertRoleAssignmentAsync(
        SqlConnection connection,
        string organizationId,
        string roleId,
        string assignmentId,
        string holderKind,
        string? humanMemberId,
        string? agentId,
        string status) =>
        ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organizational_role_assignments
                (assignment_id, organization_id, org_role_id, holder_kind, human_member_id, agent_id,
                 scope_kind, scope_unit_id, effective_from, effective_to, status,
                 assigned_by_principal_id, notes, created_at, updated_at, row_version)
            VALUES
                (@assignmentId, @organizationId, @roleId, @holderKind, @humanMemberId, @agentId,
                 N'organization', NULL, N'2026-01-01', NULL, @status,
                 N'principal_assign', NULL, @timestamp, @timestamp, 1);
            """,
            ("@assignmentId", assignmentId),
            ("@organizationId", organizationId),
            ("@roleId", roleId),
            ("@holderKind", holderKind),
            ("@humanMemberId", humanMemberId),
            ("@agentId", agentId),
            ("@status", status),
            ("@timestamp", Timestamp));

    private static Task SeedTemplateAndVersionAsync(
        SqlConnection connection,
        string ownerOrganizationId,
        string templateId,
        string versionId,
        bool published) =>
        ExecuteAsync(
            connection,
            published
                ? """
                  INSERT INTO dbo.organization_templates
                      (template_id, owner_organization_id, organization_id, [key], name, description, visibility, status,
                       latest_published_version_no, created_at, updated_at, row_version)
                  VALUES
                      (@templateId, @owner, @owner, @key, N'Published Template', NULL, N'private', N'active',
                       1, @timestamp, @timestamp, 1);
                  INSERT INTO dbo.organization_template_versions
                      (template_version_id, organization_id, template_id, version_no, status, changelog, content_hash,
                       published_at, published_by_principal_id, created_at, row_version)
                  VALUES
                      (@versionId, @owner, @templateId, 1, N'published', NULL, @hash,
                       @publishedAt, N'principal_publish', @timestamp, 1);
                  """
                : """
                  INSERT INTO dbo.organization_templates
                      (template_id, owner_organization_id, organization_id, [key], name, description, visibility, status,
                       latest_published_version_no, created_at, updated_at, row_version)
                  VALUES
                      (@templateId, @owner, @owner, @key, N'Draft Template', NULL, N'private', N'active',
                       0, @timestamp, @timestamp, 1);
                  INSERT INTO dbo.organization_template_versions
                      (template_version_id, organization_id, template_id, version_no, status, changelog, content_hash,
                       published_at, published_by_principal_id, created_at, row_version)
                  VALUES
                      (@versionId, @owner, @templateId, 1, N'draft', NULL, NULL,
                       NULL, NULL, @timestamp, 1);
                  """,
            ("@owner", ownerOrganizationId),
            ("@templateId", templateId),
            ("@versionId", versionId),
            ("@key", $"key-{templateId}"),
            ("@hash", ContentHash),
            ("@publishedAt", PublishedTimestamp),
            ("@timestamp", Timestamp));

    private static Task SeedDraftTemplateGraphAsync(SqlConnection connection) =>
        ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, organization_id, [key], name, description, visibility, status,
                 latest_published_version_no, created_at, updated_at, row_version)
            VALUES
                (@templateId, NULL, @org, N'key-trigger', N'Trigger Template', NULL, N'platform', N'active',
                 0, @timestamp, @timestamp, 1);

            INSERT INTO dbo.organization_template_versions
                (template_version_id, organization_id, template_id, version_no, status, changelog, content_hash,
                 published_at, published_by_principal_id, created_at, row_version)
            VALUES
                (@versionId, @org, @templateId, 1, N'draft', NULL, NULL,
                 NULL, NULL, @timestamp, 1);

            INSERT INTO dbo.template_job_definitions
                (template_job_def_id, template_version_id, organization_id, element_key, title, level, summary, qualifications)
            VALUES
                (N'job_main', @versionId, @org, N'job-main', N'Job Main', NULL, NULL, NULL),
                (N'job_leaf', @versionId, @org, N'job-leaf', N'Job Leaf', NULL, NULL, NULL);

            INSERT INTO dbo.template_unit_definitions
                (template_unit_def_id, template_version_id, organization_id, parent_template_unit_def_id, element_key,
                 name, unit_type, sort_order, is_required)
            VALUES
                (N'unit_main', @versionId, @org, NULL, N'unit-main', N'Unit Main', N'department', 0, 0),
                (N'unit_leaf', @versionId, @org, NULL, N'unit-leaf', N'Unit Leaf', N'department', 1, 0);

            INSERT INTO dbo.template_role_definitions
                (template_role_def_id, template_version_id, organization_id, element_key, name, scope_kind, description)
            VALUES
                (N'role_main', @versionId, @org, N'role-main', N'Role Main', N'unit', NULL),
                (N'role_leaf', @versionId, @org, N'role-leaf', N'Role Leaf', N'unit', NULL);

            INSERT INTO dbo.template_responsibility_definitions
                (template_responsibility_def_id, template_version_id, organization_id, element_key, title, description, category)
            VALUES
                (N'resp_main', @versionId, @org, N'resp-main', N'Resp Main', NULL, N'operational'),
                (N'resp_leaf', @versionId, @org, N'resp-leaf', N'Resp Leaf', NULL, N'operational');

            INSERT INTO dbo.template_position_definitions
                (template_position_def_id, template_version_id, organization_id, template_unit_def_id, template_job_def_id,
                 element_key, title_override, headcount, reports_to_template_position_def_id, is_required)
            VALUES
                (N'pos_main', @versionId, @org, N'unit_main', N'job_main',
                 N'pos-main', NULL, 1, NULL, 0),
                (N'pos_leaf', @versionId, @org, N'unit_main', N'job_main',
                 N'pos-leaf', NULL, 1, NULL, 0);

            INSERT INTO dbo.template_job_definition_duties
                (template_job_def_id, template_version_id, organization_id, sort_order, description)
            VALUES
                (N'job_main', @versionId, @org, 0, N'Duty Main');

            INSERT INTO dbo.template_position_responsibilities
                (template_version_id, organization_id, template_position_def_id, template_responsibility_def_id)
            VALUES
                (@versionId, @org, N'pos_main', N'resp_main');

            INSERT INTO dbo.template_role_responsibilities
                (template_version_id, organization_id, template_role_def_id, template_responsibility_def_id)
            VALUES
                (@versionId, @org, N'role_main', N'resp_main');

            INSERT INTO dbo.template_unit_responsibilities
                (template_version_id, organization_id, template_unit_def_id, template_responsibility_def_id)
            VALUES
                (@versionId, @org, N'unit_main', N'resp_main');

            INSERT INTO dbo.template_role_authorities
                (template_role_def_id, template_version_id, organization_id, authority_code, constraint_json)
            VALUES
                (N'role_main', @versionId, @org, N'authority-main', NULL);

            INSERT INTO dbo.template_policy_associations
                (association_id, template_version_id, organization_id, policy_key, target_template_unit_def_id,
                 target_template_role_def_id)
            VALUES
                (N'assoc_policy', @versionId, @org, N'policy-main', NULL, NULL);

            INSERT INTO dbo.template_workflow_associations
                (association_id, template_version_id, organization_id, workflow_package_key, target_template_unit_def_id,
                 target_template_position_def_id, target_template_role_def_id)
            VALUES
                (N'assoc_workflow', @versionId, @org, N'package-main', NULL, NULL, NULL);

            INSERT INTO dbo.template_schedule_expectations
                (expectation_id, template_version_id, organization_id, target_template_unit_def_id,
                 target_template_position_def_id, target_template_role_def_id, schedule_kind, cadence,
                 description, reporting_expectation)
            VALUES
                (N'schedule_main', @versionId, @org, NULL, NULL, NULL, N'monthly', N'monthly', NULL, NULL);

            INSERT INTO dbo.template_workforce_requirements
                (requirement_id, template_version_id, organization_id, target_template_position_def_id, holder_kind,
                 min_count, max_count, capability_or_qualification)
            VALUES
                (N'req_main', @versionId, @org, N'pos_main', N'human', 0, NULL, NULL);
            """,
            ("@templateId", DraftTemplateId),
            ("@versionId", DraftVersionId),
            ("@org", PlatformOrganizationId),
            ("@timestamp", Timestamp));

    private static Task PublishVersionAsync(SqlConnection connection) =>
        ExecuteAsync(
            connection,
            """
            UPDATE dbo.organization_template_versions
            SET status = N'published',
                content_hash = @hash,
                published_at = @publishedAt,
                published_by_principal_id = N'principal_publish'
            WHERE template_version_id = @versionId;
            """,
            ("@hash", ContentHash),
            ("@publishedAt", PublishedTimestamp),
            ("@versionId", DraftVersionId));

    private static IReadOnlyList<TemplateChildTriggerCase> TemplateChildTriggerCases() =>
    [
        new(
            "template_job_definition_duties",
            """
            INSERT INTO dbo.template_job_definition_duties
                (template_job_def_id, template_version_id, organization_id, sort_order, description)
            VALUES (N'job_main', @versionId, @org, 1, N'Extra duty');
            """,
            """
            UPDATE dbo.template_job_definition_duties
            SET description = description
            WHERE template_job_def_id = N'job_main' AND sort_order = 0;
            """,
            """
            DELETE FROM dbo.template_job_definition_duties
            WHERE template_job_def_id = N'job_main' AND sort_order = 0;
            """),
        new(
            "template_job_definitions",
            """
            INSERT INTO dbo.template_job_definitions
                (template_job_def_id, template_version_id, organization_id, element_key, title, level, summary, qualifications)
            VALUES (N'job_extra', @versionId, @org, N'job-extra', N'Job Extra', NULL, NULL, NULL);
            """,
            "UPDATE dbo.template_job_definitions SET title = title WHERE template_job_def_id = N'job_leaf';",
            "DELETE FROM dbo.template_job_definitions WHERE template_job_def_id = N'job_leaf';"),
        new(
            "template_policy_associations",
            """
            INSERT INTO dbo.template_policy_associations
                (association_id, template_version_id, organization_id, policy_key, target_template_unit_def_id,
                 target_template_role_def_id)
            VALUES (N'assoc_policy_extra', @versionId, @org, N'policy-extra', NULL, NULL);
            """,
            """
            UPDATE dbo.template_policy_associations
            SET policy_key = policy_key
            WHERE association_id = N'assoc_policy';
            """,
            "DELETE FROM dbo.template_policy_associations WHERE association_id = N'assoc_policy';"),
        new(
            "template_position_definitions",
            """
            INSERT INTO dbo.template_position_definitions
                (template_position_def_id, template_version_id, organization_id, template_unit_def_id, template_job_def_id,
                 element_key, title_override, headcount, reports_to_template_position_def_id, is_required)
            VALUES (N'pos_extra', @versionId, @org, N'unit_main', N'job_main',
                    N'pos-extra', NULL, 1, NULL, 0);
            """,
            """
            UPDATE dbo.template_position_definitions
            SET headcount = headcount
            WHERE template_position_def_id = N'pos_leaf';
            """,
            "DELETE FROM dbo.template_position_definitions WHERE template_position_def_id = N'pos_leaf';"),
        new(
            "template_position_responsibilities",
            """
            INSERT INTO dbo.template_position_responsibilities
                (template_version_id, organization_id, template_position_def_id, template_responsibility_def_id)
            VALUES (@versionId, @org, N'pos_leaf', N'resp_leaf');
            """,
            """
            UPDATE dbo.template_position_responsibilities
            SET template_responsibility_def_id = template_responsibility_def_id
            WHERE template_version_id = @versionId
              AND template_position_def_id = N'pos_main'
              AND template_responsibility_def_id = N'resp_main';
            """,
            """
            DELETE FROM dbo.template_position_responsibilities
            WHERE template_version_id = @versionId
              AND template_position_def_id = N'pos_main'
              AND template_responsibility_def_id = N'resp_main';
            """),
        new(
            "template_responsibility_definitions",
            """
            INSERT INTO dbo.template_responsibility_definitions
                (template_responsibility_def_id, template_version_id, organization_id, element_key, title, description, category)
            VALUES (N'resp_extra', @versionId, @org, N'resp-extra', N'Resp Extra', NULL, N'operational');
            """,
            "UPDATE dbo.template_responsibility_definitions SET title = title WHERE template_responsibility_def_id = N'resp_leaf';",
            "DELETE FROM dbo.template_responsibility_definitions WHERE template_responsibility_def_id = N'resp_leaf';"),
        new(
            "template_role_authorities",
            """
            INSERT INTO dbo.template_role_authorities
                (template_role_def_id, template_version_id, organization_id, authority_code, constraint_json)
            VALUES (N'role_leaf', @versionId, @org, N'authority-extra', NULL);
            """,
            """
            UPDATE dbo.template_role_authorities
            SET authority_code = authority_code
            WHERE template_role_def_id = N'role_main' AND authority_code = N'authority-main';
            """,
            """
            DELETE FROM dbo.template_role_authorities
            WHERE template_role_def_id = N'role_main' AND authority_code = N'authority-main';
            """),
        new(
            "template_role_definitions",
            """
            INSERT INTO dbo.template_role_definitions
                (template_role_def_id, template_version_id, organization_id, element_key, name, scope_kind, description)
            VALUES (N'role_extra', @versionId, @org, N'role-extra', N'Role Extra', N'unit', NULL);
            """,
            "UPDATE dbo.template_role_definitions SET name = name WHERE template_role_def_id = N'role_leaf';",
            "DELETE FROM dbo.template_role_definitions WHERE template_role_def_id = N'role_leaf';"),
        new(
            "template_role_responsibilities",
            """
            INSERT INTO dbo.template_role_responsibilities
                (template_version_id, organization_id, template_role_def_id, template_responsibility_def_id)
            VALUES (@versionId, @org, N'role_leaf', N'resp_leaf');
            """,
            """
            UPDATE dbo.template_role_responsibilities
            SET template_responsibility_def_id = template_responsibility_def_id
            WHERE template_version_id = @versionId
              AND template_role_def_id = N'role_main'
              AND template_responsibility_def_id = N'resp_main';
            """,
            """
            DELETE FROM dbo.template_role_responsibilities
            WHERE template_version_id = @versionId
              AND template_role_def_id = N'role_main'
              AND template_responsibility_def_id = N'resp_main';
            """),
        new(
            "template_schedule_expectations",
            """
            INSERT INTO dbo.template_schedule_expectations
                (expectation_id, template_version_id, organization_id, target_template_unit_def_id,
                 target_template_position_def_id, target_template_role_def_id, schedule_kind, cadence,
                 description, reporting_expectation)
            VALUES (N'schedule_extra', @versionId, @org, NULL, NULL, NULL, N'monthly', N'monthly', NULL, NULL);
            """,
            """
            UPDATE dbo.template_schedule_expectations
            SET cadence = cadence
            WHERE expectation_id = N'schedule_main';
            """,
            "DELETE FROM dbo.template_schedule_expectations WHERE expectation_id = N'schedule_main';"),
        new(
            "template_unit_definitions",
            """
            INSERT INTO dbo.template_unit_definitions
                (template_unit_def_id, template_version_id, organization_id, parent_template_unit_def_id, element_key,
                 name, unit_type, sort_order, is_required)
            VALUES (N'unit_extra', @versionId, @org, NULL, N'unit-extra', N'Unit Extra', N'department', 2, 0);
            """,
            "UPDATE dbo.template_unit_definitions SET name = name WHERE template_unit_def_id = N'unit_leaf';",
            "DELETE FROM dbo.template_unit_definitions WHERE template_unit_def_id = N'unit_leaf';"),
        new(
            "template_unit_responsibilities",
            """
            INSERT INTO dbo.template_unit_responsibilities
                (template_version_id, organization_id, template_unit_def_id, template_responsibility_def_id)
            VALUES (@versionId, @org, N'unit_leaf', N'resp_leaf');
            """,
            """
            UPDATE dbo.template_unit_responsibilities
            SET template_responsibility_def_id = template_responsibility_def_id
            WHERE template_version_id = @versionId
              AND template_unit_def_id = N'unit_main'
              AND template_responsibility_def_id = N'resp_main';
            """,
            """
            DELETE FROM dbo.template_unit_responsibilities
            WHERE template_version_id = @versionId
              AND template_unit_def_id = N'unit_main'
              AND template_responsibility_def_id = N'resp_main';
            """),
        new(
            "template_workflow_associations",
            """
            INSERT INTO dbo.template_workflow_associations
                (association_id, template_version_id, organization_id, workflow_package_key, target_template_unit_def_id,
                 target_template_position_def_id, target_template_role_def_id)
            VALUES (N'assoc_workflow_extra', @versionId, @org, N'package-extra', NULL, NULL, NULL);
            """,
            """
            UPDATE dbo.template_workflow_associations
            SET workflow_package_key = workflow_package_key
            WHERE association_id = N'assoc_workflow';
            """,
            "DELETE FROM dbo.template_workflow_associations WHERE association_id = N'assoc_workflow';"),
        new(
            "template_workforce_requirements",
            """
            INSERT INTO dbo.template_workforce_requirements
                (requirement_id, template_version_id, organization_id, target_template_position_def_id, holder_kind,
                 min_count, max_count, capability_or_qualification)
            VALUES (N'req_extra', @versionId, @org, N'pos_main', N'human', 0, NULL, NULL);
            """,
            """
            UPDATE dbo.template_workforce_requirements
            SET min_count = min_count
            WHERE requirement_id = N'req_main';
            """,
            """
            DELETE FROM dbo.template_workforce_requirements
            WHERE template_version_id = @versionId AND requirement_id = N'req_main';
            """),
    ];

    private sealed record TemplateChildTriggerCase(
        string Table,
        string InsertSql,
        string UpdateSql,
        string DeleteSql);
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class OrganizationSqlServerFactAttribute : FactAttribute
{
    public OrganizationSqlServerFactAttribute()
    {
        if (OrganizationSqlServerTestSettings.TryCreate() is null)
        {
            Skip = "Set CRONUSFLOW_TEST_SQLSERVER_HOST, _USERNAME and _PASSWORD (and optional _PORT, _DATABASE) to run the Organization SQL Server checks.";
        }
    }
}

internal sealed record OrganizationSqlServerTestSettings(
    string Host,
    int Port,
    string Username,
    string Password,
    string DatabasePrefix)
{
    public const string Prefix = "CRONUSFLOW_TEST_SQLSERVER";

    public static OrganizationSqlServerTestSettings? TryCreate()
    {
        var host = Environment.GetEnvironmentVariable(Prefix + "_HOST");
        var username = Environment.GetEnvironmentVariable(Prefix + "_USERNAME");
        var password = Environment.GetEnvironmentVariable(Prefix + "_PASSWORD");
        if (string.IsNullOrWhiteSpace(host)
            || string.IsNullOrWhiteSpace(username)
            || string.IsNullOrEmpty(password))
        {
            return null;
        }

        var portText = Environment.GetEnvironmentVariable(Prefix + "_PORT");
        var port = 1433;
        if (!string.IsNullOrWhiteSpace(portText)
            && (!int.TryParse(portText, out port) || port is < 1 or > 65535))
        {
            return null;
        }

        var database = Environment.GetEnvironmentVariable(Prefix + "_DATABASE");
        var databasePrefix = string.IsNullOrWhiteSpace(database)
            ? "CronusFlowOrganizationTest"
            : database.Trim();
        if (databasePrefix.Length > 80 || databasePrefix.Any(char.IsControl))
        {
            return null;
        }

        return new OrganizationSqlServerTestSettings(
            host.Trim(),
            port,
            username.Trim(),
            password,
            databasePrefix);
    }

    public OrganizationSqlServerOptions OptionsFor(string database) =>
        new(
            Host,
            Port,
            database,
            Username,
            Password,
            encrypt: true,
            trustServerCertificate: true);
}

internal sealed class OrganizationSqlServerTestScope : IAsyncDisposable
{
    private readonly OrganizationSqlServerTestSettings _settings;
    private readonly string _database;
    private readonly List<string> _logins = [];
    private bool _disposed;

    private OrganizationSqlServerTestScope(
        OrganizationSqlServerTestSettings settings,
        string database)
    {
        _settings = settings;
        _database = database;
        Options = settings.OptionsFor(database);
    }

    public OrganizationSqlServerOptions Options { get; }

    public static async Task<OrganizationSqlServerTestScope> CreateAsync()
    {
        var settings = OrganizationSqlServerTestSettings.TryCreate()
            ?? throw new InvalidOperationException("SQL Server test settings are not configured.");
        var database = $"{settings.DatabasePrefix}_{Guid.NewGuid():N}"[..Math.Min(
            80,
            settings.DatabasePrefix.Length + 33)];
        await using var connection = new SqlConnection(settings.OptionsFor("master").CreateConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE [{database}];";
        await command.ExecuteNonQueryAsync();
        return new OrganizationSqlServerTestScope(settings, database);
    }

    public async Task<OrganizationSqlServerOptions> CreateRoleLoginAsync(string roleName)
    {
        var login = $"sf1317_{Guid.NewGuid():N}";
        var password = $"CronusFlow_1317!{Guid.NewGuid():N}aa";
        await using (var master = new SqlConnection(_settings.OptionsFor("master").CreateConnectionString()))
        {
            await master.OpenAsync();
            await using var command = master.CreateCommand();
            command.CommandText =
                $"CREATE LOGIN [{login}] WITH PASSWORD = N'{password}', CHECK_POLICY = OFF, CHECK_EXPIRATION = OFF;";
            await command.ExecuteNonQueryAsync();
        }

        _logins.Add(login);
        await using (var database = new SqlConnection(Options.CreateConnectionString()))
        {
            await database.OpenAsync();
            await using var command = database.CreateCommand();
            command.CommandText =
                $"""
                CREATE USER [{login}] FOR LOGIN [{login}];
                ALTER ROLE [{roleName}] ADD MEMBER [{login}];
                """;
            await command.ExecuteNonQueryAsync();
        }

        return new OrganizationSqlServerOptions(
            _settings.Host,
            _settings.Port,
            _database,
            login,
            password,
            encrypt: true,
            trustServerCertificate: true);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            await using var connection = new SqlConnection(_settings.OptionsFor("master").CreateConnectionString());
            await connection.OpenAsync();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    $"""
                    IF DB_ID(N'{_database}') IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{_database}];
                    END
                    """;
                await command.ExecuteNonQueryAsync();
            }

            foreach (var login in _logins)
            {
                await using var dropLogin = connection.CreateCommand();
                dropLogin.CommandText =
                    $"IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN [{login}];";
                await dropLogin.ExecuteNonQueryAsync();
            }
        }
        catch (SqlException)
        {
        }
    }
}
