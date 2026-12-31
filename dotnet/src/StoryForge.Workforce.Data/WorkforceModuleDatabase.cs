using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Workforce.Data;

/// <summary>Host-owned Workforce module database path, descriptor and schema validation.</summary>
public static class WorkforceModuleDatabase
{
    public const string ModuleName = "workforce";
    public const string DatabaseFileName = "workforce.db";
    public const int SchemaVersion = 1;
    public const string TrustedScopeSourceName = "storyforge-host";

    public static TrustedDataScopeSource CreateHostTrustedScopeSource() =>
        StoryForgeTrustedScopes.CreateHostSource(
            TrustedScopeSourceName,
            ["restore", "organization-purge", "workforce-purge", "recovery", "background-worker"]);

    public static WorkforceDbContext CreateDbContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A host-owned database path is required.", nameof(databasePath));
        }

        var builder = new DbContextOptionsBuilder<WorkforceDbContext>();
        StoryForgeDbContextOptions.Apply(builder, databasePath);
        return new WorkforceDbContext(builder.Options);
    }

    public static StoryForgeModuleSchemaDescriptor CreateDescriptor() =>
        new(
            ModuleName,
            DatabaseFileName,
            SchemaVersion,
            StoryForgeDataProvider.Sqlite,
            path => CreateDbContext(path),
            ApplySchemaExtensionsAsync,
            ValidateDescriptorSchemaAsync);

    private static Task ApplySchemaExtensionsAsync(
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken) =>
        StoryForgeSqliteSchema.ApplyExtensionsAsync(
            context,
            WorkforceDbContext.SqliteSchemaExtensions,
            cancellationToken);

    private static Task<StoryForgeSchemaValidation> ValidateDescriptorSchemaAsync(
        StoryForgeModuleDbContext context,
        CancellationToken cancellationToken) =>
        StoryForgeSqliteSchema.ValidateAsync(
            context,
            WorkforceSchemaObjects.ValidateAsync,
            cancellationToken);

    public static Task<StoryForgeSchemaValidation> ValidateCurrentSchemaAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken) =>
        WorkforceSchemaObjects.ValidateAsync(connection, cancellationToken);

    /// <summary>Removes every workforce row during an owner reset.</summary>
    public static async Task<int> PurgeAllDataAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        await SetLifecycleDeleteTriggerAsync(databasePath, enabled: false, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            using var context = CreateDbContext(databasePath);
            context.UseScope(CreateHostTrustedScopeSource().CreateScope("workforce-purge"));
            await context.MemberReportingLines.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.PositionAssignments.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.PositionReporting.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.PositionResponsibilities.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.Positions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.BridgeRecords.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.BridgeRuns.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.JobDuties.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.JobVersions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.JobDefinitions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.Assignments.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.LifecycleEvents.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.Bindings.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.Capabilities.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.Agents.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.AgentDefinitions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.ContactPoints.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await context.Engagements.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            return await context.Members.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await SetLifecycleDeleteTriggerAsync(databasePath, enabled: true, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    private static async Task SetLifecycleDeleteTriggerAsync(
        string databasePath,
        bool enabled,
        CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false,
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = enabled
            ? """
              CREATE TRIGGER IF NOT EXISTS agent_lifecycle_events_no_delete
                  BEFORE DELETE ON agent_lifecycle_events
                  BEGIN
                      SELECT RAISE(ABORT, 'agent_lifecycle_events is append-only');
                  END;
              """
            : "DROP TRIGGER IF EXISTS agent_lifecycle_events_no_delete;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
