using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

public sealed record EmailCleanupResult(
    int ExpiredApprovals,
    int ExpiredDrafts,
    int PurgedDraftBodies,
    int DeletedSends,
    int DeletedExceptions,
    int DeletedInboundReceipts = 0,
    int DeletedInboundTriggers = 0);

public sealed partial class EmailStore
{
    private const string DraftColumns =
        "organization_id, draft_id, project_id, connection_id, run_id, step_id, "
        + "operation_id, work_item_id, status, current_version, current_content_hash, "
        + "version, created_by_user_id, created_by_service_identity_id, created_at, "
        + "updated_at, expires_at, content_purged_at";

    private const string VersionColumns =
        "organization_id, draft_id, draft_version, connection_id, sender_identity, "
        + "run_id, step_id, operation_id, work_item_id, subject, body_text, to_json, "
        + "cc_json, bcc_json, attachments_json, content_hash, created_by_user_id, "
        + "created_by_service_identity_id, created_at";

    private const string ApprovalColumns =
        "organization_id, approval_id, draft_id, draft_version, content_hash, decision, "
        + "actor_user_id, note, decided_at, expires_at";

    private const string SendColumns =
        "organization_id, send_id, draft_id, draft_version, content_hash, connection_id, "
        + "idempotency_key, approval_id, approver_user_id, status, handoff_phase, "
        + "handoff_started_at, attempts, max_attempts, lease_owner, lease_expires_at, "
        + "next_attempt_at, last_error_code, last_error, provider_message_id, "
        + "provider_thread_id, rfc_message_id, sent_marker, accepted_at, created_at, "
        + "updated_at, completed_at, failure_entered_at";

    private const string ExceptionColumns =
        "organization_id, exception_id, send_id, connection_id, status, reason_code, "
        + "detail, retryable, resolution_note, resolved_by_user_id, created_at, "
        + "updated_at, resolved_at";

    public EmailDraftRecord CreateDraft(
        EmailDraftRecord draft,
        EmailDraftVersionRecord version)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(version);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (ReadConnection(connection, transaction, draft.OrganizationId, draft.ConnectionId) is null)
            {
                throw new EmailValidationException("The email connection does not exist.");
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = $"""
                    INSERT INTO email_drafts ({DraftColumns})
                    VALUES ($organization, $draft, $project, $connection, $run, $step,
                        $operation, $work, $status, $currentVersion, $currentHash, $version,
                        $createdBy, $createdByService, $createdAt, $updatedAt, $expiresAt, $purgedAt);
                    """;
                BindDraft(insert, draft);
                insert.ExecuteNonQuery();
            }

