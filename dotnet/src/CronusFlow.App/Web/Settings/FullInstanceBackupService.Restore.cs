using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Core.Organizations;

namespace CronusFlow.App.Web.Settings;

internal sealed partial class FullInstanceBackupService
{
    /// <summary>
    /// Restores one encrypted full-instance archive into an absent or empty
    /// data directory. Validation completes in a sibling staging directory
    /// before anything is committed, so a failed restore leaves the target
    /// untouched. This never restores over a live data directory.
    /// </summary>
    public static FullBackupRestoreResultDto Restore(
        string archivePath,
        string dataDirectory,
        string? passphraseFile = null,
        BackupPolicy? policy = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        cancellationToken.ThrowIfCancellationRequested();

        var policyToUse = (policy ?? BackupPolicy.FromEnvironment()).Validate();
        var passphrase = policyToUse.ResolvePassphrase(passphraseFile);
        var sourcePath = Path.GetFullPath(archivePath);
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException(
                "The full-instance backup file was not found.",
                sourcePath);
        }

        var destination = Path.GetFullPath(dataDirectory);
        if (File.Exists(destination))
        {
            throw new IOException(
                "The restore destination exists and is not a directory. "
                + "Choose an empty data directory.");
        }

        if (Directory.Exists(destination)
            && Directory.EnumerateFileSystemEntries(destination).Any())
        {
            throw new InvalidOperationException(
                "The restore destination is not empty. Stop the host and move "
                + "the live data directory aside before restoring.");
        }

        var parent = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException(
                "The restore destination has no parent directory.");
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(
            parent,
            $".cronusflow-restore-{Guid.NewGuid():N}");
        HostPermissions.RestrictDirectory(staging);
        var payload = Path.Combine(staging, "payload");
        byte[]? plaintext = null;
        try
        {
            var archiveBytes = File.ReadAllBytes(sourcePath);
            plaintext = DecryptArchive(archiveBytes, passphrase);
            if (plaintext.LongLength > int.MaxValue)
            {
                throw new InvalidDataException("The backup archive is too large.");
            }

            Directory.CreateDirectory(payload);
            ExtractSafely(plaintext, payload);
            var manifest = ValidatePayload(payload, out var auditReport, out var auditValid);
            PrepareRestoredDatabases(payload);
            PrepareRestoredWebhooks(payload);
            PrepareRestoredOperations(payload);
            PrepareEmailAfterRestore(payload);
            PrepareRestoredCalendar(payload);
            PrepareRestoredReporting(payload);
            PrepareRestoredOrganization(payload);
            PrepareRestoredWorkforce(payload);

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(destination))
            {
                if (Directory.EnumerateFileSystemEntries(destination).Any())
                {
                    throw new InvalidOperationException(
                        "The restore destination is not empty. Stop the host and "
                        + "move the live data directory aside before restoring.");
                }

                Directory.Delete(destination);
            }

