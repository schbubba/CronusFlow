using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Email;
using StoryForge.App.Web.Settings;
using StoryForge.Email;

namespace StoryForge.Tests;

/// <summary>
/// Acceptance coverage for email backup/restore, partial host backup
/// exclusion, owner reset vault ordering and schema version rejection.
/// </summary>
public sealed class EmailBackupLifecycleTests
{
    private const string Passphrase = "email-backup-test-passphrase-2026";
    private const string LocalOrg = "org_local";
    private const string SecretValue = "email-backup-secret-value";

    [Fact]
    public async Task Full_backup_restores_email_disabled_unverified_and_builds_old_archive_store()
    {
        using var temp = new TempDirectory();
        var passphraseFile = WritePassphraseFile(temp.Path);

        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        CreateAppDatabase(data, "org_alpha");
        CreateRunsDatabase(data, "org_alpha", "proj_alpha");
        var store = new EmailStore(Path.Combine(data, "email.db"));
        var now = new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
        _ = CreateConnection(store, "org_alpha", "Active", now, out var activeId);
        using (var connection = new SqliteConnection(
                   $"Data Source={Path.Combine(data, "email.db")};Pooling=False"))
        {
            connection.Open();
            using var verify = connection.CreateCommand();
            verify.CommandText = """
                UPDATE email_connections
                SET status = 'active', verified_at = $verified, last_verified_at = $verified
                WHERE organization_id = 'org_alpha' AND connection_id = $connection;
                """;
            verify.Parameters.AddWithValue("$verified", now.ToString("O"));
            verify.Parameters.AddWithValue("$connection", activeId);
            verify.ExecuteNonQuery();
        }

        var revoked = CreateConnection(store, "org_alpha", "Revoked", now, out var revokedId);
        revoked = store.RevokeConnection("org_alpha", revokedId, revoked.Version, now.AddMinutes(1));
        Assert.Equal(EmailConnectionStatuses.Revoked, revoked.Status);
        var pending = CreateConnection(store, "org_alpha", "Pending", now, out var pendingId);
        Assert.Equal(EmailConnectionStatuses.Pending, pending.Status);

        var policy = new BackupPolicy { PassphraseFile = passphraseFile };
        var service = new FullInstanceBackupService(data, policy);
        var backup = await service.CreateAsync(now.AddMinutes(2));
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var restoredDirectory = Path.Combine(temp.Path, "restored");
        var result = FullInstanceBackupService.Restore(
            archivePath, restoredDirectory, passphraseFile, policy);
        Assert.True(result.FilesRestored > 0);

        var restoredPath = Path.Combine(restoredDirectory, "email.db");
        Assert.True(File.Exists(restoredPath));
        var restored = new EmailStore(restoredPath);
        Assert.Equal(EmailLimits.SchemaVersion, restored.SchemaVersion);
        var restoredActive = restored.GetConnection("org_alpha", activeId)!;
        Assert.Equal(EmailConnectionStatuses.Disabled, restoredActive.Status);
        Assert.Null(restoredActive.VerifiedAt);
        Assert.Null(restoredActive.LastVerifiedAt);
        Assert.Equal(EmailConnectionStatuses.Revoked, restored.GetConnection("org_alpha", revokedId)!.Status);
        Assert.Equal(EmailConnectionStatuses.Disabled, restored.GetConnection("org_alpha", pendingId)!.Status);

        // An older archive without email.db restores an empty, current store.
        var legacyData = Path.Combine(temp.Path, "legacy-data");
        Directory.CreateDirectory(legacyData);
        CreateAppDatabase(legacyData);
        var legacyService = new FullInstanceBackupService(legacyData, policy);
        var legacyBackup = await legacyService.CreateAsync(now.AddMinutes(3));
        var legacyArchive = Path.Combine(
            legacyService.DestinationDirectory,
            legacyBackup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var legacyRestored = Path.Combine(temp.Path, "legacy-restored");
        _ = FullInstanceBackupService.Restore(legacyArchive, legacyRestored, passphraseFile, policy);
        var legacyPath = Path.Combine(legacyRestored, "email.db");
        Assert.True(File.Exists(legacyPath));
        var legacyStore = new EmailStore(legacyPath);
        Assert.Equal(EmailLimits.SchemaVersion, legacyStore.SchemaVersion);
        Assert.Empty(legacyStore.ListAllConnections());

        // An unknown or newer schema is rejected and the restore target is untouched.
        var futureData = Path.Combine(temp.Path, "future-data");
        Directory.CreateDirectory(futureData);
        CreateAppDatabase(futureData, "org_alpha");
        using (var future = new SqliteConnection(
                   $"Data Source={Path.Combine(futureData, "email.db")};Pooling=False"))
        {
            future.Open();
            using var create = future.CreateCommand();
            create.CommandText = """
                CREATE TABLE schema_migrations (
                    version INTEGER PRIMARY KEY,
                    name TEXT NOT NULL,
                    applied_at TEXT NOT NULL
                );
                INSERT INTO schema_migrations (version, name, applied_at)
                VALUES (99, 'future_schema', $applied);
                """;
            create.Parameters.AddWithValue("$applied", now.ToString("O"));
            create.ExecuteNonQuery();
        }

        var futureService = new FullInstanceBackupService(futureData, policy);
        var futureBackup = await futureService.CreateAsync(now.AddMinutes(4));
        var futureArchive = Path.Combine(
            futureService.DestinationDirectory,
            futureBackup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var futureTarget = Path.Combine(temp.Path, "future-restored");
        var rejected = Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(futureArchive, futureTarget, passphraseFile, policy));
        Assert.Contains("unsupported schema version", rejected.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(futureTarget));
    }

    [Fact]
    public async Task Host_backup_excludes_email_database_and_connection_rows()
    {
        using var temp = new TempDirectory();
        var store = new EmailStore(Path.Combine(temp.Path, "email.db"));
        var now = new DateTimeOffset(2026, 12, 28, 11, 0, 0, TimeSpan.Zero);
        _ = CreateConnection(store, LocalOrg, "Private mailbox", now, out _);

        var backup = await new HostBackupService(temp.Path).CreateAsync();
        var archive = Path.Combine(temp.Path, "backups", backup.BackupId + ".zip");
        using var zip = ZipFile.OpenRead(archive);
        Assert.DoesNotContain(
            zip.Entries,
            entry => entry.FullName.EndsWith("email.db", StringComparison.OrdinalIgnoreCase)
                || entry.FullName.Contains("email.db-", StringComparison.OrdinalIgnoreCase));
        Assert.False(File.Exists(Path.Combine(temp.Path, "backups", "email.db")));
    }

    [Fact]
    public async Task Reset_owner_removes_email_vault_entries_before_rows_and_refuses_unavailable_vault()
    {
        using var temp = new TempDirectory();
        var vaultStore = new FakeVaultStore();
        HttpClient NewRuntimeClient() => new(
            new FakeVaultHandler(vaultStore, "runtime-admin-token"),
            disposeHandler: false);
        var startClient = NewRuntimeClient();
        var firstResetClient = NewRuntimeClient();
        var secondResetClient = NewRuntimeClient();
        var options = new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = temp.Path,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(temp.Path, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            AdminBearerToken = "runtime-admin-token",
            RuntimeHttpClient = startClient,
            ResetOwner = true,
            Email = new EmailOptions { LocalHosts = ["localhost:587", "localhost:143"] },
        };

        await using (var local = await new WebCommand().StartAsync(options))
        {
            using var client = local.CreateClient();
            using var setup = await client.PostAsJsonAsync(
                "/api/auth/setup",
                new { token = local.SetupToken, name = "owner", password = "correct horse battery" });
            Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        }

        var emailPath = Path.Combine(temp.Path, "email.db");
        var store = new EmailStore(emailPath);
        var now = DateTimeOffset.UtcNow;
        _ = CreateConnection(store, LocalOrg, "Reset mailbox", now, out var connectionId);
        vaultStore.Secrets[$"{LocalOrg}/{connectionId}"] = SecretValue;

        using var output = new StringWriter();
        var code = await WebCommand.ResetOwnerAsync(
            options with { RuntimeHttpClient = firstResetClient },
            output,
            outputRedirected: false);
        Assert.Equal(0, code);
        Assert.Empty(vaultStore.Secrets);
        Assert.Empty(new EmailStore(emailPath).ListAllConnections());
        Assert.False(new SecurityStore(Path.Combine(temp.Path, "app.db")).HasOwner());

        // Reset again with a fresh connection and an unavailable vault: refuse
        // before clearing owner data or deleting any email row.
        var storeAfterReset = new EmailStore(emailPath);
        _ = CreateConnection(storeAfterReset, LocalOrg, "Kept mailbox", now.AddMinutes(1), out var keptId);
        vaultStore.Secrets[$"{LocalOrg}/{keptId}"] = SecretValue;
        vaultStore.Unavailable = true;
        var setupTokenPath = Path.Combine(temp.Path, "setup-token");
        if (File.Exists(setupTokenPath))
        {
            File.Delete(setupTokenPath);
        }

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            WebCommand.ResetOwnerAsync(
                options with { RuntimeHttpClient = secondResetClient },
                new StringWriter(),
                outputRedirected: false));
        Assert.Contains("vault", refused.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SecretValue, vaultStore.Secrets[$"{LocalOrg}/{keptId}"]);
        Assert.NotNull(new EmailStore(emailPath).GetConnection(LocalOrg, keptId));
        Assert.False(File.Exists(setupTokenPath));
        startClient.Dispose();
        firstResetClient.Dispose();
        secondResetClient.Dispose();
    }

