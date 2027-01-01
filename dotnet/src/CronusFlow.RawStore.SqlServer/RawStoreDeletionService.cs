using CronusFlow.Platform;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

namespace CronusFlow.RawStore.SqlServer;

/// <summary>Lists the objects present under one explicit tenant scope.</summary>
public interface IRawStoreTenantObjectCatalog
{
    Task<IReadOnlyList<string>> ListRelativeKeysAsync(
        ObjectStorageScope scope,
        CancellationToken cancellationToken);
}

public sealed class RawStorePurgeRecorder
{
    private readonly Dictionary<string, Dictionary<string, long>> _counts = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public void Record(string module, IReadOnlyDictionary<string, long> counts)
    {
        lock (_sync)
        {
            if (!_counts.TryGetValue(module, out var existing))
            {
                existing = new Dictionary<string, long>(StringComparer.Ordinal);
                _counts[module] = existing;
            }

            foreach (var pair in counts)
            {
                existing[pair.Key] = pair.Value;
            }
        }
    }

    public IReadOnlyDictionary<string, long> Snapshot()
    {
        lock (_sync)
        {
            return _counts
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .SelectMany(module => module.Value.Select(
                    table => new KeyValuePair<string, long>($"{module.Key}:{table.Key}", table.Value)))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        }
    }
}

public sealed class RawStoreModulePurgeHook : IPlatformModuleHook, IRawStoreScopedWriter
{
    private readonly RawStoreSqlServerOptions _options;
    private readonly RawStoreHostedAreaGate _gate;
    private readonly IObjectStorage? _storage;
    private readonly RawStorePurgeRecorder? _recorder;

    public RawStoreModulePurgeHook(
        string moduleName,
        RawStoreSqlServerOptions options,
        RawStoreHostedAreaGate gate,
        IObjectStorage? storage = null,
        RawStorePurgeRecorder? recorder = null)
    {
        if (!PlatformModuleNames.All.Contains(moduleName, StringComparer.Ordinal))
        {
            throw new ArgumentException($"Unknown platform module '{moduleName}'.", nameof(moduleName));
        }

        ModuleName = moduleName;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _storage = storage;
        _recorder = recorder;
    }

    public string ModuleName { get; }

    public Task<PlatformModuleOperationEvidence> ProvisionAsync(
        PlatformModuleScope scope,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return Task.FromResult(new PlatformModuleOperationEvidence(
            ModuleName,
            "provision",
            scope,
            idempotencyKey,
            Succeeded: true,
            RecordsProcessed: 0));
    }

    public async Task<PlatformModuleOperationEvidence> PurgeAsync(
        PlatformModuleScope scope,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _gate.RequireEnabled(RawStoreHostedAreaGate.Deletion);
        var tenantScope = RawStoreTenantScope.Create(scope.OrganizationId);
        var tables = RawStoreLifecycleCatalog.TablesInPurgeOrder(
            RawStoreLifecycleCatalog.TablesForModule(ModuleName));
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        var filePaths = new List<string>();
        await using (var session = await RawStoreScopedSession.OpenAsync(
                _options,
                tenantScope,
                cancellationToken)
            .ConfigureAwait(false))
        {
            foreach (var table in tables)
            {
                if (table is "project_artifacts" or "project_uploads")
                {
                    filePaths.AddRange(await ReadFilePathsAsync(
                            session.Connection,
                            session.Transaction,
                            table,
                            cancellationToken)
                        .ConfigureAwait(false));
                }

                counts[table] = await RawStoreSqlData.DeleteRowsAsync(
                        session.Connection,
                        session.Transaction,
                        table,
                        "1 = 1",
                        null,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (_storage is not null)
        {
            var storageScope = new ObjectStorageScope(scope.AccountId, scope.OrganizationId);
            foreach (var path in filePaths.Distinct(StringComparer.Ordinal).OrderBy(path => path, StringComparer.Ordinal))
            {
                try
                {
                    ObjectStorageContract.ValidateScopeAndKey(storageScope, path);
                }
                catch (PlatformValidationException)
                {
                    continue;
                }

                _ = await _storage.DeleteAsync(storageScope, path, cancellationToken).ConfigureAwait(false);
            }
        }

        _recorder?.Record(ModuleName, counts);
        return new PlatformModuleOperationEvidence(
            ModuleName,
            "purge",
            scope,
            idempotencyKey,
            Succeeded: true,
            RecordsProcessed: counts.Values.Sum());
    }

    private async Task<List<string>> ReadFilePathsAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string table,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"SELECT DISTINCT relative_path FROM dbo.{RawStoreSqlData.Quote(table)} WHERE relative_path IS NOT NULL AND relative_path <> N'';";
        var paths = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!reader.IsDBNull(0))
            {
                paths.Add(reader.GetString(0));
            }
        }

        return paths;
    }
}

