using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

public sealed partial class EmailStore
{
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
}
