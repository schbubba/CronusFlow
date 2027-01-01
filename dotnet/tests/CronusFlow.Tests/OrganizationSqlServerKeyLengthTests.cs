using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;
using CronusFlow.Organization.Data.SqlServer;
using static CronusFlow.Tests.OrganizationSqlServerTests;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationSqlServerTestsKeyLengths
{
    private const string Timestamp = "2026-01-01T00:00:00.0000000+00:00";

    [OrganizationSqlServerFact]
    public async Task Creating_schema_emits_zero_key_length_warnings()
    {
        await using var scope = await OrganizationSqlServerTestScope.CreateAsync();
        using var context = OrganizationSqlServerModuleDatabase.CreateDbContext(
            new OrganizationSqlServerProvider(scope.Options));
        var script = context.Database.GenerateCreateScript();
        var messages = new List<string>();
        await using (var connection = new SqlConnection(scope.Options.CreateConnectionString()))
        {
            await connection.OpenAsync();
            connection.InfoMessage += (_, args) => messages.Add(args.Message);
            foreach (var batch in Regex.Split(script, @"(?im)^\s*GO\s*$"))
            {
                if (string.IsNullOrWhiteSpace(batch))
                {
                    continue;
                }

                await using var command = connection.CreateCommand();
                command.CommandText = batch;
                command.CommandTimeout = 300;
                await command.ExecuteNonQueryAsync();
            }
        }

        var keyWarnings = messages
            .Where(message => message.Contains("key length", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.True(
            keyWarnings.Length == 0,
            $"SQL Server emitted key-length warnings:\n{string.Join("\n", keyWarnings)}");
    }

    [OrganizationSqlServerFact]
    public async Task Key_widths_are_within_limits_and_only_large_json_columns_remain_nvarchar_max()
    {
        await using var scope = await CreateInitializedScopeAsync();
        using var context = OrganizationSqlServerModuleDatabase.CreateDbContext(
            new OrganizationSqlServerProvider(scope.Options));
        var model = context.GetService<IDesignTimeModel>().Model;
        foreach (var entityType in model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                var underlying = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (property.ClrType == typeof(string)
                    || underlying == typeof(DateTimeOffset)
                    || underlying == typeof(DateOnly))
                {
                    Assert.True(
                        property.GetMaxLength() is > 0,
                        $"SQL Server property {entityType.GetTableName()}.{property.GetColumnName()} has no bounded length.");
                }
            }
        }

        await using var connection = await OpenAsync(scope);
        var widths = new Dictionary<string, (string Table, bool Clustered, long Bytes, string Columns)>(
            StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT t.name, i.name, i.type,
                       SUM(CASE WHEN ic.is_included_column = 0 THEN CONVERT(bigint, c.max_length) ELSE 0 END),
                       STRING_AGG(CASE WHEN ic.is_included_column = 1 THEN c.name + N':inc'
                                       ELSE c.name + N':' + ty.name + N'('
                                           + CAST(CASE WHEN ty.name IN (N'nvarchar', N'nchar') THEN c.max_length / 2 ELSE c.max_length END AS nvarchar(10))
                                           + N')' END, N', ')
                           WITHIN GROUP (ORDER BY ic.key_ordinal, ic.index_column_id)
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.indexes AS i ON i.object_id = t.object_id
                JOIN sys.index_columns AS ic
                    ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                JOIN sys.columns AS c
                    ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
                WHERE s.name = N'dbo' AND t.is_ms_shipped = 0 AND i.name IS NOT NULL AND i.type IN (1, 2)
                GROUP BY t.name, i.name, i.type
                ORDER BY t.name, i.name;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var table = reader.GetString(0);
                var name = reader.GetString(1);
                var type = Convert.ToInt32(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture);
                var bytes = reader.GetInt64(3);
                var columns = reader.GetString(4);
                widths[name] = (table, type == 1, bytes, columns);
            }
        }

        Assert.NotEmpty(widths);
        var maxClustered = widths.Values.Where(item => item.Clustered).Max(item => item.Bytes);
        var maxNonclustered = widths.Values.Where(item => !item.Clustered).Max(item => item.Bytes);
        Assert.Equal(512, maxClustered);
        Assert.Equal(1088, maxNonclustered);
        Assert.Equal(1088, widths["org_role_assignments_active_unique"].Bytes);
        Assert.Equal(912, widths["organization_units_active_sibling_name"].Bytes);
        Assert.All(widths.Values, item =>
            Assert.True(
                item.Bytes <= (item.Clustered ? 900 : 1700),
                $"{item.Table} index exceeded its key limit: {item.Columns}"));

        var unbounded = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT t.name + N'.' + c.name
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.columns AS c ON c.object_id = t.object_id
                JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
                WHERE s.name = N'dbo' AND t.is_ms_shipped = 0
                  AND ty.name = N'nvarchar' AND c.max_length = -1
                ORDER BY t.name, c.name;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                unbounded.Add(reader.GetString(0));
            }
        }

        Assert.Equal(
            new[]
            {
                "template_instantiations.summary_json",
                "template_update_proposals.diff_summary_json",
            },
            unbounded);

        await using (var command = connection.CreateCommand())
        {
            command.CommandText =
                """
                SELECT t.name, c.name, ty.name, c.max_length
                FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.columns AS c ON c.object_id = t.object_id
                JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
                WHERE s.name = N'dbo' AND t.is_ms_shipped = 0 AND t.name <> N'storyforge_schema'
                  AND (c.name LIKE N'%[_]at' OR c.name IN (N'valid_from', N'valid_to', N'effective_from', N'effective_to'));
                """;
            await using var reader = await command.ExecuteReaderAsync();
            var dateColumns = 0;
            var timestampColumns = 0;
            while (await reader.ReadAsync())
            {
                var table = reader.GetString(0);
                var column = reader.GetString(1);
                var type = reader.GetString(2);
                var bytes = reader.GetInt16(3);
                Assert.True(type is "nvarchar" or "nchar", $"{table}.{column} must use a bounded string type.");
                if (column.EndsWith("_at", StringComparison.Ordinal))
                {
                    Assert.Equal(66, bytes);
                    timestampColumns++;
                }
                else
                {
                    Assert.Equal(20, bytes);
                    dateColumns++;
                }
            }

            Assert.True(timestampColumns > 0);
            Assert.True(dateColumns > 0);
        }
    }

    [OrganizationSqlServerFact]
    public async Task Maximum_length_values_pass_and_over_limit_values_fail()
    {
        Assert.Equal(33, Timestamp.Length);
        await using var scope = await CreateInitializedScopeAsync();
        await using var connection = await OpenAsync(scope);
        var orgId = new string('o', 128);
        var displayName = new string('n', 200);
        var legalName = new string('l', 300);
        var description = new string('d', 2000);
        var timezone = new string('z', 64);
        var locale = new string('e', 16);
        await SetTenantContextAsync(connection, orgId);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organizations
                (organization_id, display_name, legal_name, description, organization_kind,
                 status, timezone, default_locale, created_at, updated_at, row_version)
            VALUES
                (@orgId, @displayName, @legalName, @description, N'company',
                 N'active', @timezone, @locale, @timestamp, @timestamp, 1);
            """,
            ("@orgId", orgId),
            ("@displayName", displayName),
            ("@legalName", legalName),
            ("@description", description),
            ("@timezone", timezone),
            ("@locale", locale),
            ("@timestamp", Timestamp));
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.organizations;"));
        Assert.Equal(
            200,
            await ScalarIntAsync(
                connection,
                "SELECT LEN(display_name) FROM dbo.organizations WHERE organization_id = @orgId;",
                ("@orgId", orgId)));
        await ExecuteAsync(
            connection,
            """
            UPDATE dbo.organizations
            SET display_name = @displayName,
                legal_name = @legalName,
                description = @description,
                timezone = @timezone,
                default_locale = @locale,
                updated_at = @timestamp
            WHERE organization_id = @orgId;
            """,
            ("@orgId", orgId),
            ("@displayName", new string('N', 200)),
            ("@legalName", new string('L', 300)),
            ("@description", new string('D', 2000)),
            ("@timezone", new string('Z', 64)),
            ("@locale", new string('E', 16)),
            ("@timestamp", Timestamp));

        foreach (var (sql, parameterName, value) in new[]
                 {
                     ("UPDATE dbo.organizations SET display_name = @value WHERE organization_id = @orgId;", "@value", new string('x', 201)),
                     ("UPDATE dbo.organizations SET legal_name = @value WHERE organization_id = @orgId;", "@value", new string('x', 301)),
                     ("UPDATE dbo.organizations SET description = @value WHERE organization_id = @orgId;", "@value", new string('x', 2001)),
                     ("UPDATE dbo.organizations SET timezone = @value WHERE organization_id = @orgId;", "@value", new string('x', 65)),
                     ("UPDATE dbo.organizations SET default_locale = @value WHERE organization_id = @orgId;", "@value", new string('x', 17)),
                     ("UPDATE dbo.organizations SET organization_kind = @value WHERE organization_id = @orgId;", "@value", new string('x', 20)),
                     ("UPDATE dbo.organizations SET status = @value WHERE organization_id = @orgId;", "@value", new string('x', 9)),
                 })
        {
            await ExpectRejectedAsync(
                connection,
                sql,
                (parameterName, value),
                ("@orgId", orgId));
        }

        var templateId = "t" + new string('t', 127);
        var templateKey = new string('k', 128);
        var templateName = new string('m', 200);
        var templateDescription = new string('d', 2000);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, organization_id, [key], name, description,
                 visibility, status, latest_published_version_no, created_at, updated_at, row_version)
            VALUES
                (@templateId, @orgId, @orgId, @templateKey, @templateName, @templateDescription,
                 N'private', N'active', 0, @timestamp, @timestamp, 1);
            """,
            ("@templateId", templateId),
            ("@orgId", orgId),
            ("@templateKey", templateKey),
            ("@templateName", templateName),
            ("@templateDescription", templateDescription),
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            """
            UPDATE dbo.organization_templates
            SET [key] = @templateKey, name = @templateName, description = @templateDescription,
                updated_at = @timestamp
            WHERE template_id = @templateId;
            """,
            ("@templateId", templateId),
            ("@templateKey", new string('K', 128)),
            ("@templateName", new string('M', 200)),
            ("@templateDescription", new string('D', 2000)),
            ("@timestamp", Timestamp));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.organization_templates SET [key] = @value WHERE template_id = @templateId;",
            ("@value", new string('x', 129)),
            ("@templateId", templateId));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.organization_templates SET name = @value WHERE template_id = @templateId;",
            ("@value", new string('x', 201)),
            ("@templateId", templateId));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.organization_templates SET description = @value WHERE template_id = @templateId;",
            ("@value", new string('x', 2001)),
            ("@templateId", templateId));
        await ExpectUniqueViolationAsync(
            connection,
            """
            INSERT INTO dbo.organization_templates
                (template_id, owner_organization_id, organization_id, [key], name, description,
                 visibility, status, latest_published_version_no, created_at, updated_at, row_version)
            VALUES
                (@duplicateId, @orgId, @orgId, @templateKey, N'Duplicate', NULL,
                 N'private', N'active', 0, @timestamp, @timestamp, 1);
            """,
            ("@duplicateId", "u" + new string('u', 127)),
            ("@orgId", orgId),
            ("@templateKey", new string('K', 128)),
            ("@timestamp", Timestamp));

        var versionId = "v" + new string('v', 127);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_template_versions
                (template_version_id, organization_id, template_id, version_no, status, changelog,
                 content_hash, published_at, published_by_principal_id, created_at, row_version)
            VALUES
                (@versionId, @orgId, @templateId, 1, N'draft', @changelog,
                 NULL, NULL, NULL, @timestamp, 1);
            """,
            ("@versionId", versionId),
            ("@orgId", orgId),
            ("@templateId", templateId),
            ("@changelog", new string('g', 2000)),
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            "UPDATE dbo.organization_template_versions SET changelog = @changelog WHERE template_version_id = @versionId;",
            ("@versionId", versionId),
            ("@changelog", new string('G', 2000)));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.organization_template_versions SET changelog = @value WHERE template_version_id = @versionId;",
            ("@value", new string('x', 2001)),
            ("@versionId", versionId));

        var instantiationId = "i" + new string('i', 127);
        var json = new string('j', 20000);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.template_instantiations
                (instantiation_id, organization_id, adoption_id, template_version_id, mode,
                 started_at, completed_at, status, summary_json, actor_principal_id)
            VALUES
                (@instantiationId, @orgId, NULL, @versionId, N'initial',
                 @timestamp, NULL, N'previewed', @summaryJson, @actorPrincipalId);
            """,
            ("@instantiationId", instantiationId),
            ("@orgId", orgId),
            ("@versionId", versionId),
            ("@timestamp", Timestamp),
            ("@summaryJson", json),
            ("@actorPrincipalId", new string('p', 128)));
        Assert.Equal(
            20000,
            await ScalarIntAsync(
                connection,
                "SELECT LEN(summary_json) FROM dbo.template_instantiations WHERE instantiation_id = @id;",
                ("@id", instantiationId)));
        await ExecuteAsync(
            connection,
            "UPDATE dbo.template_instantiations SET summary_json = @json WHERE instantiation_id = @id;",
            ("@id", instantiationId),
            ("@json", new string('J', 20000)));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.template_instantiations SET summary_json = @json WHERE instantiation_id = @id;",
            ("@id", instantiationId),
            ("@json", new string('x', 20001)));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.template_instantiations SET actor_principal_id = @value WHERE instantiation_id = @id;",
            ("@id", instantiationId),
            ("@value", new string('x', 129)));

        var secondVersionId = "w" + new string('w', 127);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_template_versions
                (template_version_id, organization_id, template_id, version_no, status, changelog,
                 content_hash, published_at, published_by_principal_id, created_at, row_version)
            VALUES
                (@versionId, @orgId, @templateId, 2, N'draft', NULL,
                 NULL, NULL, NULL, @timestamp, 1);
            """,
            ("@versionId", secondVersionId),
            ("@orgId", orgId),
            ("@templateId", templateId),
            ("@timestamp", Timestamp));
        var adoptionId = "p" + new string('p', 127);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_template_adoptions
                (adoption_id, organization_id, template_version_id, template_id, adopted_at,
                 adopted_by_principal_id, status, row_version)
            VALUES
                (@adoptionId, @orgId, @versionId, @templateId, @timestamp,
                 @adoptedBy, N'active', 1);
            """,
            ("@adoptionId", adoptionId),
            ("@orgId", orgId),
            ("@versionId", versionId),
            ("@templateId", templateId),
            ("@timestamp", Timestamp),
            ("@adoptedBy", new string('a', 128)));
        var proposalId = "q" + new string('q', 127);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.template_update_proposals
                (proposal_id, organization_id, adoption_id, from_version_id, to_version_id, status,
                 diff_summary_json, created_by_principal_id, approved_by_principal_id, created_at,
                 decided_at, row_version)
            VALUES
                (@proposalId, @orgId, @adoptionId, @fromVersionId, @toVersionId, N'previewed',
                 @diffSummaryJson, @createdBy, NULL, @timestamp, NULL, 1);
            """,
            ("@proposalId", proposalId),
            ("@orgId", orgId),
            ("@adoptionId", adoptionId),
            ("@fromVersionId", versionId),
            ("@toVersionId", secondVersionId),
            ("@diffSummaryJson", new string('j', 20000)),
            ("@createdBy", new string('p', 128)),
            ("@timestamp", Timestamp));
        Assert.Equal(
            20000,
            await ScalarIntAsync(
                connection,
                "SELECT LEN(diff_summary_json) FROM dbo.template_update_proposals WHERE proposal_id = @id;",
                ("@id", proposalId)));
        await ExecuteAsync(
            connection,
            "UPDATE dbo.template_update_proposals SET diff_summary_json = @json WHERE proposal_id = @id;",
            ("@id", proposalId),
            ("@json", new string('J', 20000)));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.template_update_proposals SET diff_summary_json = @json WHERE proposal_id = @id;",
            ("@id", proposalId),
            ("@json", new string('x', 20001)));

        var unitA = "a" + new string('a', 127);
        var unitB = "b" + new string('b', 127);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_units
                (unit_id, organization_id, parent_unit_id, unit_type, name, name_normalized,
                 code, description, status, effective_from, effective_to, source_template_version_id,
                 source_template_element_key, created_at, updated_at, row_version)
            VALUES
                (@unitId, @orgId, NULL, N'department', @name, @normalizedName,
                 @code, NULL, N'active', N'2026-01-01', NULL, NULL,
                 NULL, @timestamp, @timestamp, 1);
            """,
            ("@unitId", unitA),
            ("@orgId", orgId),
            ("@name", new string('n', 200)),
            ("@normalizedName", new string('a', 200)),
            ("@code", new string('c', 40)),
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_units
                (unit_id, organization_id, parent_unit_id, unit_type, name, name_normalized,
                 code, description, status, effective_from, effective_to, source_template_version_id,
                 source_template_element_key, created_at, updated_at, row_version)
            VALUES
                (@unitId, @orgId, NULL, N'department', @name, @normalizedName,
                 @code, NULL, N'active', N'2026-01-01', NULL, NULL,
                 NULL, @timestamp, @timestamp, 1);
            """,
            ("@unitId", unitB),
            ("@orgId", orgId),
            ("@name", new string('m', 200)),
            ("@normalizedName", new string('b', 200)),
            ("@code", new string('d', 40)),
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_unit_closure
                (organization_id, ancestor_unit_id, descendant_unit_id, depth)
            VALUES (@orgId, @ancestor, @descendant, 1);
            """,
            ("@orgId", orgId),
            ("@ancestor", unitA),
            ("@descendant", unitB));
        await ExpectUniqueViolationAsync(
            connection,
            """
            INSERT INTO dbo.organization_unit_closure
                (organization_id, ancestor_unit_id, descendant_unit_id, depth)
            VALUES (@orgId, @ancestor, @descendant, 1);
            """,
            ("@orgId", orgId),
            ("@ancestor", unitA),
            ("@descendant", unitB));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.organization_units SET code = @value WHERE unit_id = @unitId;",
            ("@value", new string('x', 41)),
            ("@unitId", unitA));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.organization_units SET name_normalized = @value WHERE unit_id = @unitId;",
            ("@value", new string('x', 201)),
            ("@unitId", unitA));
        await ExpectUniqueViolationAsync(
            connection,
            """
            INSERT INTO dbo.organization_units
                (unit_id, organization_id, parent_unit_id, unit_type, name, name_normalized,
                 code, description, status, effective_from, effective_to, source_template_version_id,
                 source_template_element_key, created_at, updated_at, row_version)
            VALUES
                (@unitId, @orgId, NULL, N'department', N'Duplicate', @nameNormalized,
                 N'duplicate-code', NULL, N'active', N'2026-01-01', NULL, NULL,
                 NULL, @timestamp, @timestamp, 1);
            """,
            ("@unitId", "c" + new string('c', 127)),
            ("@orgId", orgId),
            ("@nameNormalized", new string('a', 200)),
            ("@timestamp", Timestamp));

        var roleId = "r" + new string('r', 127);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organizational_roles
                (org_role_id, organization_id, code, name, description, scope_kind, status,
                 source_template_version_id, source_template_element_key, created_at, updated_at, row_version)
            VALUES
                (@roleId, @orgId, @code, @name, NULL, N'organization', N'active',
                 NULL, NULL, @timestamp, @timestamp, 1);
            """,
            ("@roleId", roleId),
            ("@orgId", orgId),
            ("@code", new string('c', 64)),
            ("@name", new string('n', 200)),
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            "UPDATE dbo.organizational_roles SET code = @code, name = @name WHERE org_role_id = @roleId;",
            ("@roleId", roleId),
            ("@code", new string('C', 64)),
            ("@name", new string('N', 200)));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.organizational_roles SET code = @value WHERE org_role_id = @roleId;",
            ("@roleId", roleId),
            ("@value", new string('x', 65)));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.organizational_roles SET name = @value WHERE org_role_id = @roleId;",
            ("@roleId", roleId),
            ("@value", new string('x', 201)));

        var authorityId = "h" + new string('h', 127);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.approval_authorities
                (authority_id, organization_id, authority_code, title, description, action_scope,
                 requires_human, include_ancestor_unit_scopes, status, created_at, updated_at, row_version)
            VALUES
                (@authorityId, @orgId, @authorityCode, @title, NULL, @actionScope,
                 0, 0, N'active', @timestamp, @timestamp, 1);
            """,
            ("@authorityId", authorityId),
            ("@orgId", orgId),
            ("@authorityCode", new string('v', 100)),
            ("@title", new string('t', 200)),
            ("@actionScope", new string('s', 100)),
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organizational_role_authorities
                (org_role_id, authority_id, organization_id, constraint_json, created_at)
            VALUES (@roleId, @authorityId, @orgId, @constraintJson, @timestamp);
            """,
            ("@roleId", roleId),
            ("@authorityId", authorityId),
            ("@orgId", orgId),
            ("@constraintJson", new string('j', 1000)),
            ("@timestamp", Timestamp));
        await ExpectUniqueViolationAsync(
            connection,
            """
            INSERT INTO dbo.organizational_role_authorities
                (org_role_id, authority_id, organization_id, constraint_json, created_at)
            VALUES (@roleId, @authorityId, @orgId, NULL, @timestamp);
            """,
            ("@roleId", roleId),
            ("@authorityId", authorityId),
            ("@orgId", orgId),
            ("@timestamp", Timestamp));
        await ExpectRejectedAsync(
            connection,
            "UPDATE dbo.approval_authorities SET authority_code = @value WHERE authority_id = @authorityId;",
            ("@authorityId", authorityId),
            ("@value", new string('x', 101)));

        var assignmentId = "s" + new string('s', 127);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organizational_role_assignments
                (assignment_id, organization_id, org_role_id, holder_kind, human_member_id, agent_id,
                 scope_kind, scope_unit_id, effective_from, effective_to, status,
                 assigned_by_principal_id, notes, created_at, updated_at, row_version)
            VALUES
                (@assignmentId, @orgId, @roleId, N'human', @humanMemberId, NULL,
                 N'unit', @scopeUnitId, N'2026-01-01', NULL, N'active',
                 @assignedBy, @notes, @timestamp, @timestamp, 1);
            """,
            ("@assignmentId", assignmentId),
            ("@orgId", orgId),
            ("@roleId", roleId),
            ("@humanMemberId", new string('h', 128)),
            ("@scopeUnitId", unitA),
            ("@assignedBy", new string('p', 128)),
            ("@notes", new string('n', 500)),
            ("@timestamp", Timestamp));
        Assert.Equal(
            128,
            await ScalarIntAsync(
                connection,
                "SELECT LEN(holder_key) FROM dbo.organizational_role_assignments WHERE assignment_id = @id;",
                ("@id", assignmentId)));
        Assert.Equal(
            128,
            await ScalarIntAsync(
                connection,
                "SELECT LEN(scope_unit_key) FROM dbo.organizational_role_assignments WHERE assignment_id = @id;",
                ("@id", assignmentId)));
        await ExpectUniqueViolationAsync(
            connection,
            """
            INSERT INTO dbo.organizational_role_assignments
                (assignment_id, organization_id, org_role_id, holder_kind, human_member_id, agent_id,
                 scope_kind, scope_unit_id, effective_from, effective_to, status,
                 assigned_by_principal_id, notes, created_at, updated_at, row_version)
            VALUES
                (@duplicateId, @orgId, @roleId, N'human', @humanMemberId, NULL,
                 N'unit', @scopeUnitId, N'2026-01-01', NULL, N'active',
                 @assignedBy, NULL, @timestamp, @timestamp, 1);
            """,
            ("@duplicateId", "q" + new string('q', 127)),
            ("@orgId", orgId),
            ("@roleId", roleId),
            ("@humanMemberId", new string('h', 128)),
            ("@scopeUnitId", unitA),
            ("@assignedBy", new string('p', 128)),
            ("@timestamp", Timestamp));
        await ExecuteAsync(
            connection,
            """
            UPDATE dbo.organizational_role_assignments
            SET human_member_id = @humanMemberId, notes = @notes, updated_at = @timestamp
            WHERE assignment_id = @assignmentId;
            """,
            ("@assignmentId", assignmentId),
            ("@humanMemberId", new string('H', 128)),
            ("@notes", new string('N', 500)),
            ("@timestamp", Timestamp));
        foreach (var (sql, parameterName, value) in new[]
                 {
                     ("UPDATE dbo.organizational_role_assignments SET human_member_id = @value WHERE assignment_id = @id;", "@value", new string('x', 129)),
                     ("UPDATE dbo.organizational_role_assignments SET notes = @value WHERE assignment_id = @id;", "@value", new string('x', 501)),
                     ("UPDATE dbo.organizational_role_assignments SET assigned_by_principal_id = @value WHERE assignment_id = @id;", "@value", new string('x', 129)),
                 })
        {
            await ExpectRejectedAsync(
                connection,
                sql,
                (parameterName, value),
                ("@id", assignmentId));
        }
    }

    [OrganizationSqlServerFact]
    public async Task Schema_validation_rejects_keys_wider_than_sql_server_limits()
    {
        await using var scope = await OrganizationSqlServerTestScope.CreateAsync();
        await using var connection = await OpenAsync(scope);
        await ExecuteAsync(
            connection,
            """
            CREATE TABLE dbo.bad_clustered
                (a nvarchar(500) NOT NULL CONSTRAINT PK_bad_clustered PRIMARY KEY CLUSTERED);
            """);
        var clustered = await ValidateKeyWidthsAsync(connection);
        Assert.False(clustered.Valid);
        Assert.Contains("clustered limit of 900 bytes", clustered.Reason);
        Assert.Contains("PK_bad_clustered", clustered.Reason);
        await ExecuteAsync(connection, "DROP TABLE dbo.bad_clustered;");

        await ExecuteAsync(
            connection,
            """
            CREATE TABLE dbo.bad_nonclustered (a nvarchar(900) NOT NULL);
            CREATE NONCLUSTERED INDEX IX_bad_nonclustered ON dbo.bad_nonclustered (a);
            """);
        var nonclustered = await ValidateKeyWidthsAsync(connection);
        Assert.False(nonclustered.Valid);
        Assert.Contains("nonclustered limit of 1700 bytes", nonclustered.Reason);
        Assert.Contains("IX_bad_nonclustered", nonclustered.Reason);
    }

    private static async Task<CronusFlowSchemaValidation> ValidateKeyWidthsAsync(SqlConnection connection)
    {
        var validatorType = typeof(OrganizationSqlServerModuleDatabase).Assembly.GetType(
            "CronusFlow.Organization.Data.SqlServer.OrganizationSqlServerSchemaValidator",
            throwOnError: true)!;
        var method = validatorType.GetMethod(
            "ValidateKeyWidthsAsync",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var invoked = method.Invoke(null, new object?[] { connection, null, CancellationToken.None });
        var task = invoked as Task<CronusFlowSchemaValidation?>;
        if (task is null)
        {
            var taskProperty = invoked?.GetType().GetProperty(
                "Task",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            task = taskProperty?.GetValue(invoked) as Task<CronusFlowSchemaValidation?>;
        }

        Assert.NotNull(task);
        var validation = await task;
        return validation!;
    }

    private static async Task<SqlException> ExpectRejectedAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        var exception = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(connection, sql, parameters));
        Assert.True(
            exception.Number is 2628 or 547,
            $"Unexpected rejection for '{sql}': {exception.Number} {exception.Message}");
        return exception;
    }
}
