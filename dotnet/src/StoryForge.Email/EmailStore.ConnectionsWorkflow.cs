using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

public sealed partial class EmailStore
{
    public EmailConnectionRecord MarkConnectionVerified(
        string organizationId,
        string connectionId,
        int expectedVersion,
        string accountLabel,
        string capabilitiesJson,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        accountLabel = NormalizeNullableText(accountLabel, 200, "accountLabel")
            ?? throw new EmailValidationException("accountLabel is required.");
        capabilitiesJson = NormalizeJsonArray(capabilitiesJson, "capabilities");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadConnection(connection, transaction, organizationId, connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (current.Status == EmailConnectionStatuses.Revoked)
            {
                throw new EmailValidationException("A revoked email connection cannot be verified.");
            }

            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_connections
                SET status = 'active',
                    account_label = $account,
                    capabilities_json = $capabilities,
                    verified_at = $now,
                    last_verified_at = $now,
                    last_error_code = NULL,
                    version = version + 1,
                    updated_at = $now
                WHERE organization_id = $organization AND connection_id = $connection
                  AND version = $expected;
                """;
            Add(update, "$account", accountLabel);
            Add(update, "$capabilities", capabilitiesJson);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$connection", connectionId);
            Add(update, "$expected", expectedVersion);
            if (update.ExecuteNonQuery() != 1)
            {
                throw new EmailVersionConflictException();
            }

            transaction.Commit();
            return ReadConnection(connection, null, organizationId, connectionId)!;
        }
    }

    public EmailConnectionRecord MarkConnectionError(
        string organizationId,
        string connectionId,
        string? errorCode,
        bool needsReauth,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        errorCode = NormalizeErrorCode(errorCode);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadConnection(connection, transaction, organizationId, connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (current.Status == EmailConnectionStatuses.Revoked)
            {
                transaction.Rollback();
                return current;
            }

            var status = needsReauth ? EmailConnectionStatuses.NeedsReauth : current.Status;
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_connections
                SET status = $status,
                    last_error_code = $code,
                    verified_at = CASE WHEN $needsReauth = 1 THEN NULL ELSE verified_at END,
                    version = version + 1,
                    updated_at = $now
                WHERE organization_id = $organization AND connection_id = $connection;
                """;
            Add(update, "$status", status);
            Add(update, "$code", errorCode);
            Add(update, "$needsReauth", needsReauth ? 1 : 0);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$connection", connectionId);
            update.ExecuteNonQuery();
            transaction.Commit();
            return ReadConnection(connection, null, organizationId, connectionId)!;
        }
    }

    public void RollbackDecision(string organizationId, string draftId, string approvalId, int originalVersion, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM email_send_outbox
                    WHERE organization_id = $organization AND approval_id = $approval;
                    DELETE FROM email_draft_approvals
                    WHERE organization_id = $organization AND approval_id = $approval;
                    """;
                Add(delete, "$organization", organizationId);
                Add(delete, "$approval", approvalId);
                delete.ExecuteNonQuery();
            }

            using (var restore = connection.CreateCommand())
            {
                restore.Transaction = transaction;
                restore.CommandText = """
                    UPDATE email_drafts
                    SET status = 'pending_approval', version = $version, updated_at = $now
                    WHERE organization_id = $organization AND draft_id = $draft;
                    """;
                Add(restore, "$version", originalVersion);
                Add(restore, "$now", Timestamp(now));
                Add(restore, "$organization", organizationId);
                Add(restore, "$draft", draftId);
                restore.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }
}
