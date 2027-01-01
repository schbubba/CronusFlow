using CronusFlow.Platform;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

namespace CronusFlow.RawStore.SqlServer;

public sealed record RawStoreExportFile(
    string Path,
    string Sha256,
    long SizeBytes,
    IReadOnlyList<string> SourcePaths)
{
    public string? SourcePath => SourcePaths.Count == 0 ? null : SourcePaths[0];
}

public sealed record RawStoreExportTableEntry(
    string Table,
    string Module,
    bool Included,
    string? ExclusionReason,
    string? File,
    long Rows);

public sealed record RawStoreExportVerification(
    int FormatVersion,
    string AccountId,
    string OrganizationId,
    string AuditCheckpoint,
    IReadOnlyDictionary<string, long> RowCounts,
    IReadOnlyList<string> IncludedTables,
    IReadOnlyList<string> ExcludedTables,
    IReadOnlyList<RawStoreExportFile> Files,
    bool VerifiedInIsolatedStaging);

public sealed class RawStoreExportService : IRawStoreScopedWriter
{
    public const string FormatName = "cronusflow-sfexport";
    public const int FormatVersion = 1;
    public const string ArchiveFileName = "cronusflow.sfexport";
    public const string ContentType = "application/vnd.cronusflow.sfexport+zip";

    private readonly RawStoreSqlServerOptions _options;
    private readonly RawStoreHostedAreaGate _gate;
    private readonly IObjectStorage _storage;
    private readonly IPlatformClock? _clock;

