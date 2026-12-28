namespace StoryForge.Email;

public sealed partial class EmailStore
{
    public int ReapExpiredSendLeases(DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var select = connection.CreateCommand();
            select.Transaction = transaction;
            select.CommandText = $"""
                SELECT {SendColumns}
                FROM email_send_outbox
                WHERE status = 'dispatching'
                  AND lease_expires_at IS NOT NULL
                  AND lease_expires_at <= $now;
                """;
            Add(select, "$now", Timestamp(now));
            var expired = new List<EmailSendRecord>();
            using (var reader = select.ExecuteReader())
            {
                while (reader.Read())
                {
                    expired.Add(MapSend(reader));
                }
            }

            var handled = 0;
            foreach (var send in expired)
            {
                if (send.HandoffPhase == EmailHandoffPhases.None)
                {
                    using var reset = connection.CreateCommand();
                    reset.Transaction = transaction;
                    reset.CommandText = """
                        UPDATE email_send_outbox
                        SET status = 'pending',
                            handoff_phase = 'none',
                            lease_owner = NULL,
                            lease_expires_at = NULL,
                            next_attempt_at = $now,
                            last_error_code = $code,
                            last_error = 'The dispatch lease expired before handoff.',
                            updated_at = $now
                        WHERE organization_id = $organization AND send_id = $send;
                        """;
                    Add(reset, "$now", Timestamp(now));
                    Add(reset, "$code", EmailSendReasonCodes.ProviderRetryable);
                    Add(reset, "$organization", send.OrganizationId);
                    Add(reset, "$send", send.SendId);
                    reset.ExecuteNonQuery();
                }
                else
                {
                    using var unknown = connection.CreateCommand();
                    unknown.Transaction = transaction;
                    unknown.CommandText = """
                        UPDATE email_send_outbox
                        SET status = 'unknown',
                            lease_owner = NULL,
                            lease_expires_at = NULL,
                            last_error_code = $code,
                            last_error = 'The dispatch lease expired after handoff started.',
                            updated_at = $now,
                            completed_at = COALESCE(completed_at, $now)
                        WHERE organization_id = $organization AND send_id = $send;
                        """;
                    Add(unknown, "$code", EmailSendReasonCodes.ProviderUnknown);
                    Add(unknown, "$now", Timestamp(now));
                    Add(unknown, "$organization", send.OrganizationId);
                    Add(unknown, "$send", send.SendId);
                    unknown.ExecuteNonQuery();
                    OpenException(
                        connection,
                        transaction,
                        send.OrganizationId,
                        send.SendId,
                        send.ConnectionId,
                        EmailSendReasonCodes.ProviderUnknown,
                        "The provider may have accepted the message before the lease expired.",
                        retryable: false,
                        now);
                    SetDraftStatus(connection, transaction, send.OrganizationId,
                        send.DraftId, EmailDraftStatuses.Unknown, now);
                }

                handled++;
            }

            transaction.Commit();
            return handled;
        }
    }

    public EmailCleanupResult RunRetentionCleanup(
        DateTimeOffset now,
        int metadataRetentionDays = EmailWorkflowLimits.MetadataRetentionDays,
        int batchSize = EmailWorkflowLimits.CleanupBatchSize)
    {
        metadataRetentionDays = Math.Clamp(metadataRetentionDays, 1, 365);
        batchSize = Math.Clamp(batchSize, 1, 500);
        var expiredApprovals = 0;
        var expiredDrafts = 0;
        var purgedBodies = 0;
        var deletedSends = 0;
        var deletedExceptions = 0;
        var deletedInboundReceipts = 0;
        var deletedInboundTriggers = 0;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);

            // Queued approvals expire after 24 hours without dispatch.
            var approvalCutoff = now.AddHours(-EmailWorkflowLimits.ApprovalLifetimeHours);
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"""
                    SELECT s.organization_id, s.send_id, s.draft_id
                    FROM email_send_outbox s
                    JOIN email_draft_approvals a
                      ON a.organization_id = s.organization_id
                     AND a.approval_id = s.approval_id
                    WHERE s.status = 'pending'
                      AND a.decided_at <= $cutoff
                    LIMIT $batch;
                    """;
                Add(select, "$cutoff", Timestamp(approvalCutoff));
                Add(select, "$batch", batchSize);
                var rows = new List<(string Org, string SendId, string DraftId)>();
                using (var reader = select.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                    }
                }

                foreach (var row in rows)
                {
                    using var cancel = connection.CreateCommand();
                    cancel.Transaction = transaction;
                    cancel.CommandText = """
                        UPDATE email_send_outbox
                        SET status = 'failed',
                            handoff_phase = 'none',
                            lease_owner = NULL,
                            lease_expires_at = NULL,
                            last_error_code = $code,
                            last_error = 'The approval expired before dispatch.',
                            updated_at = $now,
                            completed_at = $now,
                            failure_entered_at = COALESCE(failure_entered_at, $now)
                        WHERE organization_id = $organization AND send_id = $send;
                        """;
                    Add(cancel, "$code", EmailSendReasonCodes.ApprovalExpired);
                    Add(cancel, "$now", Timestamp(now));
                    Add(cancel, "$organization", row.Org);
                    Add(cancel, "$send", row.SendId);
                    cancel.ExecuteNonQuery();
                    SetDraftStatus(connection, transaction, row.Org, row.DraftId,
                        EmailDraftStatuses.Expired, now);
                    expiredApprovals++;
                }
            }

            // Active drafts expire after 30 days.
            var draftCutoff = now.AddDays(-EmailWorkflowLimits.DraftLifetimeDays);
            using (var expire = connection.CreateCommand())
            {
                expire.Transaction = transaction;
                expire.CommandText = """
                    UPDATE email_drafts
                    SET status = 'expired', version = version + 1, updated_at = $now
                    WHERE organization_id IN (
                        SELECT organization_id FROM email_drafts
                        WHERE status IN ('draft', 'pending_approval', 'rejected')
                          AND expires_at <= $cutoff
                        ORDER BY expires_at
                        LIMIT $batch)
                      AND status IN ('draft', 'pending_approval', 'rejected')
                      AND expires_at <= $cutoff;
                    """;
                Add(expire, "$now", Timestamp(now));
                Add(expire, "$cutoff", Timestamp(draftCutoff));
                Add(expire, "$batch", batchSize);
                expiredDrafts = expire.ExecuteNonQuery();
            }

            // Terminal draft bodies and recipients are purged 7 days after terminal state.
            var bodyCutoff = now.AddDays(-EmailWorkflowLimits.TerminalBodyRetentionDays);
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = """
                    SELECT d.organization_id, d.draft_id
                    FROM email_drafts d
                    WHERE d.content_purged_at IS NULL
                      AND d.updated_at <= $cutoff
                      AND (
                        d.status IN ('sent', 'rejected', 'cancelled', 'expired', 'unknown')
                        OR EXISTS (
                            SELECT 1 FROM email_send_outbox s
                            WHERE s.organization_id = d.organization_id
                              AND s.draft_id = d.draft_id
                              AND s.status = 'failed'
                              AND s.handoff_phase = 'none'
                              AND s.failure_entered_at IS NOT NULL
                              AND s.failure_entered_at <= $cutoff))
                    ORDER BY d.updated_at
                    LIMIT $batch;
                    """;
                Add(select, "$cutoff", Timestamp(bodyCutoff));
                Add(select, "$batch", batchSize);
                var rows = new List<(string Org, string DraftId)>();
                using (var reader = select.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        rows.Add((reader.GetString(0), reader.GetString(1)));
                    }
                }

                foreach (var row in rows)
                {
                    using var purge = connection.CreateCommand();
                    purge.Transaction = transaction;
                    purge.CommandText = """
                        DELETE FROM email_draft_versions
                        WHERE organization_id = $organization AND draft_id = $draft;
                        UPDATE email_drafts
                        SET content_purged_at = $now, updated_at = $now
                        WHERE organization_id = $organization AND draft_id = $draft;
                        """;
                    Add(purge, "$organization", row.Org);
                    Add(purge, "$draft", row.DraftId);
                    Add(purge, "$now", Timestamp(now));
                    purge.ExecuteNonQuery();
                    purgedBodies++;
                }
            }

            // Metadata retention: resolved exceptions and terminal sends without open exceptions.
            var metadataCutoff = now.AddDays(-metadataRetentionDays);
            using (var deleteExceptions = connection.CreateCommand())
            {
                deleteExceptions.Transaction = transaction;
                deleteExceptions.CommandText = """
                    DELETE FROM email_send_exceptions
                    WHERE exception_id IN (
                        SELECT exception_id FROM email_send_exceptions
                        WHERE status = 'resolved' AND resolved_at IS NOT NULL
                          AND resolved_at <= $cutoff
                        ORDER BY resolved_at
                        LIMIT $batch);
                    """;
                Add(deleteExceptions, "$cutoff", Timestamp(metadataCutoff));
                Add(deleteExceptions, "$batch", batchSize);
                deletedExceptions = deleteExceptions.ExecuteNonQuery();
            }

            using (var selectSends = connection.CreateCommand())
            {
                selectSends.Transaction = transaction;
                selectSends.CommandText = """
                    SELECT s.organization_id, s.send_id, s.draft_id
                    FROM email_send_outbox s
                    WHERE s.status IN ('succeeded', 'failed', 'cancelled')
                      AND COALESCE(s.completed_at, s.updated_at) <= $cutoff
                      AND NOT EXISTS (
                          SELECT 1 FROM email_send_exceptions e
                          WHERE e.organization_id = s.organization_id
                            AND e.send_id = s.send_id
                            AND e.status = 'open')
                    ORDER BY s.updated_at
                    LIMIT $batch;
                    """;
                Add(selectSends, "$cutoff", Timestamp(metadataCutoff));
                Add(selectSends, "$batch", batchSize);
                var rows = new List<(string Org, string SendId, string DraftId)>();
                using (var reader = selectSends.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
                    }
                }

                foreach (var row in rows)
                {
                    using var deleteSend = connection.CreateCommand();
                    deleteSend.Transaction = transaction;
                    deleteSend.CommandText = """
                        DELETE FROM email_send_outbox
                        WHERE organization_id = $organization AND send_id = $send;
                        """;
                    Add(deleteSend, "$organization", row.Org);
                    Add(deleteSend, "$send", row.SendId);
                    deleteSend.ExecuteNonQuery();
                    using var cleanupDraft = connection.CreateCommand();
                    cleanupDraft.Transaction = transaction;
                    cleanupDraft.CommandText = """
                        DELETE FROM email_draft_approvals
                        WHERE organization_id = $organization AND draft_id = $draft;
                        DELETE FROM email_draft_versions
                        WHERE organization_id = $organization AND draft_id = $draft;
                        DELETE FROM email_drafts
                        WHERE organization_id = $organization AND draft_id = $draft
                          AND NOT EXISTS (
                              SELECT 1 FROM email_send_outbox s
                              WHERE s.organization_id = email_drafts.organization_id
                                AND s.draft_id = email_drafts.draft_id);
                        """;
                    Add(cleanupDraft, "$organization", row.Org);
                    Add(cleanupDraft, "$draft", row.DraftId);
                    cleanupDraft.ExecuteNonQuery();
                    deletedSends++;
                }
            }

            using (var deleteTriggers = connection.CreateCommand())
            {
                deleteTriggers.Transaction = transaction;
                deleteTriggers.CommandText = """
                    DELETE FROM email_trigger_jobs
                    WHERE rowid IN (
                        SELECT rowid FROM email_trigger_jobs
                        WHERE expires_at <= $now
                        ORDER BY expires_at
                        LIMIT $batch);
                    """;
                Add(deleteTriggers, "$now", Timestamp(now));
                Add(deleteTriggers, "$batch", batchSize);
                deletedInboundTriggers = deleteTriggers.ExecuteNonQuery();
            }

            using (var deleteReceipts = connection.CreateCommand())
            {
                deleteReceipts.Transaction = transaction;
                deleteReceipts.CommandText = """
                    DELETE FROM email_inbound_receipts
                    WHERE rowid IN (
                        SELECT r.rowid FROM email_inbound_receipts r
                        WHERE r.expires_at <= $now
                          AND NOT EXISTS (
                              SELECT 1 FROM email_trigger_jobs t
                              WHERE t.organization_id = r.organization_id
                                AND t.receipt_id = r.receipt_id)
                        ORDER BY r.expires_at
                        LIMIT $batch);
                    """;
                Add(deleteReceipts, "$now", Timestamp(now));
                Add(deleteReceipts, "$batch", batchSize);
                deletedInboundReceipts = deleteReceipts.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        return new EmailCleanupResult(
            expiredApprovals,
            expiredDrafts,
            purgedBodies,
            deletedSends,
            deletedExceptions,
            deletedInboundReceipts,
            deletedInboundTriggers);
    }
}