public sealed class RawStoreDeletionService : IRawStoreScopedWriter
{
    public const string CertificateFormat = "cronusflow-deletion-certificate";
    public const int CertificateVersion = 1;

    private readonly RawStoreSqlServerOptions _options;
    private readonly RawStoreHostedAreaGate _gate;
    private readonly IObjectStorage _storage;
    private readonly IRawStoreTenantObjectCatalog _catalog;
    private readonly IPlatformClock? _clock;

    public RawStoreDeletionService(
        RawStoreSqlServerOptions options,
        RawStoreHostedAreaGate gate,
        IObjectStorage storage,
        IRawStoreTenantObjectCatalog catalog,
        IPlatformClock? clock = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _clock = clock;
    }

    public PlatformModuleRegistry CreateRegistry(RawStorePurgeRecorder? recorder = null)
    {
        var registry = new PlatformModuleRegistry();
        foreach (var module in RawStoreLifecycleCatalog.ModuleOrder)
        {
            registry.Register(new RawStoreModulePurgeHook(
                module,
                _options,
                _gate,
                _storage,
                recorder));
        }

        return registry;
    }

    public async Task<DeletionJobRecord> RunJobAsync(
        DeletionJobService jobs,
        string deletionId,
        PlatformActor worker,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(worker);
        _gate.RequireEnabled(RawStoreHostedAreaGate.Deletion);
        var job = await jobs.GetAsync(deletionId, cancellationToken).ConfigureAwait(false);
        if (job.Status == DeletionJobStatuses.Succeeded)
        {
            return job;
        }

        if (job.Kind != DeletionJobKinds.OrganizationHardDelete)
        {
            if (job.Status is DeletionJobStatuses.Queued or DeletionJobStatuses.Running
                or DeletionJobStatuses.Verifying)
            {
                await jobs.FailAsync(
                        new FailDeletionJobRequest(
                            worker,
                            deletionId,
                            "deletion_kind_unsupported",
                            "This worker only supports organization_hard_delete."),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }

            throw new PlatformValidationException(
                $"Deletion job kind '{job.Kind}' is not supported by this raw-store deletion worker.");
        }

        if (job.Status == DeletionJobStatuses.Failed)
        {
            job = await jobs.RetryAsync(
                    new DeletionJobActionRequest(worker, deletionId, "worker retry"),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (job.Status != DeletionJobStatuses.Verifying)
        {
            await jobs.StartAsync(new DeletionJobActionRequest(worker, deletionId), cancellationToken)
                .ConfigureAwait(false);
        }
        var storageScope = new ObjectStorageScope(job.AccountId, job.OrganizationId);
        var moduleScope = new PlatformModuleScope(job.AccountId, job.OrganizationId);
        var recorder = new RawStorePurgeRecorder();
        var objectKeysDeleted = new List<string>();
        var failureCode = "purge_failed";
        var relativeCertificateKey = $"certificates/{deletionId}.json";
        try
        {
            var existingCertificate = await _storage.GetAsync(storageScope, relativeCertificateKey, cancellationToken)
                .ConfigureAwait(false);
            if (existingCertificate is not null)
            {
                ValidateExistingCertificate(existingCertificate.Content, job);
            }

            var keys = await _catalog.ListRelativeKeysAsync(storageScope, cancellationToken)
                .ConfigureAwait(false);
            foreach (var key in keys.OrderBy(key => key, StringComparer.Ordinal))
            {
                if (existingCertificate is not null
                    && string.Equals(key, relativeCertificateKey, StringComparison.Ordinal))
                {
                    continue;
                }

                await ValidateTenantKeyAsync(storageScope, key, cancellationToken).ConfigureAwait(false);
                if (await _storage.DeleteAsync(storageScope, key, cancellationToken).ConfigureAwait(false))
                {
                    objectKeysDeleted.Add(key);
                }
            }

            var registry = CreateRegistry(recorder);
            var report = await registry.PurgeAllAsync(
                    moduleScope,
                    $"delete-{deletionId}",
                    cancellationToken)
                .ConfigureAwait(false);
            if (!report.Succeeded || !report.Complete)
            {
                failureCode = report.PendingModules.Count > 0
                    ? "purge_modules_pending"
                    : "purge_incomplete";
                throw new InvalidOperationException(
                    $"Deletion purge is not complete; failed: {string.Join(",", report.FailedModules)} pending: {string.Join(",", report.PendingModules)}.");
            }

            var remainingRows = await CountRemainingRowsAsync(job.OrganizationId, cancellationToken)
                .ConfigureAwait(false);
            if (remainingRows != 0)
            {
                failureCode = "residual_rows";
                throw new InvalidOperationException(
                    $"Deletion verification found {remainingRows} residual tenant rows.");
            }

            var remainingObjects = await CheckRemainingObjectsAsync(
                    storageScope,
                    existingCertificate is not null ? relativeCertificateKey : null,
                    cancellationToken)
                .ConfigureAwait(false);
            if (remainingObjects != 0)
            {
                failureCode = "residual_objects";
                throw new InvalidOperationException(
                    $"Deletion verification found {remainingObjects} residual tenant objects.");
            }

            var now = _clock?.UtcNow ?? DateTimeOffset.UtcNow;
            var certificate = new JsonObject
            {
                ["format"] = CertificateFormat,
                ["version"] = CertificateVersion,
                ["deletionId"] = job.DeletionId,
                ["accountId"] = job.AccountId,
                ["organizationId"] = job.OrganizationId,
                ["kind"] = job.Kind,
                ["completedAt"] = now.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["verifiedZeroRows"] = true,
                ["remainingRows"] = remainingRows,
                ["verifiedZeroObjects"] = true,
                ["objectPrefixVerification"] = "zero",
                ["objectKeysDeleted"] = new JsonArray(objectKeysDeleted
                    .Select(key => (JsonNode)JsonValue.Create(key)!)
                    .ToArray()),
                ["moduleEvidence"] = new JsonArray(report.Evidence
                    .Select(item => (JsonNode)new JsonObject
                    {
                        ["moduleName"] = item.ModuleName,
                        ["operation"] = item.Operation,
                        ["succeeded"] = item.Succeeded,
                        ["recordsProcessed"] = item.RecordsProcessed,
                        ["failureCode"] = item.FailureCode,
                        ["failureMessage"] = item.FailureMessage,
                    })
                    .ToArray()),
                ["tableCounts"] = new JsonObject(recorder.Snapshot()
                    .Select(pair => new KeyValuePair<string, JsonNode?>(
                        pair.Key,
                        JsonValue.Create(pair.Value)))),
                ["restoreReapplyRequired"] = true,
                ["backupNotice"] = "Restore must reapply this deletion purge before customer access; managed backup copies can retain rows until expiry.",
            };
            var stored = existingCertificate?.Info;
            if (stored is null)
            {
                var certificateBytes = Encoding.UTF8.GetBytes(certificate.ToJsonString());
                stored = await _storage.PutAsync(
                        new ObjectStoragePutRequest(
                            storageScope,
                            relativeCertificateKey,
                            certificateBytes,
                            "application/json",
                            ObjectStorageRetentionClass.Certificate,
                            null,
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["deletionId"] = deletionId,
                                ["organizationId"] = job.OrganizationId,
                            }),
                        $"deletion-certificate-{deletionId}",
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            await jobs.BeginVerificationAsync(
                    new DeletionJobActionRequest(worker, deletionId),
                    cancellationToken)
                .ConfigureAwait(false);
            return await jobs.CompleteAsync(
                    new CompleteDeletionJobRequest(
                        worker,
                        deletionId,
                        stored.Key,
                        stored.Sha256),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            try
            {
                await jobs.FailAsync(
                        new FailDeletionJobRequest(
                            worker,
                            deletionId,
                            failureCode,
                            Sanitize(exception.Message, PlatformLimits.MaxErrorSummaryLength)),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
            }

            throw;
        }
    }

    public async Task<PlatformModuleOperationReport> ReapplyAfterRestoreAsync(
        DeletionJobService jobs,
        string deletionId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        _gate.RequireEnabled(RawStoreHostedAreaGate.Deletion);
        var job = await jobs.GetAsync(deletionId, cancellationToken).ConfigureAwait(false);
        var storageScope = new ObjectStorageScope(job.AccountId, job.OrganizationId);
        var moduleScope = new PlatformModuleScope(job.AccountId, job.OrganizationId);
        foreach (var key in await _catalog.ListRelativeKeysAsync(storageScope, cancellationToken)
            .ConfigureAwait(false))
        {
            await ValidateTenantKeyAsync(storageScope, key, cancellationToken).ConfigureAwait(false);
            _ = await _storage.DeleteAsync(storageScope, key, cancellationToken).ConfigureAwait(false);
        }

        var registry = CreateRegistry();
        var report = await registry.PurgeAllAsync(
                moduleScope,
                $"restore-reapply-{deletionId}",
                cancellationToken)
            .ConfigureAwait(false);
        if (!report.Succeeded || !report.Complete)
        {
            throw new InvalidOperationException("The restore purge reapply did not complete.");
        }

        var remainingRows = await CountRemainingRowsAsync(job.OrganizationId, cancellationToken)
            .ConfigureAwait(false);
        if (remainingRows != 0)
        {
            throw new InvalidOperationException(
                $"Restore purge reapply left {remainingRows} residual tenant rows.");
        }

        var remainingObjects = await CheckRemainingObjectsAsync(storageScope, null, cancellationToken)
            .ConfigureAwait(false);
        if (remainingObjects != 0)
        {
            throw new InvalidOperationException(
                $"Restore purge reapply left {remainingObjects} residual tenant objects.");
        }

        return report;
    }

    public async Task<long> CountRemainingRowsAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        var scope = RawStoreTenantScope.Create(organizationId);
        await using var session = await RawStoreScopedSession.OpenAsync(_options, scope, cancellationToken)
            .ConfigureAwait(false);
        long total = 0;
        foreach (var table in RawStoreSqlServerSchema.TenantTables)
        {
            total += await RawStoreSqlData.ScalarLongAsync(
                    session.Connection,
                    session.Transaction,
                    $"SELECT COUNT(*) FROM dbo.{RawStoreSqlData.Quote(table)};",
                    null,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return total;
    }

    private async Task<long> CheckRemainingObjectsAsync(
        ObjectStorageScope scope,
        string? excludedRelativeKey,
        CancellationToken cancellationToken)
    {
        var keys = await _catalog.ListRelativeKeysAsync(scope, cancellationToken).ConfigureAwait(false);
        long remaining = 0;
        foreach (var key in keys)
        {
            if (excludedRelativeKey is not null
                && string.Equals(key, excludedRelativeKey, StringComparison.Ordinal))
            {
                continue;
            }

            if (await _storage.GetMetadataAsync(scope, key, cancellationToken).ConfigureAwait(false) is not null)
            {
                remaining += 1;
            }
        }

        return remaining;
    }

    private static async Task ValidateTenantKeyAsync(
        ObjectStorageScope scope,
        string relativeKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectStorageContract.ValidateScopeAndKey(scope, relativeKey);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static void ValidateExistingCertificate(byte[] content, DeletionJobRecord job)
    {
        JsonObject? certificate;
        try
        {
            certificate = JsonNode.Parse(Encoding.UTF8.GetString(content)) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            certificate = null;
        }

        try
        {
            if (certificate is not null
                && certificate["format"]?.GetValue<string>() == CertificateFormat
                && certificate["version"]?.GetValue<int>() == CertificateVersion
                && certificate["deletionId"]?.GetValue<string>() == job.DeletionId
                && certificate["accountId"]?.GetValue<string>() == job.AccountId
                && certificate["organizationId"]?.GetValue<string>() == job.OrganizationId
                && certificate["kind"]?.GetValue<string>() == job.Kind
                && certificate["verifiedZeroRows"]?.GetValue<bool>() == true
                && certificate["verifiedZeroObjects"]?.GetValue<bool>() == true)
            {
                return;
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (FormatException)
        {
        }

        throw new InvalidOperationException(
            "The existing deletion certificate does not match this job or is invalid.");
    }

    private static string Sanitize(string value, int limit) =>
        value.Length <= limit ? value : value[..limit];
}
