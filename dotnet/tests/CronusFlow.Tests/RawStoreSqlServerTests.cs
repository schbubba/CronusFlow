using System.Globalization;
using Microsoft.Data.SqlClient;
using CronusFlow.RawStore.SqlServer;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class RawStoreSqlServerTests
{
    private const string Timestamp = "2026-01-01T00:00:00.0000000+00:00";
    private const string OrgA = "org_raw_alpha";
    private const string OrgB = "org_raw_beta";
    private const string OwnerRole = "storyforge_rawstore_owner";
    private const string PlatformRole = "storyforge_raw_platform_app";
    private const string TenantRole = "storyforge_raw_tenant_app";

    [RawStoreSqlServerFact]
    public async Task Fresh_databases_initialize_from_baseline_and_validate()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        var created = await RawStoreSqlServerDatabase.InitializeAsync(
            scope.Options,
            CancellationToken.None);
        Assert.Equal("Created", created.Kind);
        Assert.NotEqual(created.PlatformDatabase, created.TenantDatabase);

        var validation = await RawStoreSqlServerDatabase.ValidateCurrentSchemaAsync(
            scope.Options,
            CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);

        var current = await RawStoreSqlServerDatabase.InitializeAsync(
            scope.Options,
            CancellationToken.None);
        Assert.Equal("Current", current.Kind);

        await using (var platform = await scope.OpenAsync(scope.Options.Platform))
        {
            Assert.Equal(9, await CountTablesAsync(platform, "cronusflow_schema"));
            Assert.Equal(1, await ScalarIntAsync(
                platform,
                "SELECT schema_version FROM dbo.cronusflow_schema WHERE module_name = N'raw-store-platform';"));
            Assert.Equal(9, await CountTablesInSetAsync(platform, RawStoreSqlServerSchema.PlatformTables));
            Assert.Equal(0, await CountTablesInSetAsync(platform, RawStoreSqlServerSchema.TenantTables));
        }

        await using (var tenant = await scope.OpenAsync(scope.Options.Tenant))
        {
            Assert.Equal(38, await CountTablesAsync(tenant, "cronusflow_schema"));
            Assert.Equal(1, await ScalarIntAsync(
                tenant,
                "SELECT schema_version FROM dbo.cronusflow_schema WHERE module_name = N'raw-store-tenant';"));
            Assert.Equal(38, await CountTablesInSetAsync(tenant, RawStoreSqlServerSchema.TenantTables));
            Assert.Equal(0, await CountTablesInSetAsync(tenant, RawStoreSqlServerSchema.PlatformTables));
        }
    }

    [RawStoreSqlServerFact]
    public async Task Owner_migration_login_initializes_fresh_databases_while_tenant_role_is_denied()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.ProvisionRolesAsync(scope.Options, CancellationToken.None);
        var ownerOptions = await scope.CreateRoleLoginInBothAsync(OwnerRole);
        var created = await RawStoreSqlServerDatabase.InitializeAsync(
            ownerOptions,
            CancellationToken.None);
        Assert.Equal("Created", created.Kind);

        var ownerValidation = await RawStoreSqlServerDatabase.ValidateCurrentSchemaAsync(
            ownerOptions,
            CancellationToken.None);
        Assert.True(ownerValidation.Valid, ownerValidation.Reason);

        var tenantOptions = await scope.CreateRoleLoginInBothAsync(TenantRole);
        var denied = await Assert.ThrowsAsync<RawStoreSchemaException>(() =>
            RawStoreSqlServerDatabase.InitializeAsync(tenantOptions, CancellationToken.None));
        Assert.Equal("schema_permission_denied", denied.Code);

        var tenantValidation = await RawStoreSqlServerDatabase.ValidateCurrentSchemaAsync(
            tenantOptions,
            CancellationToken.None);
        Assert.False(tenantValidation.Valid);
        Assert.Contains("schema ledger", tenantValidation.Reason, StringComparison.Ordinal);
    }

    [RawStoreSqlServerFact]
    public async Task Role_grants_and_cross_database_access_follow_least_privilege()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);

        await using (var platform = await scope.OpenAsync(scope.Options.Platform))
        {
            AssertRoleGrants(platform, PlatformRole, expectedTables: 9);
            Assert.Equal(4, await LedgerDenyCountAsync(platform, PlatformRole));
            Assert.Equal(0, await DatabaseGrantCountAsync(platform, PlatformRole));
            Assert.True(await CrossRoleDeniedAsync(platform, TenantRole));
            Assert.Equal(1, await ScalarIntAsync(
                platform,
                "SELECT COUNT(*) FROM sys.database_permissions AS p JOIN sys.database_principals AS r ON r.principal_id = p.grantee_principal_id WHERE r.name = N'storyforge_rawstore_owner' AND p.permission_name = N'CONTROL' AND p.state = N'G';"));
        }

        await using (var tenant = await scope.OpenAsync(scope.Options.Tenant))
        {
            AssertRoleGrants(tenant, TenantRole, expectedTables: 38);
            Assert.Equal(4, await LedgerDenyCountAsync(tenant, TenantRole));
            Assert.Equal(0, await DatabaseGrantCountAsync(tenant, TenantRole));
            Assert.True(await CrossRoleDeniedAsync(tenant, PlatformRole));
        }

        var tenantEndpoint = await scope.CreateRoleLoginForDatabaseAsync(TenantRole, platformDatabase: false);
        await using (var tenantConnection = await scope.OpenAsync(tenantEndpoint))
        {
            var crossQuery = await Assert.ThrowsAsync<SqlException>(() => ScalarIntAsync(
                tenantConnection,
                $"SELECT COUNT(*) FROM [{scope.Options.Platform.Database}].[dbo].[users];"));
            Assert.True(crossQuery.Number is 916 or 229 or 297 or 4060 or 40532 or 18456);
        }

        var crossLogin = scope.EndpointWithCredentials(
            scope.Options.Platform.Database,
            tenantEndpoint.Username,
            scope.PasswordFor(tenantEndpoint.Username));
        var loginError = await Assert.ThrowsAsync<SqlException>(() => scope.OpenAsync(crossLogin));
        Assert.True(loginError.Number is 18456 or 4060 or 40532);

        var platformEndpoint = await scope.CreateRoleLoginForDatabaseAsync(PlatformRole, platformDatabase: true);
        await using (var platformConnection = await scope.OpenAsync(platformEndpoint))
        {
            await ExecuteAsync(
                platformConnection,
                "INSERT INTO dbo.organizations (organization_id, name, description, parent_organization_id, owner_user_id, status, created_at, updated_at) VALUES (N'org_platform_probe', N'Probe', NULL, NULL, N'user_probe', N'active', @ts, @ts);",
                ("@ts", Timestamp));
            Assert.Equal(1, await ScalarIntAsync(platformConnection, "SELECT COUNT(*) FROM dbo.organizations;"));
        }

        var platformCross = scope.EndpointWithCredentials(
            scope.Options.Tenant.Database,
            platformEndpoint.Username,
            scope.PasswordFor(platformEndpoint.Username));
        var platformCrossError = await Assert.ThrowsAsync<SqlException>(() => scope.OpenAsync(platformCross));
        Assert.True(platformCrossError.Number is 18456 or 4060 or 40532);
    }

    [RawStoreSqlServerFact]
    public async Task Tenant_rls_filters_and_blocks_writes_until_context_is_set_and_clears()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        var tenantEndpoint = await scope.CreateRoleLoginForDatabaseAsync(TenantRole, platformDatabase: false);
        await using var connection = await scope.OpenAsync(tenantEndpoint);
        await RawStoreTenantContext.SetAsync(connection, OrgA, "actor_seed_a");
        await InsertProjectAsync(connection, OrgA, "proj_a");
        await RawStoreTenantContext.SetAsync(connection, OrgB, "actor_seed_b");
        await InsertProjectAsync(connection, OrgB, "proj_b");
        await RawStoreTenantContext.ClearAsync(connection);

        Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.projects;"));
        var noContextInsert = await Assert.ThrowsAsync<SqlException>(() =>
            InsertProjectAsync(connection, OrgA, "proj_no_context"));
        Assert.True(noContextInsert.Number is 33504 or 33513 or 50000 or 10928 or 229);

        await RawStoreTenantContext.SetAsync(connection, OrgA, "actor_a");
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.projects;"));
        Assert.Equal("proj_a", await ScalarStringAsync(connection, "SELECT project_id FROM dbo.projects;"));
        await RawStoreTenantContext.SetAsync(connection, "ORG_RAW_ALPHA", "actor_a");
        Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.projects;"));
        await RawStoreTenantContext.SetAsync(connection, OrgA, "actor_a");
        var move = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            "UPDATE dbo.projects SET organization_id = @orgB WHERE project_id = N'proj_a';",
            ("@orgB", OrgB)));
        Assert.True(move.Number > 0);
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.projects;"));

        var crossInsert = await Assert.ThrowsAsync<SqlException>(() =>
            InsertProjectAsync(connection, OrgB, "proj_cross"));
        Assert.True(crossInsert.Number is 33504 or 33513 or 50000 or 10928 or 229);

        var hiddenUpdate = await ExecuteAsync(
            connection,
            "UPDATE dbo.projects SET name = N'hidden' WHERE project_id = N'proj_b';");
        Assert.Equal(0, hiddenUpdate);
        var hiddenDelete = await ExecuteAsync(
            connection,
            "DELETE FROM dbo.projects WHERE project_id = N'proj_b';");
        Assert.Equal(0, hiddenDelete);

        await RawStoreTenantContext.SetAsync(connection, OrgB, "actor_b");
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.projects;"));
        Assert.Equal("proj_b", await ScalarStringAsync(connection, "SELECT project_id FROM dbo.projects;"));
        Assert.Equal(
            0,
            await ExecuteAsync(
                connection,
                "UPDATE dbo.projects SET name = N'hidden' WHERE project_id = N'proj_a';"));

        var crossParent = await Assert.ThrowsAsync<SqlException>(() =>
            ExecuteAsync(
                connection,
                "INSERT INTO dbo.project_milestones (organization_id, milestone_id, project_id, title, description, due_date, time_zone, status, completed_at, version, created_at, updated_at) VALUES (N'org_raw_beta', N'm_cross', N'proj_a', N'Cross', NULL, N'2027-01-01', N'UTC', N'open', NULL, 1, @ts, @ts);",
                ("@ts", Timestamp)));
        Assert.Equal(547, crossParent.Number);

        await RawStoreTenantContext.ClearAsync(connection);
        Assert.Equal(0, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.projects;"));
    }

    [RawStoreSqlServerFact]
    public async Task Every_tenant_table_has_direct_org_key_and_filter_and_block_predicates()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        await using var tenant = await scope.OpenAsync(scope.Options.Tenant);
        Assert.Equal(38, await CountTablesInSetAsync(tenant, RawStoreSqlServerSchema.TenantTables));

        var policyTables = new Dictionary<string, int>(StringComparer.Ordinal);
        await using (var command = tenant.CreateCommand())
        {
            command.CommandText = """
                SELECT t.name, COUNT(*)
                FROM sys.security_policies AS p
                JOIN sys.security_predicates AS sp ON sp.object_id = p.object_id
                JOIN sys.tables AS t ON t.object_id = sp.target_object_id
                WHERE p.name = N'RawStoreTenantIsolationPolicy'
                  AND p.is_enabled = 1
                GROUP BY t.name;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                policyTables[reader.GetString(0)] = reader.GetInt32(1);
            }
        }

        foreach (var table in RawStoreSqlServerSchema.TenantTables)
        {
            Assert.True(policyTables.TryGetValue(table, out var count), table);
            Assert.Equal(3, count);
            var orgColumn = await ScalarIntAsync(
                tenant,
                $"""
                SELECT COUNT(*)
                FROM sys.tables AS t
                JOIN sys.columns AS c ON c.object_id = t.object_id
                JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
                WHERE t.name = N'{table}' AND c.name = N'organization_id'
                  AND c.is_nullable = 0 AND ty.name = N'nvarchar' AND c.max_length = 256
                  AND c.collation_name = N'Latin1_General_100_BIN2';
                """);
            Assert.Equal(1, orgColumn);
        }

        await using var platform = await scope.OpenAsync(scope.Options.Platform);
        Assert.Equal(
            0,
            await ScalarIntAsync(
                platform,
                "SELECT COUNT(*) FROM sys.security_policies;"));
    }

    [RawStoreSqlServerFact]
    public async Task Key_widths_fit_limits_and_idempotency_fails_closed_on_collision()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        await using (var tenant = await scope.OpenAsync(scope.Options.Tenant))
        {
            var maxClustered = await ScalarIntAsync(
                tenant,
                """
                SELECT ISNULL(MAX(width), 0) FROM (
                    SELECT SUM(CASE WHEN c.max_length < 0 THEN 1000000 ELSE c.max_length END) AS width
                    FROM sys.indexes AS i
                    JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
                    JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                    WHERE i.object_id = OBJECT_ID(N'dbo.projects')
                      AND i.is_primary_key = 1
                    GROUP BY i.index_id) AS widths;
                """);
            Assert.InRange(maxClustered, 1, 900);

            var maxNonclustered = await ScalarIntAsync(
                tenant,
                """
                SELECT ISNULL(MAX(width), 0) FROM (
                    SELECT SUM(CASE WHEN c.max_length < 0 THEN 1000000 ELSE c.max_length END) AS width
                    FROM sys.indexes AS i
                    JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
                    JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                    JOIN sys.tables AS t ON t.object_id = i.object_id
                    WHERE i.index_id > 0 AND i.is_primary_key = 0
                    GROUP BY t.name, i.index_id) AS widths;
                """);
            Assert.InRange(maxNonclustered, 1, 1700);

            var idempotencyWidth = await ScalarIntAsync(
                tenant,
                """
                SELECT SUM(c.max_length)
                FROM sys.indexes AS i
                JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.is_included_column = 0
                JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                WHERE i.object_id = OBJECT_ID(N'dbo.project_subresource_idempotency')
                  AND i.name = N'UX_project_subresource_idempotency_key';
                """);
            Assert.Equal(292, idempotencyWidth);
        }

        var tenantEndpoint = await scope.CreateRoleLoginForDatabaseAsync(TenantRole, platformDatabase: false);
        await using var connection = await scope.OpenAsync(tenantEndpoint);
        await RawStoreTenantContext.SetAsync(connection, OrgA);
        await InsertProjectAsync(connection, OrgA, "proj_key");
        var maxKey = new string('k', 200);
        var hash = RawStoreIdempotencyKey.ComputeHash(OrgA, "proj_key", "actor", "POST:/milestones", maxKey);
        Assert.Equal(32, hash.Length);
        await InsertIdempotencyAsync(connection, OrgA, "proj_key", "actor", "POST:/milestones", maxKey, hash);
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.project_subresource_idempotency;"));

        var duplicate = await Assert.ThrowsAsync<SqlException>(() =>
            InsertIdempotencyAsync(connection, OrgA, "proj_key", "actor", "POST:/milestones", maxKey, hash));
        Assert.True(duplicate.Number is 2601 or 2627);

        var tooLong = await Assert.ThrowsAsync<SqlException>(() =>
            InsertIdempotencyAsync(
                connection,
                OrgA,
                "proj_key",
                "actor",
                "POST:/milestones",
                new string('x', 201),
                RawStoreIdempotencyKey.ComputeHash(OrgA, "proj_key", "actor", "POST:/milestones", new string('y', 200))));
        Assert.True(tooLong.Number is 2628 or 8152);

        var collision = Assert.Throws<RawStoreIdempotencyCollisionException>(() =>
            RawStoreIdempotencyKey.VerifyNoCollision(
                hash,
                OrgA,
                "proj_key",
                "actor",
                "POST:/milestones",
                maxKey,
                OrgA,
                "proj_key",
                "actor",
                "POST:/milestones",
                new string('j', 200)));
        Assert.Contains("collision", collision.Message, StringComparison.OrdinalIgnoreCase);
        var naturalKeyCollision = Assert.Throws<RawStoreIdempotencyCollisionException>(() =>
            RawStoreIdempotencyKey.VerifyNoCollision(
                hash,
                "org_raw_other",
                "proj_key",
                "actor",
                "POST:/milestones",
                maxKey,
                OrgA,
                "proj_key",
                "actor",
                "POST:/milestones",
                maxKey));
        Assert.Contains("collision", naturalKeyCollision.Message, StringComparison.OrdinalIgnoreCase);
        RawStoreIdempotencyKey.VerifyNoCollision(
            hash,
            OrgA,
            "proj_key",
            "actor",
            "POST:/milestones",
            maxKey,
            OrgA,
            "proj_key",
            "actor",
            "POST:/milestones",
            maxKey);
    }

    [RawStoreSqlServerFact]
    public async Task Artifact_and_diagnostic_rules_match_the_hosted_decisions()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        await using var connection = await scope.OpenAsync(scope.Options.Tenant);
        await RawStoreTenantContext.SetAsync(connection, OrgA);
        await InsertProjectAsync(connection, OrgA, "proj_art");

        // A project row keeps organization_id non-null beside project_id; the
        // old exclusive CHECK is updated for hosted ownership.
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.project_artifacts
                (organization_id, project_id, artifact_id, version, artifact_type, status,
                 content_hash, run_id, step_id, attempt, created_at, slot, producer_kind,
                 report_generation_id, media_type, byte_length, relative_path, file_name)
            VALUES
                (N'org_raw_alpha', N'proj_art', N'family_upload', 1, N'document', N'draft',
                 NULL, NULL, NULL, NULL, @ts, N'', N'upload', NULL,
                 N'application/pdf', 1, N'projects/proj_art/artifacts/a.pdf', N'a.pdf'),
                (N'org_raw_alpha', NULL, N'family_org', 1, N'document', N'draft',
                 NULL, NULL, NULL, NULL, @ts, N'', N'upload', NULL,
                 N'application/pdf', 1, N'projects/org/artifacts/a.pdf', N'a.pdf'),
                (N'org_raw_alpha', N'proj_art', N'family_report', 1, N'report', N'draft',
                 NULL, NULL, NULL, NULL, @ts, N'', N'report_generation', N'report_1',
                 N'application/pdf', 1, N'projects/proj_art/artifacts/r.pdf', N'r.pdf');
            """,
            ("@ts", Timestamp));
        Assert.Equal(3, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.project_artifacts;"));

        var badReport = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.project_artifacts
                (organization_id, project_id, artifact_id, version, artifact_type, status,
                 created_at, producer_kind, report_generation_id)
            VALUES (N'org_raw_alpha', N'proj_art', N'family_bad', 1, N'report', N'draft',
                    @ts, N'report_generation', N'');
            """,
            ("@ts", Timestamp)));
        Assert.Equal(547, badReport.Number);

        // Hosted diagnostics need an explicit owner organization key; unscoped
        // rows are rejected before they reach the tenant table.
        var unscoped = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.diagnostic_occurrences
                (organization_id, occurrence_id, created_at, severity, category,
                 source_boundary, operation, code, message, fingerprint, fingerprint_version)
            VALUES (NULL, N'diag_bad', @ts, N'error', N'workflow', N'runtime',
                    N'run', N'code', N'message', N'fp', N'1');
            """,
            ("@ts", Timestamp)));
        Assert.True(unscoped.Number is 515 or 547);

        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.diagnostic_occurrences
                (organization_id, occurrence_id, created_at, severity, category,
                 source_boundary, operation, code, message, fingerprint, fingerprint_version)
            VALUES (N'org_raw_alpha', N'diag_org', @ts, N'error', N'workflow',
                    N'runtime', N'run', N'code', N'message', N'fp', N'1');
            """,
            ("@ts", Timestamp));
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.diagnostic_occurrences;"));
    }

    [RawStoreSqlServerFact]
    public async Task Login_name_uses_ci_as_sc_and_other_character_columns_use_bin2()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        var platformEndpoint = await scope.CreateRoleLoginForDatabaseAsync(PlatformRole, platformDatabase: true);
        await using var connection = await scope.OpenAsync(platformEndpoint);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.users (user_id, display_name, status, created_at, disabled_at)
            VALUES (N'user_alice', N'Alice', N'active', @ts, NULL);
            INSERT INTO dbo.user_logins (user_id, login_name, salt, hash, created_at, updated_at)
            VALUES (N'user_alice', N'Alice@Example.COM', N'salt', N'hash', @ts, @ts);
            """,
            ("@ts", Timestamp));

        Assert.Equal(1, await ScalarIntAsync(
            connection,
            "SELECT COUNT(*) FROM dbo.user_logins WHERE login_name = N'alice@example.com';"));
        var duplicate = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.users (user_id, display_name, status, created_at, disabled_at)
            VALUES (N'user_other', N'Other', N'active', @ts, NULL);
            INSERT INTO dbo.user_logins (user_id, login_name, salt, hash, created_at, updated_at)
            VALUES (N'user_other', N'ALICE@EXAMPLE.COM', N'salt', N'hash', @ts, @ts);
            """,
            ("@ts", Timestamp)));
        Assert.True(duplicate.Number is 2601 or 2627);
        Assert.Equal(0, await ScalarIntAsync(
            connection,
            "SELECT COUNT(*) FROM dbo.users WHERE user_id = N'USER_ALICE';"));
        Assert.Equal(0, await ScalarIntAsync(
            connection,
            "SELECT COUNT(*) FROM sys.columns AS c JOIN sys.tables AS t ON t.object_id = c.object_id JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id WHERE t.name = N'users' AND c.collation_name = N'Latin1_General_100_CI_AS_SC';"));

        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.users (user_id, display_name, status, created_at, disabled_at)
            VALUES (N'user_jose', N'Jose', N'active', @ts, NULL);
            INSERT INTO dbo.user_logins (user_id, login_name, salt, hash, created_at, updated_at)
            VALUES (N'user_jose', N'José@Example.COM', N'salt', N'hash', @ts, @ts);
            """,
            ("@ts", Timestamp));
        Assert.Equal(1, await ScalarIntAsync(
            connection,
            "SELECT COUNT(*) FROM dbo.user_logins WHERE login_name = N'josé@example.com';"));
        Assert.Equal(0, await ScalarIntAsync(
            connection,
            "SELECT COUNT(*) FROM dbo.user_logins WHERE login_name = N'Jose@example.com';"));
        var trailing = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.users (user_id, display_name, status, created_at, disabled_at)
            VALUES (N'user_bob', N'Bob', N'active', @ts, NULL);
            INSERT INTO dbo.user_logins (user_id, login_name, salt, hash, created_at, updated_at)
            VALUES (N'user_bob', N'Bob ', N'salt', N'hash', @ts, @ts);
            """,
            ("@ts", Timestamp)));
        Assert.Equal(547, trailing.Number);
    }

    [RawStoreSqlServerFact]
    public async Task Concurrent_initializers_and_contended_lock_fail_closed()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None)));
        Assert.Equal(1, results.Count(item => item.Kind == "Created"));
        Assert.Equal(7, results.Count(item => item.Kind == "Current"));
        var validation = await RawStoreSqlServerDatabase.ValidateCurrentSchemaAsync(
            scope.Options,
            CancellationToken.None);
        Assert.True(validation.Valid, validation.Reason);

        await using var lockedScope = await RawStoreSqlServerTestScope.CreateAsync();
        await using (var blocker = await lockedScope.OpenAsync(lockedScope.Options.Platform))
        {
            await using var transaction = (SqlTransaction)await blocker.BeginTransactionAsync();
            await using (var acquire = blocker.CreateCommand())
            {
                acquire.Transaction = transaction;
                acquire.CommandText = """
                    DECLARE @result int;
                    EXEC @result = sp_getapplock
                        @Resource = N'storyforge_schema_raw_store_platform',
                        @LockMode = N'Exclusive',
                        @LockOwner = N'Transaction',
                        @LockTimeout = 0;
                    SELECT @result;
                    """;
                Assert.True(Convert.ToInt32(await acquire.ExecuteScalarAsync(), CultureInfo.InvariantCulture) >= 0);
            }

            var timeout = await Assert.ThrowsAsync<RawStoreSchemaException>(() =>
                RawStoreSqlServerDatabase.InitializeAsync(lockedScope.Options, CancellationToken.None));
            Assert.Equal("schema_lock_timeout", timeout.Code);
            await using (var check = await lockedScope.OpenAsync(lockedScope.Options.Platform))
            {
                Assert.Equal(0, await ScalarIntAsync(
                    check,
                    "SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0;"));
            }

            await transaction.RollbackAsync();
        }

        var created = await RawStoreSqlServerDatabase.InitializeAsync(
            lockedScope.Options,
            CancellationToken.None);
        Assert.Equal("Created", created.Kind);
    }

    [RawStoreSqlServerFact]
    public async Task Pooled_session_context_is_cleared_and_does_not_leak_rows()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        var tenantEndpoint = await scope.CreateRoleLoginForDatabaseAsync(
            TenantRole,
            platformDatabase: false,
            pooling: true);

        await using (var first = await scope.OpenAsync(tenantEndpoint))
        {
            await RawStoreTenantContext.SetAsync(first, OrgA, "actor_pool");
            await InsertProjectAsync(first, OrgA, "proj_pool");
            await RawStoreTenantContext.ClearAsync(first);
        }

        await using (var second = await scope.OpenAsync(tenantEndpoint))
        {
            Assert.Null(await ScalarNullableStringAsync(
                second,
                "SELECT CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(200));"));
            Assert.Equal(0, await ScalarIntAsync(second, "SELECT COUNT(*) FROM dbo.projects;"));
            await RawStoreTenantContext.SetAsync(second, OrgA, "actor_pool");
            Assert.Equal(1, await ScalarIntAsync(second, "SELECT COUNT(*) FROM dbo.projects;"));
        }

        await using (var third = await scope.OpenAsync(tenantEndpoint))
        {
            Assert.Null(await ScalarNullableStringAsync(
                third,
                "SELECT CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(200));"));
            Assert.Equal(0, await ScalarIntAsync(third, "SELECT COUNT(*) FROM dbo.projects;"));
        }
    }

    [RawStoreSqlServerFact]
    public async Task Application_roles_cannot_alter_schema_or_bypass_rls()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);

        var tenantInPlatform = await scope.AddRoleLoginToSpecificDatabaseAsync(
            TenantRole,
            platformDatabase: true);
        await using (var connection = await scope.OpenAsync(tenantInPlatform))
        {
            await AssertSqlExceptionAsync(() => ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.users;"));
            await AssertSqlExceptionAsync(() => ExecuteAsync(connection, "CREATE TABLE dbo.evil (id int);"));
            await AssertSqlExceptionAsync(() => ExecuteAsync(connection, "ALTER TABLE dbo.users ADD x int NULL;"));
        }

        var platformInTenant = await scope.AddRoleLoginToSpecificDatabaseAsync(
            PlatformRole,
            platformDatabase: false);
        await using (var connection = await scope.OpenAsync(platformInTenant))
        {
            await AssertSqlExceptionAsync(() => ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.projects;"));
            await AssertSqlExceptionAsync(() => ExecuteAsync(connection, "CREATE TABLE dbo.evil (id int);"));
            await AssertSqlExceptionAsync(() => ExecuteAsync(connection, "ALTER TABLE dbo.projects ADD x int NULL;"));
        }

        var tenantApp = await scope.CreateRoleLoginForDatabaseAsync(TenantRole, platformDatabase: false);
        await using (var connection = await scope.OpenAsync(tenantApp))
        {
            await AssertSqlExceptionAsync(() => ExecuteAsync(connection, "CREATE TABLE dbo.evil (id int);"));
            await AssertSqlExceptionAsync(() => ExecuteAsync(connection, "ALTER TABLE dbo.projects ADD x int NULL;"));
            await AssertSqlExceptionAsync(() => ExecuteAsync(
                connection,
                "ALTER SECURITY POLICY dbo.RawStoreTenantIsolationPolicy WITH (STATE = OFF);"));
            await AssertSqlExceptionAsync(() => ExecuteAsync(
                connection,
                "DROP SECURITY POLICY dbo.RawStoreTenantIsolationPolicy;"));
        }

        await using var tenant = await scope.OpenAsync(scope.Options.Tenant);
        Assert.Equal(1, await ScalarIntAsync(
            tenant,
            "SELECT COUNT(*) FROM sys.security_policies WHERE name = N'RawStoreTenantIsolationPolicy' AND is_enabled = 1;"));
    }

    [RawStoreSqlServerFact]
    public async Task Maximum_domain_key_lengths_fit_for_projects_dated_records_and_artifacts()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        var tenantEndpoint = await scope.CreateRoleLoginForDatabaseAsync(TenantRole, platformDatabase: false);
        await using var connection = await scope.OpenAsync(tenantEndpoint);
        await RawStoreTenantContext.SetAsync(connection, OrgA);
        var projectId = new string('p', 200);
        var milestoneId = new string('m', 200);
        var artifactId = new string('a', 200);
        var parentId = new string('b', 200);
        await InsertProjectAsync(connection, OrgA, projectId);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.project_milestones
                (organization_id, milestone_id, project_id, title, description, due_date,
                 time_zone, status, completed_at, version, created_at, updated_at)
            VALUES (N'org_raw_alpha', @id, @project, N'Milestone', NULL, N'2027-01-01',
                    N'UTC', N'open', NULL, 1, @ts, @ts);
            INSERT INTO dbo.project_uploads
                (organization_id, project_id, artifact_id, file_name, media_type,
                 byte_length, relative_path, created_at)
            VALUES (N'org_raw_alpha', @project, @artifact, N'file.pdf', N'application/pdf',
                    1, N'projects/a/artifacts/file.pdf', @ts);
            INSERT INTO dbo.project_artifacts
                (organization_id, project_id, artifact_id, version, artifact_type, status,
                 content_hash, run_id, step_id, attempt, created_at, slot, producer_kind,
                 report_generation_id, media_type, byte_length, relative_path, file_name)
            VALUES (N'org_raw_alpha', @project, @artifact, 1, N'document', N'draft',
                    NULL, NULL, NULL, NULL, @ts, N'', N'upload', NULL,
                    N'application/pdf', 1, N'projects/a/artifacts/file.pdf', N'file.pdf');
            INSERT INTO dbo.project_artifact_edges
                (organization_id, project_id, child_artifact_id, child_version,
                 parent_artifact_id, parent_version, role)
            VALUES (N'org_raw_alpha', @project, @artifact, 1, @parent, 1, N'derived');
            INSERT INTO dbo.artifact_decisions
                (organization_id, project_id, artifact_id, version, decision, comment, actor, decided_at)
            VALUES (N'org_raw_alpha', @project, @artifact, 1, N'approved', NULL, N'actor', @ts);
            INSERT INTO dbo.artifact_active_versions
                (organization_id, project_id, artifact_id, version, updated_at)
            VALUES (N'org_raw_alpha', @project, @artifact, 1, @ts);
            """,
            ("@id", milestoneId),
            ("@project", projectId),
            ("@artifact", artifactId),
            ("@parent", parentId),
            ("@ts", Timestamp));
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.project_milestones;"));
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.project_uploads;"));
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.project_artifacts;"));
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.project_artifact_edges;"));
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.artifact_decisions;"));
        Assert.Equal(1, await ScalarIntAsync(connection, "SELECT COUNT(*) FROM dbo.artifact_active_versions;"));

        await InsertProjectAsync(connection, OrgA, "proj_Alpha");
        await InsertProjectAsync(connection, OrgA, "proj_alpha");
        Assert.Equal(1, await ScalarIntAsync(
            connection,
            "SELECT COUNT(*) FROM dbo.projects WHERE project_id LIKE N'proj[_]a%';"));
        Assert.Equal(
            "proj_Alpha",
            await ScalarStringAsync(
                connection,
                "SELECT TOP (1) project_id FROM dbo.projects WHERE project_id IN (N'proj_Alpha', N'proj_alpha') ORDER BY project_id;"));

        var badEnum = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.project_milestones
                (organization_id, milestone_id, project_id, title, description, due_date,
                 time_zone, status, completed_at, version, created_at, updated_at)
            VALUES (N'org_raw_alpha', N'bad_enum', @project, N'Bad', NULL, N'2027-01-01',
                    N'UTC', N'Open', NULL, 1, @ts, @ts);
            """,
            ("@project", projectId),
            ("@ts", Timestamp)));
        Assert.Equal(547, badEnum.Number);
    }

    [RawStoreSqlServerFact]
    public async Task Organization_security_and_connection_slices_enforce_org_keys_and_filtered_uniqueness()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        var tenantEndpoint = await scope.CreateRoleLoginForDatabaseAsync(TenantRole, platformDatabase: false);
        await using var connection = await scope.OpenAsync(tenantEndpoint);
        await RawStoreTenantContext.SetAsync(connection, OrgA);
        await InsertProjectAsync(connection, OrgA, "proj_sec_a");
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.service_identities
                (organization_id, service_identity_id, name, description, status,
                 created_by_user_id, created_at, updated_at, revoked_at)
            VALUES (N'org_raw_alpha', N'svc_a', N'Service', NULL, N'active', NULL, @ts, @ts, NULL);
            INSERT INTO dbo.service_identity_tokens
                (organization_id, token_id, service_identity_id, name, prefix, hash,
                 scopes, created_by_user_id, created_at, expires_at, last_used_at, revoked_at)
            VALUES (N'org_raw_alpha', N'tok_a', N'svc_a', N'Token', N'sf_a', N'hash_a',
                    N'read', NULL, @ts, NULL, NULL, NULL);
            INSERT INTO dbo.organization_agents
                (organization_id, agent_id, service_identity_id, current_instruction_revision)
            VALUES (N'org_raw_alpha', N'agent_a', N'svc_a', 1);
            INSERT INTO dbo.organization_agent_revisions
                (organization_id, agent_id, revision, instructions, instructions_sha256,
                 created_by_user_id, created_at)
            VALUES (N'org_raw_alpha', N'agent_a', 1, N'Instr', N'sha', NULL, @ts);
            INSERT INTO dbo.organization_invitations
                (organization_id, invitation_id, invited_user_id, invited_by_user_id,
                 roles_json, status, created_at, updated_at, responded_at)
            VALUES (N'org_raw_alpha', N'inv_a', N'user_a', NULL, N'["owner"]',
                    N'pending', @ts, @ts, NULL);
            INSERT INTO dbo.role_assignments
                (organization_id, assignment_id, scope_type, scope_id, principal_type,
                 principal_id, role_id, assigned_by_user_id, created_at, revoked_at)
            VALUES (N'org_raw_alpha', N'assign_a', N'organization', N'org_raw_alpha',
                    N'user', N'user_a', N'owner', NULL, @ts, NULL);
            INSERT INTO dbo.oauth_authorization_codes
                (organization_id, code_hash, client_id, redirect_uri, user_id, scopes,
                 code_challenge, resource, created_at, expires_at, used_at)
            VALUES (N'org_raw_alpha', N'code_a', N'client', N'https://example.test/cb',
                    N'user_a', N'read', N'challenge', N'https://api.example.test', @ts, @ts, NULL);
            INSERT INTO dbo.oauth_mcp_tokens
                (organization_id, token_id, token_hash, name, prefix, client_id, user_id,
                 scopes, audience, created_at, expires_at, last_used_at, revoked_at)
            VALUES (N'org_raw_alpha', N'mcp_a', N'mcphash_a', N'Name', N'sf_m', N'client',
                    N'user_a', N'read', N'aud', @ts, @ts, NULL, NULL);
            INSERT INTO dbo.mcp_delegations
                (organization_id, delegation_id, delegation_hash, mcp_token_id, actor,
                 user_id, scopes, audience, created_at, expires_at, revoked_at)
            VALUES (N'org_raw_alpha', N'del_a', N'delhash_a', N'mcp_a', N'user_a',
                    N'user_a', N'read', N'aud', @ts, @ts, NULL);
            INSERT INTO dbo.service_connections
                (organization_id, connection_id, owner_user_id, service_kind, label,
                 account_label, auth_scheme, public_config_json, secret_ref, status,
                 created_at, updated_at, verified_at, verification_json)
            VALUES (N'org_raw_alpha', N'conn_a', NULL, N'openai', N'Conn', NULL,
                    N'api_key', N'{}', N'secret_a', N'active', @ts, @ts, NULL, NULL);
            INSERT INTO dbo.project_connection_grants
                (organization_id, grant_id, project_id, connection_id, service_kind,
                 operations_json, granted_by_user_id, created_at, revoked_at)
            VALUES (N'org_raw_alpha', N'grant_a', N'proj_sec_a', N'conn_a', N'openai',
                    N'[]', N'user_a', @ts, NULL);
            INSERT INTO dbo.project_connection_defaults
                (organization_id, project_id, service_kind, connection_id)
            VALUES (N'org_raw_alpha', N'proj_sec_a', N'openai', N'conn_a');
            """,
            ("@ts", Timestamp));

        var dupGrant = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.project_connection_grants
                (organization_id, grant_id, project_id, connection_id, service_kind,
                 operations_json, granted_by_user_id, created_at, revoked_at)
            VALUES (N'org_raw_alpha', N'grant_dup', N'proj_sec_a', N'conn_a', N'openai',
                    N'[]', N'user_a', @ts, NULL);
            """,
            ("@ts", Timestamp)));
        Assert.True(dupGrant.Number is 2601 or 2627);
        await ExecuteAsync(
            connection,
            "UPDATE dbo.project_connection_grants SET revoked_at = @ts WHERE grant_id = N'grant_a';",
            ("@ts", Timestamp));
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.project_connection_grants
                (organization_id, grant_id, project_id, connection_id, service_kind,
                 operations_json, granted_by_user_id, created_at, revoked_at)
            VALUES (N'org_raw_alpha', N'grant_a2', N'proj_sec_a', N'conn_a', N'openai',
                    N'[]', N'user_a', @ts, NULL);
            """,
            ("@ts", Timestamp));

        var dupAssignment = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.role_assignments
                (organization_id, assignment_id, scope_type, scope_id, principal_type,
                 principal_id, role_id, assigned_by_user_id, created_at, revoked_at)
            VALUES (N'org_raw_alpha', N'assign_dup', N'organization', N'org_raw_alpha',
                    N'user', N'user_a', N'owner', NULL, @ts, NULL);
            """,
            ("@ts", Timestamp)));
        Assert.True(dupAssignment.Number is 2601 or 2627);

        var dupInvitation = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_invitations
                (organization_id, invitation_id, invited_user_id, invited_by_user_id,
                 roles_json, status, created_at, updated_at, responded_at)
            VALUES (N'org_raw_alpha', N'inv_dup', N'user_a', NULL, N'["owner"]',
                    N'pending', @ts, @ts, NULL);
            """,
            ("@ts", Timestamp)));
        Assert.True(dupInvitation.Number is 2601 or 2627);

        await RawStoreTenantContext.SetAsync(connection, OrgB);
        await InsertProjectAsync(connection, OrgB, "proj_sec_b");
        var crossToken = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.service_identity_tokens
                (organization_id, token_id, service_identity_id, name, prefix, hash,
                 scopes, created_by_user_id, created_at, expires_at, last_used_at, revoked_at)
            VALUES (N'org_raw_beta', N'tok_cross', N'svc_a', N'Token', N'sf_b', N'hash_b',
                    N'read', NULL, @ts, NULL, NULL, NULL);
            """,
            ("@ts", Timestamp)));
        Assert.Equal(547, crossToken.Number);
        var crossGrant = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.project_connection_grants
                (organization_id, grant_id, project_id, connection_id, service_kind,
                 operations_json, granted_by_user_id, created_at, revoked_at)
            VALUES (N'org_raw_beta', N'grant_cross', N'proj_sec_b', N'conn_a', N'openai',
                    N'[]', N'user_b', @ts, NULL);
            """,
            ("@ts", Timestamp)));
        Assert.Equal(547, crossGrant.Number);
        var crossAgent = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.organization_agent_revisions
                (organization_id, agent_id, revision, instructions, instructions_sha256,
                 created_by_user_id, created_at)
            VALUES (N'org_raw_beta', N'agent_a', 2, N'Cross', N'sha', NULL, @ts);
            """,
            ("@ts", Timestamp)));
        Assert.Equal(547, crossAgent.Number);
    }

    [RawStoreSqlServerFact]
    public async Task Idempotency_repository_replays_concurrent_writes_and_fails_closed_on_tamper()
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        var tenantEndpoint = await scope.CreateRoleLoginForDatabaseAsync(TenantRole, platformDatabase: false);
        await using (var seed = await scope.OpenAsync(tenantEndpoint))
        {
            await RawStoreTenantContext.SetAsync(seed, OrgA);
            await InsertProjectAsync(seed, OrgA, "proj_repo");
        }

        var request = new RawStoreIdempotencyRequest(
            OrgA,
            "proj_repo",
            new string('u', 200),
            new string('r', 200),
            new string('k', 200),
            new string('f', 64),
            201,
            new string('s', 200),
            1,
            "{}",
            Timestamp,
            Timestamp);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var connection = await scope.OpenAsync(tenantEndpoint);
            await RawStoreTenantContext.SetAsync(connection, OrgA);
            return await RawStoreIdempotencyRepository.WriteAsync(connection, request);
        }));
        Assert.Equal(1, results.Count(item => item.Outcome == "Created"));
        Assert.Equal(7, results.Count(item => item.Outcome == "Replayed"));
        Assert.All(results, item => Assert.Equal(201, item.ResponseStatus));

        await using (var tamper = await scope.OpenAsync(scope.Options.Tenant))
        {
            await RawStoreTenantContext.SetAsync(tamper, OrgA);
            await InsertProjectAsync(tamper, OrgA, "proj_tamper");
            await ExecuteAsync(
                tamper,
                "UPDATE dbo.project_subresource_idempotency SET project_id = N'proj_tamper' WHERE organization_id = @org;",
                ("@org", OrgA));
        }

        await using (var replay = await scope.OpenAsync(tenantEndpoint))
        {
            await RawStoreTenantContext.SetAsync(replay, OrgA);
            var collision = await Assert.ThrowsAsync<RawStoreIdempotencyCollisionException>(() =>
                RawStoreIdempotencyRepository.WriteAsync(replay, request));
            Assert.Contains("collision", collision.Message, StringComparison.OrdinalIgnoreCase);
        }

        await using (var conflict = await scope.OpenAsync(tenantEndpoint))
        {
            await RawStoreTenantContext.SetAsync(conflict, OrgA);
            var fresh = request with
            {
                ProjectId = "proj_repo",
                RouteKey = new string('q', 200),
                IdempotencyKey = new string('z', 200),
                RequestFingerprint = new string('g', 64),
            };
            await RawStoreIdempotencyRepository.WriteAsync(conflict, fresh);
            var fingerprintCollision = await Assert.ThrowsAsync<RawStoreIdempotencyCollisionException>(() =>
                RawStoreIdempotencyRepository.WriteAsync(
                    conflict,
                    fresh with { RequestFingerprint = new string('h', 64) }));
            Assert.Contains("fingerprint", fingerprintCollision.Message, StringComparison.OrdinalIgnoreCase);
        }
    }



    [RawStoreSqlServerFact]
    public async Task Validator_fails_closed_when_policy_or_key_index_is_missing()
    {
        await using (var scope = await RawStoreSqlServerTestScope.CreateAsync())
        {
            await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
            await using (var tenant = await scope.OpenAsync(scope.Options.Tenant))
            {
                await ExecuteAsync(tenant, "DROP SECURITY POLICY dbo.RawStoreTenantIsolationPolicy;");
            }

            var validation = await RawStoreSqlServerDatabase.ValidateCurrentSchemaAsync(
                scope.Options,
                CancellationToken.None);
            Assert.False(validation.Valid);
            Assert.Contains("security policy", validation.Reason, StringComparison.OrdinalIgnoreCase);
        }

        await using (var scope = await RawStoreSqlServerTestScope.CreateAsync())
        {
            await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
            await using (var tenant = await scope.OpenAsync(scope.Options.Tenant))
            {
                await ExecuteAsync(
                    tenant,
                    "DROP INDEX UX_project_subresource_idempotency_key ON dbo.project_subresource_idempotency;");
            }

            var validation = await RawStoreSqlServerDatabase.ValidateCurrentSchemaAsync(
                scope.Options,
                CancellationToken.None);
            Assert.False(validation.Valid);
            Assert.Contains("key hash index", validation.Reason, StringComparison.OrdinalIgnoreCase);
        }

        await AssertMutationInvalidAsync(
            "ALTER TABLE dbo.project_milestones DROP CONSTRAINT FK_project_milestones_project;",
            "foreign key");
        await AssertMutationInvalidAsync(
            "ALTER TABLE dbo.project_artifacts DROP CONSTRAINT CK_project_artifacts_producer_kind;",
            "check constraint");
        await AssertMutationInvalidAsync(
            "DROP INDEX UX_runs_org_request_key ON dbo.runs;",
            "filtered indexes");
        await AssertMutationInvalidAsync(
            "ALTER TABLE dbo.projects ALTER COLUMN name nvarchar(max) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL;",
            "collation");
        await AssertMutationInvalidAsync(
            "REVOKE SELECT ON dbo.projects FROM storyforge_raw_tenant_app;",
            "table grants");
        await AssertMutationInvalidAsync(
            """
            ALTER TABLE dbo.project_milestones DROP CONSTRAINT FK_project_milestones_project;
            ALTER TABLE dbo.project_milestones ADD CONSTRAINT FK_project_milestones_project
                FOREIGN KEY (organization_id, milestone_id) REFERENCES dbo.projects (organization_id, project_id);
            """,
            "foreign key");
        await AssertMutationInvalidAsync(
            """
            ALTER TABLE dbo.project_artifacts DROP CONSTRAINT CK_project_artifacts_producer_kind;
            ALTER TABLE dbo.project_artifacts ADD CONSTRAINT CK_project_artifacts_producer_kind
                CHECK (producer_kind <> 'invalid');
            """,
            "check constraint");
        await AssertMutationInvalidAsync(
            """
            ALTER TABLE dbo.project_artifacts DROP CONSTRAINT CK_project_artifacts_workflow_step;
            ALTER TABLE dbo.project_artifacts ADD CONSTRAINT CK_project_artifacts_workflow_step
                CHECK ((producer_kind <> 'workflow_step' OR run_id IS NOT NULL)
                    AND step_id IS NOT NULL AND attempt IS NOT NULL);
            """,
            "check constraint");
        await AssertMutationInvalidAsync(
            """
            ALTER TABLE dbo.project_milestones DROP CONSTRAINT DF_project_milestones_version;
            ALTER TABLE dbo.project_milestones ADD CONSTRAINT DF_project_milestones_version
                DEFAULT (2) FOR version;
            """,
            "default constraint");
        await AssertMutationInvalidAsync(
            """
            DROP INDEX UX_runs_org_request_key ON dbo.runs;
            CREATE UNIQUE INDEX UX_runs_org_request_key ON dbo.runs (organization_id, request_key)
                WHERE request_key IS NULL;
            """,
            "filtered index");
        await AssertMutationInvalidAsync(
            """
            DROP INDEX IX_runs_project_status ON dbo.runs;
            CREATE INDEX IX_runs_project_status ON dbo.runs (organization_id, project_id, status)
                INCLUDE (request_key);
            """,
            "included columns");

        await using (var scope = await RawStoreSqlServerTestScope.CreateAsync())
        {
            await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
            await using (var tenant = await scope.OpenAsync(scope.Options.Tenant))
            {
                SqlException? rejected = null;
                try
                {
                    await ExecuteAsync(
                        tenant,
                        "CREATE NONCLUSTERED INDEX IX_over_limit ON dbo.runs (organization_id, project_id, workflow_id, workflow_version, request_key, provider, model);");
                }
                catch (SqlException exception)
                {
                    rejected = exception;
                }

                if (rejected is null)
                {
                    var validation = await RawStoreSqlServerDatabase.ValidateCurrentSchemaAsync(
                        scope.Options,
                        CancellationToken.None);
                    Assert.False(validation.Valid);
                    Assert.Contains("key width", validation.Reason, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    Assert.True(rejected.Number is 1701 or 1919 or 1946 or 1085 or 1505);
                }
            }
        }
    }

    private static async Task AssertMutationInvalidAsync(string mutationSql, string expectedReason)
    {
        await using var scope = await RawStoreSqlServerTestScope.CreateAsync();
        await RawStoreSqlServerDatabase.InitializeAsync(scope.Options, CancellationToken.None);
        await using (var tenant = await scope.OpenAsync(scope.Options.Tenant))
        {
            await ExecuteAsync(tenant, mutationSql);
        }

        var validation = await RawStoreSqlServerDatabase.ValidateCurrentSchemaAsync(
            scope.Options,
            CancellationToken.None);
        Assert.False(validation.Valid);
        Assert.Contains(expectedReason, validation.Reason, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task AssertSqlExceptionAsync(Func<Task> action)
    {
        await Assert.ThrowsAsync<SqlException>(action);
    }

    [RawStoreSqlServerFact]
    public void Separate_database_options_reject_the_same_database()
    {
        var settings = RawStoreSqlServerTestSettings.TryCreate()!;
        var endpoint = settings.EndpointFor("CronusFlowRawTest_same");
        var error = Assert.Throws<ArgumentException>(() =>
            new RawStoreSqlServerOptions(endpoint, endpoint));
        Assert.Contains("separate databases", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task InsertProjectAsync(
        SqlConnection connection,
        string organizationId,
        string projectId)
    {
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.projects
                (organization_id, project_id, name, description, status, settings_json,
                 root_directory, created_at, updated_at, owner_user_id)
            VALUES (@org, @project, N'Project', NULL, N'active', N'{}', N'/tmp', @ts, @ts, NULL);
            """,
            ("@org", organizationId),
            ("@project", projectId),
            ("@ts", Timestamp));
    }

    private static async Task InsertIdempotencyAsync(
        SqlConnection connection,
        string organizationId,
        string projectId,
        string actor,
        string routeKey,
        string idempotencyKey,
        byte[] hash)
    {
        await ExecuteAsync(
            connection,
            """
            INSERT INTO dbo.project_subresource_idempotency
                (organization_id, project_id, actor_user_id, route_key, idempotency_key,
                 request_fingerprint, response_status, resource_id, resource_version,
                 response_json, created_at, expires_at, key_version, key_hash)
            VALUES (@org, @project, @actor, @route, @key, N'fingerprint', 201,
                    N'resource', 1, N'{}', @ts, @ts, 1, @hash);
            """,
            ("@org", organizationId),
            ("@project", projectId),
            ("@actor", actor),
            ("@route", routeKey),
            ("@key", idempotencyKey),
            ("@ts", Timestamp),
            ("@hash", hash));
    }

    private static void AssertRoleGrants(SqlConnection connection, string role, int expectedTables)
    {
        Assert.Equal(expectedTables * 4, ScalarIntAsync(
            connection,
            $"SELECT COUNT(*) FROM sys.database_permissions AS p JOIN sys.database_principals AS r ON r.principal_id = p.grantee_principal_id WHERE r.name = N'{role}' AND p.class = 1 AND p.state = N'G' AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');").GetAwaiter().GetResult());
        Assert.Equal(expectedTables, ScalarIntAsync(
            connection,
            $"SELECT COUNT(DISTINCT p.major_id) FROM sys.database_permissions AS p JOIN sys.database_principals AS r ON r.principal_id = p.grantee_principal_id JOIN sys.tables AS t ON t.object_id = p.major_id WHERE r.name = N'{role}' AND p.class = 1 AND p.state = N'G' AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');").GetAwaiter().GetResult());
    }

    private static Task<int> LedgerDenyCountAsync(SqlConnection connection, string role) =>
        ScalarIntAsync(
            connection,
            $"""
            SELECT COUNT(*) FROM sys.database_permissions AS p
            JOIN sys.database_principals AS r ON r.principal_id = p.grantee_principal_id
            WHERE r.name = N'{role}' AND p.class = 1
              AND p.major_id = OBJECT_ID(N'dbo.cronusflow_schema') AND p.state = N'D'
              AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
            """);

    private static Task<int> DatabaseGrantCountAsync(SqlConnection connection, string role) =>
        ScalarIntAsync(
            connection,
            $"""
            SELECT COUNT(*) FROM sys.database_permissions AS p
            JOIN sys.database_principals AS r ON r.principal_id = p.grantee_principal_id
            WHERE r.name = N'{role}' AND p.class = 0 AND p.state = N'G';
            """);

    private static async Task<bool> CrossRoleDeniedAsync(SqlConnection connection, string role)
    {
        var count = await ScalarIntAsync(
            connection,
            $"""
            SELECT COUNT(*) FROM sys.database_permissions AS p
            JOIN sys.database_principals AS r ON r.principal_id = p.grantee_principal_id
            WHERE r.name = N'{role}' AND p.class = 3 AND p.state = N'D'
              AND p.permission_name IN (N'SELECT', N'INSERT', N'UPDATE', N'DELETE');
            """);
        return count >= 4;
    }

    private static Task<int> CountTablesAsync(SqlConnection connection, string excluded) =>
        ScalarIntAsync(
            connection,
            $"""
            SELECT COUNT(*) FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            WHERE s.name = N'dbo' AND t.is_ms_shipped = 0 AND t.name <> N'{excluded}';
            """);

    private static Task<int> CountTablesInSetAsync(SqlConnection connection, string[] tables)
    {
        var names = string.Join(", ", tables.Select(table => $"N'{table}'"));
        return ScalarIntAsync(
            connection,
            $"""
            SELECT COUNT(*) FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            WHERE s.name = N'dbo' AND t.is_ms_shipped = 0 AND t.name IN ({names});
            """);
    }

    private static async Task<int> ScalarIntAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static async Task<string> ScalarStringAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture)
            ?? string.Empty;
    }

    private static async Task<string?> ScalarNullableStringAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull
            ? null
            : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static async Task<int> ExecuteAsync(
        SqlConnection connection,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync();
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class RawStoreSqlServerFactAttribute : FactAttribute
{
    public RawStoreSqlServerFactAttribute()
    {
        if (RawStoreSqlServerTestSettings.TryCreate() is null)
        {
            Skip = "Set CRONUSFLOW_TEST_SQLSERVER_HOST, _USERNAME and _PASSWORD (and optional _PORT, _DATABASE) to run the raw-store SQL Server checks.";
        }
    }
}

internal sealed record RawStoreSqlServerTestSettings(
    string Host,
    int Port,
    string Username,
    string Password,
    string DatabasePrefix)
{
    public const string Prefix = "CRONUSFLOW_TEST_SQLSERVER";

    public static RawStoreSqlServerTestSettings? TryCreate()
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
        var prefix = string.IsNullOrWhiteSpace(database) ? "CronusFlowRawTest" : database.Trim();
        if (prefix.Length > 40 || prefix.Any(char.IsControl))
        {
            return null;
        }

        return new RawStoreSqlServerTestSettings(
            host.Trim(),
            port,
            username.Trim(),
            password,
            prefix);
    }

    public RawStoreSqlServerEndpoint EndpointFor(string database) =>
        new(Host, Port, database, Username, Password, encrypt: true, trustServerCertificate: true);

    public RawStoreSqlServerEndpoint EndpointFor(
        string database,
        string username,
        string password,
        bool pooling = false) =>
        new(Host, Port, database, username, password, encrypt: true, trustServerCertificate: true, pooling: pooling);
}

