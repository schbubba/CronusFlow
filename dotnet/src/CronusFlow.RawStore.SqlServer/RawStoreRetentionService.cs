using CronusFlow.Platform;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

namespace CronusFlow.RawStore.SqlServer;

public sealed record RawStoreRetentionReport(
    string OrganizationId,
    string WorkerId,
    string LeaseResource,
    bool Succeeded,
    string? FailureCode,
    string? FailureMessage,
    IReadOnlyDictionary<string, long> Counts,
    DateTimeOffset CompletedAt)
{
    public long TotalDeleted => Counts.Values.Sum();
}

public sealed record RawStoreRetentionWorkerReport(
    string WorkerId,
    DateTimeOffset RunAt,
    IReadOnlyList<RawStoreRetentionReport> Organizations)
{
    public bool Succeeded => Organizations.All(item => item.Succeeded);

    public long TotalDeleted => Organizations.Sum(item => item.TotalDeleted);
}

public sealed class RawStoreRetentionService : IRawStoreScopedWriter
{
    public const int DiagnosticsRetentionDays = 30;
    public const int DiagnosticsRowCap = 50_000;
    public const int OperationalRetentionHours = 24;
    public const int CredentialRetentionDays = 30;
    public const int PairingCodeRetentionDays = 7;

    private readonly RawStoreSqlServerOptions _options;
    private readonly RawStoreHostedAreaGate _gate;
    private readonly IPlatformClock? _clock;

    public RawStoreRetentionService(
        RawStoreSqlServerOptions options,
        RawStoreHostedAreaGate gate,
        IPlatformClock? clock = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _clock = clock;
    }

