using Microsoft.Data.SqlClient;
using StoryForge.Data;

namespace StoryForge.Organization.Data.SqlServer;

/// <summary>
/// Provider-specific SQL Server schema initializer. It uses the Organization EF
/// model and the shared idempotent initializer. An application lock bounds
/// concurrent initialization starts on the same database.
/// </summary>
internal static class OrganizationSqlServerSchemaRunner
{
    public const int LockTimeoutMilliseconds = 10_000;
    internal const string LockResource = "storyforge_schema_organization";

    public static Task<StoryForgeSchemaInitializationResult> InitializeAsync(
        OrganizationSqlServerProvider provider,
        StoryForgeModuleSchemaDescriptor descriptor,
        CancellationToken cancellationToken) =>
        InitializeAsync(provider, descriptor, LockTimeoutMilliseconds, cancellationToken);

    internal static async Task<StoryForgeSchemaInitializationResult> InitializeAsync(
        OrganizationSqlServerProvider provider,
        StoryForgeModuleSchemaDescriptor descriptor,
        int lockTimeoutMilliseconds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(descriptor);
        if (lockTimeoutMilliseconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(lockTimeoutMilliseconds));
        }

        if (descriptor.Provider != StoryForgeDataProvider.SqlServer)
        {
            throw new StoryForgeSchemaException(
                $"Module '{descriptor.ModuleName}' is not a SQL Server descriptor.",
                "schema_provider_mismatch");
        }

        await using var lockConnection = new SqlConnection(provider.CreateConnectionString());
        await lockConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await OrganizationSqlServerRoleProvisioning
                    .IsOwnerOrMigrationAsync(lockConnection, null, cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new StoryForgeSchemaException(
                    "Only the owner/migration role can initialize or migrate the Organization SQL Server schema.",
                    "schema_permission_denied");
            }

            var lockResult = await AcquireLockAsync(
                    lockConnection,
                    lockTimeoutMilliseconds,
                    cancellationToken)
                .ConfigureAwait(false);
            if (lockResult < 0)
            {
                throw new StoryForgeSchemaException(
                    $"Could not acquire the SQL Server schema lock for module '{descriptor.ModuleName}' (result {lockResult}).",
                    "schema_lock_busy");
            }

            using var context = descriptor.CreateContext(string.Empty);
            return await StoryForgeModuleSchemaInitializer
                .InitializeAsync(descriptor, context, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await using var unlock = new SqlCommand(
                    "EXEC sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';",
                    lockConnection);
                unlock.Parameters.AddWithValue("@resource", LockResource);
                await unlock.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The lock is released with the session connection if the explicit release fails.
            }
        }
    }

    private static async Task<int> AcquireLockAsync(
        SqlConnection connection,
        int lockTimeoutMilliseconds,
        CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            DECLARE @result int;
            EXEC @result = sp_getapplock
                @Resource = @resource,
                @LockMode = 'Exclusive',
                @LockOwner = 'Session',
                @LockTimeout = @timeout;
            SELECT @result;
            """,
            connection);
        command.Parameters.AddWithValue("@resource", LockResource);
        command.Parameters.AddWithValue("@timeout", lockTimeoutMilliseconds);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result, System.Globalization.CultureInfo.InvariantCulture);
    }
}
