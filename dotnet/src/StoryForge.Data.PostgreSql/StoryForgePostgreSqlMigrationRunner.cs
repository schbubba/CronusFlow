using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace StoryForge.Data.PostgreSql;

/// <summary>
/// Provider-specific migration runner. It uses the provider migration assembly
/// instead of the SQLite file coordinator; SQLite pre-migration backup, file
/// startup locks and restore integrity checks are not PostgreSQL features.
/// A session advisory lock bounds concurrent migration starts on the same
/// database, while multi-host coordination remains out of scope.
/// </summary>
public static class StoryForgePostgreSqlMigrationRunner
{
    public static async Task<StoryForgeMigrationResult> MigrateAsync(
        StoryForgePostgreSqlProvider provider,
        Func<StoryForgeModuleDbContext> createContext,
        string moduleName,
        Func<CancellationToken, Task<StoryForgeLegacyBaselineCheck>>? validateSchemaAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(createContext);
        if (string.IsNullOrWhiteSpace(moduleName))
        {
            throw new ArgumentException("A bounded module name is required.", nameof(moduleName));
        }

        await using var lockConnection = new NpgsqlConnection(provider.CreateConnectionString());
        await lockConnection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var lockKey = moduleName.Length > 60 ? moduleName[..60] : moduleName;
        try
        {
            await using (var lockCommand = new NpgsqlCommand(
                             "SELECT pg_advisory_lock(hashtext(@key));",
                             lockConnection))
            {
                lockCommand.Parameters.AddWithValue("@key", lockKey);
                await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            using var context = createContext();
            var known = context.Database.GetMigrations().ToArray();
            var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)
                    .ConfigureAwait(false))
                .ToArray();
            ValidateHistory(moduleName, known, applied);
            var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken)
                    .ConfigureAwait(false))
                .ToArray();
            if (pending.Length == 0)
            {
                await ValidateSchemaAsync(moduleName, validateSchemaAsync, cancellationToken)
                    .ConfigureAwait(false);
                return new StoryForgeMigrationResult(
                    moduleName,
                    StoryForgeMigrationResultKind.Current,
                    null);
            }

            try
            {
                await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not StoryForgeMigrationException)
            {
                throw new StoryForgeMigrationException(
                    $"Migration failed for module '{moduleName}'.",
                    "migration_failed");
            }

            await ValidateSchemaAsync(moduleName, validateSchemaAsync, cancellationToken)
                .ConfigureAwait(false);
            var kind = applied.Length == 0
                ? StoryForgeMigrationResultKind.Fresh
                : StoryForgeMigrationResultKind.Upgraded;
            return new StoryForgeMigrationResult(moduleName, kind, null);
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
            catch
            {
                // Session close releases the advisory lock.
            }
        }
    }

    private static async Task ValidateSchemaAsync(
        string moduleName,
        Func<CancellationToken, Task<StoryForgeLegacyBaselineCheck>>? validateSchemaAsync,
        CancellationToken cancellationToken)
    {
        if (validateSchemaAsync is null)
        {
            return;
        }

        var check = await validateSchemaAsync(cancellationToken).ConfigureAwait(false);
        if (!check.Valid)
        {
            throw new StoryForgeMigrationException(
                $"The schema for module '{moduleName}' failed compatibility validation: {check.Reason}",
                "migration_schema_invalid");
        }
    }

    private static void ValidateHistory(
        string moduleName,
        IReadOnlyCollection<string> known,
        IReadOnlyCollection<string> applied)
    {
        var knownSet = new HashSet<string>(known, StringComparer.Ordinal);
        if (applied.Any(migration => !knownSet.Contains(migration)))
        {
            throw new StoryForgeMigrationException(
                $"The migration history for module '{moduleName}' is newer or unknown to this build.",
                "migration_history_unknown");
        }

        var orderedKnown = known.ToArray();
        var appliedSet = new HashSet<string>(applied, StringComparer.Ordinal);
        var expectedPrefix = orderedKnown.TakeWhile(appliedSet.Contains).Count();
        if (expectedPrefix != appliedSet.Count)
        {
            throw new StoryForgeMigrationException(
                $"The migration history for module '{moduleName}' is not a known prefix of this build.",
                "migration_history_unknown");
        }
    }
}
