using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Databases;
using StoryForge.App.Web.Settings;
using StoryForge.Databases;

namespace StoryForge.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class DatabasesApiTests
{
    private const string LocalOrg = "org_local";
    private const string Passphrase = "database-backup-passphrase-2026";
    private const string RuntimeToken = "runtime-admin-token";
    private const string SecretOne = "first-database-password-value";
    private const string SecretTwo = "second-database-password-value";

    [Fact]
    public async Task Connections_queries_status_routes_and_audit_are_safe_and_etag_checked()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Path, "sqlite-root");
        Directory.CreateDirectory(root);
        using (var source = new SqliteConnection(
                   $"Data Source={Path.Combine(root, "sample.db")}"))
        {
            source.Open();
            using var command = source.CreateCommand();
            command.CommandText = """
                CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
                INSERT INTO items (id, name) VALUES (7, 'Sample item');
                """;
            command.ExecuteNonQuery();
        }

        var policy = Policy(root);
        await using var server = await StartAsync(temp.Path, policy);
        using var client = server.CreateClient();

        var createResponse = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/organizations/{LocalOrg}/databases/connections",
            new
            {
                name = "Orders",
                engine = "sqlite",
                config = new
                {
                    targetId = "target_local",
                    file = "sample.db",
                    allowedTables = new[] { "main.items" },
                },
            },
            "conn-create-1");
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        using var createJson = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
        var connectionId = createJson.RootElement.GetProperty("connectionId").GetString()!;
        Assert.False(createJson.RootElement.GetProperty("secretReferenceSet").GetBoolean());
        Assert.DoesNotContain("vault://", await createResponse.Content.ReadAsStringAsync());
        var connectionEtag = createJson.RootElement.GetProperty("etag").GetString()!;

        using (var stale = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}",
                   new { status = "disabled" },
                   "conn-patch-stale",
                   ifMatch: "\"stale-v99\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
            Assert.Contains(
                "database.precondition_failed",
                await stale.Content.ReadAsStringAsync());
        }

        using (var patched = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}",
                   new { status = "disabled" },
                   "conn-patch-1",
                   ifMatch: connectionEtag))
        {
            Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
            using var json = JsonDocument.Parse(await patched.Content.ReadAsStringAsync());
            Assert.Equal("disabled", json.RootElement.GetProperty("status").GetString());
            connectionEtag = json.RootElement.GetProperty("etag").GetString()!;
        }

        using (var enabled = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}",
                   new { status = "active" },
                   "conn-patch-2",
                   ifMatch: connectionEtag))
        {
            Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
            using var json = JsonDocument.Parse(await enabled.Content.ReadAsStringAsync());
            connectionEtag = json.RootElement.GetProperty("etag").GetString()!;
        }

        var queryBody = new
        {
            name = "Items by id",
            connectionId,
            sqlText = "SELECT id, name FROM items WHERE id = :id",
            parameters = new[]
            {
                new { name = "id", type = "integer", required = true },
            },
            columns = new[]
            {
                new { name = "id", label = "ID", type = "integer", sensitivity = "internal" },
                new { name = "name", label = "Name", type = "text", sensitivity = "internal" },
            },
            allowedUses = new[] { "reporting", "workflow" },
            defaultRowLimit = 100,
            maxRowLimit = 1000,
            timeoutSeconds = 10,
        };
        string queryId;
        string queryEtag;
        string queryBodyText;
        using (var created = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/organizations/{LocalOrg}/databases/queries",
                   queryBody,
                   "query-create-1"))
        {
            queryBodyText = await created.Content.ReadAsStringAsync();
            Assert.True(created.StatusCode == HttpStatusCode.Created, queryBodyText);
            using var json = JsonDocument.Parse(queryBodyText);
            queryId = json.RootElement.GetProperty("queryId").GetString()!;
            queryEtag = json.RootElement.GetProperty("etag").GetString()!;
            Assert.Equal(1, json.RootElement.GetProperty("versions").GetArrayLength());
        }

        using (var replay = await SendAsyncWithoutIdempotencyKeyConflict(
                   client,
                   queryBody,
                   "query-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.Equal("true", replay.Headers.GetValues("Idempotency-Replayed").Single());
            Assert.Equal(
                queryBodyText,
                await replay.Content.ReadAsStringAsync());
        }

        using (var conflict = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/organizations/{LocalOrg}/databases/queries",
                   new
                   {
                       name = "Different",
                       connectionId,
                       sqlText = "SELECT id, name FROM items WHERE id = :id",
                       parameters = queryBody.parameters,
                       columns = queryBody.columns,
                       allowedUses = queryBody.allowedUses,
                   },
                   "query-create-1"))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Contains("database.idempotency_conflict", await conflict.Content.ReadAsStringAsync());
        }

        using (var stalePublish = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/organizations/{LocalOrg}/databases/queries/{queryId}/versions/1/publish",
                   new { },
                   "query-publish-stale",
                   ifMatch: "\"stale-v999\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stalePublish.StatusCode);
        }

        using (var published = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/organizations/{LocalOrg}/databases/queries/{queryId}/versions/1/publish",
                   new { },
                   "query-publish-1",
                   ifMatch: queryEtag))
        {
            Assert.Equal(HttpStatusCode.OK, published.StatusCode);
            using var json = JsonDocument.Parse(await published.Content.ReadAsStringAsync());
            Assert.Equal("published", json.RootElement.GetProperty("status").GetString());
            queryEtag = json.RootElement.GetProperty("etag").GetString()!;
            Assert.Equal(64, json.RootElement.GetProperty("descriptorHash").GetString()!.Length);
        }

        using (var editPublished = await SendAsync(
                   client,
                   HttpMethod.Put,
                   $"/api/organizations/{LocalOrg}/databases/queries/{queryId}/versions/1",
                   new
                   {
                       sqlText = "SELECT id, name FROM items WHERE id = :id",
                       parameters = queryBody.parameters,
                       columns = queryBody.columns,
                       allowedUses = queryBody.allowedUses,
                   },
                   "query-edit-published",
                   ifMatch: queryEtag))
        {
            Assert.Equal(HttpStatusCode.Conflict, editPublished.StatusCode);
        }

        using (var verify = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}/verify",
                   null,
                   "verify-1"))
        {
            var body = await verify.Content.ReadAsStringAsync();
            Assert.True(verify.StatusCode == HttpStatusCode.OK, body);
            using var json = JsonDocument.Parse(body);
            Assert.Equal(connectionId, json.RootElement.GetProperty("connectionId").GetString());
            Assert.Equal("verified", json.RootElement.GetProperty("outcome").GetString());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("errorCode").ValueKind);
            Assert.True(json.RootElement.GetProperty("durationMs").GetInt32() >= 0);
        }

        using (var verifiedConnection = await client.GetAsync(
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}"))
        {
            Assert.Equal(HttpStatusCode.OK, verifiedConnection.StatusCode);
            using var json = JsonDocument.Parse(await verifiedConnection.Content.ReadAsStringAsync());
            Assert.NotEqual(JsonValueKind.Null, json.RootElement.GetProperty("verifiedAt").ValueKind);
            connectionEtag = json.RootElement.GetProperty("etag").GetString()!;
        }

        using (var schema = await client.GetAsync(
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}/schema"))
        {
            var body = await schema.Content.ReadAsStringAsync();
            Assert.True(schema.StatusCode == HttpStatusCode.OK, body);
            using var json = JsonDocument.Parse(body);
            Assert.False(json.RootElement.GetProperty("truncated").GetBoolean());
            var relations = json.RootElement.GetProperty("relations");
            Assert.Equal(1, relations.GetArrayLength());
            Assert.Equal("main.items", relations[0].GetProperty("name").GetString());
            var columns = relations[0].GetProperty("columns");
            Assert.Equal(2, columns.GetArrayLength());
            Assert.Equal("id", columns[0].GetProperty("name").GetString());
            Assert.Equal("name", columns[1].GetProperty("name").GetString());
            Assert.DoesNotContain("secret", body);
        }

        using (var preview = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/organizations/{LocalOrg}/databases/queries/{queryId}/versions/1/test",
                   new { parameters = new { id = 7 }, rowLimit = 10 },
                   "preview-1"))
        {
            var body = await preview.Content.ReadAsStringAsync();
            Assert.True(preview.StatusCode == HttpStatusCode.OK, body);
            using var json = JsonDocument.Parse(body);
            Assert.False(json.RootElement.GetProperty("truncated").GetBoolean());
            Assert.Equal(1, json.RootElement.GetProperty("rowCount").GetInt32());
            var rows = json.RootElement.GetProperty("rows");
            Assert.Equal(1, rows.GetArrayLength());
            Assert.Equal(7, rows[0].GetProperty("id").GetInt32());
            Assert.Equal("Sample item", rows[0].GetProperty("name").GetString());
        }

        using (var tooManyRows = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/organizations/{LocalOrg}/databases/queries/{queryId}/versions/1/test",
                   new { parameters = new { id = 7 }, rowLimit = 101 },
                   "preview-too-many-rows"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, tooManyRows.StatusCode);
        }

        using (var audit = await client.GetAsync("/api/audit/events?category=databases&limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
            var auditText = await audit.Content.ReadAsStringAsync();
            Assert.Contains("database.connection.created", auditText);
            Assert.Contains("database.connection.verified", auditText);
            Assert.Contains("database.schema.discovered", auditText);
            Assert.Contains("database.query.version.published", auditText);
            Assert.Contains("database.query.executed", auditText);
            Assert.DoesNotContain("SELECT id, name", auditText);
            Assert.DoesNotContain("sample.db", auditText);
            Assert.DoesNotContain("Sample item", auditText);
            Assert.DoesNotContain("values", auditText);
        }

        using (var query = await client.GetAsync(
                   $"/api/organizations/{LocalOrg}/databases/queries/{queryId}"))
        {
            Assert.Equal(HttpStatusCode.OK, query.StatusCode);
            using var json = JsonDocument.Parse(await query.Content.ReadAsStringAsync());
            Assert.Equal("published", json.RootElement
                .GetProperty("versions")[0]
                .GetProperty("status").GetString());
        }

        using (var deleted = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}",
                   null,
                   "conn-delete-blocked",
                   ifMatch: connectionEtag))
        {
            Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
        }
    }

    [Fact]
    public async Task Network_secret_lifecycle_is_vault_backed_and_fails_closed()
    {
        using var temp = new TempDirectory();
        var vaultStore = new FakeDatabaseVaultStore();
        using var runtime = new HttpClient(
            new FakeDatabaseVaultHandler(vaultStore),
            disposeHandler: false);
        var policy = Policy(Path.Combine(temp.Path, "unused-root"));
        await using var server = await StartAsync(
            temp.Path, policy, runtime, adminToken: RuntimeToken);
        using var client = server.CreateClient();

        using (var created = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/organizations/{LocalOrg}/databases/connections",
                   new
                   {
                       name = "Analytics",
                       engine = "postgresql",
                       config = new
                       {
                           host = "1.1.1.1",
                           port = 5432,
                           database = "analytics",
                           username = "reader",
                           tlsServerName = "db.example.com",
                           allowedSchemas = new[] { "public" },
                           allowedRelations = new[] { "public.items" },
                       },
                   },
                   "net-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var createdText = await created.Content.ReadAsStringAsync();
            Assert.Contains("\"secretReferenceSet\":true", createdText);
            Assert.DoesNotContain("vault://", createdText);
        }

        string connectionId;
        string etag;
        using (var list = await client.GetAsync(
                   $"/api/organizations/{LocalOrg}/databases/connections"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            var item = json.RootElement.GetProperty("items")[0];
            connectionId = item.GetProperty("connectionId").GetString()!;
            etag = item.GetProperty("etag").GetString()!;
        }

        using (var status = await client.GetAsync(
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}/secret"))
        {
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            using var json = JsonDocument.Parse(await status.Content.ReadAsStringAsync());
            Assert.False(json.RootElement.GetProperty("secretSet").GetBoolean());
        }

        using (var setSecret = await SendAsync(
                   client,
                   HttpMethod.Put,
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}/secret",
                   new { secret = SecretOne },
                   "net-secret-set",
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, setSecret.StatusCode);
            var body = await setSecret.Content.ReadAsStringAsync();
            Assert.Contains("\"secretSet\":true", body);
            Assert.DoesNotContain(SecretOne, body);
            etag = setSecret.Headers.ETag!.Tag;
        }

        Assert.Equal(SecretOne, vaultStore.Secrets[$"org_local/{connectionId}"]);
        using (var db = new SqliteConnection($"Data Source={Path.Combine(temp.Path, "databases.db")}"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT config_json, secret_reference FROM database_connections WHERE connection_id = $id;";
            command.Parameters.AddWithValue("$id", connectionId);
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.DoesNotContain(SecretOne, reader.GetString(0));
            Assert.Equal("vault://databases/org_local/" + connectionId, reader.GetString(1));
        }

        using (var rotate = await SendAsync(
                   client,
                   HttpMethod.Put,
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}/secret",
                   new { secret = SecretTwo },
                   "net-secret-rotate",
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, rotate.StatusCode);
            var body = await rotate.Content.ReadAsStringAsync();
            Assert.DoesNotContain(SecretTwo, body);
            etag = rotate.Headers.ETag!.Tag;
        }

        Assert.Equal(SecretTwo, vaultStore.Secrets[$"org_local/{connectionId}"]);

        vaultStore.Unavailable = true;
        using (var unavailable = await SendAsync(
                   client,
                   HttpMethod.Put,
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}/secret",
                   new { secret = "third-secret-value" },
                   "net-secret-unavailable",
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
            Assert.Contains("database.vault_unavailable", await unavailable.Content.ReadAsStringAsync());
        }

        using (var still = await client.GetAsync(
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}"))
        {
            Assert.Equal(HttpStatusCode.OK, still.StatusCode);
            using var json = JsonDocument.Parse(await still.Content.ReadAsStringAsync());
            Assert.Equal(etag, json.RootElement.GetProperty("etag").GetString());
        }

        Assert.Equal(SecretTwo, vaultStore.Secrets[$"org_local/{connectionId}"]);
        vaultStore.Unavailable = false;

        using (var removed = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}/secret",
                   null,
                   "net-secret-remove",
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
            var body = await removed.Content.ReadAsStringAsync();
            Assert.Contains("\"secretSet\":false", body);
            Assert.Contains("\"removed\":true", body);
            etag = removed.Headers.ETag!.Tag;
        }

        Assert.False(vaultStore.Secrets.ContainsKey($"org_local/{connectionId}"));

        using (var deleteConnection = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}",
                   null,
                   "net-connection-delete",
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleteConnection.StatusCode);
        }

        using (var missing = await client.GetAsync(
                   $"/api/organizations/{LocalOrg}/databases/connections/{connectionId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        using (var credentialsAudit = await client.GetAsync(
                   "/api/audit/events?category=credentials&limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, credentialsAudit.StatusCode);
            var auditText = await credentialsAudit.Content.ReadAsStringAsync();
            Assert.Contains("database.connection.secret.updated", auditText);
            Assert.DoesNotContain(SecretOne, auditText);
            Assert.DoesNotContain(SecretTwo, auditText);
        }
    }

    [Fact]
    public async Task Full_backup_restores_databases_disabled_and_old_archive_gets_empty_store()
    {
        using var temp = new TempDirectory();
        var passphraseFile = WritePassphraseFile(temp.Path);
        var policy = new BackupPolicy { PassphraseFile = passphraseFile };

        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        CreateMinimalAppDb(data);
        var store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(data, "databases.db"));
        var connection = store.CreateConnection(new DatabaseConnectionRecord(
            "org_local",
            "dbc_backup",
            "Backup network",
            DatabaseEngines.PostgreSql,
            DatabaseConnectionStatuses.Active,
            "{\"engine\":\"postgresql\",\"host\":\"1.1.1.1\",\"port\":5432,\"database\":\"analytics\",\"username\":\"reader\",\"tlsServerName\":null,\"allowedSchemas\":[\"public\"],\"allowedRelations\":[\"public.items\"]}",
            DatabaseSecretReferences.For("org_local", "dbc_backup"),
            1,
            null,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null));
        Assert.Equal(DatabaseConnectionStatuses.Active, connection.Status);

        var service = new FullInstanceBackupService(data, policy);
        var backup = await service.CreateAsync();
        var archive = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var restored = Path.Combine(temp.Path, "restored");
        var result = FullInstanceBackupService.Restore(archive, restored, passphraseFile, policy);
        Assert.True(result.FilesRestored > 0);

        var restoredStore = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(restored, "databases.db"));
        var restoredConnection = restoredStore.GetConnection("org_local", "dbc_backup");
        Assert.NotNull(restoredConnection);
        Assert.Equal(DatabaseConnectionStatuses.Disabled, restoredConnection!.Status);
        Assert.Null(restoredConnection.VerifiedAt);

        var oldData = Path.Combine(temp.Path, "old-data");
        Directory.CreateDirectory(oldData);
        CreateMinimalAppDb(oldData);
        var oldService = new FullInstanceBackupService(oldData, policy);
        var oldBackup = await oldService.CreateAsync();
        var oldArchive = Path.Combine(
            oldService.DestinationDirectory,
            oldBackup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var oldRestored = Path.Combine(temp.Path, "old-restored");
        FullInstanceBackupService.Restore(oldArchive, oldRestored, passphraseFile, policy);
        Assert.True(File.Exists(Path.Combine(oldRestored, "databases.db")));
        var emptyStore = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(oldRestored, "databases.db"));
        Assert.Empty(emptyStore.ListAllConnections());
        Assert.NotEmpty(emptyStore.AppliedMigrations());
    }

    [Fact]
    public async Task Partial_host_backup_excludes_databases_metadata()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        foreach (var name in new[] { "runs.db", "app.db", "operations.db" })
        {
            using var connection = new SqliteConnection($"Data Source={Path.Combine(data, name)}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE marker (id INTEGER);";
            command.ExecuteNonQuery();
        }

        var store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(data, "databases.db"));
        store.CreateConnection(ConnectionForPolicy());
        var backupService = new HostBackupService(data);
        var backup = await backupService.CreateAsync();
        var archive = Path.Combine(
            temp.Path, "data", "backups", backup.BackupId + ".zip");
        if (!File.Exists(archive))
        {
            archive = Directory.EnumerateFiles(Path.Combine(data, "backups"), "*.zip").Single();
        }

        using var zip = ZipFile.OpenRead(archive);
        Assert.DoesNotContain(zip.Entries, entry =>
            string.Equals(entry.FullName, "databases.db", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Reset_owner_purges_database_metadata()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        var store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(data, "databases.db"));
        store.CreateConnection(ConnectionForPolicy());
        using var output = new StringWriter();
        var code = await WebCommand.ResetOwnerAsync(
            new WebCommandOptions
            {
                Host = "127.0.0.1",
                DataDirectory = data,
                ResetOwner = true,
            },
            output,
            outputRedirected: false);
        Assert.Equal(0, code);
        Assert.Empty(PersistenceTestSupport.CreateDatabasesStore(Path.Combine(data, "databases.db")).ListAllConnections());
    }

    [Fact]
    public async Task Organization_removal_vault_failure_preserves_all_module_rows()
    {
        using var temp = new TempDirectory();
        var vaultStore = new FakeDatabaseVaultStore();
        using var runtime = new HttpClient(
            new FakeDatabaseVaultHandler(vaultStore),
            disposeHandler: false);
        var policy = Policy(Path.Combine(temp.Path, "unused-root"));
        await using var server = await StartAsync(
            temp.Path, policy, runtime, adminToken: RuntimeToken);
        using var client = server.CreateClient();

        string organizationId;
        using (var createdOrg = await client.PostAsJsonAsync(
                   "/api/organizations",
                   new { name = "Database removal organization" }))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            using var json = JsonDocument.Parse(await createdOrg.Content.ReadAsStringAsync());
            organizationId = json.RootElement.GetProperty("organizationId").GetString()!;
        }

        string subscriptionId;
        using (var subscription = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/webhooks/subscriptions",
                   new
                   {
                       name = "Removal preservation hook",
                       targetUrl = "https://93.184.216.34/hook",
                       eventTypes = new[] { "run.succeeded" },
                   },
                   "removal-webhook-create"))
        {
            Assert.Equal(HttpStatusCode.Created, subscription.StatusCode);
            using var json = JsonDocument.Parse(await subscription.Content.ReadAsStringAsync());
            subscriptionId = json.RootElement.GetProperty("subscriptionId").GetString()!;
        }

        string connectionId;
        string etag;
        using (var created = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/organizations/{organizationId}/databases/connections",
                   new
                   {
                       name = "Removal analytics",
                       engine = "postgresql",
                       config = new
                       {
                           host = "1.1.1.1",
                           port = 5432,
                           database = "analytics",
                           username = "reader",
                           tlsServerName = "db.example.com",
                           allowedSchemas = new[] { "public" },
                           allowedRelations = new[] { "public.items" },
                       },
                   },
                   "removal-db-create"))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            connectionId = json.RootElement.GetProperty("connectionId").GetString()!;
            etag = json.RootElement.GetProperty("etag").GetString()!;
        }

        using (var secret = await SendAsync(
                   client,
                   HttpMethod.Put,
                   $"/api/organizations/{organizationId}/databases/connections/{connectionId}/secret",
                   new { secret = SecretOne },
                   "removal-db-secret",
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, secret.StatusCode);
        }

        using (var webhookSecret = await SendAsync(
                   client,
                   HttpMethod.Put,
                   $"/api/webhooks/subscriptions/{subscriptionId}/secret",
                   new { secret = SecretTwo },
                   "removal-webhook-secret"))
        {
            Assert.Equal(HttpStatusCode.OK, webhookSecret.StatusCode);
        }

        var vaultKey = $"{organizationId}/{connectionId}";
        var webhookVaultKey = $"subscriptions/{organizationId}/{subscriptionId}";
        Assert.Equal(SecretOne, vaultStore.Secrets[vaultKey]);
        Assert.Equal(SecretTwo, vaultStore.Secrets[webhookVaultKey]);
        vaultStore.Unavailable = true;
        using (var failed = await client.PostAsync(
                   $"/api/organizations/{organizationId}/remove",
                   content: null))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
            Assert.Contains("database secrets", await failed.Content.ReadAsStringAsync());
        }

        Assert.Equal(SecretOne, vaultStore.Secrets[vaultKey]);
        Assert.Equal(SecretTwo, vaultStore.Secrets[webhookVaultKey]);
        Assert.Equal(
            HttpStatusCode.OK,
            (await client.GetAsync(
                $"/api/organizations/{organizationId}/databases/connections/{connectionId}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await client.GetAsync($"/api/webhooks/subscriptions/{subscriptionId}")).StatusCode);

        vaultStore.Unavailable = false;
        using (var removed = await client.PostAsync(
                   $"/api/organizations/{organizationId}/remove",
                   content: null))
        {
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        }

        Assert.False(vaultStore.Secrets.ContainsKey(vaultKey));
        Assert.False(vaultStore.Secrets.ContainsKey(webhookVaultKey));
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(
                $"/api/organizations/{organizationId}/databases/connections/{connectionId}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/webhooks/subscriptions/{subscriptionId}")).StatusCode);
    }

    [Fact]
    public async Task Reset_owner_refuses_when_database_vault_is_unavailable()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        var store = PersistenceTestSupport.CreateDatabasesStore(Path.Combine(data, "databases.db"));
        store.CreateConnection(new DatabaseConnectionRecord(
            LocalOrg,
            "dbc_reset",
            "Reset analytics",
            DatabaseEngines.PostgreSql,
            DatabaseConnectionStatuses.Active,
            "{\"engine\":\"postgresql\",\"host\":\"1.1.1.1\",\"port\":5432,\"database\":\"analytics\",\"username\":\"reader\",\"tlsServerName\":null,\"allowedSchemas\":[\"public\"],\"allowedRelations\":[\"public.items\"]}",
            DatabaseSecretReferences.For(LocalOrg, "dbc_reset"),
            1,
            null,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null));
        var vaultStore = new FakeDatabaseVaultStore();
        var vaultKey = $"{LocalOrg}/dbc_reset";
        vaultStore.Secrets[vaultKey] = SecretOne;
        vaultStore.Unavailable = true;
        using var runtime = new HttpClient(
            new FakeDatabaseVaultHandler(vaultStore),
            disposeHandler: false);
        using var output = new StringWriter();
        await Assert.ThrowsAsync<InvalidOperationException>(() => WebCommand.ResetOwnerAsync(
            new WebCommandOptions
            {
                Host = "127.0.0.1",
                DataDirectory = data,
                ResetOwner = true,
                AdminBearerToken = RuntimeToken,
                RuntimeHttpClient = runtime,
            },
            output,
            outputRedirected: false));
        Assert.NotNull(PersistenceTestSupport.CreateDatabasesStore(Path.Combine(data, "databases.db"))
            .GetConnection(LocalOrg, "dbc_reset"));
        Assert.Equal(SecretOne, vaultStore.Secrets[vaultKey]);

        vaultStore.Unavailable = false;
        using var retryRuntime = new HttpClient(
            new FakeDatabaseVaultHandler(vaultStore),
            disposeHandler: false);
        using var retryOutput = new StringWriter();
        var code = await WebCommand.ResetOwnerAsync(
            new WebCommandOptions
            {
                Host = "127.0.0.1",
                DataDirectory = data,
                ResetOwner = true,
                AdminBearerToken = RuntimeToken,
                RuntimeHttpClient = retryRuntime,
            },
            retryOutput,
            outputRedirected: false);
        Assert.Equal(0, code);
        Assert.Empty(PersistenceTestSupport.CreateDatabasesStore(Path.Combine(data, "databases.db")).ListAllConnections());
        Assert.False(vaultStore.Secrets.ContainsKey(vaultKey));
    }

    [Fact]
    public async Task Network_database_routes_are_human_only_and_hide_other_organization_ids()
    {
        using var temp = new TempDirectory();
        await SetupOwnerAsync(temp.Path);
        await using var server = await StartNetworkAsync(temp.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string serviceToken;
        using (var identity = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{LocalOrg}/service-identities",
                   new
                   {
                       name = "Database administrator service",
                       roles = new[] { RbacRoles.Administrator },
                       scopes = new[] { "read", "run" },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, identity.StatusCode);
            using var json = JsonDocument.Parse(await identity.Content.ReadAsStringAsync());
            serviceToken = json.RootElement.GetProperty("token").GetString()!;
        }

        using var service = Client(server);
        service.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", serviceToken);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await service.GetAsync($"/api/organizations/{LocalOrg}/databases/connections")).StatusCode);

        using (var viewerCreate = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{LocalOrg}/users",
                   new
                   {
                       displayName = "Database viewer",
                       loginName = "dbviewer",
                       password = "database-viewer-pass-12345",
                       roles = new[] { RbacRoles.Viewer },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, viewerCreate.StatusCode);
        }

        using var viewer = Client(server);
        await LoginAsync(viewer, "dbviewer", "database-viewer-pass-12345");
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await viewer.GetAsync($"/api/organizations/{LocalOrg}/databases/connections")).StatusCode);

        using (var managerCreate = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   $"/api/organizations/{LocalOrg}/users",
                   new
                   {
                       displayName = "Database manager",
                       loginName = "dbmanager",
                       password = "database-manager-pass-12345",
                       roles = new[] { RbacRoles.Manager },
                   },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, managerCreate.StatusCode);
        }

        using var manager = Client(server);
        await LoginAsync(manager, "dbmanager", "database-manager-pass-12345");
        Assert.Equal(
            HttpStatusCode.OK,
            (await manager.GetAsync($"/api/organizations/{LocalOrg}/databases/connections")).StatusCode);

        string otherOrganizationId;
        using (var createdOrg = await SendNetworkAsync(
                   owner,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Other database organization" },
                   csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            using var json = JsonDocument.Parse(await createdOrg.Content.ReadAsStringAsync());
            otherOrganizationId = json.RootElement.GetProperty("organizationId").GetString()!;
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await manager.GetAsync(
                $"/api/organizations/{otherOrganizationId}/databases/connections")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync(
                $"/api/organizations/{otherOrganizationId}/databases/connections")).StatusCode);
    }

    private static DatabaseHostPolicy Policy(string root) =>
        new(
            [new DatabaseSqliteTarget("target_local", LocalOrg, root)],
            [new DatabaseNetworkTarget(
                DatabaseEngines.PostgreSql,
                "1.1.1.1",
                5432,
                ["1.1.1.1"],
                AllowPrivateNetwork: false,
                [])]);

    private static DatabaseConnectionRecord ConnectionForPolicy() =>
        new(
            LocalOrg,
            "dbc_partial",
            "Partial",
            DatabaseEngines.Sqlite,
            DatabaseConnectionStatuses.Active,
            "{\"engine\":\"sqlite\",\"targetId\":\"target_local\",\"file\":\"sample.db\",\"allowedTables\":[\"main.items\"]}",
            null,
            1,
            null,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null);

    private static void CreateMinimalAppDb(string data)
    {
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(data, "app.db")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE organizations (
                organization_id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                description TEXT NULL,
                owner_user_id TEXT NOT NULL,
                status TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            INSERT INTO organizations
                (organization_id, name, description, owner_user_id, status, created_at, updated_at)
            VALUES
                ('org_local', 'Local', NULL, 'user_local', 'active', '2026-12-27T00:00:00Z', '2026-12-27T00:00:00Z');
            """;
        command.ExecuteNonQuery();
    }

    private static Task<WebServerHandle> StartAsync(
        string data,
        DatabaseHostPolicy policy,
        HttpClient? runtime = null,
        string? adminToken = null) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            AdminBearerToken = adminToken,
            RuntimeHttpClient = runtime,
            DatabasePolicy = policy,
        });

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string idempotencyKey,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAsyncWithoutIdempotencyKeyConflict(
        HttpClient client,
        object body,
        string idempotencyKey) =>
        await SendAsync(client, HttpMethod.Post, $"/api/organizations/{LocalOrg}/databases/queries", body, idempotencyKey);

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<WebServerHandle> StartNetworkAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static async Task<HttpResponseMessage> SendNetworkAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, relative);
    }

    private sealed class FakeDatabaseVaultStore
    {
        public ConcurrentDictionary<string, string> Secrets { get; } =
            new(StringComparer.Ordinal);

        public volatile bool Unavailable;
    }

    private sealed class FakeDatabaseVaultHandler : HttpMessageHandler
    {
        private const string Prefix = "/v1/admin/databases/connections/";
        private readonly FakeDatabaseVaultStore _store;

        public FakeDatabaseVaultHandler(FakeDatabaseVaultStore store) => _store = store;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Scheme != "Bearer"
                || request.Headers.Authorization?.Parameter != RuntimeToken)
            {
                return Json(HttpStatusCode.Forbidden, new { error = new { message = "forbidden" } });
            }

            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (path.StartsWith("/v1/admin/webhooks/", StringComparison.Ordinal))
            {
                var webhookParts = path["/v1/admin/webhooks/".Length..]
                    .Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (webhookParts.Length != 4 || webhookParts[3] != "secret")
                {
                    return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
                }

                var webhookKey = $"{webhookParts[0]}/{webhookParts[1]}/{webhookParts[2]}";
                if (request.Method == HttpMethod.Put && request.Content is not null)
                {
                    using var webhookDocument = JsonDocument.Parse(
                        await request.Content.ReadAsStringAsync(cancellationToken));
                    if (webhookDocument.RootElement.TryGetProperty("secret", out var webhookSecretElement))
                    {
                        if (webhookSecretElement.ValueKind == JsonValueKind.Null)
                        {
                            _store.Secrets.TryRemove(webhookKey, out _);
                        }
                        else if (webhookSecretElement.ValueKind == JsonValueKind.String)
                        {
                            _store.Secrets[webhookKey] = webhookSecretElement.GetString()!;
                        }
                    }
                }

                return Json(HttpStatusCode.OK, new
                {
                    secret_set = _store.Secrets.ContainsKey(webhookKey),
                    removed = request.Method != HttpMethod.Get,
                    restart_required = false,
                    warning = (string?)null,
                });
            }

            if (_store.Unavailable)
            {
                return Json(HttpStatusCode.ServiceUnavailable, new
                {
                    error = new { code = "secret_vault_unavailable", message = "unavailable" },
                });
            }

            if (!path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
            }

            var parts = path[Prefix.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is not (3 or 4)
                || parts[2] != "secret"
                || (parts.Length == 4 && parts[3] != "resolve"))
            {
                return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
            }

            var key = $"{parts[0]}/{parts[1]}";
            var resolve = parts.Length == 4;
            if (resolve)
            {
                if (request.Method != HttpMethod.Post)
                {
                    return Json(HttpStatusCode.MethodNotAllowed, new { error = new { message = "method" } });
                }

                if (!_store.Secrets.TryGetValue(key, out var value))
                {
                    return Json(HttpStatusCode.NotFound, new
                    {
                        error = new { code = "connection_secret_missing", message = "missing" },
                    });
                }

                return Json(HttpStatusCode.OK, new { secret = value });
            }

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
            if (!document.RootElement.TryGetProperty("secret", out var secretElement))
            {
                return Json(HttpStatusCode.UnprocessableEntity, new { error = new { message = "body" } });
            }

            var removed = false;
            if (secretElement.ValueKind == JsonValueKind.Null)
            {
                removed = _store.Secrets.TryRemove(key, out _);
            }
            else if (secretElement.ValueKind == JsonValueKind.String)
            {
                _store.Secrets[key] = secretElement.GetString()!;
            }
            else
            {
                return Json(HttpStatusCode.UnprocessableEntity, new { error = new { message = "body" } });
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
                Content = new StringContent(
                    JsonSerializer.Serialize(body),
                    Encoding.UTF8,
                    "application/json"),
            };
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

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-databases-api-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
