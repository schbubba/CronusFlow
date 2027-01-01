using CronusFlow.Data;

namespace CronusFlow.Platform.Data;

public sealed record PlatformHostedStartupResult(
    string DataDirectory,
    string DatabasePath,
    string SchemaVersion,
    bool SchemaCreated,
    bool SharedOrgLocalExposed,
    bool HostedTrafficEnabled,
    bool BillingEnabled);

/// <summary>
/// Hosted control-plane startup boundary. The hosted platform database is separate
/// from self-hosted app.db/runs.db and never exposes a shared org_local organization
/// or data marker.
/// </summary>
public static class PlatformHostedStartup
{
    public static async Task<PlatformHostedStartupResult> InitializeAsync(
        string hostedDataDirectory,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(hostedDataDirectory))
        {
            throw new PlatformValidationException("A hosted data directory is required.");
        }

        var directory = Path.GetFullPath(hostedDataDirectory);
        if (ContainsSelfHostedSharedData(directory))
        {
            throw new PlatformValidationException(
                "Hosted startup refuses a directory that contains self-hosted shared data (app.db, runs.db or org_local).",
                PlatformErrorCodes.HostedBoundary);
        }

        Directory.CreateDirectory(directory);
        var options = new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, directory);
        var coordinator = new CronusFlowSchemaCoordinator(options);
        var results = await coordinator
            .InitializeAsync([PlatformModuleDatabase.CreateDescriptor()], cancellationToken)
            .ConfigureAwait(false);
        var result = results.Single();
        if (ContainsSelfHostedSharedData(directory))
        {
            throw new PlatformValidationException(
                "Hosted startup created a self-hosted shared data path, which is not allowed.",
                PlatformErrorCodes.HostedBoundary);
        }

        return new PlatformHostedStartupResult(
            directory,
            PlatformModuleDatabase.ResolveDatabasePath(directory),
            PlatformModuleDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            result.Kind == CronusFlowSchemaInitializationKind.Created,
            SharedOrgLocalExposed: false,
            HostedTrafficEnabled: false,
            BillingEnabled: false);
    }

    private static bool ContainsSelfHostedSharedData(string directory) =>
        File.Exists(Path.Combine(directory, "app.db"))
        || File.Exists(Path.Combine(directory, "runs.db"))
        || File.Exists(Path.Combine(directory, "org_local"))
        || Directory.Exists(Path.Combine(directory, "org_local"));
}
