using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Webhooks;

/// <summary>
/// The only writer of webhooks.db. Every subscription, inbound endpoint and
/// idempotency row carries an organization scope. The module never opens
/// another module database and stores only vault:// secret references.
/// </summary>
public sealed partial class WebhookStore
{
    private sealed record Migration(int Version, string Name, string Sql);

    private const string SubscriptionColumns =
        "organization_id, subscription_id, name, project_id, target_url, "
        + "event_types_json, schema_version, secret_reference, status, version, "
        + "secret_updated_at, created_at, updated_at, deleted_at";

    private const string EndpointColumns =
        "organization_id, endpoint_id, name, project_id, workflow_id, "
        + "workflow_version, service_identity_id, input_mapping_json, "
        + "secret_reference, status, max_body_bytes, rate_limit_per_minute, "
        + "replay_window_seconds, version, secret_updated_at, created_at, "
        + "updated_at, deleted_at";

    private static readonly string[] OrganizationTables =
    [
        "webhook_idempotency_keys",
        "webhook_delivery_exceptions",
        "webhook_deliveries",
        "webhook_events",
        "webhook_event_cursors",
        "webhook_inbound_triggers",
        "webhook_inbound_receipts",
        "webhook_inbound_endpoints",
        "webhook_subscriptions",
    ];

    private readonly string _connectionString;
    private readonly object _gate = new();

