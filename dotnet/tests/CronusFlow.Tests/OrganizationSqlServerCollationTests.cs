using Microsoft.Data.SqlClient;
using CronusFlow.Organization.Data.SqlServer;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationSqlServerTestsCollation
{
    private const string Timestamp = "2026-01-01T00:00:00.0000000+00:00";
    private const string PublishedTimestamp = "2026-01-02T00:00:00.0000000+00:00";
    private const string LowerHash =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string UpperHash =
        "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

    [OrganizationSqlServerFact]
    public async Task All_string_columns_and_rls_predicate_use_explicit_binary_collation()
    {
        await using var scope = await OrganizationSqlServerTests.CreateInitializedScopeAsync();
        await using var connection = await OrganizationSqlServerTests.OpenAsync(scope);

        var nonBinary = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT t.name + N'.' + c.name + N'=' + ISNULL(c.collation_name, N'<null>')
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.columns AS c ON c.object_id = t.object_id
                WHERE s.name = N'dbo' AND t.is_ms_shipped = 0
                  AND c.collation_name IS NOT NULL
                  AND c.collation_name <> N'Latin1_General_100_BIN2'
                ORDER BY t.name, c.name;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                nonBinary.Add(reader.GetString(0));
            }
        }

        Assert.True(
            nonBinary.Count == 0,
            $"String columns without binary collation:\n{string.Join("\n", nonBinary)}");

        var stringColumnCount = await OrganizationSqlServerTests.ScalarIntAsync(
            connection,
            """
            SELECT COUNT(*)
            FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            JOIN sys.columns AS c ON c.object_id = t.object_id
            WHERE s.name = N'dbo' AND t.is_ms_shipped = 0
              AND c.collation_name IS NOT NULL;
            """);
        Assert.True(stringColumnCount > 100);

        var rlsDefinition = await ScalarStringAsync(
            connection,
            """
            SELECT m.definition
            FROM sys.objects AS o
            JOIN sys.sql_modules AS m ON m.object_id = o.object_id
            WHERE o.name = N'fn_cronusflow_tenant_predicate'
              AND SCHEMA_NAME(o.schema_id) = N'dbo';
            """);
        Assert.Contains("COLLATE Latin1_General_100_BIN2", rlsDefinition);
    }

    [OrganizationSqlServerFact]
    public async Task Case_variant_identifiers_are_distinct_and_rls_is_case_sensitive()
    {
        await using var scope = await OrganizationSqlServerTests.CreateInitializedScopeAsync();
        await using var connection = await OrganizationSqlServerTests.OpenAsync(scope);

        await OrganizationSqlServerTests.SetTenantContextAsync(connection, "org_Case");
        await InsertOrganizationAsync(connection, "org_Case", "Upper Case");
        await OrganizationSqlServerTests.SetTenantContextAsync(connection, "org_case");
        await InsertOrganizationAsync(connection, "org_case", "Lower Case");

        Assert.Equal(
            1,
            await OrganizationSqlServerTests.ScalarIntAsync(
                connection,
                "SELECT COUNT(*) FROM dbo.organizations;"));
        Assert.Equal(
            "org_case",
            await ScalarStringAsync(
                connection,
                "SELECT organization_id FROM dbo.organizations;"));

        await OrganizationSqlServerTests.SetTenantContextAsync(connection, "org_Case");
        Assert.Equal(
            1,
            await OrganizationSqlServerTests.ScalarIntAsync(
                connection,
                "SELECT COUNT(*) FROM dbo.organizations;"));
        Assert.Equal(
            "org_Case",
            await ScalarStringAsync(
                connection,
                "SELECT organization_id FROM dbo.organizations;"));

        await OrganizationSqlServerTests.SetTenantContextAsync(connection, "org_CASE");
        Assert.Equal(
            0,
            await OrganizationSqlServerTests.ScalarIntAsync(
                connection,
                "SELECT COUNT(*) FROM dbo.organizations;"));
    }

    [OrganizationSqlServerFact]
    public async Task Enum_checks_reject_wrong_case_like_sqlite()
    {
        await using var scope = await OrganizationSqlServerTests.CreateInitializedScopeAsync();
        await using var connection = await OrganizationSqlServerTests.OpenAsync(scope);
        await OrganizationSqlServerTests.SetTenantContextAsync(connection, "org_enum");

        await InsertOrganizationAsync(connection, "org_enum", "Enum Org");
        await ExpectSqlErrorAsync(
            connection,
            "UPDATE dbo.organizations SET status = N'ACTIVE' WHERE organization_id = N'org_enum';",
            547);

        await InsertUnitAsync(connection, "org_enum", "unit_case", "unit-a", "Alpha");
        await ExpectSqlErrorAsync(
            connection,
            "UPDATE dbo.organization_units SET unit_type = N'DEPARTMENT' WHERE unit_id = N'unit_case';",
            547);
        await ExpectSqlErrorAsync(
            connection,
            "UPDATE dbo.organization_units SET status = N'ACTIVE' WHERE unit_id = N'unit_case';",
            547);

        await OrganizationSqlServerTests.SetTenantContextAsync(connection, "org_other");
        await InsertOrganizationAsync(connection, "org_other", "Other Org");
        await OrganizationSqlServerTests.SetTenantContextAsync(connection, "org_enum");
        await OrganizationSqlServerTests.ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_relationships
                (relationship_id, organization_id, target_organization_id,
                 relationship_type, effective_from, effective_to, status, notes,
                 created_at, updated_at, row_version)
            VALUES
                (N'rel_case', N'org_enum', N'org_other', N'partner', N'2026-01-01',
                 NULL, N'active', NULL, @timestamp, @timestamp, 1);
            """,
            ("@timestamp", Timestamp));
        await ExpectSqlErrorAsync(
            connection,
            "UPDATE dbo.organization_relationships SET relationship_type = N'PARTNER' WHERE relationship_id = N'rel_case';",
            547);
        await ExpectSqlErrorAsync(
            connection,
            "UPDATE dbo.organization_relationships SET status = N'ACTIVE' WHERE relationship_id = N'rel_case';",
            547);
    }

    [OrganizationSqlServerFact]
    public async Task Case_sensitive_keys_and_filtered_indexes_follow_sqlite_binary_rules()
    {
        await using var scope = await OrganizationSqlServerTests.CreateInitializedScopeAsync();
        await using var connection = await OrganizationSqlServerTests.OpenAsync(scope);
        await OrganizationSqlServerTests.SetTenantContextAsync(connection, "org_keys");

        await InsertOrganizationAsync(connection, "org_keys", "Key Org");
        await OrganizationSqlServerTests.ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, organization_id, [key], name, description,
                 visibility, status, latest_published_version_no, created_at, updated_at, row_version)
            VALUES
                (N'tpl_upper', N'org_keys', N'org_keys', N'CaseKey', N'Upper Key', NULL,
                 N'private', N'active', 0, @timestamp, @timestamp, 1),
                (N'tpl_lower', N'org_keys', N'org_keys', N'casekey', N'Lower Key', NULL,
                 N'private', N'active', 0, @timestamp, @timestamp, 1),
                (N'tpl_accent_plain', N'org_keys', N'org_keys', N'Cafe', N'Cafe Key', NULL,
                 N'private', N'active', 0, @timestamp, @timestamp, 1),
                (N'tpl_accent_marked', N'org_keys', N'org_keys', N'Café', N'Café Key', NULL,
                 N'private', N'active', 0, @timestamp, @timestamp, 1);
            """,
            ("@timestamp", Timestamp));
        await OrganizationSqlServerTests.ExpectUniqueViolationAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, organization_id, [key], name, description,
                 visibility, status, latest_published_version_no, created_at, updated_at, row_version)
            VALUES
                (N'tpl_dup', N'org_keys', N'org_keys', N'casekey', N'Duplicate Key', NULL,
                 N'private', N'active', 0, @timestamp, @timestamp, 1);
            """,
            ("@timestamp", Timestamp));

        await InsertUnitAsync(connection, "org_keys", "unit_code_upper", "CodeCase", "Upper Code");
        await InsertUnitAsync(connection, "org_keys", "unit_code_lower", "codecase", "Lower Code");
        await OrganizationSqlServerTests.ExpectUniqueViolationAsync(
            connection,
            """
            INSERT INTO dbo.organization_units
                (unit_id, organization_id, parent_unit_id, unit_type, name, name_normalized,
                 code, description, status, effective_from, effective_to, source_template_version_id,
                 source_template_element_key, created_at, updated_at, row_version)
            VALUES
                (N'unit_code_dup', N'org_keys', NULL, N'team', N'Duplicate Code', N'duplicate code',
                 N'codecase', NULL, N'active', N'2026-01-01', NULL, NULL, NULL, @timestamp, @timestamp, 1);
            """,
            ("@timestamp", Timestamp));
    }

    [OrganizationSqlServerFact]
    public async Task Hash_and_published_version_checks_are_case_sensitive()
    {
        await using var scope = await OrganizationSqlServerTests.CreateInitializedScopeAsync();
        await using var connection = await OrganizationSqlServerTests.OpenAsync(scope);
        await OrganizationSqlServerTests.SetTenantContextAsync(connection, "org_hash");

        await InsertOrganizationAsync(connection, "org_hash", "Hash Org");
        await OrganizationSqlServerTests.ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, organization_id, [key], name, description,
                 visibility, status, latest_published_version_no, created_at, updated_at, row_version)
            VALUES
                (N'tpl_hash', N'org_hash', N'org_hash', N'hash-key', N'Hash Key', NULL,
                 N'private', N'active', 1, @timestamp, @timestamp, 1);
            """,
            ("@timestamp", Timestamp));

        await ExpectSqlErrorAsync(
            connection,
            """
            INSERT INTO dbo.organization_template_versions
                (template_version_id, organization_id, template_id, version_no, status, changelog,
                 content_hash, published_at, published_by_principal_id, created_at, row_version)
            VALUES
                (N'tv_bad_hash', N'org_hash', N'tpl_hash', 1, N'published', N'ChangeLog',
                 @hash, @publishedAt, N'principal_hash', @timestamp, 1);
            """,
            547,
            ("@hash", UpperHash),
            ("@publishedAt", PublishedTimestamp),
            ("@timestamp", Timestamp));

        await OrganizationSqlServerTests.ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_template_versions
                (template_version_id, organization_id, template_id, version_no, status, changelog,
                 content_hash, published_at, published_by_principal_id, created_at, row_version)
            VALUES
                (N'tv_published', N'org_hash', N'tpl_hash', 1, N'published', N'ChangeLog',
                 @hash, @publishedAt, N'principal_hash', @timestamp, 1);
            """,
            ("@hash", LowerHash),
            ("@publishedAt", PublishedTimestamp),
            ("@timestamp", Timestamp));

        var updateError = await ExpectSqlErrorAsync(
            connection,
            "UPDATE dbo.organization_template_versions SET changelog = N'changelog' WHERE template_version_id = N'tv_published';",
            50004);
        Assert.Contains("Published template versions are immutable", updateError.Message);

        await ExpectSqlErrorAsync(
            connection,
            "UPDATE dbo.organization_template_versions SET status = N'Published' WHERE template_version_id = N'tv_published';",
            547);
    }

    [OrganizationSqlServerFact]
    public async Task Trailing_space_length_and_trim_checks_follow_sqlite_rules()
    {
        await using var scope = await OrganizationSqlServerTests.CreateInitializedScopeAsync();
        await using var connection = await OrganizationSqlServerTests.OpenAsync(scope);
        await OrganizationSqlServerTests.SetTenantContextAsync(connection, "org_space");

        await OrganizationSqlServerTests.ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organizations
                (organization_id, display_name, legal_name, description, organization_kind,
                 status, timezone, default_locale, created_at, updated_at, row_version)
            VALUES
                (N'org_space', N'  spaced  ', N'   ', NULL, N'company',
                 N'active', NULL, NULL, @timestamp, @timestamp, 1);
            """,
            ("@timestamp", Timestamp));
        Assert.Equal(
            3,
            await OrganizationSqlServerTests.ScalarIntAsync(
                connection,
                "SELECT LEN(legal_name + N'x') - 1 FROM dbo.organizations WHERE organization_id = N'org_space';"));

        await ExpectSqlErrorAsync(
            connection,
            "UPDATE dbo.organizations SET display_name = N'   ' WHERE organization_id = N'org_space';",
            547);

        var paddedName = "a" + new string(' ', 199);
        await OrganizationSqlServerTests.ExecuteAsync(
            connection,
            "UPDATE dbo.organizations SET display_name = @name WHERE organization_id = N'org_space';",
            ("@name", paddedName));
        Assert.Equal(
            200,
            await OrganizationSqlServerTests.ScalarIntAsync(
                connection,
                "SELECT LEN(display_name + N'x') - 1 FROM dbo.organizations WHERE organization_id = N'org_space';"));

        await ExpectSqlErrorAsync(
            connection,
            "UPDATE dbo.organizations SET display_name = @name WHERE organization_id = N'org_space';",
            2628,
            ("@name", new string('x', 201)));
        await OrganizationSqlServerTests.ExecuteAsync(
            connection,
            "UPDATE dbo.organizations SET legal_name = @name WHERE organization_id = N'org_space';",
            ("@name", "a" + new string(' ', 300)));
        Assert.Equal(
            300,
            await OrganizationSqlServerTests.ScalarIntAsync(
                connection,
                "SELECT LEN(legal_name + N'x') - 1 FROM dbo.organizations WHERE organization_id = N'org_space';"));
    }

    private static Task InsertOrganizationAsync(
        SqlConnection connection,
        string organizationId,
        string displayName) =>
        OrganizationSqlServerTests.ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organizations
                (organization_id, display_name, legal_name, description, organization_kind,
                 status, timezone, default_locale, created_at, updated_at, row_version)
            VALUES
                (@organizationId, @displayName, NULL, NULL, N'company',
                 N'active', NULL, NULL, @timestamp, @timestamp, 1);
            """,
            ("@organizationId", organizationId),
            ("@displayName", displayName),
            ("@timestamp", Timestamp));

    private static Task InsertUnitAsync(
        SqlConnection connection,
        string organizationId,
        string unitId,
        string code,
        string name) =>
        OrganizationSqlServerTests.ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_units
                (unit_id, organization_id, parent_unit_id, unit_type, name, name_normalized,
                 code, description, status, effective_from, effective_to, source_template_version_id,
                 source_template_element_key, created_at, updated_at, row_version)
            VALUES
                (@unitId, @organizationId, NULL, N'team', @name, @nameNormalized,
                 @code, NULL, N'active', N'2026-01-01', NULL, NULL, NULL, @timestamp, @timestamp, 1);
            """,
            ("@unitId", unitId),
            ("@organizationId", organizationId),
            ("@code", code),
            ("@name", name),
            ("@nameNormalized", name.ToLowerInvariant()),
            ("@timestamp", Timestamp));

    private static async Task<SqlException> ExpectSqlErrorAsync(
        SqlConnection connection,
        string sql,
        int errorNumber,
        params (string Name, object? Value)[] parameters)
    {
        var exception = await Assert.ThrowsAsync<SqlException>(
            () => OrganizationSqlServerTests.ExecuteAsync(connection, sql, parameters));
        Assert.Equal(errorNumber, exception.Number);
        return exception;
    }

    private static async Task<string> ScalarStringAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = await command.ExecuteScalarAsync();
        return Convert.ToString(result, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }
}