    public async Task<RawStoreRetentionReport> RunOrganizationAsync(
        RawStoreTenantScope scope,
        string workerId,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        _gate.RequireEnabled(RawStoreHostedAreaGate.Retention);
        var verified = RawStoreTenantScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        if (string.IsNullOrWhiteSpace(workerId) || workerId.Length > PlatformLimits.MaxIdLength)
        {
            throw new ArgumentException("A bounded worker id is required.", nameof(workerId));
        }

        var runAt = now ?? _clock?.UtcNow ?? DateTimeOffset.UtcNow;
        var leaseResource = $"rawstore_retention:{verified.OrganizationId}";
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        var cutoff30 = Timestamp(runAt.AddDays(-DiagnosticsRetentionDays));
        var cutoff24 = Timestamp(runAt.AddHours(-OperationalRetentionHours));
        var cutoff7 = Timestamp(runAt.AddDays(-PairingCodeRetentionDays));
        var cutoff1h = Timestamp(runAt.AddHours(-1));
        var cutoff1d = Timestamp(runAt.AddDays(-1));
        var cutoff30Credential = cutoff30;

        await using (var session = await RawStoreScopedSession.OpenAsync(
                _options,
                verified,
                cancellationToken)
            .ConfigureAwait(false))
        {
            var lockResult = Convert.ToInt32(
                await RawStoreSqlData.ScalarLongAsync(
                        session.Connection,
                        session.Transaction,
                        $$"""
                        DECLARE @result int;
                        EXEC @result = sp_getapplock
                            @Resource = @resource,
                            @LockMode = N'Exclusive',
                            @LockOwner = N'Transaction',
                            @LockTimeout = 0;
                        SELECT @result;
                        """,
                        new Dictionary<string, object?> { ["@resource"] = leaseResource },
                        cancellationToken)
                    .ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            if (lockResult < 0)
            {
                return new RawStoreRetentionReport(
                    verified.OrganizationId,
                    workerId,
                    leaseResource,
                    Succeeded: false,
                    FailureCode: "worker_lease_busy",
                    FailureMessage: "Another retention worker holds the organization lease.",
                    counts,
                    DateTimeOffset.UtcNow);
            }

            try
            {
                counts["diagnostics_expired"] = await RawStoreSqlData.DeleteRowsAsync(
                        session.Connection,
                        session.Transaction,
                        "diagnostic_occurrences",
                        "created_at < @cutoff",
                        new Dictionary<string, object?> { ["@cutoff"] = cutoff30 },
                        cancellationToken)
                    .ConfigureAwait(false);
                counts["diagnostics_over_cap"] = await RawStoreSqlData.ScalarLongAsync(
                        session.Connection,
                        session.Transaction,
                        """
                        DELETE FROM dbo.diagnostic_occurrences
                        WHERE occurrence_id IN (
                            SELECT occurrence_id FROM (
                                SELECT occurrence_id,
                                       ROW_NUMBER() OVER (ORDER BY created_at DESC, occurrence_id DESC) AS rn
                                FROM dbo.diagnostic_occurrences
                            ) AS ranked
                            WHERE rn > @cap
                        );
                        SELECT @@ROWCOUNT;
                        """,
                        new Dictionary<string, object?> { ["@cap"] = DiagnosticsRowCap },
                        cancellationToken)
                    .ConfigureAwait(false);
                counts["run_leases"] = await RawStoreSqlData.DeleteRowsAsync(
                        session.Connection,
                        session.Transaction,
                        "run_leases",
                        "expires_at < @cutoff",
                        new Dictionary<string, object?> { ["@cutoff"] = cutoff24 },
                        cancellationToken)
                    .ConfigureAwait(false);
                counts["project_subresource_idempotency"] = await RawStoreSqlData.DeleteRowsAsync(
                        session.Connection,
                        session.Transaction,
                        "project_subresource_idempotency",
                        "expires_at < @cutoff",
                        new Dictionary<string, object?> { ["@cutoff"] = cutoff24 },
                        cancellationToken)
                    .ConfigureAwait(false);
                counts["service_identity_tokens"] = await RawStoreSqlData.DeleteRowsAsync(
                        session.Connection,
                        session.Transaction,
                        "service_identity_tokens",
                        """
                        (revoked_at IS NOT NULL AND revoked_at < @cutoff)
                        OR (revoked_at IS NULL AND expires_at IS NOT NULL AND expires_at < @cutoff)
                        """,
                        new Dictionary<string, object?> { ["@cutoff"] = cutoff30Credential },
                        cancellationToken)
                    .ConfigureAwait(false);
                counts["oauth_authorization_codes"] = await RawStoreSqlData.DeleteRowsAsync(
                        session.Connection,
                        session.Transaction,
                        "oauth_authorization_codes",
                        "(used_at IS NOT NULL AND used_at < @cutoff) OR expires_at < @cutoff",
                        new Dictionary<string, object?> { ["@cutoff"] = cutoff1h },
                        cancellationToken)
                    .ConfigureAwait(false);
                counts["mcp_delegations"] = await RawStoreSqlData.DeleteRowsAsync(
                        session.Connection,
                        session.Transaction,
                        "mcp_delegations",
                        """
                        (revoked_at IS NOT NULL AND revoked_at < @cutoff)
                        OR (revoked_at IS NULL AND expires_at < @cutoff)
                        """,
                        new Dictionary<string, object?> { ["@cutoff"] = cutoff1h },
                        cancellationToken)
                    .ConfigureAwait(false);
                counts["oauth_mcp_tokens"] = await RawStoreSqlData.DeleteRowsAsync(
                        session.Connection,
                        session.Transaction,
                        "oauth_mcp_tokens",
                        """
                        (revoked_at IS NOT NULL AND revoked_at < @cutoff)
                        OR (revoked_at IS NULL AND expires_at < @cutoff)
                        """,
                        new Dictionary<string, object?> { ["@cutoff"] = cutoff1d },
                        cancellationToken)
                    .ConfigureAwait(false);
                await using (var platform = new SqlConnection(_options.Platform.CreateConnectionString()))
                {
                    await platform.OpenAsync(cancellationToken).ConfigureAwait(false);
                    await using var transaction = (SqlTransaction)await platform.BeginTransactionAsync(cancellationToken)
                        .ConfigureAwait(false);
                    counts["sessions"] = await DeletePlatformAsync(
                            platform,
                            transaction,
                            """
                            DELETE FROM dbo.sessions
                            WHERE organization_id = @org
                              AND ((revoked_at IS NOT NULL AND revoked_at < @cutoff)
                                   OR (revoked_at IS NULL AND expires_at < @cutoff));
                            SELECT @@ROWCOUNT;
                            """,
                            verified.OrganizationId,
                            cutoff30Credential,
                            cancellationToken)
                        .ConfigureAwait(false);
                    counts["api_tokens"] = await DeletePlatformAsync(
                            platform,
                            transaction,
                            """
                            DELETE FROM dbo.api_tokens
                            WHERE organization_id = @org
                              AND ((revoked_at IS NOT NULL AND revoked_at < @cutoff)
                                   OR (revoked_at IS NULL AND expires_at IS NOT NULL AND expires_at < @cutoff));
                            SELECT @@ROWCOUNT;
                            """,
                            verified.OrganizationId,
                            cutoff30Credential,
                            cancellationToken)
                        .ConfigureAwait(false);
                    counts["pairing_codes"] = await DeletePlatformAsync(
                            platform,
                            transaction,
                            """
                            DELETE FROM dbo.pairing_codes
                            WHERE organization_id = @org
                              AND ((used_at IS NOT NULL AND used_at < @cutoff)
                                   OR (used_at IS NULL AND expires_at < @cutoff));
                            SELECT @@ROWCOUNT;
                            """,
                            verified.OrganizationId,
                            cutoff7,
                            cancellationToken)
                        .ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }

                await session.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return new RawStoreRetentionReport(
                    verified.OrganizationId,
                    workerId,
                    leaseResource,
                    Succeeded: false,
                    FailureCode: "retention_failed",
                    FailureMessage: Sanitize(exception.Message),
                    counts,
                    DateTimeOffset.UtcNow);
            }
        }

        return new RawStoreRetentionReport(
            verified.OrganizationId,
            workerId,
            leaseResource,
            Succeeded: true,
            FailureCode: null,
            FailureMessage: null,
            counts,
            DateTimeOffset.UtcNow);
    }

    public async Task<DeletionJobRecord> RunJobAsync(
        DeletionJobService jobs,
        IObjectStorage storage,
        string deletionId,
        string workerId,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(storage);
        _gate.RequireEnabled(RawStoreHostedAreaGate.Retention);
        var runAt = now ?? _clock?.UtcNow ?? DateTimeOffset.UtcNow;
        var worker = PlatformActor.System("rawstore-retention-worker");
        var job = await jobs.GetAsync(deletionId, cancellationToken).ConfigureAwait(false);
        if (job.Status == DeletionJobStatuses.Succeeded)
        {
            return job;
        }

        if (job.Kind != DeletionJobKinds.RetentionPurge)
        {
            if (job.Status is DeletionJobStatuses.Queued or DeletionJobStatuses.Running
                or DeletionJobStatuses.Verifying)
            {
                await jobs.FailAsync(
                        new FailDeletionJobRequest(
                            worker,
                            deletionId,
                            "deletion_kind_unsupported",
                            "This worker only supports retention_purge."),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }

            throw new PlatformValidationException(
                $"Deletion job kind '{job.Kind}' is not supported by the retention worker.");
        }

        if (job.ScheduledFor is not null && runAt < job.ScheduledFor.Value)
        {
            throw new PlatformValidationException("Retention job is not due yet.");
        }

        if (job.Status == DeletionJobStatuses.Failed)
        {
            job = await jobs.RetryAsync(
                    new DeletionJobActionRequest(worker, deletionId, "retention retry"),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (job.Status != DeletionJobStatuses.Verifying)
        {
            await jobs.StartAsync(new DeletionJobActionRequest(worker, deletionId), cancellationToken)
                .ConfigureAwait(false);
        }

        try
        {
            var report = await RunOrganizationAsync(
                    RawStoreTenantScope.Create(job.OrganizationId),
                    workerId,
                    runAt,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!report.Succeeded)
            {
                return await jobs.FailAsync(
                        new FailDeletionJobRequest(
                            worker,
                            deletionId,
                            report.FailureCode ?? "retention_failed",
                            report.FailureMessage),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            var storageScope = new ObjectStorageScope(job.AccountId, job.OrganizationId);
            var evidence = new JsonObject
            {
                ["format"] = "cronusflow-retention-evidence",
                ["version"] = 1,
                ["deletionId"] = job.DeletionId,
                ["accountId"] = job.AccountId,
                ["organizationId"] = job.OrganizationId,
                ["kind"] = job.Kind,
                ["workerId"] = workerId,
                ["runAt"] = runAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                ["succeeded"] = true,
                ["counts"] = new JsonObject(report.Counts
                    .Select(pair => new KeyValuePair<string, JsonNode?>(
                        pair.Key,
                        JsonValue.Create(pair.Value)))),
            };
            var bytes = Encoding.UTF8.GetBytes(evidence.ToJsonString());
            var relativeKey = $"retention/{deletionId}.json";
            var stored = await storage.PutAsync(
                    new ObjectStoragePutRequest(
                        storageScope,
                        relativeKey,
                        bytes,
                        "application/json",
                        ObjectStorageRetentionClass.Certificate,
                        null,
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["deletionId"] = job.DeletionId,
                            ["organizationId"] = job.OrganizationId,
                            ["kind"] = job.Kind,
                        }),
                    $"retention-{deletionId}",
                    cancellationToken)
                .ConfigureAwait(false);
            if (!stored.Key.StartsWith(
                    $"tenants/{storageScope.AccountId}/{storageScope.OrganizationId}/retention/",
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The retention evidence object is outside the tenant prefix.");
            }

            await jobs.BeginVerificationAsync(
                    new DeletionJobActionRequest(worker, deletionId),
                    cancellationToken)
                .ConfigureAwait(false);
            return await jobs.CompleteAsync(
                    new CompleteDeletionJobRequest(worker, deletionId, stored.Key, stored.Sha256),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            try
            {
                await jobs.FailAsync(
                        new FailDeletionJobRequest(
                            worker,
                            deletionId,
                            "retention_job_failed",
                            Sanitize(exception.Message)),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
            }

            throw;
        }
    }

    private static async Task<long> DeletePlatformAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        string sql,
        string organizationId,
        string cutoff,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("@org", organizationId);
        command.Parameters.AddWithValue("@cutoff", cutoff);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? 0L : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string Sanitize(string value) =>
        value.Length <= PlatformLimits.MaxErrorSummaryLength
            ? value
            : value[..PlatformLimits.MaxErrorSummaryLength];
}

public sealed class RawStoreRetentionWorker : IRawStoreScopedWriter
{
    private readonly RawStoreSqlServerOptions _options;
    private readonly RawStoreHostedAreaGate _gate;
    private readonly IPlatformClock? _clock;

    public RawStoreRetentionWorker(
        RawStoreSqlServerOptions options,
        RawStoreHostedAreaGate gate,
        IPlatformClock? clock = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _clock = clock;
    }

    public async Task<RawStoreRetentionWorkerReport> RunJobsAsync(
        DeletionJobService jobs,
        IObjectStorage storage,
        string workerId,
        IReadOnlyList<string> deletionIds,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(deletionIds);
        _gate.RequireEnabled(RawStoreHostedAreaGate.Retention);
        var runAt = now ?? _clock?.UtcNow ?? DateTimeOffset.UtcNow;
        var service = new RawStoreRetentionService(_options, _gate, _clock);
        var reports = new List<RawStoreRetentionReport>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var deletionId in deletionIds.OrderBy(id => id, StringComparer.Ordinal))
        {
            if (!seen.Add(deletionId))
            {
                continue;
            }

            var job = await service.RunJobAsync(
                    jobs,
                    storage,
                    deletionId,
                    workerId,
                    runAt,
                    cancellationToken)
                .ConfigureAwait(false);
            reports.Add(new RawStoreRetentionReport(
                job.OrganizationId,
                workerId,
                $"rawstore_retention:{job.OrganizationId}",
                job.Status == DeletionJobStatuses.Succeeded,
                job.ErrorCode,
                job.ErrorCode,
                new Dictionary<string, long>(StringComparer.Ordinal),
                runAt));
        }

        return new RawStoreRetentionWorkerReport(workerId, runAt, reports);
    }
}
