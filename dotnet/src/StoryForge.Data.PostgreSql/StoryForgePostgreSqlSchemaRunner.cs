using Npgsql;
using StoryForge.Data;

namespace StoryForge.Data.PostgreSql;

/// <summary>
/// Provider-specific PostgreSQL schema initializer. It uses the module EF model
/// and the shared idempotent initializer; SQLite file locks and restore checks
/// are not PostgreSQL features. A session advisory lock bounds concurrent
/// initialization starts on the same database.
/// </summary>
public static class StoryForgePostgreSqlSchemaRunner
{
    public static async Task<StoryForgeSchemaInitializationResult> InitializeAsync(
        StoryForgePostgreSqlProvider provider,
        StoryForgeModuleSchemaDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.Provider != StoryForgeDataProvider.PostgreSql)
        {
            throw new StoryForgeSchemaException(
                $"Module '{descriptor.ModuleName}' is not a PostgreSQL descriptor.",
                "schema_provider_mismatch");
        }

        await using var lockConnection = new NpgsqlConnection(provider.CreateConnectionString());
        await lockConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var lockKey = descriptor.ModuleName.Length > 60
            ? descriptor.ModuleName[..60]
            : descriptor.ModuleName;
        try
        {
            await using (var lockCommand = new NpgsqlCommand(
                             "SELECT pg_advisory_lock(hashtext(@key));",
                             lockConnection))
            {
                lockCommand.Parameters.AddWithValue("@key", lockKey);
                await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
                await using var unlock = new NpgsqlCommand(
                    "SELECT pg_advisory_unlock(hashtext(@key));",
                    lockConnection);
                unlock.Parameters.AddWithValue("@key", lockKey);
                await unlock.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The lock is released with the session connection even if the explicit unlock fails.
            }
        }
    }

    public static async Task ValidateAsync(
        StoryForgePostgreSqlProvider provider,
        StoryForgeModuleSchemaDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(descriptor);
        using var context = descriptor.CreateContext(string.Empty);
        var validation = await StoryForgeModuleSchemaInitializer
            .ValidateExistingAsync(descriptor, context, cancellationToken)
            .ConfigureAwait(false);
        if (!validation.Valid)
        {
            throw new StoryForgeSchemaException(
                $"The schema for module '{descriptor.ModuleName}' failed compatibility validation: {validation.Reason ?? "required objects are missing."}",
                "schema_invalid");
        }
    }
}