internal sealed class RawStoreSqlServerTestScope : IAsyncDisposable
{
    private readonly RawStoreSqlServerTestSettings _settings;
    private readonly string _platformDatabase;
    private readonly string _tenantDatabase;
    private readonly List<string> _logins = [];
    private readonly Dictionary<string, string> _passwords = new(StringComparer.Ordinal);
    private bool _disposed;

    public RawStoreSqlServerTestScope(
        RawStoreSqlServerTestSettings settings,
        string platformDatabase,
        string tenantDatabase)
    {
        _settings = settings;
        _platformDatabase = platformDatabase;
        _tenantDatabase = tenantDatabase;
        Options = new RawStoreSqlServerOptions(
            settings.EndpointFor(platformDatabase),
            settings.EndpointFor(tenantDatabase));
    }

    public RawStoreSqlServerOptions Options { get; }

    public static async Task<RawStoreSqlServerTestScope> CreateAsync()
    {
        var settings = RawStoreSqlServerTestSettings.TryCreate()
            ?? throw new InvalidOperationException("SQL Server test settings are not configured.");
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var platform = $"{settings.DatabasePrefix}_p_{suffix}";
        var tenant = $"{settings.DatabasePrefix}_t_{suffix}";
        await using var master = new SqlConnection(settings.EndpointFor("master").CreateConnectionString());
        await master.OpenAsync();
        foreach (var database in new[] { platform, tenant })
        {
            await using var command = master.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{database}];";
            await command.ExecuteNonQueryAsync();
        }

