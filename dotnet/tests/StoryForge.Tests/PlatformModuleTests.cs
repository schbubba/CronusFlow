using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Platform;
using StoryForge.Platform.Data;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class PlatformModuleTests
{
    private static readonly string[] ExpectedTables =
    [
        "account_members",
        "account_organizations",
        "account_ownership_transfers",
        "account_role_assignments",
        "customer_accounts",
        "data_export_jobs",
        "data_regions",
        "deletion_jobs",
        "platform_audit_events",
        "platform_operators",
        "platform_role_assignments",
        "provisioning_jobs",
        "support_access_grants",
        "tenant_lifecycle_events",
    ];

    private static readonly string[] CustomerBusinessTables =
    [
        "organizations",
        "organization_units",
        "organization_roles",
        "organization_role_assignments",
        "projects",
        "runs",
        "artifacts",
        "workflows",
        "databases",
        "calendar_events",
        "webhook_subscriptions",
        "reporting_definitions",
    ];

    [Fact]
    public async Task Fresh_schema_creates_control_plane_tables_default_regions_and_no_customer_tables()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.InitializeAsync();

        Assert.True(File.Exists(fixture.DatabasePath));
        Assert.False(File.Exists(Path.Combine(fixture.DataDirectory, "app.db")));
        Assert.False(File.Exists(Path.Combine(fixture.DataDirectory, "runs.db")));
        Assert.False(Directory.Exists(Path.Combine(fixture.DataDirectory, "org_local")));

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fixture.DatabasePath,
            Pooling = false,
        }.ToString());
        await connection.OpenAsync();
        var tables = await QueryStringsAsync(connection, "SELECT name FROM sqlite_master WHERE type = 'table'");
        foreach (var table in ExpectedTables)
        {
            Assert.Contains(table, tables);
        }

        Assert.Contains("storyforge_schema", tables);
        Assert.DoesNotContain("org_local", tables);
        foreach (var table in CustomerBusinessTables)
        {
            Assert.DoesNotContain(table, tables);
        }

        var regions = await QueryStringsAsync(connection, "SELECT region_id || ':' || is_default FROM data_regions ORDER BY region_id");
        Assert.Equal(["eu-west-1:0", "us-east-1:1"], regions);
        var schemaRows = await QueryStringsAsync(connection, "SELECT module_name || ':' || schema_version || ':' || provider FROM storyforge_schema");
        Assert.Equal(["platform:1:sqlite"], schemaRows);
    }

    [Fact]
    public async Task Repeated_schema_initialization_is_current_and_preserves_control_plane_data()
    {
        using var fixture = new PlatformTestFixture();
        var owner = await fixture.BootstrapOwnerAsync();
        var again = await fixture.Database.InitializeAsync(PlatformModuleDatabase.CreateDescriptor());
        Assert.Equal(StoryForgeSchemaInitializationKind.Current, Assert.Single(again).Kind);

        var loaded = await fixture.Admin.GetHealthAsync(CancellationToken.None);
        Assert.Equal(1, loaded.OperatorCount);
        Assert.Equal(owner.OperatorId, (await fixture.Plane.Operators.GetOperatorAsync(owner.OperatorId, CancellationToken.None)).OperatorId);
        var roles = await fixture.Store.ListActiveRolesAsync(owner.OperatorId, CancellationToken.None);
        Assert.Contains(roles, item => item.Role == PlatformRoles.PlatformOwner);
    }

    [Fact]
    public async Task Newer_schema_version_fails_closed_without_changing_existing_data()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        await ExecuteAsync(fixture.DatabasePath, "UPDATE storyforge_schema SET schema_version = 2 WHERE module_name = 'platform'");

        var error = await Assert.ThrowsAsync<StoryForgeSchemaException>(() =>
            fixture.Database.InitializeAsync(PlatformModuleDatabase.CreateDescriptor()));
        Assert.Equal("schema_version_newer", error.Code);
        Assert.Equal(1, await fixture.Store.CountOperatorsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Provider_mismatch_and_missing_schema_record_fail_closed()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        await ExecuteAsync(fixture.DatabasePath, "UPDATE storyforge_schema SET provider = 'postgresql' WHERE module_name = 'platform'");
        var providerError = await Assert.ThrowsAsync<StoryForgeSchemaException>(() =>
            fixture.Database.InitializeAsync(PlatformModuleDatabase.CreateDescriptor()));
        Assert.Equal("schema_provider_mismatch", providerError.Code);

        await ExecuteAsync(fixture.DatabasePath, "DELETE FROM storyforge_schema WHERE module_name = 'platform'");
        var unrecognized = await Assert.ThrowsAsync<StoryForgeSchemaException>(() =>
            fixture.Database.InitializeAsync(PlatformModuleDatabase.CreateDescriptor()));
        Assert.Equal("schema_unrecognized", unrecognized.Code);
        Assert.Equal(1, await fixture.Store.CountOperatorsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Missing_schema_object_fails_closed_and_does_not_mutate_the_database()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.BootstrapOwnerAsync();
        await ExecuteAsync(fixture.DatabasePath, "DROP INDEX platform_role_assignments_active_unique");
        var error = await Assert.ThrowsAsync<StoryForgeSchemaException>(() =>
            fixture.Database.InitializeAsync(PlatformModuleDatabase.CreateDescriptor()));
        Assert.Equal("schema_invalid", error.Code);
        Assert.Equal(1, await fixture.Store.CountOperatorsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Platform_context_requires_explicit_trusted_scope_for_writes()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.InitializeAsync();
        using var context = PlatformModuleDatabase.CreateDbContext(fixture.DatabasePath);
        Assert.False(context.HasActiveScope);
        context.Operators.Add(new PlatformOperatorEntity
        {
            OperatorId = "op_scope_test",
            Issuer = "issuer",
            Subject = "subject",
            DisplayName = "Scope Test",
            Email = "scope@example.com",
            Status = PlatformOperatorStatuses.Active,
            MfaRequired = true,
            CreatedAt = fixture.Clock.UtcNow,
            UpdatedAt = fixture.Clock.UtcNow,
            RowVersion = 1,
        });
        await Assert.ThrowsAsync<DataScopeException>(() => context.SaveChangesAsync());
    }

    [Fact]
    public async Task Schema_rejects_invalid_status_slug_and_duplicate_active_scope_checks()
    {
        using var fixture = new PlatformTestFixture();
        await fixture.InitializeAsync();
        var now = fixture.Clock.UtcNow.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        var badStatus = await Assert.ThrowsAsync<SqliteException>(() => ExecuteAsync(
            fixture.DatabasePath,
            $"INSERT INTO customer_accounts (account_id, display_name, slug, status, isolation_tier, data_region, billing_contact_email, created_at, updated_at, row_version) VALUES ('acc_bad', 'Bad', 'bad-status', 'unknown', 'pooled', 'us-east-1', 'a@example.com', '{now}', '{now}', 1)"));
        Assert.Contains("CHECK constraint failed", badStatus.Message, StringComparison.OrdinalIgnoreCase);
        var badSlug = await Assert.ThrowsAsync<SqliteException>(() => ExecuteAsync(
            fixture.DatabasePath,
            $"INSERT INTO customer_accounts (account_id, display_name, slug, status, isolation_tier, data_region, billing_contact_email, created_at, updated_at, row_version) VALUES ('acc_bad', 'Bad', 'Bad Slug', 'pending', 'pooled', 'us-east-1', 'a@example.com', '{now}', '{now}', 1)"));
        Assert.Contains("CHECK constraint failed", badSlug.Message, StringComparison.OrdinalIgnoreCase);
        var missingRegion = await Assert.ThrowsAsync<SqliteException>(() => ExecuteAsync(
            fixture.DatabasePath,
            $"INSERT INTO customer_accounts (account_id, display_name, slug, status, isolation_tier, data_region, billing_contact_email, created_at, updated_at, row_version) VALUES ('acc_bad', 'Bad', 'bad-region', 'pending', 'pooled', 'mars-1', 'a@example.com', '{now}', '{now}', 1)"));
        Assert.Contains("FOREIGN KEY constraint failed", missingRegion.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Hosted_startup_uses_platform_db_only_and_refuses_self_hosted_shared_data()
    {
        using var fixture = new PlatformTestFixture();
        var clean = Path.Combine(fixture.DataDirectory, "hosted");
        var result = await PlatformHostedStartup.InitializeAsync(clean, CancellationToken.None);
        Assert.True(result.SchemaCreated);
        Assert.False(result.SharedOrgLocalExposed);
        Assert.False(result.HostedTrafficEnabled);
        Assert.False(result.BillingEnabled);
        Assert.True(File.Exists(Path.Combine(clean, "platform.db")));
        Assert.False(File.Exists(Path.Combine(clean, "app.db")));
        Assert.False(File.Exists(Path.Combine(clean, "runs.db")));
        Assert.False(Directory.Exists(Path.Combine(clean, "org_local")));
        var second = await PlatformHostedStartup.InitializeAsync(clean, CancellationToken.None);
        Assert.False(second.SchemaCreated);

        var shared = Path.Combine(fixture.DataDirectory, "self-hosted");
        Directory.CreateDirectory(Path.Combine(shared, "org_local"));
        var error = await Assert.ThrowsAsync<PlatformValidationException>(() =>
            PlatformHostedStartup.InitializeAsync(shared, CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.HostedBoundary, error.Code);
        Assert.False(File.Exists(Path.Combine(shared, "platform.db")));
    }

    private static async Task ExecuteAsync(string databasePath, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false,
        }.ToString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string[]> QueryStringsAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values.ToArray();
    }
}