    public RawStoreExportService(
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

    public async Task<DataExportJobRecord> RunJobAsync(
        DataExportJobService jobs,
        string exportId,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        _gate.RequireEnabled(RawStoreHostedAreaGate.Exports);
        var job = await jobs.GetAsync(exportId, cancellationToken).ConfigureAwait(false);
        if (job.Status == DataExportJobStatuses.Ready)
        {
            return job;
        }

        var worker = PlatformActor.System("rawstore-export-worker");
        var now = _clock?.UtcNow ?? DateTimeOffset.UtcNow;
        if (job.Status == DataExportJobStatuses.Failed)
        {
            throw new PlatformInvalidTransitionException(
                "A failed export job cannot be restarted by the worker.",
                job.Status,
                DataExportJobStatuses.Running);
        }

        var running = await jobs.StartAsync(
                new DataExportJobActionRequest(worker, exportId),
                cancellationToken)
            .ConfigureAwait(false);
        var failed = false;
        try
        {
            var scope = new ObjectStorageScope(job.AccountId, job.OrganizationId);
            var archive = await BuildArchiveAsync(
                    scope,
                    exportId,
                    now,
                    cancellationToken)
                .ConfigureAwait(false);
            _ = await VerifyArchiveAsync(archive, scope, cancellationToken).ConfigureAwait(false);
            var relativeKey = BuildRelativeKey(exportId);
            var stored = await _storage.PutAsync(
                    new ObjectStoragePutRequest(
                        scope,
                        relativeKey,
                        archive,
                        ContentType,
                        ObjectStorageRetentionClass.Export,
                        expiresAt,
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["exportId"] = exportId,
                            ["format"] = FormatName,
                            ["formatVersion"] = FormatVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        }),
                    $"export-{exportId}-v{FormatVersion}",
                    cancellationToken)
                .ConfigureAwait(false);
            if (!stored.Key.StartsWith(
                    $"tenants/{scope.AccountId}/{scope.OrganizationId}/",
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The export object key is outside the tenant prefix.");
            }

            return await jobs.CompleteAsync(
                    new CompleteDataExportJobRequest(
                        worker,
                        exportId,
                        stored.Key,
                        stored.SizeBytes,
                        stored.Sha256,
                        expiresAt),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (!failed && exception is not OperationCanceledException)
            {
                failed = true;
                try
                {
                    await jobs.FailAsync(
                            new FailDataExportJobRequest(
                                worker,
                                exportId,
                                "export_failed",
                                Truncate(exception.Message, PlatformLimits.MaxErrorSummaryLength)),
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }

            throw;
        }
    }

    public static string BuildRelativeKey(string exportId) =>
        $"exports/{exportId}/{ArchiveFileName}";

    public async Task<byte[]> BuildArchiveAsync(
        ObjectStorageScope scope,
        string exportId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        _gate.RequireEnabled(RawStoreHostedAreaGate.Exports);
        ArgumentNullException.ThrowIfNull(scope);
        PlatformRules.RequireObjectStorageScope(scope);
        PlatformRules.RequireId(exportId, nameof(exportId));
        var tenantScope = RawStoreTenantScope.Create(scope.OrganizationId);
        await using var session = await RawStoreScopedSession.OpenAsync(
                _options,
                tenantScope,
                cancellationToken)
            .ConfigureAwait(false);

        var tableEntries = new List<JsonObject>();
        var moduleFiles = new List<(string Module, byte[] Bytes, long Rows)>();
        var rowCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        var allRows = new Dictionary<string, List<JsonObject>>(StringComparer.Ordinal);
        foreach (var table in RawStoreSqlServerSchema.TenantTables)
        {
            var rows = RawStoreLifecycleCatalog.IsExportIncluded(table)
                ? await RawStoreSqlData.ReadRowsAsync(
                        session.Connection,
                        session.Transaction,
                        table,
                        "1 = 1",
                        null,
                        cancellationToken)
                    .ConfigureAwait(false)
                : [];
            allRows[table] = rows;
            rowCounts[table] = rows.Count;
        }

        foreach (var module in PlatformModuleNames.All)
        {
            var builder = new StringBuilder();
            long moduleRows = 0;
            foreach (var table in RawStoreLifecycleCatalog.TablesForModule(module))
            {
                if (!RawStoreLifecycleCatalog.IsExportIncluded(table))
                {
                    continue;
                }

                foreach (var row in allRows[table])
                {
                    var wrapper = new JsonObject
                    {
                        ["table"] = table,
                        ["row"] = row.DeepClone(),
                    };
                    builder.Append(wrapper.ToJsonString(JsonOptions));
                    builder.Append('\n');
                    moduleRows += 1;
                }
            }

            if (builder.Length == 0)
            {
                continue;
            }

            moduleFiles.Add((module, Encoding.UTF8.GetBytes(builder.ToString()), moduleRows));
        }

        var filesBySha = new Dictionary<string, (byte[] Bytes, List<string> SourcePaths)>(StringComparer.Ordinal);
        var sourcePaths = allRows["project_artifacts"]
            .Select(row => row["relative_path"]?.GetValue<string>())
            .Concat(allRows["project_uploads"].Select(row => row["relative_path"]?.GetValue<string>()))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        foreach (var sourcePath in sourcePaths)
        {
            try
            {
                ObjectStorageContract.ValidateScopeAndKey(scope, sourcePath);
            }
            catch (PlatformValidationException exception)
            {
                throw new InvalidOperationException(
                    $"An exported object path '{sourcePath}' is outside the tenant scope.",
                    exception);
            }

            var stored = await _storage.GetAsync(scope, sourcePath, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    $"Referenced object '{sourcePath}' is missing from object storage.");

            var sha = Sha256Hex(stored.Content);
            if (stored.Info.Sha256 != sha)
            {
                throw new InvalidOperationException($"Stored object '{sourcePath}' failed its SHA-256 check.");
            }

            if (!filesBySha.TryGetValue(sha, out var file))
            {
                file = (stored.Content, []);
                filesBySha[sha] = file;
            }

            file.SourcePaths.Add(sourcePath);
        }

        var fileEntries = new List<JsonObject>();
        var archiveFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (sha, file) in filesBySha.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var archivePath = $"files/{sha}";
            archiveFiles[archivePath] = file.Bytes;
            fileEntries.Add(new JsonObject
            {
                ["path"] = archivePath,
                ["sha256"] = sha,
                ["sizeBytes"] = file.Bytes.LongLength,
                ["sourcePaths"] = new JsonArray(file.SourcePaths
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .Select(path => (JsonNode)JsonValue.Create(path)!)
                    .ToArray()),
            });
        }

        foreach (var table in RawStoreSqlServerSchema.TenantTables)
        {
            var included = RawStoreLifecycleCatalog.IsExportIncluded(table);
            var module = RawStoreLifecycleCatalog.ModuleForTable(table);
            tableEntries.Add(new JsonObject
            {
                ["table"] = table,
                ["module"] = module,
                ["included"] = included,
                ["reason"] = RawStoreLifecycleCatalog.ExportExclusionReason(table),
                ["file"] = included ? $"data/{module}.jsonl" : null,
                ["rows"] = rowCounts[table],
            });
        }

        var totalRows = rowCounts.Values.Sum();
        var auditCheckpoint = Sha256Hex(Encoding.UTF8.GetBytes(
            $"{scope.AccountId}|{scope.OrganizationId}|{exportId}|{now:O}|{totalRows}"));
        var manifest = new JsonObject
        {
            ["format"] = FormatName,
            ["version"] = FormatVersion,
            ["accountId"] = scope.AccountId,
            ["organizationId"] = scope.OrganizationId,
            ["exportId"] = exportId,
            ["createdAt"] = now.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["schemaVersions"] = new JsonObject
            {
                ["raw-store-platform"] = RawStoreSqlServerSchema.SchemaVersion,
                ["raw-store-tenant"] = RawStoreSqlServerSchema.SchemaVersion,
            },
            ["auditCheckpoint"] = auditCheckpoint,
            ["tables"] = new JsonArray(tableEntries.ToArray()),
            ["modules"] = new JsonArray(moduleFiles
                .Select(file => (JsonNode)new JsonObject
                {
                    ["module"] = file.Module,
                    ["schemaVersion"] = RawStoreSqlServerSchema.SchemaVersion,
                    ["file"] = $"data/{file.Module}.jsonl",
                    ["rows"] = file.Rows,
                    ["sizeBytes"] = file.Bytes.LongLength,
                    ["sha256"] = Sha256Hex(file.Bytes),
                })
                .ToArray()),
            ["files"] = new JsonArray(fileEntries.ToArray()),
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

            foreach (var (module, bytes, _) in moduleFiles)
            {
                var entry = zip.CreateEntry($"data/{module}.jsonl", CompressionLevel.Optimal);
                await using var output = entry.Open();
                await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            }

            foreach (var (path, bytes) in archiveFiles)
            {
                var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
                await using var output = entry.Open();
                await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            }
        }

        return stream.ToArray();
    }

    public async Task<RawStoreExportVerification> VerifyArchiveAsync(
        byte[] archive,
        ObjectStorageScope expectedScope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(expectedScope);
        PlatformRules.RequireObjectStorageScope(expectedScope);
        var staging = Path.Combine(
            Path.GetTempPath(),
            $"cronusflow-sfexport-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            using (var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read))
            {
                if (zip.Entries.Count > MaxArchiveEntries
                    || zip.Entries.Sum(entry => entry.Length) > MaxArchiveUncompressedBytes)
                {
                    throw new InvalidOperationException("The export archive exceeds safe entry or size limits.");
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
                        throw new InvalidOperationException("The export archive has an invalid path.");
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    entry.ExtractToFile(destination, overwrite: true);
                }
            }

            var manifestPath = Path.Combine(staging, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                throw new InvalidOperationException("The export archive has no manifest.");
            }

            var manifest = JsonNode.Parse(
                    await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false))
                as JsonObject
                ?? throw new InvalidOperationException("The export manifest is not an object.");
            if (manifest["format"]?.GetValue<string>() != FormatName
                || manifest["version"]?.GetValue<int>() != FormatVersion)
            {
                throw new InvalidOperationException("The export format or version is not supported.");
            }

            if (manifest["accountId"]?.GetValue<string>() != expectedScope.AccountId
                || manifest["organizationId"]?.GetValue<string>() != expectedScope.OrganizationId)
            {
                throw new InvalidOperationException("The export scope does not match the expected tenant.");
            }

            var rows = manifest["tables"]?.AsArray()
                ?? throw new InvalidOperationException("The export manifest has no table list.");
            var tableNames = rows
                .Select(row => row!["table"]!.GetValue<string>())
                .ToArray();
            if (tableNames.Length != RawStoreSqlServerSchema.TenantTables.Length
                || !tableNames.ToHashSet(StringComparer.Ordinal)
                    .SetEquals(RawStoreSqlServerSchema.TenantTables))
            {
                throw new InvalidOperationException("The export manifest does not list every tenant table.");
            }

            var rowCounts = new Dictionary<string, long>(StringComparer.Ordinal);
            var included = new List<string>();
            var excluded = new List<string>();
            foreach (var entry in rows)
            {
                var table = entry!["table"]!.GetValue<string>();
                var isIncluded = entry["included"]!.GetValue<bool>();
                var reason = entry["reason"]?.GetValue<string>();
                var file = entry["file"]?.GetValue<string>();
                if (isIncluded)
                {
                    included.Add(table);
                    if (RawStoreLifecycleCatalog.ExportExclusionReason(table) is not null)
                    {
                        throw new InvalidOperationException(
                            $"Excluded table '{table}' is marked included in the manifest.");
                    }

                    if (string.IsNullOrWhiteSpace(file) || reason is not null)
                    {
                        throw new InvalidOperationException(
                            $"Included table '{table}' has an invalid manifest row.");
                    }
                }
                else
                {
                    excluded.Add(table);
                    if (RawStoreLifecycleCatalog.ExportExclusionReason(table) is null
                        || string.IsNullOrWhiteSpace(reason)
                        || file is not null)
                    {
                        throw new InvalidOperationException(
                            $"Excluded table '{table}' has a missing reason or unexpected file.");
                    }
                }

                rowCounts[table] = entry["rows"]?.GetValue<long>() ?? -1;
            }

            var seenFiles = new HashSet<string>(StringComparer.Ordinal) { "manifest.json" };
            var referencedPaths = new HashSet<string>(StringComparer.Ordinal);
            var actualTableRows = RawStoreSqlServerSchema.TenantTables
                .ToDictionary(table => table, _ => 0L, StringComparer.Ordinal);
            var moduleFiles = manifest["modules"]?.AsArray()
                ?? throw new InvalidOperationException("The export manifest has no module list.");
            foreach (var module in moduleFiles)
            {
                var moduleName = module!["module"]?.GetValue<string>()
                    ?? throw new InvalidOperationException("An export module has no name.");
                var file = module!["file"]!.GetValue<string>();
                if (file != $"data/{moduleName}.jsonl" || !PlatformModuleNames.All.Contains(moduleName, StringComparer.Ordinal))
                {
                    throw new InvalidOperationException("An export module entry has an invalid name or file.");
                }

                if (!seenFiles.Add(file))
                {
                    throw new InvalidOperationException($"Export file '{file}' is listed more than once.");
                }

                var bytes = await File.ReadAllBytesAsync(
                        Path.Combine(staging, file.Replace('/', Path.DirectorySeparatorChar)),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (bytes.LongLength != module["sizeBytes"]!.GetValue<long>()
                    || Sha256Hex(bytes) != module["sha256"]!.GetValue<string>())
                {
                    throw new InvalidOperationException($"Export file '{file}' failed its hash check.");
                }

                long moduleRows = 0;
                foreach (var line in Encoding.UTF8.GetString(bytes)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var wrapper = JsonNode.Parse(line) as JsonObject
                        ?? throw new InvalidOperationException("An export JSONL line is not an object.");
                    var table = wrapper["table"]?.GetValue<string>()
                        ?? throw new InvalidOperationException("An export row has no table name.");
                    var row = wrapper["row"] as JsonObject
                        ?? throw new InvalidOperationException("An export row has no payload.");
                    if (!rowCounts.ContainsKey(table))
                    {
                        throw new InvalidOperationException($"Unknown table '{table}' in export data.");
                    }

                    if (RawStoreLifecycleCatalog.ModuleForTable(table) != moduleName)
                    {
                        throw new InvalidOperationException(
                            $"Table '{table}' has data in the wrong module file '{file}'.");
                    }

                    if (RawStoreLifecycleCatalog.ExportExclusionReason(table) is not null)
                    {
                        throw new InvalidOperationException(
                            $"Excluded table '{table}' has data in the export archive.");
                    }

                    if (row["organization_id"]?.GetValue<string>() != expectedScope.OrganizationId)
                    {
                        throw new InvalidOperationException(
                            $"Table '{table}' contains a row outside the export tenant.");
                    }

                    if (table is "project_artifacts" or "project_uploads"
                        && row["relative_path"]?.GetValue<string>() is { Length: > 0 } relativePath)
                    {
                        referencedPaths.Add(relativePath);
                    }

                    actualTableRows[table] += 1;
                    moduleRows += 1;
                }

                if (moduleRows != module["rows"]!.GetValue<long>())
                {
                    throw new InvalidOperationException(
                        $"Export module '{moduleName}' row count does not match the manifest.");
                }
            }

            foreach (var table in RawStoreSqlServerSchema.TenantTables)
            {
                if (actualTableRows[table] != rowCounts[table])
                {
                    throw new InvalidOperationException(
                        $"Table '{table}' row count does not match the manifest.");
                }

                if (!included.Contains(table, StringComparer.Ordinal) && rowCounts[table] != 0)
                {
                    throw new InvalidOperationException(
                        $"Excluded table '{table}' has a non-zero manifest count.");
                }
            }

            var files = new List<RawStoreExportFile>();
            var fileList = manifest["files"]?.AsArray()
                ?? throw new InvalidOperationException("The export manifest has no file list.");
            foreach (var fileNode in fileList)
            {
                var path = fileNode!["path"]!.GetValue<string>();
                var sha = fileNode["sha256"]!.GetValue<string>();
                var size = fileNode["sizeBytes"]!.GetValue<long>();
                var sourcePaths = fileNode["sourcePaths"]?.AsArray()
                        ?.Select(node => node?.GetValue<string>() ?? string.Empty)
                        .ToArray()
                    ?? (fileNode["sourcePath"]?.GetValue<string>() is { Length: > 0 } single
                        ? [single]
                        : []);
                if (sourcePaths.Length == 0
                    || sourcePaths.Any(string.IsNullOrWhiteSpace)
                    || sourcePaths.Distinct(StringComparer.Ordinal).Count() != sourcePaths.Length)
                {
                    throw new InvalidOperationException("An export file has invalid source paths.");
                }

                if (path != $"files/{sha}")
                {
                    throw new InvalidOperationException("An export file key is not content-addressed.");
                }

                foreach (var sourcePath in sourcePaths)
                {
                    try
                    {
                        ObjectStorageContract.ValidateScopeAndKey(expectedScope, sourcePath);
                    }
                    catch (PlatformValidationException exception)
                    {
                        throw new InvalidOperationException(
                            $"Export file '{path}' has a source path outside the tenant scope.",
                            exception);
                    }
                }

                if (!seenFiles.Add(path))
                {
                    throw new InvalidOperationException($"Export file '{path}' is listed more than once.");
                }

                var bytes = await File.ReadAllBytesAsync(
                        Path.Combine(staging, path.Replace('/', Path.DirectorySeparatorChar)),
                        cancellationToken)
                    .ConfigureAwait(false);
                if (bytes.LongLength != size || Sha256Hex(bytes) != sha)
                {
                    throw new InvalidOperationException($"Export file '{path}' failed its hash check.");
                }

                files.Add(new RawStoreExportFile(
                    path,
                    sha,
                    size,
                    sourcePaths));
            }

            var declaredSourcePaths = files
                .SelectMany(file => file.SourcePaths)
                .ToHashSet(StringComparer.Ordinal);
            if (!referencedPaths.SetEquals(declaredSourcePaths))
            {
                var missing = referencedPaths
                    .Where(path => !declaredSourcePaths.Contains(path))
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .ToArray();
                throw new InvalidOperationException(
                    missing.Length > 0
                        ? $"The export archive is missing referenced objects: {string.Join(", ", missing)}."
                        : "The export archive lists files not referenced by exported rows.");
            }

            var unexpected = Directory
                .EnumerateFiles(staging, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(staging, path).Replace('\\', '/'))
                .Where(path => !seenFiles.Contains(path))
                .ToArray();
            if (unexpected.Length > 0)
            {
                throw new InvalidOperationException(
                    $"The export archive has unexpected entries: {string.Join(", ", unexpected)}.");
            }

            return new RawStoreExportVerification(
                FormatVersion,
                expectedScope.AccountId,
                expectedScope.OrganizationId,
                manifest["auditCheckpoint"]?.GetValue<string>()
                    ?? throw new InvalidOperationException("The export manifest has no audit checkpoint."),
                rowCounts,
                included,
                excluded,
                files,
                VerifiedInIsolatedStaging: true);
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    public async Task<RawStoreExportVerification> VerifyStoredAsync(
        ObjectStorageScope scope,
        string relativeKey,
        CancellationToken cancellationToken)
    {
        _gate.RequireEnabled(RawStoreHostedAreaGate.Exports);
        var stored = await _storage.GetAsync(scope, relativeKey, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new FileNotFoundException($"Export object '{relativeKey}' was not found.");
        var expectedKey = ObjectStorageContract.BuildKey(scope, relativeKey);
        if (stored.Info.Key != expectedKey
            || !stored.Info.Key.StartsWith(
                $"tenants/{scope.AccountId}/{scope.OrganizationId}/",
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The stored export object is outside the tenant prefix.");
        }

        if (Sha256Hex(stored.Content) != stored.Info.Sha256)
        {
            throw new InvalidOperationException("The stored export object failed its SHA-256 check.");
        }

        return await VerifyArchiveAsync(stored.Content, scope, cancellationToken).ConfigureAwait(false);
    }

    private const int MaxArchiveEntries = 10_000;
    private const long MaxArchiveUncompressedBytes = 512L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
    };

    private static string Sha256Hex(byte[] content) =>
        Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    private static string Truncate(string value, int limit) =>
        value.Length <= limit ? value : value[..limit];
}
