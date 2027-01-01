using CronusFlow.Platform;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

namespace CronusFlow.RawStore.SqlServer;

public sealed record HostedProjectBackupRecord(
    string BackupId,
    string ProjectId,
    string RelativeKey,
    ObjectStorageObject Object,
    int FormatVersion);

public sealed record HostedProjectRestoreResult(
    string ProjectId,
    int FormatVersion,
    int IncludedTableCount,
    long RestoredRows,
    long PreservedDiagnostics);

public sealed record HostedProjectBackupDeleteResult(string RelativeKey, bool Deleted);

public sealed class RawStoreProjectBackupService : IRawStoreScopedWriter
{
    public const string FormatName = "cronusflow-hosted-project";
    public const int FormatVersion = 2;
    public const int LegacyFormatVersion = 1;
    public const string ContentType = "application/vnd.cronusflow.project+zip";

    public static readonly string[] LegacyTables =
    [
        "projects",
        "project_milestones",
        "project_deliverable_targets",
        "runs",
        "run_steps",
        "run_feedback",
        "run_events",
        "approvals",
        "approval_rounds",
        "run_artifacts",
        "project_artifacts",
        "project_artifact_edges",
        "project_uploads",
    ];

    public static readonly string[] AddedTables =
    [
        "artifact_decisions",
        "artifact_ratings",
        "artifact_revisions",
        "artifact_active_versions",
        "qa_reports",
        "qa_judgments",
        "qa_calibrations",
        "qa_reviews",
        "batches",
        "batch_runs",
    ];

    public static readonly string[] IncludedTables =
        [.. LegacyTables, .. AddedTables];

    public static readonly string[] ExcludedTables =
    [
        "diagnostic_occurrences",
        "run_leases",
        "project_subresource_idempotency",
    ];

