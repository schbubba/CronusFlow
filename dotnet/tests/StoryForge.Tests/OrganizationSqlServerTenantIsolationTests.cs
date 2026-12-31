using Microsoft.Data.SqlClient;
using StoryForge.Data;
using StoryForge.Organization.Data.SqlServer;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationSqlServerTestsTenantIsolation
{
    private const string Timestamp = "2026-01-01T00:00:00.0000000+00:00";
    private const string OrgA = "org_tenant_alpha";
    private const string OrgB = "org_tenant_beta";
    private const string PlatformOrganizationId =
        OrganizationSqlServerSchemaObjects.PlatformOrganizationId;
    private const string PlatformRoleName = OrganizationSqlServerSchemaObjects.PlatformRoleName;
    private const string TenantRoleName = "storyforge_tenant_app";

    private static readonly IReadOnlyList<TableCase> TableCases = BuildTableCases();

    [OrganizationSqlServerFact]
    public async Task Table_by_table_read_insert_update_delete_is_isolated_for_two_tenants()
    {
        await using var scope = await CreateInitializedScopeAsync();
        await using var connection = await OpenAsync(scope);

        await SetTenantContextAsync(connection, OrgA);
        await InsertOrganizationAsync(connection, OrgA);
        await SetTenantContextAsync(connection, OrgB);
        await InsertOrganizationAsync(connection, OrgB);

        await SetTenantContextAsync(connection, OrgA);
        await SeedTenantTablesAsync(connection, OrgA, OrgB, "a");
        await SetTenantContextAsync(connection, OrgB);
        await SeedTenantTablesAsync(connection, OrgB, OrgA, "b");

        var allTables = TableCases.Select(item => item.Table)
            .Append("organizations")
            .OrderBy(table => table, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(32, allTables.Length);

        await SetTenantContextAsync(connection, null);
        foreach (var table in allTables)
        {
            Assert.Equal(0, await CountTableAsync(connection, table));
        }

        await SetTenantContextAsync(connection, "org_missing_context");
        foreach (var table in allTables)
        {
            Assert.Equal(0, await CountTableAsync(connection, table));
        }

        await SetTenantContextAsync(connection, OrgA);
        await AssertTenantReadsAsync(connection, allTables, OrgA, OrgB);
        await SetTenantContextAsync(connection, OrgB);
        await AssertTenantReadsAsync(connection, allTables, OrgB, OrgA);

        await AssertOrganizationTableOperationsAsync(connection);

        foreach (var item in TableCases)
        {
            await AssertTableOperationsAsync(connection, item);
        }
    }

    [OrganizationSqlServerFact]
    public async Task Restricted_tenant_role_only_sees_own_rows_in_all_organization_tables()
    {
        await using var scope = await CreateInitializedScopeAsync();
        await using var connection = await OpenAsync(scope);
        await CreateRestrictedRolesAsync(connection);

        await SetTenantContextAsync(connection, OrgA);
        await InsertOrganizationAsync(connection, OrgA);
        await SetTenantContextAsync(connection, OrgB);
        await InsertOrganizationAsync(connection, OrgB);
        await SetTenantContextAsync(connection, OrgA);
        await SeedTenantTablesAsync(connection, OrgA, OrgB, "a");
        await SetTenantContextAsync(connection, OrgB);
        await SeedTenantTablesAsync(connection, OrgB, OrgA, "b");

        var allTables = TableCases.Select(item => item.Table)
            .Append("organizations")
            .OrderBy(table => table, StringComparer.Ordinal)
            .ToArray();

        await SetTenantContextAsync(connection, null);
        await ExecuteAsync(connection, "EXECUTE AS USER = N'tenant_rls_user';");
        try
        {
            foreach (var table in allTables)
            {
                Assert.Equal(0, await CountTableAsync(connection, table));
            }

            await ExpectErrorAsync(
                connection,
                $$"""
                INSERT INTO dbo.organizations
                    (organization_id, display_name, legal_name, description, organization_kind,
                     status, timezone, default_locale, created_at, updated_at, row_version)
                VALUES
                    (N'org_tenant_role_blocked', N'Blocked', NULL, NULL, N'company',
                     N'active', NULL, NULL, @timestamp, @timestamp, 1);
                """,
                33504);
            foreach (var item in TableCases)
            {
                await ExpectErrorAsync(
                    connection,
                    item.InsertSql(OrgA, OrgB, "a", "probe"),
                    33504);
            }

            await SetTenantContextAsync(connection, OrgA);
            foreach (var table in allTables)
            {
                Assert.True(
                    await CountByOrganizationAsync(connection, table, OrgA) >= 1,
                    $"{table} should expose own-tenant rows to the tenant role.");
                Assert.Equal(
                    0,
                    await CountByOrganizationAsync(connection, table, OrgB));
            }

            await ExpectErrorAsync(
                connection,
                TableCases.Single(item => item.Table == "template_job_definitions")
                    .InsertSql(OrgB, OrgA, "b", "probe"),
                33504);
        }
        finally
        {
            await ExecuteAsync(connection, "REVERT;");
            await SetTenantContextAsync(connection, null);
        }
    }

    [OrganizationSqlServerFact]
    public async Task Policy_and_ownership_keys_cover_every_organization_table()
    {
        await using var scope = await CreateInitializedScopeAsync();
        await using var connection = await OpenAsync(scope);

        Assert.Equal(
            32,
            await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(DISTINCT OBJECT_NAME(spr.target_object_id))
                FROM sys.security_predicates AS spr
                JOIN sys.security_policies AS sp ON sp.object_id = spr.object_id
                WHERE sp.name = N'TenantIsolationPolicy';
                """));
        Assert.Equal(
            96,
            await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.security_predicates AS spr
                JOIN sys.security_policies AS sp ON sp.object_id = spr.object_id
                WHERE sp.name = N'TenantIsolationPolicy';
                """));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.security_predicates AS spr
                JOIN sys.security_policies AS sp ON sp.object_id = spr.object_id
                WHERE sp.name = N'TenantIsolationPolicy'
                  AND OBJECT_NAME(spr.target_object_id) = N'storyforge_schema';
                """));
        Assert.Equal(
            32,
            await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(DISTINCT t.object_id)
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.columns AS c ON c.object_id = t.object_id
                WHERE s.name = N'dbo' AND t.is_ms_shipped = 0
                  AND c.name = N'organization_id' AND c.is_nullable = 0;
                """));
        Assert.Equal(
            1,
            await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.columns
                WHERE object_id = OBJECT_ID(N'dbo.organization_relationships')
                  AND name = N'organization_id';
                """));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.columns
                WHERE object_id = OBJECT_ID(N'dbo.organization_relationships')
                  AND name = N'source_organization_id';
                """));
        Assert.Equal(
            22,
            await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.foreign_keys
                WHERE name IN (
                    N'fk_organization_template_versions_org_template',
                    N'fk_organization_template_adoptions_org_version',
                    N'fk_organization_template_adoptions_org_template',
                    N'fk_template_instantiations_org_adoption',
                    N'fk_template_instantiations_org_version',
                    N'fk_template_update_proposals_org_adoption',
                    N'fk_template_update_proposals_org_from_version',
                    N'fk_template_update_proposals_org_to_version')
                   OR (name LIKE N'fk_template[_]%[_]org_version'
                       AND name <> N'fk_template_instantiations_org_version');
                """));
        Assert.Equal(
            3,
            await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.key_constraints
                WHERE name IN (
                    N'ak_organization_templates_org_template',
                    N'ak_organization_template_versions_org_version',
                    N'ak_organization_template_adoptions_org_adoption');
                """));
        Assert.Equal(
            16,
            await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.default_constraints AS dc
                JOIN sys.columns AS c
                  ON c.object_id = dc.parent_object_id
                 AND c.column_id = dc.parent_column_id
                WHERE c.name = N'organization_id'
                  AND dc.definition LIKE N'%session_context%';
                """));
        Assert.Equal(
            1,
            await ScalarIntAsync(
                connection,
                """
                SELECT COUNT(*)
                FROM sys.check_constraints
                WHERE name = N'ck_organization_templates_11_ownership';
                """));
    }

    [OrganizationSqlServerFact]
    public async Task Platform_template_rows_are_owned_by_the_platform_role_and_hidden_from_tenant_role()
    {
        await using var scope = await CreateInitializedScopeAsync();
        await using var connection = await OpenAsync(scope);
        await CreateRestrictedRolesAsync(connection);

        await SetTenantContextAsync(connection, OrgA);
        await InsertOrganizationAsync(connection, OrgA);
        await SetTenantContextAsync(connection, OrgB);
        await InsertOrganizationAsync(connection, OrgB);

        foreach (var item in TableCases.Where(item => IsTemplateTable(item.Table)))
        {
            await SetTenantContextAsync(connection, OrgA);
            await ExecuteAsync(connection, item.InsertSql(OrgA, OrgB, "a", "seed"));
            await SetTenantContextAsync(connection, OrgB);
            await ExecuteAsync(connection, item.InsertSql(OrgB, OrgA, "b", "seed"));
        }

        await SetTenantContextAsync(connection, PlatformOrganizationId);
        foreach (var item in TableCases.Where(item => IsPlatformTemplateTable(item.Table)))
        {
            await ExecuteAsync(
                connection,
                item.InsertSql(PlatformOrganizationId, PlatformOrganizationId, "p", "seed"));
        }

        var templateTables = TableCases.Where(item => IsPlatformTemplateTable(item.Table))
            .Select(item => item.Table)
            .ToArray();
        Assert.Equal(16, templateTables.Length);

        await SetTenantContextAsync(connection, PlatformOrganizationId);
        await ExecuteAsync(connection, "EXECUTE AS USER = N'tenant_rls_user';");
        try
        {
            foreach (var table in templateTables)
            {
                Assert.Equal(
                    0,
                    await CountByOrganizationAsync(connection, table, PlatformOrganizationId));
            }

            await SetTenantContextAsync(connection, OrgA);
            Assert.Equal(1, await CountByOrganizationAsync(connection, "organization_templates", OrgA));
            foreach (var table in templateTables)
            {
                Assert.Equal(
                    0,
                    await CountByOrganizationAsync(connection, table, PlatformOrganizationId));
            }

            await SetTenantContextAsync(connection, PlatformOrganizationId);
            await ExpectErrorAsync(
                connection,
                """
                INSERT INTO dbo.organization_templates
                    (template_id, owner_organization_id, organization_id, [key], name,
                     description, visibility, status, latest_published_version_no,
                     created_at, updated_at, row_version)
                VALUES
                    (N'tenant_platform_insert', NULL, @platformOrg, N'denied-platform',
                     N'Denied', NULL, N'platform', N'active', 0,
                     @timestamp, @timestamp, 1);
                """,
                33504,
                ("@platformOrg", PlatformOrganizationId),
                ("@timestamp", Timestamp));

            Assert.Equal(
                0,
                await ExecuteAsync(
                    connection,
                    "UPDATE dbo.organization_templates SET name = N'TenantChanged' WHERE template_id = N'template_p_seed';"));
            Assert.Equal(
                0,
                await ExecuteAsync(
                    connection,
                    "DELETE FROM dbo.organization_templates WHERE template_id = N'template_p_seed';"));
            Assert.Equal(
                0,
                await ExecuteAsync(
                    connection,
                    "UPDATE dbo.template_job_definitions SET title = N'TenantChanged' WHERE template_job_def_id = N'tjob_p_seed';"));
            Assert.Equal(
                0,
                await ExecuteAsync(
                    connection,
                    "DELETE FROM dbo.template_job_definitions WHERE template_job_def_id = N'tjob_p_seed';"));
        }
        finally
        {
            await ExecuteAsync(connection, "REVERT;");
        }

        await SetTenantContextAsync(connection, PlatformOrganizationId);
        await ExecuteAsync(connection, "EXECUTE AS USER = N'platform_rls_user';");
        try
        {
            foreach (var table in templateTables)
            {
                Assert.True(
                    await CountByOrganizationAsync(connection, table, PlatformOrganizationId) >= 1,
                    $"{table} should expose platform rows to the platform role.");
            }

            Assert.Equal(
                "Platform Template p seed",
                await ScalarStringAsync(
                    connection,
                    "SELECT name FROM dbo.organization_templates WHERE template_id = N'template_p_seed';"));
            Assert.Equal(
                "Template Job p seed",
                await ScalarStringAsync(
                    connection,
                    "SELECT title FROM dbo.template_job_definitions WHERE template_job_def_id = N'tjob_p_seed';"));

            await SetTenantContextAsync(connection, OrgA);
            Assert.Equal(
                0,
                await CountByOrganizationAsync(connection, "organizations", OrgA));
            foreach (var table in templateTables)
            {
                Assert.Equal(
                    0,
                    await CountByOrganizationAsync(connection, table, OrgA));
            }

            Assert.Equal(
                0,
                await ExecuteAsync(
                    connection,
                    "UPDATE dbo.organization_templates SET name = N'PlatformChanged' WHERE template_id = N'template_a_seed';"));
            Assert.Equal(
                0,
                await ExecuteAsync(
                    connection,
                    "DELETE FROM dbo.organization_templates WHERE template_id = N'template_a_seed';"));
            await ExpectErrorAsync(
                connection,
                """
                INSERT INTO dbo.organization_templates
                    (template_id, owner_organization_id, organization_id, [key], name,
                     description, visibility, status, latest_published_version_no,
                     created_at, updated_at, row_version)
                VALUES
                    (N'platform_tenant_insert', N'org_tenant_alpha', N'org_tenant_alpha',
                     N'denied-tenant', N'Denied', NULL, N'private', N'active', 0,
                     @timestamp, @timestamp, 1);
                """,
                33504,
                ("@timestamp", Timestamp));
        }
        finally
        {
            await ExecuteAsync(connection, "REVERT;");
        }

        await SetTenantContextAsync(connection, OrgA);
        await ExpectErrorAsync(
            connection,
            """
            INSERT INTO dbo.organization_template_adoptions
                (adoption_id, organization_id, template_version_id, template_id,
                 adopted_at, adopted_by_principal_id, status, row_version)
            VALUES
                (N'adoption_platform_denied', N'org_tenant_alpha',
                 N'template_version_p_seed', N'template_p_seed',
                 @timestamp, N'principal_adopt', N'active', 1);
            """,
            547,
            ("@timestamp", Timestamp));
        await SetTenantContextAsync(connection, OrgA);
        await ExpectErrorAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, organization_id, [key], name,
                 description, visibility, status, latest_published_version_no,
                 created_at, updated_at, row_version)
            VALUES
                (N'tenant_platform_owner_mismatch', NULL, N'org_tenant_alpha',
                 N'denied-owner', N'Denied', NULL, N'platform', N'active', 0,
                 @timestamp, @timestamp, 1);
            """,
            547,
            ("@timestamp", Timestamp));
        await ExpectErrorAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, organization_id, [key], name,
                 description, visibility, status, latest_published_version_no,
                 created_at, updated_at, row_version)
            VALUES
                (N'tenant_owner_mismatch', N'org_tenant_beta', N'org_tenant_alpha',
                 N'denied-owner-b', N'Denied', NULL, N'private', N'active', 0,
                 @timestamp, @timestamp, 1);
            """,
            547,
            ("@timestamp", Timestamp));
        await SetTenantContextAsync(connection, null);
    }

    [OrganizationSqlServerFact]
    public async Task Composite_ownership_keys_block_cross_tenant_template_references()
    {
        await using var scope = await CreateInitializedScopeAsync();
        await using var connection = await OpenAsync(scope);

        await SetTenantContextAsync(connection, OrgA);
        await InsertOrganizationAsync(connection, OrgA);
        await SetTenantContextAsync(connection, OrgB);
        await InsertOrganizationAsync(connection, OrgB);
        await SetTenantContextAsync(connection, OrgA);
        await SeedTenantTablesAsync(connection, OrgA, OrgB, "a");
        await SetTenantContextAsync(connection, OrgB);
        await SeedTenantTablesAsync(connection, OrgB, OrgA, "b");

        await SetTenantContextAsync(connection, OrgA);
        await ExpectErrorAsync(
            connection,
            """
            INSERT INTO dbo.organization_template_versions
                (template_version_id, organization_id, template_id, version_no, status,
                 changelog, content_hash, published_at, published_by_principal_id,
                 created_at, row_version)
            VALUES
                (N'cross_version', N'org_tenant_alpha', N'template_b_seed', 9, N'draft',
                 NULL, NULL, NULL, NULL, @timestamp, 1);
            """,
            547,
            ("@timestamp", Timestamp));
        await ExpectErrorAsync(
            connection,
            """
            INSERT INTO dbo.template_job_definitions
                (template_job_def_id, template_version_id, organization_id, element_key,
                 title, level, summary, qualifications)
            VALUES
                (N'cross_job', N'template_version_b_seed', N'org_tenant_alpha',
                 N'cross-job', N'Cross Job', NULL, NULL, NULL);
            """,
            547);
        await ExpectErrorAsync(
            connection,
            """
            INSERT INTO dbo.organization_template_adoptions
                (adoption_id, organization_id, template_version_id, template_id,
                 adopted_at, adopted_by_principal_id, status, row_version)
            VALUES
                (N'cross_adoption', N'org_tenant_alpha', N'template_version_b_seed',
                 N'template_b_seed', @timestamp, N'principal_adopt', N'active', 1);
            """,
            547,
            ("@timestamp", Timestamp));
        await ExpectErrorAsync(
            connection,
            """
            INSERT INTO dbo.template_instantiations
                (instantiation_id, organization_id, adoption_id, template_version_id,
                 mode, started_at, completed_at, status, summary_json,
                 actor_principal_id)
            VALUES
                (N'cross_instantiation', N'org_tenant_alpha', N'adoption_b_seed',
                 N'template_version_b_seed', N'initial', @timestamp, NULL, N'previewed',
                 NULL, N'principal_instantiate');
            """,
            547,
            ("@timestamp", Timestamp));
        await ExpectErrorAsync(
            connection,
            """
            INSERT INTO dbo.template_update_proposals
                (proposal_id, organization_id, adoption_id, from_version_id,
                 to_version_id, status, diff_summary_json, created_by_principal_id,
                 approved_by_principal_id, created_at, decided_at, row_version)
            VALUES
                (N'cross_proposal', N'org_tenant_alpha', N'adoption_b_seed',
                 N'template_version_a_seed', N'template_version_b_seed', N'draft',
                 NULL, N'principal_propose', NULL, @timestamp, NULL, 1);
            """,
            547,
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.template_job_definitions
                (template_job_def_id, template_version_id, organization_id, element_key,
                 title, level, summary, qualifications)
            VALUES
                (N'own_job', N'template_version_a_seed', N'org_tenant_alpha',
                 N'own-job', N'Own Job', NULL, NULL, NULL);
            """);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, [key], name, description,
                 visibility, status, latest_published_version_no,
                 created_at, updated_at, row_version)
            VALUES
                (N'default_ctx_template', N'org_tenant_alpha', N'default-ctx-key',
                 N'Default Context Template', NULL, N'private', N'active', 0,
                 @timestamp, @timestamp, 1);
            """);
        Assert.Equal(
            OrgA,
            await ScalarStringAsync(
                connection,
                "SELECT organization_id FROM dbo.organization_templates WHERE template_id = N'default_ctx_template';"));
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.template_job_definitions
                (template_job_def_id, template_version_id, element_key,
                 title, level, summary, qualifications)
            VALUES
                (N'default_ctx_job', N'template_version_a_seed', N'default-ctx-job',
                 N'Default Context Job', NULL, NULL, NULL);
            """);
        Assert.Equal(
            OrgA,
            await ScalarStringAsync(
                connection,
                "SELECT organization_id FROM dbo.template_job_definitions WHERE template_job_def_id = N'default_ctx_job';"));
        await SetTenantContextAsync(connection, OrgB);
        await ExpectErrorAsync(
            connection,
            """
            INSERT INTO dbo.template_job_definitions
                (template_job_def_id, template_version_id, element_key,
                 title, level, summary, qualifications)
            VALUES
                (N'cross_default_ctx_job', N'template_version_a_seed', N'cross-default-job',
                 N'Cross Default Job', NULL, NULL, NULL);
            """,
            547);
        await SetTenantContextAsync(connection, null);
    }

    private static async Task AssertTenantReadsAsync(
        SqlConnection connection,
        IReadOnlyList<string> tables,
        string ownOrganizationId,
        string otherOrganizationId)
    {
        foreach (var table in tables)
        {
            var own = await CountByOrganizationAsync(connection, table, ownOrganizationId);
            var other = await CountByOrganizationAsync(connection, table, otherOrganizationId);
            Assert.True(own >= 1, $"{table} should expose own-tenant rows.");
            Assert.Equal(0, other);
            Assert.Equal(own, await CountTableAsync(connection, table));
        }
    }

    private static async Task AssertOrganizationTableOperationsAsync(SqlConnection connection)
    {
        const string probeA = "org_probe_alpha";
        const string probeB = "org_probe_beta";

        await SetTenantContextAsync(connection, OrgA);
        await Assert.ThrowsAsync<SqlException>(() => InsertOrganizationAsync(connection, probeB));
        Assert.Equal(
            0,
            await ExecuteAsync(
                connection,
                $"UPDATE dbo.organizations SET display_name = display_name WHERE organization_id = N'{OrgB}';"));
        Assert.Equal(
            0,
            await ExecuteAsync(
                connection,
                $"DELETE FROM dbo.organizations WHERE organization_id = N'{OrgB}';"));

        await SetTenantContextAsync(connection, probeA);
        await Assert.ThrowsAsync<SqlException>(() => InsertOrganizationAsync(connection, probeB));
        await InsertOrganizationAsync(connection, probeA);
        Assert.Equal(
            1,
            await ExecuteAsync(
                connection,
                $"UPDATE dbo.organizations SET display_name = N'Updated' WHERE organization_id = N'{probeA}';"));
        Assert.Equal(
            0,
            await ExecuteAsync(
                connection,
                $"UPDATE dbo.organizations SET display_name = display_name WHERE organization_id = N'{OrgB}';"));
        Assert.Equal(
            1,
            await ExecuteAsync(
                connection,
                $"DELETE FROM dbo.organizations WHERE organization_id = N'{probeA}';"));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                connection,
                $"SELECT COUNT(*) FROM dbo.organizations WHERE organization_id = N'{probeA}';"));
    }

    private static async Task AssertTableOperationsAsync(SqlConnection connection, TableCase item)
    {
        await SetTenantContextAsync(connection, OrgA);
        await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            item.InsertSql(OrgB, OrgA, "b", "probe")));

        await SetTenantContextAsync(connection, OrgB);
        Assert.Equal(0, await CountProbeAsync(connection, item, "b", "probe"));

        await SetTenantContextAsync(connection, null);
        await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            item.InsertSql(OrgA, OrgB, "a", "probe")));
        await SetTenantContextAsync(connection, "org_missing_context");
        await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            item.InsertSql(OrgA, OrgB, "a", "probe")));

        await SetTenantContextAsync(connection, OrgB);
        await ExecuteAsync(connection, item.InsertSql(OrgB, OrgA, "b", "probe"));
        Assert.Equal(1, await CountProbeAsync(connection, item, "b", "probe"));

        await SetTenantContextAsync(connection, OrgA);
        Assert.Equal(0, await ExecuteAsync(connection, item.UpdateSql("b", "probe")));
        Assert.Equal(0, await ExecuteAsync(connection, item.DeleteSql("b", "probe")));
        await SetTenantContextAsync(connection, OrgB);
        Assert.Equal(1, await CountProbeAsync(connection, item, "b", "probe"));
        if (item.OwnDeleteBlocked)
        {
            await ExpectErrorAsync(connection, item.DeleteSql("b", "probe"), 50001);
        }
        else
        {
            Assert.Equal(1, await ExecuteAsync(connection, item.DeleteSql("b", "probe")));
            Assert.Equal(0, await CountProbeAsync(connection, item, "b", "probe"));
        }

        await SetTenantContextAsync(connection, OrgA);
        await ExecuteAsync(connection, item.InsertSql(OrgA, OrgB, "a", "probe"));
        Assert.Equal(1, await CountProbeAsync(connection, item, "a", "probe"));
        Assert.Equal(1, await ExecuteAsync(connection, item.UpdateSql("a", "probe")));
        if (item.OwnDeleteBlocked)
        {
            await ExpectErrorAsync(connection, item.DeleteSql("a", "probe"), 50001);
            Assert.Equal(1, await CountProbeAsync(connection, item, "a", "probe"));
        }
        else
        {
            Assert.Equal(1, await ExecuteAsync(connection, item.DeleteSql("a", "probe")));
            Assert.Equal(0, await CountProbeAsync(connection, item, "a", "probe"));
        }
    }

    private static async Task<string> ScalarStringAsync(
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

        return Convert.ToString(
            await command.ExecuteScalarAsync(),
            System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static Task<int> CountProbeAsync(
        SqlConnection connection,
        TableCase item,
        string prefix,
        string kind) =>
        ScalarIntAsync(
            connection,
            $"SELECT COUNT(*) FROM dbo.[{item.Table}] WHERE {item.WhereSql(prefix, kind)};");

    private static async Task SeedTenantTablesAsync(
        SqlConnection connection,
        string organizationId,
        string otherOrganizationId,
        string prefix)
    {
        foreach (var item in TableCases)
        {
            await ExecuteAsync(
                connection,
                item.InsertSql(organizationId, otherOrganizationId, prefix, "seed"));
        }

        await ExecuteAsync(
            connection,
            $"""
            INSERT INTO dbo.organization_units
                (unit_id, organization_id, parent_unit_id, unit_type, name, name_normalized,
                 code, description, status, effective_from, effective_to,
                 source_template_version_id, source_template_element_key,
                 created_at, updated_at, row_version)
            VALUES
                (N'orgunit2_{prefix}_seed', N'{organizationId}', NULL, N'department',
                 N'Second Unit {prefix}', N'second unit {prefix}', NULL, NULL, N'active',
                 N'2026-01-01', NULL, NULL, NULL, @timestamp, @timestamp, 1);
            """,
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            $"""
            INSERT INTO dbo.responsibility_definitions
                (responsibility_id, organization_id, code, title, description, category,
                 status, source_template_version_id, source_template_element_key,
                 created_at, updated_at, row_version)
            VALUES
                (N'orgresp2_{prefix}_seed', N'{organizationId}', N'orgresp2-code-{prefix}',
                 N'Second Responsibility {prefix}', NULL, N'operational', N'active',
                 NULL, NULL, @timestamp, @timestamp, 1);
            """,
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            $"""
            INSERT INTO dbo.approval_authorities
                (authority_id, organization_id, authority_code, title, description,
                 action_scope, requires_human, include_ancestor_unit_scopes, status,
                 created_at, updated_at, row_version)
            VALUES
                (N'authority2_{prefix}_seed', N'{organizationId}', N'authority2-code-{prefix}',
                 N'Second Authority {prefix}', NULL, N'organization', 0, 0, N'active',
                 @timestamp, @timestamp, 1);
            """,
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            $"""
            INSERT INTO dbo.template_responsibility_definitions
                (template_responsibility_def_id, template_version_id, organization_id,
                 element_key, title, description, category)
            VALUES
                (N'resp2_{prefix}_seed', N'template_version_{prefix}_seed',
                 N'{organizationId}', N'resp2-key-{prefix}', N'Second Resp {prefix}',
                 NULL, N'operational');
            """);
    }

    private static IReadOnlyList<TableCase> BuildTableCases()
    {
        return
        [
            new(
                "organization_sync_outbox",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.organization_sync_outbox
                        (outbox_id, organization_id, direction, event_type, state, attempts,
                         last_error, occurred_at, created_at, processed_at)
                    VALUES
                        (N'outbox_{{prefix}}_{{kind}}', N'{{org}}', N'security_to_organization',
                         N'profile', N'pending', 0, NULL, @timestamp, @timestamp, NULL);
                    """,
                (prefix, kind) => $"outbox_id = N'outbox_{prefix}_{kind}'",
                "attempts = attempts"),
            new(
                "organization_units",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.organization_units
                        (unit_id, organization_id, parent_unit_id, unit_type, name, name_normalized,
                         code, description, status, effective_from, effective_to,
                         source_template_version_id, source_template_element_key,
                         created_at, updated_at, row_version)
                    VALUES
                        (N'orgunit_{{prefix}}_{{kind}}', N'{{org}}', NULL, N'department',
                         N'Unit {{prefix}} {{kind}}', N'unit {{prefix}} {{kind}}', NULL, NULL,
                         N'active', N'2026-01-01', NULL, NULL, NULL,
                         @timestamp, @timestamp, 1);
                    """,
                (prefix, kind) => $"unit_id = N'orgunit_{prefix}_{kind}'",
                "description = description"),
            new(
                "organization_unit_closure",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.organization_unit_closure
                        (organization_id, ancestor_unit_id, descendant_unit_id, depth)
                    VALUES
                        (N'{{org}}',
                         N'{{(kind == "seed" ? $"orgunit_{prefix}_{kind}" : $"orgunit2_{prefix}_seed")}}',
                         N'{{(kind == "seed" ? $"orgunit_{prefix}_{kind}" : $"orgunit2_{prefix}_seed")}}',
                         0);
                    """,
                (prefix, kind) =>
                    kind == "seed"
                        ? $"ancestor_unit_id = N'orgunit_{prefix}_seed' AND descendant_unit_id = N'orgunit_{prefix}_seed'"
                        : $"ancestor_unit_id = N'orgunit2_{prefix}_seed' AND descendant_unit_id = N'orgunit2_{prefix}_seed'",
                "depth = depth"),
            new(
                "organization_unit_history",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.organization_unit_history
                        (history_id, organization_id, unit_id, valid_from, valid_to,
                         parent_unit_id, unit_type, name, code, status, change_reason,
                         changed_by_principal_id, recorded_at)
                    VALUES
                        (N'history_{{prefix}}_{{kind}}', N'{{org}}',
                         N'{{(kind == "seed" ? $"orgunit_{prefix}_seed" : $"orgunit2_{prefix}_seed")}}',
                         N'2026-01-01', NULL, NULL,
                         N'department', N'History {{prefix}} {{kind}}', NULL, N'active',
                         NULL, N'principal_history', @timestamp);
                    """,
                (prefix, kind) => $"history_id = N'history_{prefix}_{kind}'",
                "valid_to = N'2026-01-02'",
                OwnDeleteBlocked: true),
            new(
                "organization_relationships",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.organization_relationships
                        (relationship_id, organization_id, target_organization_id,
                         relationship_type, effective_from, effective_to, status, notes,
                         created_at, updated_at, row_version)
                    VALUES
                        (N'rel_{{prefix}}_{{kind}}', N'{{org}}', N'{{other}}', N'partner',
                         N'2026-01-01', NULL,
                         N'{{(kind == "seed" ? "active" : "ended")}}', NULL,
                         @timestamp, @timestamp, 1);
                    """,
                (prefix, kind) => $"relationship_id = N'rel_{prefix}_{kind}'",
                "notes = notes"),
            new(
                "responsibility_definitions",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.responsibility_definitions
                        (responsibility_id, organization_id, code, title, description,
                         category, status, source_template_version_id,
                         source_template_element_key, created_at, updated_at, row_version)
                    VALUES
                        (N'responsibility_{{prefix}}_{{kind}}', N'{{org}}',
                         N'resp-code-{{prefix}}-{{kind}}', N'Responsibility {{prefix}} {{kind}}',
                         NULL, N'operational', N'active', NULL, NULL,
                         @timestamp, @timestamp, 1);
                    """,
                (prefix, kind) => $"responsibility_id = N'responsibility_{prefix}_{kind}'",
                "title = title"),
            new(
                "organizational_roles",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.organizational_roles
                        (org_role_id, organization_id, code, name, description, scope_kind,
                         status, source_template_version_id, source_template_element_key,
                         created_at, updated_at, row_version)
                    VALUES
                        (N'orgrole_{{prefix}}_{{kind}}', N'{{org}}',
                         N'role-code-{{prefix}}-{{kind}}', N'Role {{prefix}} {{kind}}', NULL,
                         N'organization', N'active', NULL, NULL,
                         @timestamp, @timestamp, 1);
                    """,
                (prefix, kind) => $"org_role_id = N'orgrole_{prefix}_{kind}'",
                "name = name"),
            new(
                "approval_authorities",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.approval_authorities
                        (authority_id, organization_id, authority_code, title, description,
                         action_scope, requires_human, include_ancestor_unit_scopes, status,
                         created_at, updated_at, row_version)
                    VALUES
                        (N'authority_{{prefix}}_{{kind}}', N'{{org}}',
                         N'authority-code-{{prefix}}-{{kind}}',
                         N'Authority {{prefix}} {{kind}}', NULL, N'organization', 0, 0,
                         N'active', @timestamp, @timestamp, 1);
                    """,
                (prefix, kind) => $"authority_id = N'authority_{prefix}_{kind}'",
                "title = title"),
            new(
                "organizational_role_authorities",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.organizational_role_authorities
                        (org_role_id, authority_id, organization_id, constraint_json, created_at)
                    VALUES
                        (N'orgrole_{{prefix}}_seed',
                         N'{{(kind == "seed" ? $"authority_{prefix}_seed" : $"authority2_{prefix}_seed")}}',
                         N'{{org}}', NULL, @timestamp);
                    """,
                (prefix, kind) =>
                    $"org_role_id = N'orgrole_{prefix}_seed' AND authority_id = N'"
                    + (kind == "seed" ? $"authority_{prefix}_seed" : $"authority2_{prefix}_seed")
                    + "'",
                "constraint_json = constraint_json"),
            new(
                "organizational_role_responsibilities",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.organizational_role_responsibilities
                        (org_role_id, responsibility_id, organization_id, created_at)
                    VALUES
                        (N'orgrole_{{prefix}}_seed',
                         N'{{(kind == "seed" ? $"responsibility_{prefix}_seed" : $"orgresp2_{prefix}_seed")}}',
                         N'{{org}}', @timestamp);
                    """,
                (prefix, kind) =>
                    $"org_role_id = N'orgrole_{prefix}_seed' AND responsibility_id = N'"
                    + (kind == "seed" ? $"responsibility_{prefix}_seed" : $"orgresp2_{prefix}_seed")
                    + "'",
                "created_at = created_at"),
            new(
                "organizational_role_assignments",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.organizational_role_assignments
                        (assignment_id, organization_id, org_role_id, holder_kind,
                         human_member_id, agent_id, scope_kind, scope_unit_id,
                         effective_from, effective_to, status, assigned_by_principal_id,
                         notes, created_at, updated_at, row_version)
                    VALUES
                        (N'orgasg_{{prefix}}_{{kind}}', N'{{org}}', N'orgrole_{{prefix}}_seed',
                         N'human', N'human_{{prefix}}_{{kind}}', NULL, N'organization', NULL,
                         N'2026-01-01', NULL, N'active', N'principal_assign', NULL,
                         @timestamp, @timestamp, 1);
                    """,
                (prefix, kind) => $"assignment_id = N'orgasg_{prefix}_{kind}'",
                "notes = notes"),
            new(
                "responsibility_assignments",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.responsibility_assignments
                        (assignment_id, organization_id, responsibility_id, target_kind,
                         org_role_id, scope_unit_id, position_id, human_member_id, agent_id,
                         effective_from, effective_to, status, source, created_at,
                         updated_at, row_version)
                    VALUES
                        (N'respasg_{{prefix}}_{{kind}}', N'{{org}}',
                         N'responsibility_{{prefix}}_seed', N'org_role',
                         N'orgrole_{{prefix}}_seed', NULL, NULL, NULL, NULL,
                         N'2026-01-01', NULL, N'active', N'direct',
                         @timestamp, @timestamp, 1);
                    """,
                (prefix, kind) => $"assignment_id = N'respasg_{prefix}_{kind}'",
                "status = status"),
            new(
                "organization_templates",
                (org, other, prefix, kind) =>
                    org == PlatformOrganizationId
                        ? $$"""
                          INSERT INTO dbo.organization_templates
                              (template_id, owner_organization_id, organization_id, [key],
                               name, description, visibility, status,
                               latest_published_version_no, created_at, updated_at, row_version)
                          VALUES
                              (N'template_{{prefix}}_{{kind}}', NULL, N'{{PlatformOrganizationId}}',
                               N'template-key-{{prefix}}-{{kind}}',
                               N'Platform Template {{prefix}} {{kind}}', NULL, N'platform',
                               N'active', 0, @timestamp, @timestamp, 1);
                          """
                        : $$"""
                          INSERT INTO dbo.organization_templates
                              (template_id, owner_organization_id, organization_id, [key],
                               name, description, visibility, status,
                               latest_published_version_no, created_at, updated_at, row_version)
                          VALUES
                              (N'template_{{prefix}}_{{kind}}', N'{{org}}', N'{{org}}',
                               N'template-key-{{prefix}}-{{kind}}',
                               N'Template {{prefix}} {{kind}}', NULL, N'private',
                               N'active', 0, @timestamp, @timestamp, 1);
                          """,
                (prefix, kind) => $"template_id = N'template_{prefix}_{kind}'",
                "name = name"),
            new(
                "organization_template_versions",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.organization_template_versions
                        (template_version_id, organization_id, template_id, version_no,
                         status, changelog, content_hash, published_at,
                         published_by_principal_id, created_at, row_version)
                    VALUES
                        (N'template_version_{{prefix}}_{{kind}}', N'{{org}}',
                         N'template_{{prefix}}_seed', {{(kind == "seed" ? 1 : 2)}},
                         N'draft', NULL, NULL, NULL, NULL, @timestamp, 1);
                    """,
                (prefix, kind) => $"template_version_id = N'template_version_{prefix}_{kind}'",
                "changelog = changelog"),
            new(
                "template_unit_definitions",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_unit_definitions
                        (template_unit_def_id, template_version_id, organization_id,
                         parent_template_unit_def_id, element_key, name, unit_type,
                         sort_order, is_required)
                    VALUES
                        (N'tunit_{{prefix}}_{{kind}}', N'template_version_{{prefix}}_seed',
                         N'{{org}}', NULL, N'tunit-key-{{prefix}}-{{kind}}',
                         N'Template Unit {{prefix}} {{kind}}', N'department', 0, 0);
                    """,
                (prefix, kind) => $"template_unit_def_id = N'tunit_{prefix}_{kind}'",
                "name = name"),
            new(
                "template_job_definitions",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_job_definitions
                        (template_job_def_id, template_version_id, organization_id,
                         element_key, title, level, summary, qualifications)
                    VALUES
                        (N'tjob_{{prefix}}_{{kind}}', N'template_version_{{prefix}}_seed',
                         N'{{org}}', N'tjob-key-{{prefix}}-{{kind}}',
                         N'Template Job {{prefix}} {{kind}}', NULL, NULL, NULL);
                    """,
                (prefix, kind) => $"template_job_def_id = N'tjob_{prefix}_{kind}'",
                "title = title"),
            new(
                "template_job_definition_duties",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_job_definition_duties
                        (template_job_def_id, template_version_id, organization_id,
                         sort_order, description)
                    VALUES
                        (N'tjob_{{prefix}}_seed', N'template_version_{{prefix}}_seed',
                         N'{{org}}', {{(kind == "seed" ? 0 : 5)}},
                         N'Duty {{prefix}} {{kind}}');
                    """,
                (prefix, kind) =>
                    $"template_job_def_id = N'tjob_{prefix}_seed' AND sort_order = {(kind == "seed" ? 0 : 5)}",
                "description = description"),
            new(
                "template_position_definitions",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_position_definitions
                        (template_position_def_id, template_version_id, organization_id,
                         template_unit_def_id, template_job_def_id, element_key,
                         title_override, headcount, reports_to_template_position_def_id,
                         is_required)
                    VALUES
                        (N'tpos_{{prefix}}_{{kind}}', N'template_version_{{prefix}}_seed',
                         N'{{org}}', N'tunit_{{prefix}}_seed', N'tjob_{{prefix}}_seed',
                         N'tpos-key-{{prefix}}-{{kind}}', NULL, 1, NULL, 0);
                    """,
                (prefix, kind) => $"template_position_def_id = N'tpos_{prefix}_{kind}'",
                "headcount = headcount"),
            new(
                "template_role_definitions",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_role_definitions
                        (template_role_def_id, template_version_id, organization_id,
                         element_key, name, scope_kind, description)
                    VALUES
                        (N'trole_{{prefix}}_{{kind}}', N'template_version_{{prefix}}_seed',
                         N'{{org}}', N'trole-key-{{prefix}}-{{kind}}',
                         N'Template Role {{prefix}} {{kind}}', N'unit', NULL);
                    """,
                (prefix, kind) => $"template_role_def_id = N'trole_{prefix}_{kind}'",
                "name = name"),
            new(
                "template_responsibility_definitions",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_responsibility_definitions
                        (template_responsibility_def_id, template_version_id, organization_id,
                         element_key, title, description, category)
                    VALUES
                        (N'tresp_{{prefix}}_{{kind}}', N'template_version_{{prefix}}_seed',
                         N'{{org}}', N'tresp-key-{{prefix}}-{{kind}}',
                         N'Template Resp {{prefix}} {{kind}}', NULL, N'operational');
                    """,
                (prefix, kind) => $"template_responsibility_def_id = N'tresp_{prefix}_{kind}'",
                "title = title"),
            new(
                "template_role_authorities",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_role_authorities
                        (template_role_def_id, template_version_id, organization_id,
                         authority_code, constraint_json)
                    VALUES
                        (N'trole_{{prefix}}_seed', N'template_version_{{prefix}}_seed',
                         N'{{org}}', N'auth-code-{{prefix}}-{{kind}}', NULL);
                    """,
                (prefix, kind) =>
                    $"template_role_def_id = N'trole_{prefix}_seed' AND authority_code = N'auth-code-{prefix}-{kind}'",
                "authority_code = authority_code"),
            new(
                "template_unit_responsibilities",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_unit_responsibilities
                        (template_version_id, organization_id, template_unit_def_id,
                         template_responsibility_def_id)
                    VALUES
                        (N'template_version_{{prefix}}_seed', N'{{org}}',
                         N'tunit_{{prefix}}_seed',
                         N'{{(kind == "seed" ? $"tresp_{prefix}_seed" : $"resp2_{prefix}_seed")}}');
                    """,
                (prefix, kind) =>
                    $"template_unit_def_id = N'tunit_{prefix}_seed' AND template_responsibility_def_id = N'"
                    + (kind == "seed" ? $"tresp_{prefix}_seed" : $"resp2_{prefix}_seed")
                    + "'",
                "template_responsibility_def_id = template_responsibility_def_id"),
            new(
                "template_position_responsibilities",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_position_responsibilities
                        (template_version_id, organization_id, template_position_def_id,
                         template_responsibility_def_id)
                    VALUES
                        (N'template_version_{{prefix}}_seed', N'{{org}}',
                         N'tpos_{{prefix}}_seed',
                         N'{{(kind == "seed" ? $"tresp_{prefix}_seed" : $"resp2_{prefix}_seed")}}');
                    """,
                (prefix, kind) =>
                    $"template_position_def_id = N'tpos_{prefix}_seed' AND template_responsibility_def_id = N'"
                    + (kind == "seed" ? $"tresp_{prefix}_seed" : $"resp2_{prefix}_seed")
                    + "'",
                "template_responsibility_def_id = template_responsibility_def_id"),
            new(
                "template_role_responsibilities",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_role_responsibilities
                        (template_version_id, organization_id, template_role_def_id,
                         template_responsibility_def_id)
                    VALUES
                        (N'template_version_{{prefix}}_seed', N'{{org}}',
                         N'trole_{{prefix}}_seed',
                         N'{{(kind == "seed" ? $"tresp_{prefix}_seed" : $"resp2_{prefix}_seed")}}');
                    """,
                (prefix, kind) =>
                    $"template_role_def_id = N'trole_{prefix}_seed' AND template_responsibility_def_id = N'"
                    + (kind == "seed" ? $"tresp_{prefix}_seed" : $"resp2_{prefix}_seed")
                    + "'",
                "template_responsibility_def_id = template_responsibility_def_id"),
            new(
                "template_workforce_requirements",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_workforce_requirements
                        (requirement_id, template_version_id, organization_id,
                         target_template_position_def_id, holder_kind, min_count,
                         max_count, capability_or_qualification)
                    VALUES
                        (N'treq_{{prefix}}_{{kind}}', N'template_version_{{prefix}}_seed',
                         N'{{org}}', N'tpos_{{prefix}}_seed', N'human', 0, NULL, NULL);
                    """,
                (prefix, kind) =>
                    $"template_version_id = N'template_version_{prefix}_seed' AND requirement_id = N'treq_{prefix}_{kind}'",
                "min_count = min_count"),
            new(
                "template_policy_associations",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_policy_associations
                        (association_id, template_version_id, organization_id, policy_key,
                         target_template_unit_def_id, target_template_role_def_id)
                    VALUES
                        (N'tpolicy_{{prefix}}_{{kind}}', N'template_version_{{prefix}}_seed',
                         N'{{org}}', N'policy-key-{{prefix}}-{{kind}}', NULL, NULL);
                    """,
                (prefix, kind) => $"association_id = N'tpolicy_{prefix}_{kind}'",
                "policy_key = policy_key"),
            new(
                "template_workflow_associations",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_workflow_associations
                        (association_id, template_version_id, organization_id,
                         workflow_package_key, target_template_unit_def_id,
                         target_template_position_def_id, target_template_role_def_id)
                    VALUES
                        (N'tworkflow_{{prefix}}_{{kind}}',
                         N'template_version_{{prefix}}_seed', N'{{org}}',
                         N'workflow-key-{{prefix}}-{{kind}}', NULL, NULL, NULL);
                    """,
                (prefix, kind) => $"association_id = N'tworkflow_{prefix}_{kind}'",
                "workflow_package_key = workflow_package_key"),
            new(
                "template_schedule_expectations",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_schedule_expectations
                        (expectation_id, template_version_id, organization_id,
                         target_template_unit_def_id, target_template_position_def_id,
                         target_template_role_def_id, schedule_kind, cadence,
                         description, reporting_expectation)
                    VALUES
                        (N'tschedule_{{prefix}}_{{kind}}',
                         N'template_version_{{prefix}}_seed', N'{{org}}', NULL, NULL,
                         NULL, N'monthly', N'monthly', NULL, NULL);
                    """,
                (prefix, kind) => $"expectation_id = N'tschedule_{prefix}_{kind}'",
                "cadence = cadence"),
            new(
                "organization_template_adoptions",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.organization_template_adoptions
                        (adoption_id, organization_id, template_version_id, template_id,
                         adopted_at, adopted_by_principal_id, status, row_version)
                    VALUES
                        (N'adoption_{{prefix}}_{{kind}}', N'{{org}}',
                         N'template_version_{{prefix}}_seed', N'template_{{prefix}}_seed',
                         @timestamp, N'principal_adopt',
                         N'{{(kind == "seed" ? "active" : "withdrawn")}}', 1);
                    """,
                (prefix, kind) => $"adoption_id = N'adoption_{prefix}_{kind}'",
                "row_version = row_version"),
            new(
                "template_instantiations",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_instantiations
                        (instantiation_id, organization_id, adoption_id, template_version_id,
                         mode, started_at, completed_at, status, summary_json,
                         actor_principal_id)
                    VALUES
                        (N'instantiation_{{prefix}}_{{kind}}', N'{{org}}',
                         N'adoption_{{prefix}}_seed', N'template_version_{{prefix}}_seed',
                         N'initial', @timestamp, NULL, N'previewed', NULL,
                         N'principal_instantiate');
                    """,
                (prefix, kind) => $"instantiation_id = N'instantiation_{prefix}_{kind}'",
                "status = status"),
            new(
                "template_update_proposals",
                (org, other, prefix, kind) =>
                    $$"""
                    INSERT INTO dbo.template_update_proposals
                        (proposal_id, organization_id, adoption_id, from_version_id,
                         to_version_id, status, diff_summary_json, created_by_principal_id,
                         approved_by_principal_id, created_at, decided_at, row_version)
                    VALUES
                        (N'proposal_{{prefix}}_{{kind}}', N'{{org}}',
                         N'adoption_{{prefix}}_seed', N'template_version_{{prefix}}_seed',
                         N'template_version_{{prefix}}_seed', N'draft', NULL,
                         N'principal_propose', NULL, @timestamp, NULL, 1);
                    """,
                (prefix, kind) => $"proposal_id = N'proposal_{prefix}_{kind}'",
                "status = status"),
        ];
    }

    private static bool IsTemplateTable(string table) =>
        table is "organization_templates"
            or "organization_template_versions"
            or "organization_template_adoptions"
            or "template_instantiations"
            or "template_update_proposals"
        || OrganizationSqlServerSchemaObjects.TemplateChildTables.Contains(
            table,
            StringComparer.Ordinal);

    private static bool IsPlatformTemplateTable(string table) =>
        IsTemplateTable(table)
        && table is not "organization_template_adoptions"
            and not "template_instantiations"
            and not "template_update_proposals";

    private static async Task<OrganizationSqlServerTestScope> CreateInitializedScopeAsync()
    {
        var scope = await OrganizationSqlServerTestScope.CreateAsync();
        var result = await OrganizationSqlServerModuleDatabase.InitializeAsync(
            scope.Options,
            CancellationToken.None);
        Assert.Equal(StoryForgeSchemaInitializationKind.Created, result.Kind);
        return scope;
    }

    private static async Task<SqlConnection> OpenAsync(OrganizationSqlServerTestScope scope)
    {
        var connection = new SqlConnection(scope.Options.CreateConnectionString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, "SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON;");
        return connection;
    }

    private static Task CreateRestrictedRolesAsync(SqlConnection connection) =>
        ExecuteAsync(
            connection,
            $"""
            CREATE ROLE [{TenantRoleName}];
            CREATE ROLE [{PlatformRoleName}];
            CREATE USER tenant_rls_user WITHOUT LOGIN;
            CREATE USER platform_rls_user WITHOUT LOGIN;
            ALTER ROLE [{TenantRoleName}] ADD MEMBER tenant_rls_user;
            ALTER ROLE [{PlatformRoleName}] ADD MEMBER platform_rls_user;
            GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::dbo TO [{TenantRoleName}];
            GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::dbo TO [{PlatformRoleName}];
            """);

    private static async Task<int> ExecuteAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using         var command = connection.CreateCommand();
        command.CommandText = sql;
        if (sql.Contains("@timestamp", StringComparison.Ordinal)
            && !parameters.Any(parameter => parameter.Name == "@timestamp"))
        {
            command.Parameters.AddWithValue("@timestamp", Timestamp);
        }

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
        var exception = await Assert.ThrowsAsync<SqlException>(() =>
            ExecuteAsync(connection, sql, parameters));
        Assert.Equal(number, exception.Number);
        return exception;
    }

    private static async Task<int> ScalarIntAsync(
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

    private static Task<int> CountTableAsync(SqlConnection connection, string table) =>
        ScalarIntAsync(connection, $"SELECT COUNT(*) FROM dbo.[{table}];");

    private static Task<int> CountByOrganizationAsync(
        SqlConnection connection,
        string table,
        string organizationId) =>
        ScalarIntAsync(
            connection,
            $"SELECT COUNT(*) FROM dbo.[{table}] WHERE organization_id = @organizationId;",
            ("@organizationId", organizationId));

    private static Task SetTenantContextAsync(SqlConnection connection, string? organizationId) =>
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

    private sealed record TableCase(
        string Table,
        Func<string, string, string, string, string> InsertSql,
        Func<string, string, string> WhereSql,
        string UpdateColumn,
        bool OwnDeleteBlocked = false)
    {
        public string UpdateSql(string prefix, string kind) =>
            $"UPDATE dbo.[{Table}] SET {UpdateColumn} WHERE {WhereSql(prefix, kind)};";

        public string DeleteSql(string prefix, string kind) =>
            $"DELETE FROM dbo.[{Table}] WHERE {WhereSql(prefix, kind)};";
    }
}
