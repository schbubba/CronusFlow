using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Email.Data.Migrations;

namespace StoryForge.Email.Data;

/// <summary>Host-owned Email module database path, descriptor and baseline validation.</summary>
public static class EmailModuleDatabase
{
    public const string ModuleName = "email";
    public const string DatabaseFileName = "email.db";
    public const string TrustedScopeSourceName = "storyforge-host";
    public const string InitialMigrationId = EmailFoundation.MigrationId;
    public const string DraftsApprovalsOutboxMigrationId = EmailDraftsApprovalsOutbox.MigrationId;
    public const string InboundIngestionMigrationId = EmailInboundIngestion.MigrationId;
    public const string LatestMigrationId = InboundIngestionMigrationId;
    public const int LegacySchemaVersion = EmailLimits.SchemaVersion;

    private static readonly (int Version, string Name)[] LegacyMigrations =
    [
        (1, "email_foundation"),
        (2, "email_drafts_approvals_outbox"),
        (3, "email_inbound_ingestion"),
    ];

    private static readonly string[] MigrationIds =
    [
        InitialMigrationId,
        DraftsApprovalsOutboxMigrationId,
        InboundIngestionMigrationId,
    ];

    public static IReadOnlyDictionary<int, string> LegacyBaselineMigrationIds { get; } =
        LegacyMigrations
            .Select((item, index) => (item.Version, Id: MigrationIds[index]))
            .ToDictionary(item => item.Version, item => item.Id);

    public static IReadOnlyList<int> SupportedLegacyVersions { get; } =
        LegacyMigrations.Select(item => item.Version).ToArray();

    public static IReadOnlyList<string> SupportedLegacyVersionNames { get; } =
        LegacyMigrations.Select(item => item.Name).ToArray();

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        StoryForgeTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "recovery", "background-worker"]);

    public static EmailDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<EmailDbContext>();
        StoryForgeDbContextOptions.Apply(builder, databasePath);
        return new EmailDbContext(builder.Options);
    }

    public static StoryForgeModuleDatabaseDescriptor CreateDescriptor() =>
        new(
            ModuleName,
            DatabaseFileName,
            LatestMigrationId,
            LegacySchemaVersion,
            path => CreateDbContext(path),
            ValidateLegacyBaselineAsync,
            ValidateCurrentSchemaAsync,
            LegacyBaselineMigrationIds);

    public static Task<StoryForgeLegacyBaselineCheck> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        EmailSchemaObjects.ValidateAsync(connection, cancellationToken);

    public static async Task<StoryForgeLegacyBaselineCheck> ValidateLegacyBaselineAsync(
        SqliteConnection connection,
        int expectedLegacyVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedLegacyVersion != LegacySchemaVersion)
        {
            return StoryForgeLegacyBaselineCheck.Fail(
                "The expected legacy schema version is not supported.");
        }

        try
        {
            var migrations = new List<(int Version, string Name)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT version, name FROM schema_migrations ORDER BY version;";
                using var reader = await command.ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    migrations.Add((reader.GetInt32(0), reader.GetString(1)));
                }
            }

            if (migrations.Count == 0
                || migrations.Count > LegacyMigrations.Length
                || !migrations.SequenceEqual(LegacyMigrations.Take(migrations.Count)))
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    "The legacy migration ledger is unknown or newer than this build.");
            }

            var actualVersion = migrations[^1].Version;
            var schema = await EmailSchemaObjects.ValidateVersionAsync(
                    connection, actualVersion, cancellationToken)
                .ConfigureAwait(false);
            if (!schema.Valid)
            {
                return StoryForgeLegacyBaselineCheck.Fail(
                    $"The legacy schema is not compatible with the approved baseline: {schema.Reason}");
            }

            return StoryForgeLegacyBaselineCheck.Pass(actualVersion);
        }
        catch (SqliteException)
        {
            return StoryForgeLegacyBaselineCheck.Fail(
                "The legacy database schema or ledger could not be read.");
        }
    }
}
