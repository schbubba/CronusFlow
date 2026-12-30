using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.App.Security;
using StoryForge.Data;
using StoryForge.Organization;
using StoryForge.Organization.Data;

namespace StoryForge.App;

internal sealed record VerifyCommandOptions(
    string Target,
    string DataDirectory,
    bool Json)
{
    public static VerifyCommandOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0 || args[0] != "organization")
        {
            throw new ArgumentException(
                "Use 'verify organization [--data <dir>] [--json]'.");
        }

        var data = "data";
        var json = false;
        for (var index = 1; index < args.Count; index++)
        {
            var argument = args[index];
            var value = index + 1 < args.Count ? args[index + 1] : null;
            switch (argument)
            {
                case "--data":
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        throw new ArgumentException("--data requires a value.");
                    }

                    data = value;
                    index++;
                    break;
                case "--json":
                    json = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown verify option '{argument}'.");
            }
        }

        return new VerifyCommandOptions("organization", data, json);
    }
}

internal static class VerifyCommand
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<int> ExecuteAsync(
        VerifyCommandOptions options,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();

        var dataDirectory = Path.GetFullPath(options.DataDirectory);
        var securityPath = Path.Combine(dataDirectory, "app.db");
        var organizationPath = Path.Combine(
            dataDirectory,
            OrganizationModuleDatabase.DatabaseFileName);
        if (!File.Exists(securityPath))
        {
            throw new FileNotFoundException(
                "The security database was not found.",
                securityPath);
        }

        var securityOrganizations =
            SecurityStore.ReadOrganizationProjections(securityPath);
        OrganizationVerificationReport report;
        if (!File.Exists(organizationPath))
        {
            report = MissingRegistryReport(securityOrganizations);
        }
        else
        {
            try
            {
                using var connection = new SqliteConnection(
                    new SqliteConnectionStringBuilder
                    {
                        DataSource = organizationPath,
                        Mode = SqliteOpenMode.ReadOnly,
                        Pooling = false,
                    }.ToString());
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                if (!HasCurrentMigrationHistory(connection))
                {
                    throw new InvalidDataException(
                        "organization.db migration history is missing the current migration.");
                }

                var coordinator = new StoryForgeMigrationCoordinator(
                    new StoryForgeDataOptions(
                        StoryForgeDataProvider.Sqlite,
                        dataDirectory));
                await coordinator
                    .ValidateMigrationHistoryAsync(
                        OrganizationModuleDatabase.CreateDescriptor(),
                        organizationPath,
                        cancellationToken)
                    .ConfigureAwait(false);
                var schema = await OrganizationModuleDatabase
                    .ValidateCurrentSchemaAsync(connection, cancellationToken)
                    .ConfigureAwait(false);
                if (!schema.Valid)
                {
                    throw new InvalidDataException(
                        "organization.db schema is invalid: "
                        + (schema.Reason ?? "required objects are missing."));
                }

                var services = new ServiceCollection();
                services.AddOrganizationData(organizationPath);
                await using var provider = services.BuildServiceProvider();
                var reconciliation = new OrganizationReconciliation(
                    provider.GetRequiredService<IServiceScopeFactory>());
                report = await reconciliation
                    .VerifyAsync(securityOrganizations, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is StoryForgeMigrationException
                or SqliteException
                or OrganizationException
                or DataScopeException
                or InvalidOperationException
                or InvalidDataException
                or FormatException
                or OverflowException
                or IOException)
            {
                report = new OrganizationVerificationReport(
                    false,
                    securityOrganizations.Count,
                    0,
                    0,
                    [],
                    0,
                    [],
                    [],
                    $"organization.db could not be read: {exception.Message}");
            }
        }

        await WriteAsync(output, report, options.Json).ConfigureAwait(false);
        return report.Valid ? 0 : 1;
    }

    private static bool HasCurrentMigrationHistory(SqliteConnection connection)
    {
        using (var table = connection.CreateCommand())
        {
            table.CommandText =
                "SELECT COUNT(*) FROM sqlite_master "
                + "WHERE type = 'table' AND name = '__EFMigrationsHistory';";
            if (Convert.ToInt64(table.ExecuteScalar()) == 0)
            {
                return false;
            }
        }

        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId = $id;";
        command.Parameters.AddWithValue("$id", OrganizationModuleDatabase.LatestMigrationId);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    private static OrganizationVerificationReport MissingRegistryReport(
        IReadOnlyList<OrganizationSecurityProjection> securityOrganizations) =>
        new(
            false,
            securityOrganizations.Count,
            0,
            0,
            securityOrganizations
                .Select(item => new OrganizationDriftEntry(
                    item.OrganizationId,
                    "missing_in_registry",
                    []))
                .ToArray(),
            0,
            [],
            [],
            "organization.db was not found.");

    private static async Task WriteAsync(
        TextWriter output,
        OrganizationVerificationReport report,
        bool json)
    {
        if (json)
        {
            await output
                .WriteLineAsync(JsonSerializer.Serialize(report, Json))
                .ConfigureAwait(false);
            return;
        }

        await output
            .WriteLineAsync(
                $"organization verify: {(report.Valid ? "valid" : "INVALID")} "
                + $"(security {report.SecurityCount}, registry {report.RegistryCount}, "
                + $"matched {report.MatchedCount}, pending sync {report.PendingSyncCount})")
            .ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(report.Failure))
        {
            await output.WriteLineAsync($"failure: {report.Failure}").ConfigureAwait(false);
        }

        foreach (var drift in report.Drifts)
        {
            var detail = drift.Fields.Count == 0
                ? drift.Kind
                : $"{drift.Kind} ({string.Join(", ", drift.Fields)})";
            await output
                .WriteLineAsync($"{drift.OrganizationId}: {detail}")
                .ConfigureAwait(false);
        }

        if (report.PendingOutboxIds.Count > 0)
        {
            await output
                .WriteLineAsync(
                    "pending outbox: " + string.Join(", ", report.PendingOutboxIds))
                .ConfigureAwait(false);
        }

        foreach (var item in report.PendingOutbox)
        {
            await output
                .WriteLineAsync(
                    "  pending outbox detail: "
                    + $"{item.OutboxId} organization={item.OrganizationId} "
                    + $"direction={item.Direction} event={item.EventType} "
                    + $"attempts={item.Attempts} "
                    + $"lastError={item.LastError ?? "none"} "
                    + $"occurredAt={item.OccurredAt:O} createdAt={item.CreatedAt:O}")
                .ConfigureAwait(false);
        }
    }
}