    public WebhookStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = false,
        }.ToString();
        Initialize();
    }

    public string DatabasePath { get; }

    public int SchemaVersion => Migrations[^1].Version;

    /// <summary>
    /// Runs ordered, additive SQLite migrations. Each version is recorded once,
    /// so repeated startup is idempotent and leaves existing data intact.
    /// </summary>
    public void Initialize()
    {
        lock (_gate)
        {
            using var connection = Open();
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA journal_mode = WAL;";
                pragma.ExecuteNonQuery();
            }

            using var transaction = connection.BeginTransaction(deferred: false);
            using (var create = connection.CreateCommand())
            {
                create.Transaction = transaction;
                create.CommandText = """
                    CREATE TABLE IF NOT EXISTS schema_migrations (
                        version INTEGER PRIMARY KEY,
                        name TEXT NOT NULL,
                        applied_at TEXT NOT NULL
                    );
                    """;
                create.ExecuteNonQuery();
            }

            var applied = AppliedVersions(connection, transaction);
            foreach (var migration in Migrations)
            {
                if (applied.Contains(migration.Version))
                {
                    continue;
                }

                using (var migrate = connection.CreateCommand())
                {
                    migrate.Transaction = transaction;
                    migrate.CommandText = migration.Sql;
                    migrate.ExecuteNonQuery();
                }

                using var record = connection.CreateCommand();
                record.Transaction = transaction;
                record.CommandText = """
                    INSERT INTO schema_migrations (version, name, applied_at)
                    VALUES ($version, $name, $applied);
                    """;
                Add(record, "$version", migration.Version);
                Add(record, "$name", migration.Name);
                Add(record, "$applied", Timestamp(DateTimeOffset.UtcNow));
                record.ExecuteNonQuery();
            }

            transaction.Commit();
            RestrictFile(DatabasePath);
        }
    }

    public IReadOnlyList<WebhookMigrationRecord> AppliedMigrations()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT version, name, applied_at
                FROM schema_migrations
                ORDER BY version;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<WebhookMigrationRecord>();
            while (reader.Read())
            {
                rows.Add(new WebhookMigrationRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    ParseTimestamp(reader.GetString(2))));
            }

            return rows;
        }
    }

    private static WebhookSubscriptionRecord? ReadSubscription(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string subscriptionId,
        bool includeDeleted)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {SubscriptionColumns}
            FROM webhook_subscriptions
            WHERE organization_id = $organization AND subscription_id = $subscription
            ORDER BY CASE WHEN status = 'deleted' THEN 1 ELSE 0 END;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$subscription", subscriptionId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var record = MapSubscription(reader);
        if (record.Status == WebhookSubscriptionStatuses.Deleted && !includeDeleted)
        {
            return null;
        }

        return record;
    }

    private static WebhookInboundEndpointRecord? ReadEndpoint(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string endpointId,
        bool includeDeleted)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {EndpointColumns}
            FROM webhook_inbound_endpoints
            WHERE organization_id = $organization AND endpoint_id = $endpoint;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$endpoint", endpointId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var record = MapEndpoint(reader);
        if (record.Status == WebhookInboundEndpointStatuses.Deleted && !includeDeleted)
        {
            return null;
        }

        return record;
    }

    private static WebhookSubscriptionRecord MapSubscription(SqliteDataReader reader)
    {
        var eventTypes = JsonSerializer.Deserialize<string[]>(reader.GetString(5)) ?? [];
        return new WebhookSubscriptionRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4),
            eventTypes,
            reader.GetInt32(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetInt32(9),
            reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)),
            ParseTimestamp(reader.GetString(12)),
            reader.IsDBNull(13) ? null : ParseTimestamp(reader.GetString(13)));
    }

    private static WebhookInboundEndpointRecord MapEndpoint(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            reader.GetInt32(10),
            reader.GetInt32(11),
            reader.GetInt32(12),
            reader.GetInt32(13),
            reader.IsDBNull(14) ? null : ParseTimestamp(reader.GetString(14)),
            ParseTimestamp(reader.GetString(15)),
            ParseTimestamp(reader.GetString(16)),
            reader.IsDBNull(17) ? null : ParseTimestamp(reader.GetString(17)));

    private static void AddSubscriptionParameters(
        SqliteCommand command,
        WebhookSubscriptionRecord record)
    {
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$subscription", record.SubscriptionId);
        Add(command, "$name", record.Name);
        Add(command, "$project", record.ProjectId);
        Add(command, "$target", record.TargetUrl);
        Add(command, "$events", JsonSerializer.Serialize(record.EventTypes));
        Add(command, "$schema", record.SchemaVersion);
        Add(command, "$secret", record.SecretReference);
        Add(command, "$status", record.Status);
        Add(command, "$version", record.Version);
        Add(
            command,
            "$secretUpdatedAt",
            record.SecretUpdatedAt is null ? null : Timestamp(record.SecretUpdatedAt.Value));
        Add(command, "$createdAt", Timestamp(record.CreatedAt));
        Add(command, "$updatedAt", Timestamp(record.UpdatedAt));
        Add(
            command,
            "$deletedAt",
            record.DeletedAt is null ? null : Timestamp(record.DeletedAt.Value));
    }

    private static void AddEndpointParameters(
        SqliteCommand command,
        WebhookInboundEndpointRecord record)
    {
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$endpoint", record.EndpointId);
        Add(command, "$name", record.Name);
        Add(command, "$project", record.ProjectId);
        Add(command, "$workflow", record.WorkflowId);
        Add(command, "$workflowVersion", record.WorkflowVersion);
        Add(command, "$service", record.ServiceIdentityId);
        Add(command, "$mapping", record.InputMappingJson);
        Add(command, "$secret", record.SecretReference);
        Add(command, "$status", record.Status);
        Add(command, "$maxBody", record.MaxBodyBytes);
        Add(command, "$rate", record.RateLimitPerMinute);
        Add(command, "$replay", record.ReplayWindowSeconds);
        Add(command, "$version", record.Version);
        Add(
            command,
            "$secretUpdatedAt",
            record.SecretUpdatedAt is null ? null : Timestamp(record.SecretUpdatedAt.Value));
        Add(command, "$createdAt", Timestamp(record.CreatedAt));
        Add(command, "$updatedAt", Timestamp(record.UpdatedAt));
        Add(
            command,
            "$deletedAt",
            record.DeletedAt is null ? null : Timestamp(record.DeletedAt.Value));
    }

    private static string? OptionalProjectId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return WebhookValidation.RequireSafeId(value, "projectId");
    }

    private static string NormalizeTargetUrl(string? value)
    {
        WebhookValidation.ValidateTargetUrl(value);
        return value!.Trim();
    }

    private static string ValidateStoredMapping(string? mappingJson)
    {
        if (string.IsNullOrWhiteSpace(mappingJson))
        {
            throw new WebhookValidationException("inputMapping is required.");
        }

        var bytes = Encoding.UTF8.GetByteCount(mappingJson);
        if (bytes > WebhookLimits.MaxMappingBytes)
        {
            throw new WebhookValidationException(
                $"inputMapping must be at most {WebhookLimits.MaxMappingBytes} UTF-8 bytes.");
        }

        try
        {
            using var document = JsonDocument.Parse(mappingJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || document.RootElement.EnumerateObject().Count() != 1
                || !document.RootElement.TryGetProperty("inputs", out var inputs)
                || inputs.ValueKind != JsonValueKind.Object)
            {
                throw new WebhookValidationException(
                    "inputMapping must contain only the 'inputs' object.");
            }
        }
        catch (JsonException)
        {
            throw new WebhookValidationException("inputMapping must be valid JSON.");
        }

        return mappingJson;
    }

    private static string NormalizeManageableStatus(string? value)
    {
        var status = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (status is not (WebhookSubscriptionStatuses.Active
            or WebhookSubscriptionStatuses.Disabled))
        {
            throw new WebhookValidationException("status must be active or disabled.");
        }

        return status;
    }

    private static HashSet<int> AppliedVersions(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT version FROM schema_migrations;";
        using var reader = command.ExecuteReader();
        var versions = new HashSet<int>();
        while (reader.Read())
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static string RequireOrganization(string? value) =>
        WebhookValidation.RequireSafeId(value, "organizationId");

    private static string RequireId(string? value, string parameter)
    {
        if (!WebhookSecretReferences.IsSafeId(value))
        {
            throw new WebhookValidationException(
                $"{parameter} must be a bounded safe identifier.");
        }

        return value!;
    }

    private static string RequireIdempotencyKey(string? value)
    {
        var key = RequireId(value, "idempotencyKey");
        if (key.Length > WebhookLimits.MaxIdempotencyKeyLength)
        {
            throw new WebhookValidationException(
                $"idempotencyKey must be at most {WebhookLimits.MaxIdempotencyKeyLength} characters.");
        }

        return key;
    }

    private static void Add(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static bool IsUniqueViolation(SqliteException exception) =>
        exception.SqliteErrorCode == 19;

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