        return new RawStoreSqlServerTestScope(settings, platform, tenant);
    }

    public async Task<SqlConnection> OpenAsync(RawStoreSqlServerEndpoint endpoint)
    {
        var connection = new SqlConnection(endpoint.CreateConnectionString());
        await connection.OpenAsync();
        return connection;
    }

    public async Task<RawStoreSqlServerOptions> CreateRoleLoginInBothAsync(string roleName)
    {
        var credentials = await CreateLoginAsync();
        await AddLoginToDatabaseAsync(_platformDatabase, roleName, credentials.Username);
        await AddLoginToDatabaseAsync(_tenantDatabase, roleName, credentials.Username);
        return new RawStoreSqlServerOptions(
            _settings.EndpointFor(_platformDatabase, credentials.Username, credentials.Password),
            _settings.EndpointFor(_tenantDatabase, credentials.Username, credentials.Password));
    }

    public async Task<RawStoreSqlServerEndpoint> CreateRoleLoginForDatabaseAsync(
        string roleName,
        bool platformDatabase,
        bool pooling = false)
    {
        var credentials = await CreateLoginAsync();
        var database = platformDatabase ? _platformDatabase : _tenantDatabase;
        await AddLoginToDatabaseAsync(database, roleName, credentials.Username);
        return _settings.EndpointFor(database, credentials.Username, credentials.Password, pooling);
    }

    public async Task<RawStoreSqlServerEndpoint> AddRoleLoginToSpecificDatabaseAsync(
        string roleName,
        bool platformDatabase)
    {
        var credentials = await CreateLoginAsync();
        var database = platformDatabase ? _platformDatabase : _tenantDatabase;
        await AddLoginToDatabaseAsync(database, roleName, credentials.Username);
        return _settings.EndpointFor(database, credentials.Username, credentials.Password);
    }

    public RawStoreSqlServerEndpoint EndpointWithCredentials(
        string database,
        string username,
        string password) =>
        _settings.EndpointFor(database, username, password);

    public string PasswordFor(string username) => _passwords[username];

    private async Task<(string Username, string Password)> CreateLoginAsync()
    {
        var login = $"sfraw_{Guid.NewGuid():N}";
        var password = $"CronusFlow_Raw!{Guid.NewGuid():N}aa";
        await using var master = new SqlConnection(
            _settings.EndpointFor("master").CreateConnectionString());
        await master.OpenAsync();
        await using var command = master.CreateCommand();
        command.CommandText =
            $"CREATE LOGIN [{login}] WITH PASSWORD = N'{password}', CHECK_POLICY = OFF, CHECK_EXPIRATION = OFF;";
        await command.ExecuteNonQueryAsync();
        _logins.Add(login);
        _passwords[login] = password;
        return (login, password);
    }

    private async Task AddLoginToDatabaseAsync(
        string database,
        string roleName,
        string login)
    {
        await using var connection = new SqlConnection(
            _settings.EndpointFor(database).CreateConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            CREATE USER [{login}] FOR LOGIN [{login}];
            ALTER ROLE [{roleName}] ADD MEMBER [{login}];
            """;
        await command.ExecuteNonQueryAsync();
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
            await using var connection = new SqlConnection(
                _settings.EndpointFor("master").CreateConnectionString());
            await connection.OpenAsync();
            foreach (var database in new[] { _platformDatabase, _tenantDatabase })
            {
                await using var command = connection.CreateCommand();
                command.CommandText =
                    $"""
                    IF DB_ID(N'{database}') IS NOT NULL
                    BEGIN
                        ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        DROP DATABASE [{database}];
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
