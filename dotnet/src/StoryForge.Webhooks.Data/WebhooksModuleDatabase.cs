using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Webhooks.Data;

/// <summary>Host-owned Webhooks module database path, descriptor and baseline validation.</summary>
public static class WebhooksModuleDatabase
{
    public const string ModuleName = "webhooks";
    public const string DatabaseFileName = "webhooks.db";
    public const string TrustedScopeSourceName = "storyforge-host";
    public const string InitialMigrationId = Migrations.InitialCreate.MigrationId;
    public const string DeliveryHistoryMigrationId = Migrations.DeliveryHistory.MigrationId;
    public const string InboundReceiptsTriggersMigrationId = Migrations.InboundReceiptsTriggers.MigrationId;
    public const string LatestMigrationId = InboundReceiptsTriggersMigrationId;

    private static readonly IReadOnlyDictionary<int, string> LegacyBaselineMigrationIds =
        new Dictionary<int, string>
        {
            [1] = InitialMigrationId,
            [2] = DeliveryHistoryMigrationId,
            [3] = InboundReceiptsTriggersMigrationId,
        };

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        StoryForgeTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "recovery", "background-worker"]);

    public static WebhooksDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<WebhooksDbContext>();
        StoryForgeDbContextOptions.Apply(builder, databasePath);
        return new WebhooksDbContext(builder.Options);
    }

    public static StoryForgeModuleDatabaseDescriptor CreateDescriptor() =>
        new(
            ModuleName,
            DatabaseFileName,
            LatestMigrationId,
            WebhookLimits.SchemaVersion + 2,
            path => CreateDbContext(path),
            ValidateLegacyBaselineAsync,
            ValidateCurrentSchemaAsync,
            LegacyBaselineMigrationIds);

    public static Task<StoryForgeLegacyBaselineCheck> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        WebhooksSchemaObjects.ValidateAsync(connection, cancellationToken);

    public static async Task<StoryForgeLegacyBaselineCheck> ValidateLegacyBaselineAsync(
        SqliteConnection connection,
        int expectedLegacyVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedLegacyVersion != WebhookLimits.SchemaVersion + 2)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The expected legacy schema version is not supported.");
        }

        try
        {
            var migrations = new List<(int Version, string Name)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT version, name FROM schema_migrations ORDER BY version;";
                using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    migrations.Add((reader.GetInt32(0), reader.GetString(1)));
                }
            }

            var expected = new[]
            {
                (1, "webhooks_foundation"),
                (2, "webhooks_delivery_history"),
                (3, "webhooks_inbound_receipts_triggers"),
            };
            if (migrations.Count is < 1 or > 3
                || !migrations.SequenceEqual(expected.Take(migrations.Count)))
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    "The legacy migration ledger is unknown or newer than this build.");
            }

            var legacyVersion = migrations[^1].Version;
            var schema = await WebhooksSchemaObjects.ValidateAsync(connection, legacyVersion, cancellationToken)
                .ConfigureAwait(false);
            if (!schema.Valid)
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    $"The legacy schema is not compatible with the approved baseline: {schema.Reason}");
            }

            return StoryForgeLegacyBaselineCheck.Pass(legacyVersion);
        }
        catch (SqliteException)
        {
            return StoryForgeLegacyBaselineCheck.Fail("The legacy database schema could not be read.");
        }
    }
}