    private static EmailConnectionRecord CreateConnection(
        EmailStore store,
        string organizationId,
        string name,
        DateTimeOffset now,
        out string connectionId)
    {
        connectionId = EmailIds.NewConnectionId();
        var config = EmailValidation.CanonicalConfigJson(
            EmailProviderKinds.LocalSmtpImap,
            JsonDocument.Parse("""
                {"smtpHost":"localhost","smtpPort":587,"imapHost":"localhost","imapPort":143,
                 "tlsMode":"starttls","fromAddress":"user@example.com"}
                """).RootElement.Clone());
        return store.CreateConnection(new EmailConnectionRecord(
            organizationId,
            connectionId,
            name,
            EmailProviderKinds.LocalSmtpImap,
            EmailConnectionStatuses.Pending,
            config,
            EmailSecretReferences.ForConnection(organizationId, connectionId),
            "[]",
            "[]",
            null,
            1,
            null,
            null,
            null,
            now,
            now,
            null));
    }

    private static void CreateAppDatabase(string data, params string[] organizationIds)
    {
        Directory.CreateDirectory(data);
        using var app = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(data, "app.db"),
                Pooling = false,
            }.ToString());
        app.Open();
        using (var create = app.CreateCommand())
        {
            create.CommandText = """
                CREATE TABLE organizations (
                    organization_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    status TEXT NOT NULL
                );
                """;
            create.ExecuteNonQuery();
        }

        foreach (var organizationId in organizationIds)
        {
            using var insert = app.CreateCommand();
            insert.CommandText = """
                INSERT INTO organizations (organization_id, name, status)
                VALUES ($id, $name, 'active');
                """;
            insert.Parameters.AddWithValue("$id", organizationId);
            insert.Parameters.AddWithValue("$name", "Organization " + organizationId);
            insert.ExecuteNonQuery();
        }
    }

    private static void CreateRunsDatabase(string data, string organizationId, string projectId)
    {
        Directory.CreateDirectory(data);
        using var runs = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(data, "runs.db"),
                Pooling = false,
            }.ToString());
        runs.Open();
        using var create = runs.CreateCommand();
        create.CommandText = """
            CREATE TABLE projects (
                project_id TEXT PRIMARY KEY,
                organization_id TEXT NULL
            );
            INSERT INTO projects (project_id, organization_id)
            VALUES ($project, $organization);
            """;
        create.Parameters.AddWithValue("$project", projectId);
        create.Parameters.AddWithValue("$organization", organizationId);
        create.ExecuteNonQuery();
    }

    private static string WritePassphraseFile(string root)
    {
        var path = Path.Combine(root, "passphrase.txt");
        File.WriteAllText(path, Passphrase + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
               && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-email-backup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class FakeVaultStore
    {
        public ConcurrentDictionary<string, string> Secrets { get; } =
            new(StringComparer.Ordinal);

        public volatile bool Unavailable;
    }

    private sealed class FakeVaultHandler : HttpMessageHandler
    {
        private const string Prefix = "/v1/admin/email/connections/";
        private readonly FakeVaultStore _store;
        private readonly string _bearerToken;

        public FakeVaultHandler(FakeVaultStore store, string bearerToken)
        {
            _store = store;
            _bearerToken = bearerToken;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Scheme != "Bearer"
                || request.Headers.Authorization?.Parameter != _bearerToken)
            {
                return Json(HttpStatusCode.Forbidden, new { error = new { code = "forbidden" } });
            }

            if (_store.Unavailable)
            {
                return Json(HttpStatusCode.ServiceUnavailable, new
                {
                    error = new { code = "secret_vault_unavailable", message = "unavailable" },
                });
            }

            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (!path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
            }

            var parts = path[Prefix.Length..].Split(
                '/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || parts[2] != "secret")
            {
                return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
            }

            var key = $"{parts[0]}/{parts[1]}";
            if (request.Method == HttpMethod.Get)
            {
                return Json(HttpStatusCode.OK, new
                {
                    secret_set = _store.Secrets.ContainsKey(key),
                    removed = false,
                    restart_required = false,
                    warning = (string?)null,
                });
            }

            if (request.Method != HttpMethod.Put || request.Content is null)
            {
                return Json(HttpStatusCode.MethodNotAllowed, new { error = new { message = "method" } });
            }

            using var document = JsonDocument.Parse(
                await request.Content.ReadAsStringAsync(cancellationToken));
            var secret = document.RootElement.GetProperty("secret");
            var removed = false;
            if (secret.ValueKind == JsonValueKind.Null)
            {
                removed = _store.Secrets.TryRemove(key, out _);
            }
            else
            {
                _store.Secrets[key] = secret.GetString()!;
            }

            return Json(HttpStatusCode.OK, new
            {
                secret_set = _store.Secrets.ContainsKey(key),
                removed,
                restart_required = false,
                warning = (string?)null,
            });
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status)
            {
                Content = JsonContent.Create(body),
            };
    }
}
