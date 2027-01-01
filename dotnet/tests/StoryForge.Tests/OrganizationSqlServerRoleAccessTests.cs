using Microsoft.Data.SqlClient;
using StoryForge.Data;
using StoryForge.Organization.Data.SqlServer;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class OrganizationSqlServerTestsRoleAccess
{
    private const string Timestamp = "2026-01-01T00:00:00.0000000+00:00";
    private const string OrgA = "org_role_alpha";
    private const string OrgB = "org_role_beta";
    private const string OwnerRole = OrganizationSqlServerSchemaObjects.OwnerRoleName;
    private const string TenantRole = OrganizationSqlServerSchemaObjects.TenantRoleName;
    private const string PlatformRole = OrganizationSqlServerSchemaObjects.PlatformRoleName;

    [OrganizationSqlServerFact]
    public async Task Owner_migration_role_initializes_and_validates_while_tenant_role_is_denied()
    {
        await using var scope = await OrganizationSqlServerTestScope.CreateAsync();
        await OrganizationSqlServerModuleDatabase.ProvisionRolesAsync(
            scope.Options,
            CancellationToken.None);
        var ownerOptions = await scope.CreateRoleLoginAsync(OwnerRole);
        var tenantOptions = await scope.CreateRoleLoginAsync(TenantRole);

        var created = await OrganizationSqlServerModuleDatabase.InitializeAsync(
            ownerOptions,
            CancellationToken.None);
        Assert.Equal(StoryForgeSchemaInitializationKind.Created, created.Kind);

        var ownerValidation = await OrganizationSqlServerModuleDatabase.ValidateCurrentSchemaAsync(
            ownerOptions,
            CancellationToken.None);
        Assert.True(ownerValidation.Valid, ownerValidation.Reason);

        var current = await OrganizationSqlServerModuleDatabase.InitializeAsync(
            ownerOptions,
            CancellationToken.None);
        Assert.Equal(StoryForgeSchemaInitializationKind.Current, current.Kind);
        await OrganizationSqlServerModuleDatabase.ProvisionRolesAsync(
            ownerOptions,
            CancellationToken.None);
        await using (var ownerConnection = new SqlConnection(ownerOptions.CreateConnectionString()))
        {
            await ownerConnection.OpenAsync();
            Assert.Equal(
                0,
                await ScalarIntAsync(
                    ownerConnection,
                    "SELECT CASE WHEN IS_MEMBER(N'db_owner') = 1 OR IS_SRVROLEMEMBER(N'sysadmin') = 1 THEN 1 ELSE 0 END;"));
        }

        var denied = await Assert.ThrowsAsync<StoryForgeSchemaException>(() =>
            OrganizationSqlServerModuleDatabase.InitializeAsync(
                tenantOptions,
                CancellationToken.None));
        Assert.Equal("schema_permission_denied", denied.Code);

        var tenantValidation = await OrganizationSqlServerModuleDatabase
            .ValidateCurrentSchemaAsync(tenantOptions, CancellationToken.None);
        Assert.False(tenantValidation.Valid);
        Assert.Contains("owner/migration role", tenantValidation.Reason, StringComparison.Ordinal);

        var provisioningDenied = await Assert.ThrowsAsync<StoryForgeSchemaException>(() =>
            OrganizationSqlServerModuleDatabase.ProvisionRolesAsync(
                tenantOptions,
                CancellationToken.None));
        Assert.Equal("schema_permission_denied", provisioningDenied.Code);

        await using var connection = await OpenAsync(scope.Options);
        Assert.Equal(
            1,
            await ScalarIntAsync(
                connection,
                "SELECT COUNT(*) FROM dbo.storyforge_schema WHERE module_name = N'organization';"));
        Assert.Equal(
            1,
            await ScalarIntAsync(
                connection,
                "SELECT schema_version FROM dbo.storyforge_schema WHERE module_name = N'organization';"));
    }

    [OrganizationSqlServerFact]
    public async Task Owner_role_provisioning_repairs_existing_role_without_grants()
    {
        await using var scope = await OrganizationSqlServerTestScope.CreateAsync();
        await using (var connection = await OpenAsync(scope.Options))
        {
            await ExecuteAsync(connection, "CREATE ROLE [storyforge_organization_owner];");
        }

        await OrganizationSqlServerModuleDatabase.ProvisionRolesAsync(
            scope.Options,
            CancellationToken.None);
        var ownerOptions = await scope.CreateRoleLoginAsync(OwnerRole);
        var created = await OrganizationSqlServerModuleDatabase.InitializeAsync(
            ownerOptions,
            CancellationToken.None);
        Assert.Equal(StoryForgeSchemaInitializationKind.Created, created.Kind);
        var validation = await OrganizationSqlServerModuleDatabase.ValidateCurrentSchemaAsync(
            ownerOptions,
            CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);
    }

    [OrganizationSqlServerFact]
    public async Task Role_grants_and_denials_match_the_least_privilege_model()
    {
        await using var scope = await CreateInitializedScopeAsync();
        var ownerLogin = await scope.CreateRoleLoginAsync(OwnerRole);
        var tenantLogin = await scope.CreateRoleLoginAsync(TenantRole);
        var platformLogin = await scope.CreateRoleLoginAsync(PlatformRole);

        await using (var connection = await OpenAsync(scope.Options))
        {
            var roles = await ReadStringsAsync(
                connection,
                """
                SELECT name
                FROM sys.database_principals
                WHERE type = N'R'
                  AND name IN (
                      N'storyforge_organization_owner',
                      N'storyforge_tenant_app',
                      N'storyforge_platform')
                ORDER BY name;
                """);
            Assert.Equal(
                new[] { OwnerRole, PlatformRole, TenantRole },
                roles.OrderBy(role => role, StringComparer.Ordinal).ToArray());

            Assert.Equal(
                0,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.database_role_members AS membership
                    JOIN sys.database_principals AS role_principal
                      ON role_principal.principal_id = membership.role_principal_id
                    JOIN sys.database_principals AS member_principal
                      ON member_principal.principal_id = membership.member_principal_id
                    WHERE member_principal.name IN (
                        N'storyforge_organization_owner',
                        N'storyforge_tenant_app',
                        N'storyforge_platform');
                    """));

            Assert.Equal(
                128,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.database_permissions AS p
                    JOIN sys.database_principals AS grantee
                      ON grantee.principal_id = p.grantee_principal_id
                    WHERE grantee.name = N'storyforge_tenant_app'
                      AND p.class = 1
                      AND p.minor_id = 0
                      AND p.state = N'G'
                      AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
                    """));
            Assert.Equal(
                32,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(DISTINCT p.major_id)
                    FROM sys.database_permissions AS p
                    JOIN sys.database_principals AS grantee
                      ON grantee.principal_id = p.grantee_principal_id
                    WHERE grantee.name = N'storyforge_tenant_app'
                      AND p.class = 1
                      AND p.minor_id = 0
                      AND p.state = N'G'
                      AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
                    """));
            Assert.Equal(
                4,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.database_permissions AS p
                    JOIN sys.database_principals AS grantee
                      ON grantee.principal_id = p.grantee_principal_id
                    WHERE grantee.name = N'storyforge_tenant_app'
                      AND p.class = 1
                      AND p.major_id = OBJECT_ID(N'dbo.storyforge_schema')
                      AND p.state = N'D'
                      AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
                    """));

            Assert.Equal(
                64,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.database_permissions AS p
                    JOIN sys.database_principals AS grantee
                      ON grantee.principal_id = p.grantee_principal_id
                    WHERE grantee.name = N'storyforge_platform'
                      AND p.class = 1
                      AND p.minor_id = 0
                      AND p.state = N'G'
                      AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
                    """));
            Assert.Equal(
                16,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(DISTINCT p.major_id)
                    FROM sys.database_permissions AS p
                    JOIN sys.database_principals AS grantee
                      ON grantee.principal_id = p.grantee_principal_id
                    WHERE grantee.name = N'storyforge_platform'
                      AND p.class = 1
                      AND p.minor_id = 0
                      AND p.state = N'G'
                      AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
                    """));
            Assert.Equal(
                4,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.database_permissions AS p
                    JOIN sys.database_principals AS grantee
                      ON grantee.principal_id = p.grantee_principal_id
                    WHERE grantee.name = N'storyforge_platform'
                      AND p.class = 1
                      AND p.major_id = OBJECT_ID(N'dbo.storyforge_schema')
                      AND p.state = N'D'
                      AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
                    """));
            Assert.Equal(
                0,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.database_permissions AS p
                    JOIN sys.database_principals AS grantee
                      ON grantee.principal_id = p.grantee_principal_id
                    WHERE grantee.name = N'storyforge_platform'
                      AND p.class = 1
                      AND OBJECT_NAME(p.major_id) IN (
                          N'organizations',
                          N'organization_units',
                          N'organization_template_adoptions',
                          N'template_instantiations',
                          N'template_update_proposals');
                    """));
            Assert.Equal(
                10,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.database_permissions AS p
                    JOIN sys.database_principals AS grantee
                      ON grantee.principal_id = p.grantee_principal_id
                    WHERE grantee.name = N'storyforge_tenant_app'
                      AND p.class = 0
                      AND p.state = N'D'
                      AND p.permission_name IN (
                          N'ALTER ANY SECURITY POLICY',
                          N'ALTER ANY ROLE',
                          N'ALTER ANY SCHEMA',
                          N'CREATE TABLE',
                          N'CREATE VIEW',
                          N'CREATE FUNCTION',
                          N'CREATE PROCEDURE',
                          N'CREATE TYPE',
                          N'CREATE SYNONYM',
                          N'VIEW DEFINITION');
                    """));
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.database_permissions AS p
                    JOIN sys.database_principals AS grantee
                      ON grantee.principal_id = p.grantee_principal_id
                    WHERE grantee.name = N'storyforge_tenant_app'
                      AND p.class = 3
                      AND p.major_id = SCHEMA_ID(N'dbo')
                      AND p.state = N'D'
                      AND p.permission_name = N'ALTER';
                    """));
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.database_permissions AS p
                    JOIN sys.database_principals AS grantee
                      ON grantee.principal_id = p.grantee_principal_id
                    WHERE grantee.name = N'storyforge_organization_owner'
                      AND p.class = 0
                      AND p.permission_name = N'ALTER ANY SECURITY POLICY'
                      AND p.state IN (N'G', N'W');
                    """));
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.database_permissions AS p
                    JOIN sys.database_principals AS grantee
                      ON grantee.principal_id = p.grantee_principal_id
                    WHERE grantee.name = N'storyforge_organization_owner'
                      AND p.class = 3
                      AND p.major_id = SCHEMA_ID(N'dbo')
                      AND p.permission_name = N'CONTROL'
                      AND p.state IN (N'G', N'W');
                    """));
            Assert.Equal(
                0,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.tables AS t
                    JOIN sys.database_principals AS owner
                      ON owner.principal_id = t.principal_id
                    WHERE owner.name IN (
                        @tenantLogin, N'storyforge_tenant_app',
                        @platformLogin, N'storyforge_platform');
                    """,
                    ("@tenantLogin", tenantLogin.Username),
                    ("@platformLogin", platformLogin.Username)));
        }

        await using var tenantConnection = new SqlConnection(tenantLogin.CreateConnectionString());
        await tenantConnection.OpenAsync();
        Assert.Equal(
            0,
            await ScalarIntAsync(
                tenantConnection,
                "SELECT CASE WHEN IS_MEMBER(N'db_owner') = 1 THEN 1 ELSE 0 END;"));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                tenantConnection,
                "SELECT CASE WHEN IS_SRVROLEMEMBER(N'sysadmin') = 1 THEN 1 ELSE 0 END;"));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                tenantConnection,
                "SELECT CASE WHEN HAS_PERMS_BY_NAME(NULL, NULL, N'ALTER ANY SECURITY POLICY') = 1 THEN 1 ELSE 0 END;"));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                tenantConnection,
                "SELECT CASE WHEN HAS_PERMS_BY_NAME(NULL, NULL, N'CREATE TABLE') = 1 THEN 1 ELSE 0 END;"));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                tenantConnection,
                "SELECT COUNT(*) FROM sys.tables WHERE principal_id = DATABASE_PRINCIPAL_ID();"));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                tenantConnection,
                "SELECT COUNT(*) FROM sys.security_policies WHERE name = N'TenantIsolationPolicy';"));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                tenantConnection,
                """
                SELECT COUNT(*)
                FROM sys.sql_modules
                WHERE object_id = OBJECT_ID(N'dbo.fn_storyforge_tenant_predicate');
                """));
    }

    [OrganizationSqlServerFact]
    public async Task Tenant_role_cannot_modify_storyforge_schema_or_schema_objects()
    {
        await using var scope = await CreateInitializedScopeAsync();
        await using (var setup = await OpenAsync(scope.Options))
        {
            await SetTenantContextAsync(setup, OrgA);
            await InsertOrganizationAsync(setup, OrgA);
            await ExecuteAsync(
                setup,
                """
                INSERT INTO dbo.organization_templates
                    (template_id, owner_organization_id, organization_id, [key], name,
                     description, visibility, status, latest_published_version_no,
                     created_at, updated_at, row_version)
                VALUES
                    (N'role_tenant_template', N'org_role_alpha', N'org_role_alpha',
                     N'role-tenant-key', N'Role Tenant Template', NULL, N'private',
                     N'active', 0, @timestamp, @timestamp, 1);
                """);
        }

        var tenantOptions = await scope.CreateRoleLoginAsync(TenantRole);
        await using (var connection = new SqlConnection(tenantOptions.CreateConnectionString()))
        {
            await connection.OpenAsync();
            await SetTenantContextAsync(connection, OrgA);
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    connection,
                    "SELECT COUNT(*) FROM dbo.organization_templates WHERE template_id = N'role_tenant_template';"));

            await ExecuteAsync(
                connection,
                """
                INSERT INTO dbo.organization_templates
                    (template_id, owner_organization_id, [key], name,
                     description, visibility, status, latest_published_version_no,
                     created_at, updated_at, row_version)
                VALUES
                    (N'role_tenant_insert', N'org_role_alpha', N'role-tenant-insert-key',
                     N'Role Tenant Insert', NULL, N'private', N'active', 0,
                     @timestamp, @timestamp, 1);
                """);
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    connection,
                    "SELECT COUNT(*) FROM dbo.organization_templates WHERE template_id = N'role_tenant_insert';"));

            foreach (var sql in new[]
                     {
                         "SELECT * FROM dbo.storyforge_schema;",
                         "INSERT INTO dbo.storyforge_schema (module_name, schema_version, provider, initialized_at) VALUES (N'denied', 1, N'sqlserver', N'2026-01-01');",
                         "UPDATE dbo.storyforge_schema SET schema_version = 99;",
                         "DELETE FROM dbo.storyforge_schema;",
                         "CREATE TABLE dbo.tenant_denied_table (id int NOT NULL);",
                         "CREATE VIEW dbo.tenant_denied_view AS SELECT organization_id FROM dbo.organizations;",
                         "CREATE PROCEDURE dbo.tenant_denied_proc AS SELECT 1;",
                         "CREATE TYPE dbo.tenant_denied_type FROM int;",
                         "CREATE SYNONYM dbo.tenant_denied_synonym FOR dbo.organizations;",
                         "CREATE SCHEMA tenant_denied_schema AUTHORIZATION dbo;",
                         "ALTER TABLE dbo.organizations ADD extra_column int NULL;",
                         "DROP TABLE dbo.organizations;",
                         "CREATE FUNCTION dbo.fn_tenant_denied() RETURNS int AS BEGIN RETURN 1; END;",
                         "CREATE SECURITY POLICY dbo.TenantDeniedPolicy ADD FILTER PREDICATE dbo.fn_storyforge_tenant_predicate([organization_id]) ON dbo.organizations;",
                         "ALTER SECURITY POLICY dbo.TenantIsolationPolicy WITH (STATE = OFF);",
                         "DROP SECURITY POLICY dbo.TenantIsolationPolicy;",
                         "CREATE ROLE [tenant_denied_role];",
                         "ALTER ROLE [storyforge_tenant_app] ADD MEMBER tenant_rls_user;",
                         "SELECT * FROM dbo.fn_storyforge_tenant_predicate(N'org_role_alpha');",
                     })
            {
                var exception = await Assert.ThrowsAsync<SqlException>(
                    () => ExecuteAsync(connection, sql));
                Assert.True(
                    exception.Number is 229 or 262 or 297 or 1088 or 15151 or 15247 or 33268 or 3701,
                    $"Unexpected permission error for '{sql}': {exception.Number} {exception.Message}");
            }

            Assert.Equal(
                0,
                await ScalarIntAsync(
                    connection,
                    "SELECT COUNT(*) FROM sys.database_principals WHERE name = N'tenant_denied_role';"));
            Assert.Equal(
                0,
                await ScalarIntAsync(
                    connection,
                    "SELECT COUNT(*) FROM sys.security_policies WHERE name = N'TenantIsolationPolicy';"));
            Assert.Equal(
                0,
                await ScalarIntAsync(
                    connection,
                    """
                    SELECT COUNT(*)
                    FROM sys.sql_modules
                    WHERE object_id = OBJECT_ID(N'dbo.fn_storyforge_tenant_predicate');
                    """));
        }

        await using (var verify = await OpenAsync(scope.Options))
        {
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    verify,
                    "SELECT schema_version FROM dbo.storyforge_schema WHERE module_name = N'organization';"));
            Assert.Equal(
                1,
                await ScalarIntAsync(
                    verify,
                    """
                    SELECT COUNT(*)
                    FROM sys.security_policies
                    WHERE name = N'TenantIsolationPolicy' AND is_enabled = 1;
                    """));
        }

        var validation = await OrganizationSqlServerModuleDatabase.ValidateCurrentSchemaAsync(
            scope.Options,
            CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);
    }

    [OrganizationSqlServerFact]
    public async Task Tenant_role_login_uses_own_tenant_rows_and_cannot_read_platform_rows()
    {
        await using var scope = await CreateInitializedScopeAsync();
        await using (var setup = await OpenAsync(scope.Options))
        {
            await SetTenantContextAsync(setup, OrgA);
            await InsertOrganizationAsync(setup, OrgA);
            await ExecuteAsync(
                setup,
                """
                INSERT INTO dbo.organization_templates
                    (template_id, owner_organization_id, organization_id, [key], name,
                     description, visibility, status, latest_published_version_no,
                     created_at, updated_at, row_version)
                VALUES
                    (N'role_tenant_template', N'org_role_alpha', N'org_role_alpha',
                     N'role-tenant-key', N'Role Tenant Template', NULL, N'private',
                     N'active', 0, @timestamp, @timestamp, 1);
                """);
            await SetTenantContextAsync(setup, "__storyforge_platform__");
            await ExecuteAsync(
                setup,
                """
                INSERT INTO dbo.organization_templates
                    (template_id, owner_organization_id, organization_id, [key], name,
                     description, visibility, status, latest_published_version_no,
                     created_at, updated_at, row_version)
                VALUES
                    (N'role_platform_template', NULL, N'__storyforge_platform__',
                     N'role-platform-key', N'Role Platform Template', NULL, N'platform',
                     N'active', 0, @timestamp, @timestamp, 1);
                """);
        }

        await using (var setup = await OpenAsync(scope.Options))
        {
            await SetTenantContextAsync(setup, OrgB);
            await InsertOrganizationAsync(setup, OrgB);
        }

        var tenantOptions = await scope.CreateRoleLoginAsync(TenantRole);
        await using var connection = new SqlConnection(tenantOptions.CreateConnectionString());
        await connection.OpenAsync();
        await SetTenantContextAsync(connection, null);
        Assert.Equal(
            0,
            await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.organizations;"));

        await SetTenantContextAsync(connection, OrgA);
        Assert.Equal(
            1,
            await ScalarIntAsync(
                connection,
                "SELECT COUNT(*) FROM dbo.organizations WHERE organization_id = N'org_role_alpha';"));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                connection,
                "SELECT COUNT(*) FROM dbo.organizations WHERE organization_id = N'org_role_beta';"));
        Assert.Equal(
            1,
            await ScalarIntAsync(
                connection,
                "SELECT COUNT(*) FROM dbo.organization_templates WHERE template_id = N'role_tenant_template';"));

        await SetTenantContextAsync(connection, "__storyforge_platform__");
        Assert.Equal(
            0,
            await ScalarIntAsync(
                connection,
                "SELECT COUNT(*) FROM dbo.organization_templates WHERE template_id = N'role_platform_template';"));

        await SetTenantContextAsync(connection, OrgB);
        Assert.Equal(
            0,
            await ScalarIntAsync(
                connection,
                "SELECT COUNT(*) FROM dbo.organizations WHERE organization_id = N'org_role_alpha';"));
        Assert.Equal(
            0,
            await ScalarIntAsync(
                connection,
                "SELECT COUNT(*) FROM dbo.organization_templates WHERE template_id = N'role_tenant_template';"));
    }

    [OrganizationSqlServerFact]
    public async Task Schema_validation_rejects_changed_role_permissions()
    {
        var cases = new[]
        {
            (
                "missing tenant table grant",
                "REVOKE SELECT ON dbo.organizations FROM [storyforge_tenant_app];",
                "role permission set does not match"),
            (
                "unexpected platform table grant",
                "GRANT SELECT ON dbo.organizations TO [storyforge_platform];",
                "role permission set does not match"),
            (
                "missing storyforge_schema deny",
                "REVOKE SELECT ON dbo.storyforge_schema FROM [storyforge_tenant_app];",
                "role permission set does not match"),
            (
                "tenant role in db_owner",
                "ALTER ROLE [db_owner] ADD MEMBER [storyforge_tenant_app];",
                "must remain separate"),
            (
                "missing tenant database permission deny",
                "REVOKE ALTER ANY SECURITY POLICY FROM [storyforge_tenant_app];",
                "role permission set does not match"),
        };

        foreach (var item in cases)
        {
            await using var scope = await CreateInitializedScopeAsync();
            await using var connection = await OpenAsync(scope.Options);
            await ExecuteAsync(connection, item.Item2);
            var validation = await OrganizationSqlServerModuleDatabase.ValidateCurrentSchemaAsync(
                scope.Options,
                CancellationToken.None);
            Assert.False(validation.Valid, $"{item.Item1} should fail validation.");
            Assert.Contains(item.Item3, validation.Reason ?? string.Empty, StringComparison.Ordinal);
        }
    }

    private static async Task<OrganizationSqlServerTestScope> CreateInitializedScopeAsync()
    {
        var scope = await OrganizationSqlServerTestScope.CreateAsync();
        var result = await OrganizationSqlServerModuleDatabase.InitializeAsync(
            scope.Options,
            CancellationToken.None);
        Assert.Equal(StoryForgeSchemaInitializationKind.Created, result.Kind);
        return scope;
    }

    private static async Task<SqlConnection> OpenAsync(OrganizationSqlServerOptions options)
    {
        var connection = new SqlConnection(options.CreateConnectionString());
        await connection.OpenAsync();
        await ExecuteAsync(connection, "SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON;");
        return connection;
    }

    private static async Task<int> ExecuteAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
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

        return Convert.ToInt32(
            await command.ExecuteScalarAsync(),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<IReadOnlyList<string>> ReadStringsAsync(
        SqlConnection connection,
        string sql)
    {
        var values = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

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
            ("@organizationId", organizationId));
}