            InsertVersion(connection, transaction, version);
            transaction.Commit();
            return draft;
        }
    }

    public EmailDraftRecord? GetDraft(string organizationId, string draftId)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadDraft(connection, null, organizationId, draftId);
        }
    }

    public IReadOnlyList<EmailDraftRecord> ListDrafts(
        string organizationId,
        string? projectId = null,
        string? status = null,
        int limit = 50)
    {
        organizationId = RequireOrganization(organizationId);
        if (status is not null && !EmailDraftStatuses.IsValid(status))
        {
            throw new EmailValidationException("draft status is not valid.");
        }

        limit = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {DraftColumns}
                FROM email_drafts
                WHERE organization_id = $organization
                  AND ($project IS NULL OR project_id = $project)
                  AND ($status IS NULL OR status = $status)
                ORDER BY updated_at DESC, draft_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$project", string.IsNullOrWhiteSpace(projectId) ? null : projectId);
            Add(command, "$status", status);
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailDraftRecord>();
            while (reader.Read())
            {
                rows.Add(MapDraft(reader));
            }

            return rows;
        }
    }

    public EmailDraftVersionRecord? GetDraftVersion(
        string organizationId,
        string draftId,
        int version)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadVersion(connection, null, organizationId, draftId, version);
        }
    }

    public IReadOnlyList<EmailDraftVersionRecord> ListDraftVersions(
        string organizationId,
        string draftId)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {VersionColumns}
                FROM email_draft_versions
                WHERE organization_id = $organization AND draft_id = $draft
                ORDER BY draft_version DESC;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$draft", draftId);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailDraftVersionRecord>();
            while (reader.Read())
            {
                rows.Add(MapVersion(reader));
            }

            return rows;
        }
    }

    public EmailDraftRecord SaveDraftVersion(
        string organizationId,
        string draftId,
        int expectedVersion,
        EmailDraftRecord updated,
        EmailDraftVersionRecord version)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        if (!string.Equals(updated.OrganizationId, organizationId, StringComparison.Ordinal)
            || !string.Equals(updated.DraftId, draftId, StringComparison.Ordinal))
        {
            throw new EmailValidationException("Draft identity does not match the update.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadDraft(connection, transaction, organizationId, draftId)
                ?? throw new EmailNotFoundException("The email draft was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            if (current.ContentPurgedAt is not null)
            {
                throw new EmailStateException(
                    "email.draft.content_purged",
                    "The draft content was purged by retention and cannot be edited.");
            }

            if (current.Status is EmailDraftStatuses.Queued or EmailDraftStatuses.Sending
                or EmailDraftStatuses.Sent or EmailDraftStatuses.Unknown)
            {
                throw new EmailStateException(
                    "email.draft.locked",
                    "The draft is locked while a send is queued or in flight.");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_drafts
                    SET project_id = $project,
                        connection_id = $connection,
                        run_id = $run,
                        step_id = $step,
                        operation_id = $operation,
                        work_item_id = $work,
                        status = $status,
                        current_version = $currentVersion,
                        current_content_hash = $currentHash,
                        version = version + 1,
                        updated_at = $updatedAt,
                        expires_at = $expiresAt
                    WHERE organization_id = $organization AND draft_id = $draft
                      AND version = $expectedVersion;
                    """;
                BindDraft(update, updated);
                Add(update, "$expectedVersion", expectedVersion);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }
            }

            InsertVersion(connection, transaction, version);
            transaction.Commit();
            return updated with { Version = expectedVersion + 1 };
        }
    }

    public EmailDraftRecord UpdateDraftStatus(
        string organizationId,
        string draftId,
        int expectedVersion,
        string status,
        DateTimeOffset now,
        string? errorCode = null)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        if (!EmailDraftStatuses.IsValid(status))
        {
            throw new EmailValidationException("draft status is not valid.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadDraft(connection, transaction, organizationId, draftId)
                ?? throw new EmailNotFoundException("The email draft was not found.");
            if (current.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_drafts
                    SET status = $status, version = version + 1, updated_at = $updatedAt
                    WHERE organization_id = $organization AND draft_id = $draft
                      AND version = $expectedVersion;
                    """;
                Add(update, "$status", status);
                Add(update, "$updatedAt", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$draft", draftId);
                Add(update, "$expectedVersion", expectedVersion);
                update.ExecuteNonQuery();
            }

            if (errorCode is not null)
            {
                using var touch = connection.CreateCommand();
                touch.Transaction = transaction;
                touch.CommandText = """
                    UPDATE email_send_outbox
                    SET last_error_code = $code, updated_at = $updatedAt
                    WHERE organization_id = $organization AND draft_id = $draft
                      AND status IN ('pending', 'failed', 'cancelled');
                    """;
                Add(touch, "$code", errorCode);
                Add(touch, "$updatedAt", Timestamp(now));
                Add(touch, "$organization", organizationId);
                Add(touch, "$draft", draftId);
                touch.ExecuteNonQuery();
            }

            transaction.Commit();
            return ReadDraft(connection, null, organizationId, draftId)!;
        }
    }

    private static void SetDraftStatus(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string draftId,
        string status,
        DateTimeOffset now)
    {
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE email_drafts
            SET status = $status, version = version + 1, updated_at = $updatedAt
            WHERE organization_id = $organization AND draft_id = $draft
              AND status NOT IN ('sent');
            """;
        Add(update, "$status", status);
        Add(update, "$updatedAt", Timestamp(now));
        Add(update, "$organization", organizationId);
        Add(update, "$draft", draftId);
        update.ExecuteNonQuery();
    }

    private static void InsertVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        EmailDraftVersionRecord version)
    {
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"""
            INSERT INTO email_draft_versions ({VersionColumns})
            VALUES ($organization, $draft, $version, $connection, $sender, $run, $step,
                $operation, $work, $subject, $body, $to, $cc, $bcc, $attachments,
                $hash, $createdBy, $createdByService, $createdAt);
            """;
        BindVersion(insert, version);
        insert.ExecuteNonQuery();
    }

    private static EmailDraftRecord? ReadDraft(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string draftId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {DraftColumns} FROM email_drafts
            WHERE organization_id = $organization AND draft_id = $draft;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$draft", draftId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapDraft(reader) : null;
    }

    private static EmailDraftVersionRecord? ReadVersion(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string draftId,
        int version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {VersionColumns} FROM email_draft_versions
            WHERE organization_id = $organization AND draft_id = $draft
              AND draft_version = $version;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$draft", draftId);
        Add(command, "$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapVersion(reader) : null;
    }

    private static EmailDraftRecord MapDraft(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetString(8),
            reader.GetInt32(9),
            reader.GetString(10),
            reader.GetInt32(11),
            reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            ParseTimestamp(reader.GetString(14)),
            ParseTimestamp(reader.GetString(15)),
            ParseTimestamp(reader.GetString(16)),
            reader.IsDBNull(17) ? null : ParseTimestamp(reader.GetString(17)));

    private static EmailDraftVersionRecord MapVersion(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.GetString(9),
            reader.GetString(10),
            reader.GetString(11),
            reader.GetString(12),
            reader.GetString(13),
            reader.GetString(14),
            reader.GetString(15),
            reader.GetString(16),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            ParseTimestamp(reader.GetString(18)));

    private static void BindDraft(SqliteCommand command, EmailDraftRecord draft)
    {
        Add(command, "$organization", draft.OrganizationId);
        Add(command, "$draft", draft.DraftId);
        Add(command, "$project", draft.ProjectId);
        Add(command, "$connection", draft.ConnectionId);
        Add(command, "$run", draft.RunId);
        Add(command, "$step", draft.StepId);
        Add(command, "$operation", draft.OperationId);
        Add(command, "$work", draft.WorkItemId);
        Add(command, "$status", draft.Status);
        Add(command, "$currentVersion", draft.CurrentVersion);
        Add(command, "$currentHash", draft.CurrentContentHash);
        Add(command, "$version", draft.Version);
        Add(command, "$createdBy", draft.CreatedByUserId);
        Add(command, "$createdByService", draft.CreatedByServiceIdentityId);
        Add(command, "$createdAt", Timestamp(draft.CreatedAt));
        Add(command, "$updatedAt", Timestamp(draft.UpdatedAt));
        Add(command, "$expiresAt", Timestamp(draft.ExpiresAt));
        Add(command, "$purgedAt", draft.ContentPurgedAt is null
            ? null
            : Timestamp(draft.ContentPurgedAt.Value));
    }

    private static void BindVersion(SqliteCommand command, EmailDraftVersionRecord version)
    {
        Add(command, "$organization", version.OrganizationId);
        Add(command, "$draft", version.DraftId);
        Add(command, "$version", version.DraftVersion);
        Add(command, "$connection", version.ConnectionId);
        Add(command, "$sender", version.SenderIdentity);
        Add(command, "$run", version.RunId);
        Add(command, "$step", version.StepId);
        Add(command, "$operation", version.OperationId);
        Add(command, "$work", version.WorkItemId);
        Add(command, "$subject", version.Subject);
        Add(command, "$body", version.BodyText);
        Add(command, "$to", version.ToJson);
        Add(command, "$cc", version.CcJson);
        Add(command, "$bcc", version.BccJson);
        Add(command, "$attachments", version.AttachmentsJson);
        Add(command, "$hash", version.ContentHash);
        Add(command, "$createdBy", version.CreatedByUserId);
        Add(command, "$createdByService", version.CreatedByServiceIdentityId);
        Add(command, "$createdAt", Timestamp(version.CreatedAt));
    }
}
