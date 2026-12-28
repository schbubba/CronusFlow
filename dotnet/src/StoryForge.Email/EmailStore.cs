using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

/// <summary>
/// The only writer of email.db. It owns connection metadata, explicit project
/// grants and durable idempotency records. It never stores secret values,
/// plaintext OAuth tokens, drafts or message content.
/// </summary>
public sealed partial class EmailStore
{
    private const string ConnectionColumns =
        "organization_id, connection_id, name, provider_kind, status, config_json, "
        + "secret_reference, granted_scopes_json, capabilities_json, account_label, "
        + "version, verified_at, last_verified_at, last_error_code, created_at, "
        + "updated_at, revoked_at";

    private const string GrantColumns =
        "organization_id, grant_id, connection_id, project_id, operations_json, "
        + "status, version, created_at, updated_at, revoked_at";

    private static readonly string[] OrganizationTables =
    [
        "email_trigger_jobs",
        "email_inbound_receipts",
        "email_inbound_cursors",
        "email_inbound_bindings",
        "email_send_exceptions",
        "email_send_outbox",
        "email_draft_approvals",
        "email_draft_versions",
        "email_drafts",
        "email_idempotency",
        "email_connection_grants",
        "email_connections",
    ];

    private readonly string _connectionString;
    private readonly object _gate = new();

    public EmailStore(string databasePath)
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
            var knownVersions = Migrations.Select(migration => migration.Version).ToHashSet();
            var newerOrUnknown = applied.Where(version => !knownVersions.Contains(version))
                .Order()
                .ToArray();
            if (newerOrUnknown.Length > 0)
            {
                throw new EmailSchemaVersionException(
                    $"The email database schema version(s) {string.Join(", ", newerOrUnknown)} "
                    + $"are not supported; this host reads version {SchemaVersion}.");
            }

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