            Directory.Move(payload, destination);
            HostPermissions.RestrictDirectory(destination);
            RestrictTree(destination);
            return new FullBackupRestoreResultDto(
                manifest.Files.Count,
                auditValid,
                auditReport?.EventsChecked ?? 0);
        }
        finally
        {
            if (plaintext is not null)
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }

            TryDeleteDirectory(staging);
        }
    }

    private static void ExtractSafely(byte[] zipBytes, string payload)
    {
        using var archive = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var root = Path.GetFullPath(payload);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.Length == 0 || name.EndsWith('/'))
            {
                continue;
            }

            if (name.StartsWith('/')
                || name.Contains('\0')
                || Path.IsPathRooted(name)
                || name.Split('/').Any(segment => segment == ".."))
            {
                throw new InvalidDataException(
                    "The backup archive contains a path outside the restore directory.");
            }

            var target = Path.GetFullPath(
                Path.Combine(payload, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(rootWithSeparator, comparison))
            {
                throw new InvalidDataException(
                    "The backup archive contains a path outside the restore directory.");
            }

            if (File.Exists(target) || Directory.Exists(target))
            {
                throw new InvalidDataException(
                    "The backup archive contains duplicate paths.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = new FileStream(
                target,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);
            input.CopyTo(output);
        }
    }

    private static FullBackupManifest ValidatePayload(
        string payload,
        out AuditIntegrityReport? auditReport,
        out bool auditValid)
    {
        auditReport = null;
        auditValid = true;
        var manifestPath = Path.Combine(payload, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            throw new InvalidDataException(
                "The backup archive has no manifest file.");
        }

        FullBackupManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<FullBackupManifest>(
                    File.ReadAllText(manifestPath),
                    Json)
                ?? throw new InvalidDataException("The backup manifest is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The backup manifest is not valid JSON.", exception);
        }

        if (!string.Equals(manifest.Format, FormatName, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"The backup format '{manifest.Format}' is not a full-instance backup.");
        }

        if (manifest.Version != FormatVersion)
        {
            throw new InvalidDataException(
                $"The full-instance backup version {manifest.Version} is not supported; "
                + $"this host reads version {FormatVersion}.");
        }

        if (manifest.Files is null)
        {
            throw new InvalidDataException("The backup manifest has no file list.");
        }

        var root = Path.GetFullPath(payload);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in manifest.Files)
        {
            if (string.IsNullOrWhiteSpace(file.Path)
                || file.Path.Contains('\\')
                || file.Path.StartsWith('/')
                || Path.IsPathRooted(file.Path)
                || file.Path.Split('/').Any(segment => segment is ".." or "." or ""))
            {
                throw new InvalidDataException(
                    "The backup manifest contains an unsafe file path.");
            }

            if (!expected.Add(file.Path))
            {
                throw new InvalidDataException(
                    "The backup manifest contains a duplicate file path.");
            }

            var path = Path.GetFullPath(
                Path.Combine(payload, file.Path.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(rootWithSeparator, comparison))
            {
                throw new InvalidDataException(
                    "The backup manifest contains a path outside the payload.");
            }

            if (!File.Exists(path))
            {
                throw new InvalidDataException(
                    $"The backup is missing the file '{file.Path}'.");
            }

            var info = new FileInfo(path);
            if (info.Length != file.Size)
            {
                throw new InvalidDataException(
                    $"The backup file '{file.Path}' has an unexpected size.");
            }

            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            var actual = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            if (!string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"The backup file '{file.Path}' failed its SHA-256 check.");
            }
        }

        var actualFiles = Directory
            .EnumerateFiles(payload, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(payload, path).Replace('\\', '/'))
            .Where(relative => relative != ManifestFileName)
            .ToHashSet(StringComparer.Ordinal);
        if (!actualFiles.SetEquals(expected))
        {
            throw new InvalidDataException(
                "The backup files do not match the manifest file list.");
        }

        foreach (var database in expected.Where(path => !path.Contains('/')
                     && SnapshotDatabases.Contains(path, StringComparer.OrdinalIgnoreCase)))
        {
            var path = Path.Combine(payload, database);
            if (database.Equals("audit.db", StringComparison.OrdinalIgnoreCase))
            {
                auditReport = AuditIntegrityVerifier.VerifyFile(path);
                if (!auditReport.Valid)
                {
                    throw new InvalidDataException(
                        "The restored audit database failed integrity verification: "
                        + auditReport.Failure);
                }

                if (manifest.Audit is null
                    || !manifest.Audit.Valid
                    || manifest.Audit.EventsChecked != auditReport.EventsChecked)
                {
                    throw new InvalidDataException(
                        "The audit summary in the backup manifest does not match the audit database.");
                }

                auditValid = true;
            }
            else
            {
                CheckDatabaseIntegrity(path, database);
            }
        }

        if (manifest.Audit is { Valid: false })
        {
            throw new InvalidDataException("The backup manifest audit summary is invalid.");
        }

        VerifyOrganizationReferences(payload);
        VerifyOrganizationHierarchy(payload);
        VerifyWorkforceAndGovernanceReferences(payload);
        return manifest;
    }

}
