using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

public sealed partial class EmailStore
{
    public (EmailDraftRecord Draft, EmailDraftApprovalRecord Approval, EmailSendRecord? Send)
        DecideDraft(
            string organizationId,
            string draftId,
            int expectedVersion,
            EmailDraftApprovalRecord approval,
            EmailSendRecord? send,
            DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        ArgumentNullException.ThrowIfNull(approval);
        if (!EmailApprovalDecisions.IsValid(approval.Decision))
        {
            throw new EmailValidationException("approval decision is not valid.");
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

            if (current.Status != EmailDraftStatuses.PendingApproval)
            {
                throw new EmailStateException(
                    "email.draft.not_pending_approval",
                    "Only a draft pending approval can be approved or rejected.");
            }

            if (approval.DraftVersion != current.CurrentVersion
                || !string.Equals(approval.ContentHash, current.CurrentContentHash, StringComparison.Ordinal))
            {
                throw new EmailStateException(
                    "email.draft.stale_version",
                    "The approval does not match the current draft version and content hash.");
            }

            if (approval.Decision == EmailApprovalDecisions.Approved && send is null)
            {
                throw new EmailValidationException("An approval must queue one send.");
            }

            if (send is not null
                && (send.DraftId != draftId
                    || send.DraftVersion != current.CurrentVersion
                    || send.ContentHash != current.CurrentContentHash
                    || send.ApprovalId != approval.ApprovalId))
            {
                throw new EmailValidationException("The queued send does not match the approval.");
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = $"""
                    INSERT INTO email_draft_approvals ({ApprovalColumns})
                    VALUES ($organization, $approval, $draft, $version, $hash, $decision,
                        $actor, $note, $decidedAt, $expiresAt);
                    """;
                BindApproval(insert, approval);
                try
                {
                    insert.ExecuteNonQuery();
                }
                catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
                {
                    throw new EmailConflictException("This draft version already has a decision.");
                }
            }

            if (send is not null)
            {
                InsertSend(connection, transaction, send);
            }

            var nextStatus = approval.Decision == EmailApprovalDecisions.Approved
                ? EmailDraftStatuses.Queued
                : EmailDraftStatuses.Rejected;
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_drafts
                    SET status = $status, version = version + 1, updated_at = $updatedAt
                    WHERE organization_id = $organization AND draft_id = $draft
                      AND version = $expectedVersion;
                    """;
                Add(update, "$status", nextStatus);
                Add(update, "$updatedAt", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$draft", draftId);
                Add(update, "$expectedVersion", expectedVersion);
                update.ExecuteNonQuery();
            }

            transaction.Commit();
            return (
                ReadDraft(connection, null, organizationId, draftId)!,
                approval,
                send);
        }
    }

    public EmailDraftApprovalRecord? GetApproval(
        string organizationId,
        string draftId,
        int version)
    {
        organizationId = RequireOrganization(organizationId);
        draftId = RequireId(draftId, "draftId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadApproval(connection, null, organizationId, draftId, version);
        }
    }

    public IReadOnlyList<EmailDraftApprovalRecord> ListApprovals(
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
                SELECT {ApprovalColumns}
                FROM email_draft_approvals
                WHERE organization_id = $organization AND draft_id = $draft
                ORDER BY decided_at DESC, approval_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$draft", draftId);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailDraftApprovalRecord>();
            while (reader.Read())
            {
                rows.Add(MapApproval(reader));
            }

            return rows;
        }
    }

    private static EmailDraftApprovalRecord? ReadApproval(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string draftId,
        int version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ApprovalColumns} FROM email_draft_approvals
            WHERE organization_id = $organization AND draft_id = $draft
              AND draft_version = $version;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$draft", draftId);
        Add(command, "$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapApproval(reader) : null;
    }

    private static EmailDraftApprovalRecord MapApproval(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            ParseTimestamp(reader.GetString(8)),
            ParseTimestamp(reader.GetString(9)));

    private static void BindApproval(SqliteCommand command, EmailDraftApprovalRecord approval)
    {
        Add(command, "$organization", approval.OrganizationId);
        Add(command, "$approval", approval.ApprovalId);
        Add(command, "$draft", approval.DraftId);
        Add(command, "$version", approval.DraftVersion);
        Add(command, "$hash", approval.ContentHash);
        Add(command, "$decision", approval.Decision);
        Add(command, "$actor", approval.ActorUserId);
        Add(command, "$note", approval.Note);
        Add(command, "$decidedAt", Timestamp(approval.DecidedAt));
        Add(command, "$expiresAt", Timestamp(approval.ExpiresAt));
    }
}