    public IReadOnlyList<EmailMigrationRecord> AppliedMigrations()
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
            var rows = new List<EmailMigrationRecord>();
            while (reader.Read())
            {
                rows.Add(new EmailMigrationRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    ParseTimestamp(reader.GetString(2))));
            }

            return rows;
        }
    }

    public EmailConnectionRecord CreateConnection(EmailConnectionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = RequireOrganization(record.OrganizationId);
        var connectionId = RequireId(record.ConnectionId, "connectionId");
        var name = EmailValidation.NormalizeName(record.Name);
        var providerKind = EmailValidation.ValidateProviderKind(record.ProviderKind);
        var configJson = CanonicalConfig(providerKind, record.ConfigJson);
        if (!EmailSecretReferences.IsValidForConnection(
                record.SecretReference, organizationId, connectionId))
        {
            throw new EmailValidationException(
                "secretReference must be the canonical vault://email reference for this connection.");
        }

        var status = record.Status?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!EmailConnectionStatuses.IsManageable(status))
        {
            throw new EmailValidationException("A new connection must start pending or disabled.");
        }

        if (record.VerifiedAt is not null || record.RevokedAt is not null)
        {
            throw new EmailValidationException("A new connection cannot be verified or revoked.");
        }

        var version = record.Version < 1 ? 1 : record.Version;
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var count = connection.CreateCommand())
            {
                count.Transaction = transaction;
                count.CommandText = """
                    SELECT COUNT(*) FROM email_connections
                    WHERE organization_id = $organization AND status <> 'revoked';
                    """;
                Add(count, "$organization", organizationId);
                if (Convert.ToInt32(count.ExecuteScalar()) >= EmailLimits.MaxConnectionsPerOrganization)
                {
                    throw new EmailValidationException(
                        $"An organization can have at most {EmailLimits.MaxConnectionsPerOrganization} non-revoked email connections.");
                }
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO email_connections (
                    organization_id, connection_id, name, provider_kind, status,
                    config_json, secret_reference, granted_scopes_json,
                    capabilities_json, account_label, version, verified_at,
                    last_verified_at, last_error_code, created_at, updated_at, revoked_at)
                VALUES (
                    $organization, $connection, $name, $provider, $status,
                    $config, $secretRef, $scopes, $capabilities, $account,
                    $version, NULL, NULL, $lastError, $createdAt, $updatedAt, NULL);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            Add(command, "$name", name);
            Add(command, "$provider", providerKind);
            Add(command, "$status", status);
            Add(command, "$config", configJson);
            Add(command, "$secretRef", record.SecretReference);
            Add(command, "$scopes", NormalizeJsonArray(record.GrantedScopesJson, "grantedScopes"));
            Add(command, "$capabilities", NormalizeJsonArray(record.CapabilitiesJson, "capabilities"));
            Add(command, "$account", NormalizeNullableText(record.AccountLabel, 200, "accountLabel"));
            Add(command, "$version", version);
            Add(command, "$lastError", NormalizeErrorCode(record.LastErrorCode));
            Add(command, "$createdAt", Timestamp(createdAt));
            Add(command, "$updatedAt", Timestamp(updatedAt));
            try
            {
                command.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new EmailConflictException($"An email connection named '{name}' already exists.");
            }

            transaction.Commit();
        }

        return record with
        {
            OrganizationId = organizationId,
            ConnectionId = connectionId,
            Name = name,
            ProviderKind = providerKind,
            Status = status,
            ConfigJson = configJson,
            GrantedScopesJson = NormalizeJsonArray(record.GrantedScopesJson, "grantedScopes"),
            CapabilitiesJson = NormalizeJsonArray(record.CapabilitiesJson, "capabilities"),
            AccountLabel = NormalizeNullableText(record.AccountLabel, 200, "accountLabel"),
            LastErrorCode = NormalizeErrorCode(record.LastErrorCode),
            Version = version,
            VerifiedAt = null,
            LastVerifiedAt = null,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            RevokedAt = null,
        };
    }

    public EmailConnectionRecord? GetConnection(string organizationId, string connectionId)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadConnection(connection, null, organizationId, connectionId);
        }
    }

    public IReadOnlyList<EmailConnectionRecord> ListConnections(string organizationId)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ConnectionColumns}
                FROM email_connections
                WHERE organization_id = $organization
                ORDER BY updated_at DESC, connection_id;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailConnectionRecord>();
            while (reader.Read())
            {
                rows.Add(MapConnection(reader));
            }

            return rows;
        }
    }

    public IReadOnlyList<EmailConnectionRecord> ListAllConnections()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ConnectionColumns}
                FROM email_connections
                ORDER BY organization_id, connection_id;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<EmailConnectionRecord>();
            while (reader.Read())
            {
                rows.Add(MapConnection(reader));
            }

            return rows;
        }
    }

    public EmailConnectionRecord UpdateConnection(
        string organizationId,
        string connectionId,
        EmailConnectionUpdate update,
        int expectedVersion,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadConnection(connection, transaction, organizationId, connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (current.Status == EmailConnectionStatuses.Revoked)
            {
                throw new EmailValidationException("A revoked email connection cannot be changed.");
            }

            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            var name = update.Name is null
                ? current.Name
                : EmailValidation.NormalizeName(update.Name);
            var status = update.Status is null
                ? current.Status
                : EmailValidation.ValidateConnectionStatus(update.Status);
            if (status == EmailConnectionStatuses.Revoked)
            {
                throw new EmailValidationException("Use the disconnect route to revoke a connection.");
            }

            if (status == EmailConnectionStatuses.Active && current.VerifiedAt is null)
            {
                throw new EmailValidationException(
                    "A connection cannot become active before explicit verification.");
            }

            var config = update.ConfigJson is null
                ? current.ConfigJson
                : CanonicalConfig(current.ProviderKind, update.ConfigJson);
            var clearVerification = update.ClearVerification
                || !string.Equals(config, current.ConfigJson, StringComparison.Ordinal)
                || (status != current.Status && status != EmailConnectionStatuses.Active);
            if (clearVerification && status == EmailConnectionStatuses.Active)
            {
                if (update.Status is not null)
                {
                    throw new EmailValidationException(
                        "A connection cannot become active before explicit verification.");
                }

                status = EmailConnectionStatuses.Pending;
            }

            var verifiedAt = clearVerification ? null : current.VerifiedAt;
            var lastVerifiedAt = clearVerification ? null : current.LastVerifiedAt;
            if (status == EmailConnectionStatuses.Active && verifiedAt is null)
            {
                throw new EmailValidationException(
                    "A connection cannot become active before explicit verification.");
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE email_connections
                SET name = $name,
                    status = $status,
                    config_json = $config,
                    granted_scopes_json = $scopes,
                    capabilities_json = $capabilities,
                    account_label = $account,
                    verified_at = $verifiedAt,
                    last_verified_at = $lastVerified,
                    last_error_code = $lastError,
                    version = version + 1,
                    updated_at = $updatedAt
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  AND version = $expected;
                """;
            Add(command, "$name", name);
            Add(command, "$status", status);
            Add(command, "$config", config);
            Add(command, "$scopes", update.GrantedScopesJson is null
                ? current.GrantedScopesJson
                : NormalizeJsonArray(update.GrantedScopesJson, "grantedScopes"));
            Add(command, "$capabilities", update.CapabilitiesJson is null
                ? current.CapabilitiesJson
                : NormalizeJsonArray(update.CapabilitiesJson, "capabilities"));
            Add(command, "$account", update.AccountLabel is null
                ? current.AccountLabel
                : NormalizeNullableText(update.AccountLabel, 200, "accountLabel"));
            Add(command, "$verifiedAt", verifiedAt is null ? null : Timestamp(verifiedAt.Value));
            Add(command, "$lastVerified", lastVerifiedAt is null ? null : Timestamp(lastVerifiedAt.Value));
            Add(command, "$lastError", update.LastErrorCode is null
                ? current.LastErrorCode
                : NormalizeErrorCode(update.LastErrorCode));
            Add(command, "$updatedAt", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            Add(command, "$expected", expectedVersion);
            try
            {
                if (command.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new EmailConflictException($"An email connection named '{name}' already exists.");
            }

            var updated = ReadConnection(connection, transaction, organizationId, connectionId)!;
            transaction.Commit();
            return updated;
        }
    }

    public EmailConnectionRecord MarkSecretChanged(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadConnection(connection, transaction, organizationId, connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (current.Status == EmailConnectionStatuses.Revoked)
            {
                throw new EmailValidationException("A revoked email connection cannot be changed.");
            }

            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            var nextStatus = current.Status == EmailConnectionStatuses.Disabled
                ? EmailConnectionStatuses.Disabled
                : EmailConnectionStatuses.Pending;
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE email_connections
                SET status = $status,
                    verified_at = NULL,
                    last_verified_at = NULL,
                    last_error_code = NULL,
                    version = version + 1,
                    updated_at = $updatedAt
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  AND version = $expected;
                """;
            Add(command, "$status", nextStatus);
            Add(command, "$updatedAt", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            Add(command, "$expected", expectedVersion);
            if (command.ExecuteNonQuery() != 1)
            {
                throw new EmailVersionConflictException();
            }

            var updated = ReadConnection(connection, transaction, organizationId, connectionId)!;
            transaction.Commit();
            return updated;
        }
    }

    public EmailConnectionRecord RevokeConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadConnection(connection, transaction, organizationId, connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            if (current.Status != EmailConnectionStatuses.Revoked)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE email_connections
                    SET status = 'revoked',
                        verified_at = NULL,
                        last_verified_at = NULL,
                        version = version + 1,
                        updated_at = $updatedAt,
                        revoked_at = $revokedAt
                    WHERE organization_id = $organization
                      AND connection_id = $connection
                      AND version = $expected;
                    """;
                Add(command, "$updatedAt", Timestamp(now));
                Add(command, "$revokedAt", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$connection", connectionId);
                Add(command, "$expected", expectedVersion);
                if (command.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }
            }

            var updated = ReadConnection(connection, transaction, organizationId, connectionId)!;
            transaction.Commit();
            return updated;
        }
    }

    public EmailConnectionGrantRecord SetGrant(
        string organizationId,
        string connectionId,
        string projectId,
        IReadOnlyList<string>? operations,
        int? expectedVersion,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        projectId = RequireId(projectId, "projectId");
        var normalizedOperations = EmailValidation.NormalizeGrantOperations(operations);
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var owner = ReadConnection(connection, transaction, organizationId, connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (owner.Status == EmailConnectionStatuses.Revoked)
            {
                throw new EmailValidationException("A revoked email connection cannot receive project grants.");
            }

            var existing = ReadGrant(connection, transaction, organizationId, connectionId, projectId, includeRevoked: true);
            if (existing is not null && existing.Status == EmailGrantStatuses.Active)
            {
                if (expectedVersion is null || existing.Version != expectedVersion.Value)
                {
                    if (expectedVersion is not null)
                    {
                        throw new EmailVersionConflictException();
                    }

                    throw new EmailVersionConflictException();
                }

                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_connection_grants
                    SET operations_json = $operations,
                        version = version + 1,
                        updated_at = $updatedAt
                    WHERE organization_id = $organization
                      AND grant_id = $grantId
                      AND version = $expected;
                    """;
                Add(update, "$operations", JsonSerializer.Serialize(normalizedOperations));
                Add(update, "$updatedAt", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$grantId", existing.GrantId);
                Add(update, "$expected", existing.Version);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }

                var updated = ReadGrantById(connection, transaction, organizationId, existing.GrantId)!;
                transaction.Commit();
                return updated;
            }

            if (existing is not null && expectedVersion is not null
                && existing.Version != expectedVersion.Value)
            {
                throw new EmailVersionConflictException();
            }

            var grantId = EmailIds.NewGrantId();
            var version = existing is null ? 1 : existing.Version + 1;
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            if (existing is null)
            {
                insert.CommandText = """
                    INSERT INTO email_connection_grants (
                        organization_id, grant_id, connection_id, project_id,
                        operations_json, status, version, created_at, updated_at, revoked_at)
                    VALUES (
                        $organization, $grantId, $connection, $project,
                        $operations, 'active', $version, $createdAt, $updatedAt, NULL);
                    """;
                Add(insert, "$createdAt", Timestamp(now));
            }
            else
            {
                insert.CommandText = """
                    UPDATE email_connection_grants
                    SET grant_id = $grantId,
                        operations_json = $operations,
                        status = 'active',
                        version = version + 1,
                        updated_at = $updatedAt,
                        revoked_at = NULL
                    WHERE organization_id = $organization
                      AND grant_id = $oldGrantId;
                    """;
                Add(insert, "$oldGrantId", existing.GrantId);
                Add(insert, "$operations", JsonSerializer.Serialize(normalizedOperations));
                Add(insert, "$updatedAt", Timestamp(now));
                Add(insert, "$grantId", grantId);
                Add(insert, "$organization", organizationId);
                Add(insert, "$connection", connectionId);
                Add(insert, "$project", projectId);
                Add(insert, "$version", version);
                if (insert.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }

                var replaced = ReadGrantById(connection, transaction, organizationId, grantId)!;
                transaction.Commit();
                return replaced;
            }

            Add(insert, "$organization", organizationId);
            Add(insert, "$grantId", grantId);
            Add(insert, "$connection", connectionId);
            Add(insert, "$project", projectId);
            Add(insert, "$operations", JsonSerializer.Serialize(normalizedOperations));
            Add(insert, "$version", version);
            Add(insert, "$updatedAt", Timestamp(now));
            try
            {
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new EmailConflictException("An active grant already exists for this project.");
            }

            var created = ReadGrantById(connection, transaction, organizationId, grantId)!;
            transaction.Commit();
            return created;
        }
    }

    public EmailConnectionGrantRecord? GetGrant(
        string organizationId,
        string connectionId,
        string projectId,
        bool includeRevoked = false)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        projectId = RequireId(projectId, "projectId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadGrant(connection, null, organizationId, connectionId, projectId, includeRevoked);
        }
    }

    public IReadOnlyList<EmailConnectionGrantRecord> ListGrants(
        string organizationId,
        string connectionId,
        bool includeRevoked = false)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {GrantColumns}
                FROM email_connection_grants
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  {(includeRevoked ? "" : "AND status = 'active'")}
                ORDER BY updated_at DESC, grant_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailConnectionGrantRecord>();
            while (reader.Read())
            {
                rows.Add(MapGrant(reader));
            }

            return rows;
        }
    }

    public EmailConnectionGrantRecord RevokeGrant(
        string organizationId,
        string connectionId,
        string projectId,
        int expectedVersion,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        projectId = RequireId(projectId, "projectId");
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var grant = ReadGrant(connection, transaction, organizationId, connectionId, projectId, includeRevoked: true)
                ?? throw new EmailNotFoundException("The email project grant was not found.");
            if (grant.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            if (grant.Status == EmailGrantStatuses.Active)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE email_connection_grants
                    SET status = 'revoked',
                        version = version + 1,
                        updated_at = $updatedAt,
                        revoked_at = $revokedAt
                    WHERE organization_id = $organization
                      AND grant_id = $grantId
                      AND version = $expected;
                    """;
                Add(command, "$updatedAt", Timestamp(now));
                Add(command, "$revokedAt", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$grantId", grant.GrantId);
                Add(command, "$expected", expectedVersion);
                if (command.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }
            }

            var updated = ReadGrantById(connection, transaction, organizationId, grant.GrantId)!;
            transaction.Commit();
            return updated;
        }
    }

    public bool TryGetIdempotency(
        string organizationId,
        string route,
        string idempotencyKey,
        out EmailIdempotencyRecord record,
        DateTimeOffset? now = null)
    {
        organizationId = RequireOrganization(organizationId);
        route = RequireRoute(route);
        idempotencyKey = RequireIdempotencyKey(idempotencyKey);
        var cutoff = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, route, idempotency_key, request_fingerprint,
                       response_status, response_content_type, response_location,
                       response_body, resource_id, created_at, expires_at
                FROM email_idempotency
                WHERE organization_id = $organization
                  AND route = $route
                  AND idempotency_key = $key;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$route", route);
            Add(command, "$key", idempotencyKey);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                record = null!;
                return false;
            }

            var expiresAt = ParseTimestamp(reader.GetString(10));
            record = new EmailIdempotencyRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                ParseTimestamp(reader.GetString(9)));
            reader.Close();
            if (expiresAt <= cutoff)
            {
                using var delete = connection.CreateCommand();
                delete.CommandText = """
                    DELETE FROM email_idempotency
                    WHERE organization_id = $organization
                      AND route = $route
                      AND idempotency_key = $key;
                    """;
                Add(delete, "$organization", organizationId);
                Add(delete, "$route", route);
                Add(delete, "$key", idempotencyKey);
                delete.ExecuteNonQuery();
                record = null!;
                return false;
            }

            return true;
        }
    }

    public void SaveIdempotency(EmailIdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = RequireOrganization(record.OrganizationId);
        var route = RequireRoute(record.Route);
        var key = RequireIdempotencyKey(record.IdempotencyKey);
        var fingerprint = record.RequestFingerprint;
        if (string.IsNullOrEmpty(fingerprint) || fingerprint.Length != 64
            || fingerprint.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw new EmailValidationException("requestFingerprint must be 64 hexadecimal characters.");
        }

        fingerprint = fingerprint.ToLowerInvariant();
        var createdAt = record.CreatedAt.ToUniversalTime();
        var expiresAt = createdAt.AddHours(EmailLimits.IdempotencyRetentionHours);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO email_idempotency (
                    organization_id, route, idempotency_key, request_fingerprint,
                    response_status, response_content_type, response_location,
                    response_body, resource_id, created_at, expires_at)
                VALUES (
                    $organization, $route, $key, $fingerprint,
                    $status, $contentType, $location,
                    $body, $resource, $createdAt, $expiresAt);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$route", route);
            Add(command, "$key", key);
            Add(command, "$fingerprint", fingerprint);
            Add(command, "$status", record.ResponseStatus);
            Add(command, "$contentType", record.ResponseContentType);
            Add(command, "$location", record.ResponseLocation);
            Add(command, "$body", record.ResponseBody);
            Add(command, "$resource", record.ResourceId);
            Add(command, "$createdAt", Timestamp(createdAt));
            Add(command, "$expiresAt", Timestamp(expiresAt));
            try
            {
                command.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                throw new EmailConflictException(
                    "An idempotency record with this key already exists.");
            }
        }
    }

    /// <summary>Prunes idempotency records for one organization older than cutoff.</summary>
    public int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM email_idempotency
                WHERE organization_id = $organization AND created_at < $cutoff;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$cutoff", Timestamp(cutoff));
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>Prunes idempotency records for every organization older than cutoff.</summary>
    public int PurgeAllIdempotencyBefore(DateTimeOffset cutoff)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM email_idempotency WHERE created_at < $cutoff;";
            Add(command, "$cutoff", Timestamp(cutoff));
            return command.ExecuteNonQuery();
        }
    }

    public int PurgeOrganization(string organizationId)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var removed = 0;
            foreach (var table in OrganizationTables)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    $"DELETE FROM {table} WHERE organization_id = $organization;";
                Add(command, "$organization", organizationId);
                removed += command.ExecuteNonQuery();
            }

            transaction.Commit();
            return removed;
        }
    }

    public int PurgeAllData()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var removed = 0;
            foreach (var table in OrganizationTables)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"DELETE FROM {table};";
                removed += command.ExecuteNonQuery();
            }

            transaction.Commit();
            return removed;
        }
    }

    /// <summary>
    /// Explicit migration/restore hook. Revoked rows stay revoked; every other
    /// restored connection is disabled and unverified until a human verifies it.
    /// </summary>
    public int DisableAllForRestore(DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE email_connections
                SET status = CASE WHEN status = 'revoked' THEN 'revoked' ELSE 'disabled' END,
                    verified_at = NULL,
                    last_verified_at = NULL,
                    last_error_code = NULL,
                    version = version + 1,
                    updated_at = $updatedAt
                WHERE status <> 'revoked';
                """;
            Add(command, "$updatedAt", Timestamp(now));
            return command.ExecuteNonQuery();
        }
    }

    private static EmailConnectionRecord? ReadConnection(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string connectionId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ConnectionColumns}
            FROM email_connections
            WHERE organization_id = $organization AND connection_id = $connection;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$connection", connectionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapConnection(reader) : null;
    }

    private static EmailConnectionGrantRecord? ReadGrant(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string connectionId,
        string projectId,
        bool includeRevoked)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {GrantColumns}
            FROM email_connection_grants
            WHERE organization_id = $organization
              AND connection_id = $connection
              AND project_id = $project
              {(includeRevoked ? "" : "AND status = 'active'")}
            ORDER BY CASE WHEN status = 'active' THEN 0 ELSE 1 END, version DESC
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$connection", connectionId);
        Add(command, "$project", projectId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapGrant(reader) : null;
    }

    private static EmailConnectionGrantRecord? ReadGrantById(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string grantId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {GrantColumns}
            FROM email_connection_grants
            WHERE organization_id = $organization AND grant_id = $grant;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$grant", grantId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapGrant(reader) : null;
    }

    private static EmailConnectionRecord MapConnection(SqliteDataReader reader) =>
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
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetInt32(10),
            reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)),
            reader.IsDBNull(12) ? null : ParseTimestamp(reader.GetString(12)),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            ParseTimestamp(reader.GetString(14)),
            ParseTimestamp(reader.GetString(15)),
            reader.IsDBNull(16) ? null : ParseTimestamp(reader.GetString(16)));

    private static EmailConnectionGrantRecord MapGrant(SqliteDataReader reader)
    {
        var operations = JsonSerializer.Deserialize<string[]>(reader.GetString(4))
            ?? [];
        return new EmailConnectionGrantRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            operations,
            reader.GetString(5),
            reader.GetInt32(6),
            ParseTimestamp(reader.GetString(7)),
            ParseTimestamp(reader.GetString(8)),
            reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)));
    }

    private static string CanonicalConfig(string providerKind, string? configJson)
    {
        if (string.IsNullOrWhiteSpace(configJson))
        {
            throw new EmailValidationException("config is required.");
        }

        try
        {
            using var document = JsonDocument.Parse(configJson);
            return EmailValidation.CanonicalConfigJson(providerKind, document.RootElement);
        }
        catch (JsonException)
        {
            throw new EmailValidationException("config must be valid JSON.");
        }
    }

    private static string NormalizeJsonArray(string? json, string name)
    {
        var value = string.IsNullOrWhiteSpace(json) ? "[]" : json;
        if (Encoding.UTF8.GetByteCount(value) > 4096)
        {
            throw new EmailValidationException($"{name} is too large.");
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Array
                || document.RootElement.EnumerateArray().Any(
                    item => item.ValueKind != JsonValueKind.String))
            {
                throw new EmailValidationException($"{name} must be a JSON string array.");
            }
        }
        catch (JsonException)
        {
            throw new EmailValidationException($"{name} must be valid JSON.");
        }

        return value;
    }

    private static string? NormalizeNullableText(string? value, int maximum, string name)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length < 1 || trimmed.Length > maximum
            || trimmed.Any(char.IsControl))
        {
            throw new EmailValidationException($"{name} must be bounded printable text.");
        }

        return trimmed;
    }

    private static string? NormalizeErrorCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var code = value.Trim().ToLowerInvariant();
        if (code.Length > 64
            || code.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new EmailValidationException("lastErrorCode must be a safe error code.");
        }

        return code;
    }

    private static string RequireRoute(string? value)
    {
        var route = (value ?? string.Empty).Trim();
        if (route.Length is < 1 or > 256 || route.Any(char.IsControl))
        {
            throw new EmailValidationException("route must be bounded printable text.");
        }

        return route;
    }

    private static string RequireIdempotencyKey(string? value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > EmailLimits.MaxIdempotencyKeyLength
            || !value.All(character =>
                char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':'))
        {
            throw new EmailValidationException("idempotencyKey is invalid.");
        }

        return value;
    }

    private static string RequireOrganization(string? value) =>
        EmailValidation.RequireSafeId(value, "organizationId");

    private static string RequireId(string? value, string parameter) =>
        EmailValidation.RequireSafeId(value, parameter);

    private static HashSet<int> AppliedVersions(SqliteConnection connection, SqliteTransaction transaction)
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
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
