using System.Globalization;
using Microsoft.Data.SqlClient;

namespace StoryForge.RawStore.SqlServer;

/// <summary>
/// Applies the platform and tenant raw-store baselines with a transaction-scoped
/// application lock, maintains the schema ledger, and provisions the least
/// privilege roles and permissions in each database.
/// </summary>
public static class RawStoreSqlServerDatabase
{
    private const string LedgerTable = "dbo.storyforge_schema";
    private const string PlatformLockResource = "storyforge_schema_raw_store_platform";
    private const string TenantLockResource = "storyforge_schema_raw_store_tenant";

    public static async Task<RawStoreSchemaInitializationResult> InitializeAsync(
        RawStoreSqlServerOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        await EnsureOwnerAsync(options.Platform, cancellationToken).ConfigureAwait(false);
        await EnsureOwnerAsync(options.Tenant, cancellationToken).ConfigureAwait(false);

        await using var platformConnection = new SqlConnection(
            options.Platform.CreateConnectionString());
        await platformConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var platformTransaction =
            (SqlTransaction)await platformConnection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
        try
        {
            // The platform application lock spans both baselines, so two
            // independent processes cannot each report Created by splitting the
            // platform and tenant work between them.
            await AcquireApplicationLockAsync(
                    platformConnection,
                    platformTransaction,
                    PlatformLockResource,
                    cancellationToken)
                .ConfigureAwait(false);
            var platformKind = await ApplySchemaInTransactionAsync(
                    platformConnection,
                    platformTransaction,
                    options.Platform.Database,
                    isPlatform: true,
                    cancellationToken)
                .ConfigureAwait(false);
            var tenantKind = await ApplyStandaloneSchemaAsync(
                    options.Tenant,
                    isPlatform: false,
                    cancellationToken)
                .ConfigureAwait(false);
            await platformTransaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            var kind = platformKind == "Created" || tenantKind == "Created"
                ? "Created"
                : "Current";
            return new RawStoreSchemaInitializationResult(
                kind,
                options.Platform.Database,
                options.Tenant.Database);
        }
        catch
        {
            await platformTransaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public static async Task ProvisionRolesAsync(
        RawStoreSqlServerOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        await EnsureOwnerAsync(options.Platform, cancellationToken).ConfigureAwait(false);
        await EnsureOwnerAsync(options.Tenant, cancellationToken).ConfigureAwait(false);
        await ProvisionDatabaseRolesAsync(options.Platform, isPlatform: true, cancellationToken)
            .ConfigureAwait(false);
        await ProvisionDatabaseRolesAsync(options.Tenant, isPlatform: false, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task<RawStoreSchemaValidation> ValidateCurrentSchemaAsync(
        RawStoreSqlServerOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        try
        {
            await using var platform = new SqlConnection(
                options.Platform.CreateConnectionString());
            await platform.OpenAsync(cancellationToken).ConfigureAwait(false);
            var platformReason = await RawStoreSqlServerValidator.ValidateDatabaseAsync(
                    platform,
                    options.Platform.Database,
                    isPlatform: true,
                    cancellationToken)
                .ConfigureAwait(false);
            if (platformReason is not null)
            {
                return new RawStoreSchemaValidation(false, platformReason);
            }

            await using var tenant = new SqlConnection(
                options.Tenant.CreateConnectionString());
            await tenant.OpenAsync(cancellationToken).ConfigureAwait(false);
            var tenantReason = await RawStoreSqlServerValidator.ValidateDatabaseAsync(
                    tenant,
                    options.Tenant.Database,
                    isPlatform: false,
                    cancellationToken)
                .ConfigureAwait(false);
            return tenantReason is null
                ? new RawStoreSchemaValidation(true, "valid")
                : new RawStoreSchemaValidation(false, tenantReason);
        }
        catch (SqlException exception)
        {
            return new RawStoreSchemaValidation(
                false,
                $"SQL Server schema validation failed: {exception.Message}");
        }
        catch (InvalidOperationException exception)
        {
            return new RawStoreSchemaValidation(
                false,
                $"SQL Server schema validation failed: {exception.Message}");
        }
    }

    private static async Task EnsureOwnerAsync(
        RawStoreSqlServerEndpoint endpoint,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(endpoint.CreateConnectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT CASE
                WHEN IS_SRVROLEMEMBER(N'sysadmin') = 1
                  OR ISNULL(IS_MEMBER(N'db_owner'), 0) = 1
                  OR ISNULL(IS_MEMBER(N'{RawStoreSqlServerSchema.OwnerRoleName}'), 0) = 1
                THEN 1 ELSE 0 END;
            """;
        var allowed = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        if (allowed != 1)
        {
            throw new RawStoreSchemaException(
                "Only the owner/migration role can initialize or provision the raw-store SQL Server databases.",
                "schema_permission_denied");
        }
    }

    private static async Task<string> ApplyStandaloneSchemaAsync(
        RawStoreSqlServerEndpoint endpoint,
        bool isPlatform,
        CancellationToken cancellationToken)
    {
        var lockResource = isPlatform ? PlatformLockResource : TenantLockResource;
        await using var connection = new SqlConnection(endpoint.CreateConnectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction =
            (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
        try
        {
            await AcquireApplicationLockAsync(
                    connection,
                    transaction,
                    lockResource,
                    cancellationToken)
                .ConfigureAwait(false);
            var kind = await ApplySchemaInTransactionAsync(
                    connection,
                    transaction,
                    endpoint.Database,
                    isPlatform,
                    cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return kind;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<string> ApplySchemaInTransactionAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string database,
        bool isPlatform,
        CancellationToken cancellationToken)
    {
        var module = isPlatform
            ? RawStoreSqlServerSchema.PlatformModuleName
            : RawStoreSqlServerSchema.TenantModuleName;
        var kind = "Current";
        await EnsureLedgerAsync(connection, transaction, cancellationToken).ConfigureAwait(false);

        var version = await ReadLedgerVersionAsync(
                connection,
                transaction,
                module,
                cancellationToken)
            .ConfigureAwait(false);
        if (version > RawStoreSqlServerSchema.SchemaVersion)
        {
            throw new RawStoreSchemaException(
                $"The raw-store database schema version {version} is newer than the supported version {RawStoreSqlServerSchema.SchemaVersion}.",
                "schema_version_newer");
        }

        if (version <= 0)
        {
            var statements = isPlatform
                ? RawStoreSqlServerSchema.PlatformStatements
                : RawStoreSqlServerSchema.TenantStatements;
            foreach (var sql in statements)
            {
                await ExecuteAsync(connection, transaction, sql, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!isPlatform)
            {
                await ExecuteAsync(
                        connection,
                        transaction,
                        RawStoreSqlServerSchema.PredicateFunctionSql,
                        cancellationToken)
                    .ConfigureAwait(false);
                await ExecuteAsync(
                        connection,
                        transaction,
                        RawStoreSqlServerSchema.DropSecurityPolicySql,
                        cancellationToken)
                    .ConfigureAwait(false);
                await ExecuteAsync(
                        connection,
                        transaction,
                        RawStoreSqlServerSchema.BuildSecurityPolicySql(),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            await RecordLedgerAsync(
                    connection,
                    transaction,
                    module,
                    RawStoreSqlServerSchema.SchemaVersion,
                    DateTimeOffset.UtcNow,
                    cancellationToken)
                .ConfigureAwait(false);
            kind = "Created";
        }

        try
        {
            await ProvisionDatabaseRolesAsync(
                    connection,
                    transaction,
                    database,
                    isPlatform,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqlException exception)
        {
            throw new RawStoreSchemaException(
                $"Failed to provision raw-store SQL Server roles: {exception.Message}",
                "schema_initialization_failed",
                exception);
        }

        return kind;
    }

    private static async Task ProvisionDatabaseRolesAsync(
        RawStoreSqlServerEndpoint endpoint,
        bool isPlatform,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(endpoint.CreateConnectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await ProvisionDatabaseRolesAsync(
                connection,
                null,
                endpoint.Database,
                isPlatform,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task ProvisionDatabaseRolesAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string database,
        bool isPlatform,
        CancellationToken cancellationToken)
    {
        var owner = RawStoreSqlServerSchema.OwnerRoleName;
        var platformRole = RawStoreSqlServerSchema.PlatformRoleName;
        var tenantRole = RawStoreSqlServerSchema.TenantRoleName;
        var appRole = isPlatform ? platformRole : tenantRole;
        var crossRole = isPlatform ? tenantRole : platformRole;
        var appTables = isPlatform
            ? RawStoreSqlServerSchema.PlatformAppTables
            : RawStoreSqlServerSchema.TenantAppTables;
        var tablesExist = await AllTablesExistAsync(connection, transaction, appTables, cancellationToken)
            .ConfigureAwait(false);

        await ExecuteNonQueryAsync(
                connection,
                transaction,
                $"""
                IF DATABASE_PRINCIPAL_ID(N'{owner}') IS NULL CREATE ROLE [{owner}];
                IF DATABASE_PRINCIPAL_ID(N'{platformRole}') IS NULL CREATE ROLE [{platformRole}];
                IF DATABASE_PRINCIPAL_ID(N'{tenantRole}') IS NULL CREATE ROLE [{tenantRole}];
                GRANT CONTROL ON DATABASE::[{Escape(database)}] TO [{owner}];
                """,
                cancellationToken)
            .ConfigureAwait(false);

        if (!tablesExist)
        {
            return;
        }

        var grantStatements = new List<string>();
        foreach (var table in appTables)
        {
            grantStatements.Add(
                $"GRANT SELECT, INSERT, UPDATE, DELETE ON dbo.[{table}] TO [{appRole}];");
        }

        grantStatements.Add(
            $"DENY SELECT, INSERT, UPDATE, DELETE ON OBJECT::{LedgerTable} TO [{appRole}];");
        grantStatements.Add(
            $"DENY CREATE TABLE, CREATE VIEW, CREATE PROCEDURE, CREATE FUNCTION, ALTER ANY SCHEMA, ALTER ANY USER, ALTER ANY ROLE, CREATE ROLE TO [{appRole}];");
        grantStatements.Add(
            $"DENY SELECT, INSERT, UPDATE, DELETE ON SCHEMA::dbo TO [{crossRole}];");
        await ExecuteNonQueryAsync(connection, transaction, string.Join("\n", grantStatements), cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<bool> AllTablesExistAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string[] tables,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var parameters = new List<string>();
        for (var index = 0; index < tables.Length; index++)
        {
            var name = $"@t{index}";
            parameters.Add(name);
            command.Parameters.AddWithValue(name, tables[index]);
        }

        command.CommandText = $"""
            SELECT COUNT(*) FROM sys.tables AS t
            JOIN sys.schemas AS s ON s.schema_id = t.schema_id
            WHERE s.name = N'dbo' AND t.name IN ({string.Join(", ", parameters)});
            """;
        var count = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        return count == tables.Length;
    }

    private static async Task AcquireApplicationLockAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string resource,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            DECLARE @result int;
            EXEC @result = sp_getapplock
                @Resource = N'{Escape(resource)}',
                @LockMode = N'Exclusive',
                @LockOwner = N'Transaction',
                @LockTimeout = 10000;
            SELECT @result;
            """;
        var result = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        if (result < 0)
        {
            throw new RawStoreSchemaException(
                "The raw-store schema initialization lock could not be acquired.",
                "schema_lock_timeout");
        }
    }

    private static async Task EnsureLedgerAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        CancellationToken cancellationToken)
    {
        const string sql = """
            IF OBJECT_ID(N'dbo.storyforge_schema', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.storyforge_schema (
                    module_name nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
                    schema_version int NOT NULL,
                    applied_at nvarchar(33) COLLATE Latin1_General_100_BIN2 NOT NULL,
                    CONSTRAINT PK_storyforge_schema PRIMARY KEY (module_name)
                );
            END
            """;
        await ExecuteAsync(connection, transaction, sql, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> ReadLedgerVersionAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string module,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT schema_version FROM dbo.storyforge_schema WHERE module_name = @module;";
        command.Parameters.AddWithValue("@module", module);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull
            ? 0
            : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static async Task RecordLedgerAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string module,
        int version,
        DateTimeOffset appliedAt,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO dbo.storyforge_schema (module_name, schema_version, applied_at)
            VALUES (@module, @version, @appliedAt);
            """;
        command.Parameters.AddWithValue("@module", module);
        command.Parameters.AddWithValue("@version", version);
        command.Parameters.AddWithValue("@appliedAt", appliedAt.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ExecuteAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task ExecuteNonQueryAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string Escape(string identifier) => identifier.Replace("]", "]]", StringComparison.Ordinal);
}