    private const int MaxArchiveEntries = 10_000;
    private const long MaxArchiveUncompressedBytes = 512L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
    };

    private readonly RawStoreSqlServerOptions _options;
    private readonly RawStoreHostedAreaGate _gate;
    private readonly IObjectStorage _storage;
    private readonly IPlatformClock? _clock;

    public RawStoreProjectBackupService(
        RawStoreSqlServerOptions options,
        RawStoreHostedAreaGate gate,
        IObjectStorage storage,
        IPlatformClock? clock = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _clock = clock;
    }

    public static string BuildRelativeKey(string projectId, string backupId) =>
        $"projects/{projectId}/backups/{backupId}.cfproject";

    public async Task<HostedProjectBackupRecord> CreateAsync(
        ObjectStorageScope scope,
        string projectId,
        string? backupId = null,
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default)
    {
        _gate.RequireEnabled(RawStoreHostedAreaGate.ProjectBackup);
        PlatformRules.RequireObjectStorageScope(scope);
        PlatformRules.RequireId(projectId, nameof(projectId));
        var resolvedBackupId = backupId ?? PlatformRules.NewId("bkp");
        PlatformRules.RequireId(resolvedBackupId, nameof(backupId));
        var now = _clock?.UtcNow ?? DateTimeOffset.UtcNow;
        var tenantScope = RawStoreTenantScope.Create(scope.OrganizationId);
        await using var session = await RawStoreScopedSession.OpenAsync(
                _options,
                tenantScope,
                cancellationToken)
            .ConfigureAwait(false);
        var exists = await RawStoreSqlData.ScalarLongAsync(
                session.Connection,
                session.Transaction,
                "SELECT COUNT(*) FROM dbo.projects WHERE project_id = @project;",
                new Dictionary<string, object?> { ["@project"] = projectId },
                cancellationToken)
            .ConfigureAwait(false);
        if (exists == 0)
        {
            throw new KeyNotFoundException($"Project '{projectId}' was not found for this tenant.");
        }

        var archive = await BuildArchiveAsync(
                session,
                scope,
                projectId,
                FormatVersion,
                resolvedBackupId,
                now,
                cancellationToken)
            .ConfigureAwait(false);
        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        var relativeKey = BuildRelativeKey(projectId, resolvedBackupId);
        var stored = await _storage.PutAsync(
                new ObjectStoragePutRequest(
                    scope,
                    relativeKey,
                    archive,
                    ContentType,
                    ObjectStorageRetentionClass.Temporary,
                    expiresAt,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["projectId"] = projectId,
                        ["backupId"] = resolvedBackupId,
                        ["formatVersion"] = FormatVersion.ToString(CultureInfo.InvariantCulture),
                    }),
                $"project-backup-{projectId}-{resolvedBackupId}",
                cancellationToken)
            .ConfigureAwait(false);
        if (!stored.Key.StartsWith(
                $"tenants/{scope.AccountId}/{scope.OrganizationId}/projects/{projectId}/",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The project backup key is outside the tenant project prefix.");
        }

        return new HostedProjectBackupRecord(
            resolvedBackupId,
            projectId,
            relativeKey,
            stored,
            FormatVersion);
    }

    public async Task<HostedProjectRestoreResult> RestoreAsync(
        ObjectStorageScope scope,
        string relativeKey,
        string projectId,
        bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        _gate.RequireEnabled(RawStoreHostedAreaGate.ProjectBackup);
        PlatformRules.RequireObjectStorageScope(scope);
        PlatformRules.RequireId(projectId, nameof(projectId));
        ObjectStorageContract.ValidateScopeAndKey(scope, relativeKey);
        var projectPrefix = $"projects/{projectId}/";
        if (!relativeKey.StartsWith(projectPrefix, StringComparison.Ordinal))
        {
            throw new RawStoreScopeException(
                "The restore key is outside the requested project prefix.",
                "project_prefix_invalid");
        }

        var stored = await _storage.GetAsync(scope, relativeKey, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new FileNotFoundException($"Project backup '{relativeKey}' was not found.");
        var archive = await VerifyArchiveAsync(
                stored.Content,
                scope,
                projectId,
                cancellationToken)
            .ConfigureAwait(false);
        if (!overwrite)
        {
            await using var check = await RawStoreScopedSession.OpenAsync(
                    _options,
                    RawStoreTenantScope.Create(scope.OrganizationId),
                    cancellationToken)
                .ConfigureAwait(false);
            var exists = await RawStoreSqlData.ScalarLongAsync(
                    check.Connection,
                    check.Transaction,
                    "SELECT COUNT(*) FROM dbo.projects WHERE project_id = @project;",
                    new Dictionary<string, object?> { ["@project"] = projectId },
                    cancellationToken)
                .ConfigureAwait(false);
            await check.CommitAsync(cancellationToken).ConfigureAwait(false);
            if (exists > 0)
            {
                throw new InvalidOperationException(
                    $"Project '{projectId}' already exists; overwrite is required.");
            }
        }

        await using var session = await RawStoreScopedSession.OpenAsync(
                _options,
                RawStoreTenantScope.Create(scope.OrganizationId),
                cancellationToken)
            .ConfigureAwait(false);
        var preservedDiagnostics = await PreserveDiagnosticsAsync(
                session,
                projectId,
                archive,
                overwrite,
                cancellationToken)
            .ConfigureAwait(false);
        var preservedGrants = await PreserveProjectRowsAsync(
                session,
                "project_connection_grants",
                projectId,
                overwrite,
                cancellationToken)
            .ConfigureAwait(false);
        var preservedDefaults = await PreserveProjectRowsAsync(
                session,
                "project_connection_defaults",
                projectId,
                overwrite,
                cancellationToken)
            .ConfigureAwait(false);
        if (overwrite)
        {
            var parameters = new Dictionary<string, object?> { ["@project"] = projectId };
            _ = await RawStoreSqlData.DeleteRowsAsync(
                    session.Connection,
                    session.Transaction,
                    "run_leases",
                    "run_id IN (SELECT run_id FROM dbo.runs WHERE project_id = @project)",
                    parameters,
                    cancellationToken)
                .ConfigureAwait(false);
            _ = await RawStoreSqlData.DeleteRowsAsync(
                    session.Connection,
                    session.Transaction,
                    "project_subresource_idempotency",
                    "project_id = @project",
                    parameters,
                    cancellationToken)
                .ConfigureAwait(false);
            foreach (var table in RawStoreLifecycleCatalog.TablesInPurgeOrder(IncludedTables))
            {
                var (filter, filterParameters) = ScopeFilter(table, projectId, scope.OrganizationId);
                _ = await RawStoreSqlData.DeleteRowsAsync(
                        session.Connection,
                        session.Transaction,
                        table,
                        filter,
                        filterParameters,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        long restoredRows = 0;
        foreach (var table in archive.Tables.Keys)
        {
            restoredRows += await RawStoreSqlData.InsertRowsAsync(
                    session.Connection,
                    session.Transaction,
                    table,
                    archive.Tables[table].Rows,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (preservedGrants.Count > 0)
        {
            _ = await RawStoreSqlData.InsertRowsAsync(
                    session.Connection,
                    session.Transaction,
                    "project_connection_grants",
                    preservedGrants,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (preservedDefaults.Count > 0)
        {
            _ = await RawStoreSqlData.InsertRowsAsync(
                    session.Connection,
                    session.Transaction,
                    "project_connection_defaults",
                    preservedDefaults,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        if (preservedDiagnostics.Count > 0)
        {
            _ = await RawStoreSqlData.InsertRowsAsync(
                    session.Connection,
                    session.Transaction,
                    "diagnostic_occurrences",
                    preservedDiagnostics,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new HostedProjectRestoreResult(
            projectId,
            archive.FormatVersion,
            archive.Tables.Count,
            restoredRows,
            preservedDiagnostics.Count);
    }

    public async Task<IReadOnlyList<HostedProjectBackupDeleteResult>> DeleteBackupObjectsAsync(
        ObjectStorageScope scope,
        string projectId,
        IReadOnlyList<string> relativeKeys,
        CancellationToken cancellationToken = default)
    {
        _gate.RequireEnabled(RawStoreHostedAreaGate.ProjectBackup);
        PlatformRules.RequireObjectStorageScope(scope);
        PlatformRules.RequireId(projectId, nameof(projectId));
        ArgumentNullException.ThrowIfNull(relativeKeys);
        var prefix = $"projects/{projectId}/";
        foreach (var key in relativeKeys)
        {
            ObjectStorageContract.ValidateScopeAndKey(scope, key);
            if (!key.StartsWith(prefix, StringComparison.Ordinal))
            {
                throw new RawStoreScopeException(
                    "A backup cleanup key is outside the tenant project prefix.",
                    "project_prefix_invalid");
            }
        }

        var results = new List<HostedProjectBackupDeleteResult>();
        foreach (var key in relativeKeys.Distinct(StringComparer.Ordinal).OrderBy(key => key, StringComparer.Ordinal))
        {
            var deleted = await _storage.DeleteAsync(scope, key, cancellationToken).ConfigureAwait(false);
            results.Add(new HostedProjectBackupDeleteResult(key, deleted));
        }

        return results;
    }

    private static async Task<byte[]> BuildArchiveAsync(
        RawStoreScopedSession session,
        ObjectStorageScope scope,
        string projectId,
        int formatVersion,
        string backupId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var tables = formatVersion == LegacyFormatVersion ? LegacyTables : IncludedTables;
        var tableEntries = new List<JsonObject>();
        var tableFiles = new List<(string Table, byte[] Bytes, long Rows)>();
        foreach (var table in tables)
        {
            var (filter, parameters) = ScopeFilter(table, projectId, scope.OrganizationId);
            var rows = await RawStoreSqlData.ReadRowsAsync(
                    session.Connection,
                    session.Transaction,
                    table,
                    filter,
                    parameters,
                    cancellationToken)
                .ConfigureAwait(false);
            var builder = new StringBuilder();
            foreach (var row in rows)
            {
                builder.Append(row.ToJsonString(JsonOptions));
                builder.Append('\n');
            }

            var bytes = Encoding.UTF8.GetBytes(builder.ToString());
            tableFiles.Add((table, bytes, rows.Count));
            tableEntries.Add(new JsonObject
            {
                ["table"] = table,
                ["file"] = $"tables/{table}.jsonl",
                ["rows"] = rows.Count,
                ["sizeBytes"] = bytes.LongLength,
                ["sha256"] = Sha256Hex(bytes),
            });
        }

        var manifest = new JsonObject
        {
            ["format"] = FormatName,
            ["version"] = formatVersion,
            ["accountId"] = scope.AccountId,
            ["organizationId"] = scope.OrganizationId,
            ["projectId"] = projectId,
            ["backupId"] = backupId,
            ["createdAt"] = now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["includedTables"] = new JsonArray(tables.Select(table => (JsonNode)JsonValue.Create(table)!).ToArray()),
            ["excludedTables"] = new JsonArray(ExcludedTables
                .Select(table => (JsonNode)new JsonObject
                {
                    ["table"] = table,
                    ["reason"] = table switch
                    {
                        "diagnostic_occurrences" => "live_diagnostics_retained",
                        "run_leases" => "transient_leases",
                        _ => "transient_idempotency",
                    },
                })
                .ToArray()),
            ["tables"] = new JsonArray(tableEntries.ToArray()),
        };
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
            await using (var output = manifestEntry.Open())
            {
                var bytes = Encoding.UTF8.GetBytes(manifest.ToJsonString(JsonOptions));
                await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            }

            foreach (var (table, bytes, _) in tableFiles)
            {
                var entry = zip.CreateEntry($"tables/{table}.jsonl", CompressionLevel.Optimal);
                await using var output = entry.Open();
                await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            }
        }

        return stream.ToArray();
    }

    private sealed record VerifiedArchive(
        int FormatVersion,
        IReadOnlyDictionary<string, VerifiedTable> Tables);

    private sealed record VerifiedTable(IReadOnlyList<JsonObject> Rows);

    private static async Task<VerifiedArchive> VerifyArchiveAsync(
        byte[] archive,
        ObjectStorageScope scope,
        string projectId,
        CancellationToken cancellationToken)
    {
        var staging = Path.Combine(
            Path.GetTempPath(),
            $"cronusflow-project-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            using (var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read))
            {
                if (zip.Entries.Count > MaxArchiveEntries
                    || zip.Entries.Sum(entry => entry.Length) > MaxArchiveUncompressedBytes)
                {
                    throw new InvalidOperationException("The project archive exceeds safe entry or size limits.");
                }

                var root = Path.GetFullPath(staging);
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        continue;
                    }

                    var destination = Path.GetFullPath(
                        Path.Combine(staging, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destination.StartsWith(
                            root + Path.DirectorySeparatorChar,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("The project archive has an invalid path.");
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    entry.ExtractToFile(destination, overwrite: true);
                }
            }

            var manifestPath = Path.Combine(staging, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                throw new InvalidOperationException("The project archive has no manifest.");
            }

            var manifest = JsonNode.Parse(
                    await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false))
                as JsonObject
                ?? throw new InvalidOperationException("The project archive manifest is not an object.");
            if (manifest["format"]?.GetValue<string>() != FormatName)
            {
                throw new InvalidOperationException("The project archive format is not supported.");
            }

            var formatVersion = manifest["version"]?.GetValue<int>() ?? 0;
            if (formatVersion is not (LegacyFormatVersion or FormatVersion))
            {
                throw new InvalidOperationException("The project archive version is not supported.");
            }

            if (manifest["organizationId"]?.GetValue<string>() != scope.OrganizationId
                || manifest["projectId"]?.GetValue<string>() != projectId
                || (manifest["accountId"] is not null
                    && manifest["accountId"]!.GetValue<string>() != scope.AccountId))
            {
                throw new InvalidOperationException("The project archive scope does not match.");
            }

            var expectedTables = formatVersion == LegacyFormatVersion ? LegacyTables : IncludedTables;
            var tableNodes = manifest["tables"]?.AsArray()
                ?? throw new InvalidOperationException("The project archive has no table list.");
            var tableNames = tableNodes
                .Select(node => node!["table"]!.GetValue<string>())
                .ToArray();
            if (tableNames.Length != expectedTables.Length
                || !tableNames.ToHashSet(StringComparer.Ordinal).SetEquals(expectedTables))
            {
                throw new InvalidOperationException(
                    "The project archive table set does not match its format version.");
            }

            var archiveTables = new Dictionary<string, VerifiedTable>(StringComparer.Ordinal);
            foreach (var node in tableNodes)
            {
                var table = node!["table"]!.GetValue<string>();
                if (ExcludedTables.Contains(table, StringComparer.Ordinal))
                {
                    throw new InvalidOperationException($"Excluded table '{table}' is present in the archive.");
                }

                var file = node["file"]!.GetValue<string>();
                var expectedFile = $"tables/{table}.jsonl";
                if (file != expectedFile)
                {
                    throw new InvalidOperationException($"Table '{table}' has an unexpected archive file.");
                }

                var bytes = await File.ReadAllBytesAsync(
                        Path.Combine(staging, file.Replace('/', Path.DirectorySeparatorChar)),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (bytes.LongLength != node["sizeBytes"]!.GetValue<long>()
                    || Sha256Hex(bytes) != node["sha256"]!.GetValue<string>())
                {
                    throw new InvalidOperationException($"Project archive table '{table}' failed its hash check.");
                }

                var rows = new List<JsonObject>();
                foreach (var line in Encoding.UTF8.GetString(bytes)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var row = JsonNode.Parse(line) as JsonObject
                        ?? throw new InvalidOperationException("A project archive row is not an object.");
                    if (row["organization_id"]?.GetValue<string>() != scope.OrganizationId)
                    {
                        throw new InvalidOperationException(
                            $"Table '{table}' contains a row outside the project tenant.");
                    }

                    rows.Add(row);
                }

                if (rows.Count != node["rows"]!.GetValue<long>())
                {
                    throw new InvalidOperationException($"Table '{table}' row count does not match its manifest.");
                }

                archiveTables[table] = new VerifiedTable(rows);
            }

            ValidateProjectMembership(archiveTables, projectId);
            return new VerifiedArchive(formatVersion, archiveTables);
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    private static void ValidateProjectMembership(
        IReadOnlyDictionary<string, VerifiedTable> tables,
        string projectId)
    {
        var runIds = tables["runs"].Rows
            .Select(row => row["run_id"]?.GetValue<string>() ?? string.Empty)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.Ordinal);
        var batchIds = tables.TryGetValue("batches", out var batches)
            ? batches.Rows
                .Select(row => row["batch_id"]?.GetValue<string>() ?? string.Empty)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var runScoped = new HashSet<string>(StringComparer.Ordinal)
        {
            "run_steps", "run_feedback", "run_events", "approvals",
            "approval_rounds", "run_artifacts",
        };
        foreach (var (table, verified) in tables)
        {
            foreach (var row in verified.Rows)
            {
                if (row["organization_id"]?.GetValue<string>() is null)
                {
                    throw new InvalidOperationException($"Table '{table}' has a row without an organization key.");
                }

                if (table == "batch_runs")
                {
                    var batchId = row["batch_id"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(batchId) || !batchIds.Contains(batchId))
                    {
                        throw new InvalidOperationException(
                            "batch_runs contains a row outside the archived project batches.");
                    }

                    var linkedRunId = row["run_id"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(linkedRunId) || !runIds.Contains(linkedRunId))
                    {
                        throw new InvalidOperationException(
                            "batch_runs contains a row outside the archived project runs.");
                    }

                    continue;
                }

                if (runScoped.Contains(table))
                {
                    var runId = row["run_id"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(runId) || !runIds.Contains(runId))
                    {
                        throw new InvalidOperationException(
                            $"Table '{table}' contains a row outside the archived project runs.");
                    }

                    continue;
                }

                if (row["project_id"]?.GetValue<string>() != projectId)
                {
                    throw new InvalidOperationException(
                        $"Table '{table}' contains a row outside project '{projectId}'.");
                }
            }
        }
    }

    private static async Task<List<JsonObject>> PreserveDiagnosticsAsync(
        RawStoreScopedSession session,
        string projectId,
        VerifiedArchive archive,
        bool overwrite,
        CancellationToken cancellationToken)
    {
        if (!overwrite)
        {
            return [];
        }

        var filter =
            "project_id = @project OR run_id IN (SELECT run_id FROM dbo.runs WHERE project_id = @project)";
        var parameters = new Dictionary<string, object?> { ["@project"] = projectId };
        var rows = await RawStoreSqlData.ReadRowsAsync(
                session.Connection,
                session.Transaction,
                "diagnostic_occurrences",
                filter,
                parameters,
                cancellationToken)
            .ConfigureAwait(false);
        if (rows.Count > 0)
        {
            _ = await RawStoreSqlData.DeleteRowsAsync(
                    session.Connection,
                    session.Transaction,
                    "diagnostic_occurrences",
                    filter,
                    parameters,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var archivedRunIds = archive.Tables.TryGetValue("runs", out var runs)
            ? runs.Rows
                .Select(row => row["run_id"]?.GetValue<string>() ?? string.Empty)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var runId = row["run_id"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(runId) && !archivedRunIds.Contains(runId))
            {
                row["run_id"] = null;
            }
        }

        return rows;
    }

    private static async Task<List<JsonObject>> PreserveProjectRowsAsync(
        RawStoreScopedSession session,
        string table,
        string projectId,
        bool overwrite,
        CancellationToken cancellationToken)
    {
        if (!overwrite)
        {
            return [];
        }

        var filter = "project_id = @project";
        var parameters = new Dictionary<string, object?> { ["@project"] = projectId };
        var rows = await RawStoreSqlData.ReadRowsAsync(
                session.Connection,
                session.Transaction,
                table,
                filter,
                parameters,
                cancellationToken)
            .ConfigureAwait(false);
        if (rows.Count > 0)
        {
            _ = await RawStoreSqlData.DeleteRowsAsync(
                    session.Connection,
                    session.Transaction,
                    table,
                    filter,
                    parameters,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return rows;
    }

    private static (string Sql, Dictionary<string, object?> Parameters) ScopeFilter(
        string table,
        string projectId,
        string organizationId)
    {
        var parameters = new Dictionary<string, object?>
        {
            ["@project"] = projectId,
            ["@org"] = organizationId,
        };
        var runScoped = table is "run_steps" or "run_feedback" or "run_events"
            or "approvals" or "approval_rounds" or "run_artifacts";
        if (runScoped)
        {
            return (
                "run_id IN (SELECT run_id FROM dbo.runs WHERE organization_id = @org AND project_id = @project)",
                parameters);
        }

        if (table == "batch_runs")
        {
            return (
                "batch_id IN (SELECT batch_id FROM dbo.batches WHERE organization_id = @org AND project_id = @project)",
                parameters);
        }

        return ("organization_id = @org AND project_id = @project", parameters);
    }

    private static string Sha256Hex(byte[] content) =>
        Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
}
