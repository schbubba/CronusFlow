using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed record ReportOutboxRecord(
    string OrganizationId,
    string OutboxId,
    string RuleRunId,
    string RuleId,
    int RuleVersion,
    int ActionIndex,
    string RequestKey,
    string? ProjectId,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string? ParametersJson,
    string? TimeZone,
    string? Locale,
    DateTimeOffset TriggeredAt,
    string AuthorityUserId,
    string Status,
    int Attempts,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset NextAttemptAt,
    string? LastErrorCode,
    string? GenerationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DispatchedAt);

public sealed record ReportOutboxFailure(ReportOutboxRecord Record, bool Final);

/// <summary>
/// Durable Operations outbox for report generation actions. Rows hold report
/// parameters only until dispatch or terminal failure; no report row or
/// document bytes are copied into Operations history.
/// </summary>
public sealed partial class OperationsStore
{
    private const string ReportOutboxColumns = """
        organization_id, outbox_id, rule_run_id, rule_id, rule_version,
        action_index, request_key, project_id, report_key, definition_version,
        template_key, template_version, format, parameters_json, time_zone,
        locale, triggered_at, authority_user_id, status, attempts, lease_owner,
        lease_expires_at, next_attempt_at, last_error_code, generation_id,
        created_at, updated_at, dispatched_at
        """;

    public IReadOnlyList<ReportOutboxRecord> ListReportOutbox(
        string organizationId,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ReportOutboxColumns}
                FROM operations_report_outbox
                WHERE organization_id = $organization
                ORDER BY created_at DESC, outbox_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var items = new List<ReportOutboxRecord>();
            while (reader.Read())
            {
                items.Add(ReadReportOutbox(reader));
            }

            return items;
        }
    }

    public IReadOnlyList<ReportOutboxRecord> ListFailedReportOutboxRequests(
        string organizationId,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ReportOutboxColumns}
                FROM operations_report_outbox
                WHERE organization_id = $organization
                  AND status = 'failed'
                ORDER BY updated_at DESC, outbox_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var items = new List<ReportOutboxRecord>();
            while (reader.Read())
            {
                items.Add(ReadReportOutbox(reader));
            }

            return items;
        }
    }

    public IReadOnlyList<ReportOutboxRecord> ListReportOutboxForRuleRun(
        string organizationId,
        string ruleRunId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ReportOutboxColumns}
                FROM operations_report_outbox
                WHERE organization_id = $organization
                  AND rule_run_id = $run
                ORDER BY action_index, outbox_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$run", ruleRunId);
            using var reader = command.ExecuteReader();
            var items = new List<ReportOutboxRecord>();
            while (reader.Read())
            {
                items.Add(ReadReportOutbox(reader));
            }

            return items;
        }
    }

    public IReadOnlyList<ReportOutboxRecord> ClaimDueReportOutboxRequests(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20)
    {
        RequireIdentifier(leaseOwner, "leaseOwner");
        var bounded = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var candidates = new List<ReportOutboxRecord>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"""
                    SELECT {ReportOutboxColumns}
                    FROM operations_report_outbox
                    WHERE (status = 'pending' AND next_attempt_at <= $now)
                       OR (status = 'dispatching'
                           AND (lease_expires_at IS NULL OR lease_expires_at <= $now))
                    ORDER BY created_at, outbox_id
                    LIMIT $limit;
                    """;
                Add(select, "$now", Timestamp(now));
                Add(select, "$limit", bounded);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    candidates.Add(ReadReportOutbox(reader));
                }
            }

            var claimed = new List<ReportOutboxRecord>(candidates.Count);
            foreach (var candidate in candidates)
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE operations_report_outbox
                    SET status = 'dispatching',
                        attempts = attempts + 1,
                        lease_owner = $owner,
                        lease_expires_at = $lease,
                        updated_at = $now
                    WHERE organization_id = $organization
                      AND outbox_id = $outbox
                      AND (
                        (status = 'pending' AND next_attempt_at <= $now)
                        OR (status = 'dispatching'
                            AND (lease_expires_at IS NULL OR lease_expires_at <= $now))
                      );
                    """;
                Add(update, "$owner", leaseOwner);
                Add(update, "$lease", Timestamp(leaseExpiresAt));
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", candidate.OrganizationId);
                Add(update, "$outbox", candidate.OutboxId);
                if (update.ExecuteNonQuery() == 1)
                {
                    var updated = ReadReportOutboxRow(
                        connection, transaction, candidate.OrganizationId, candidate.OutboxId);
                    if (updated is not null)
                    {
                        claimed.Add(updated);
                    }
                }
            }

            transaction.Commit();
            return claimed;
        }
    }

    public ReportOutboxRecord? CompleteReportOutboxDispatch(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string generationId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        RequireIdentifier(generationId, "generationId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadReportOutboxRow(
                connection, transaction, organizationId, outboxId);
            if (current is null
                || !string.Equals(
                    current.Status, OperationsOutboxStatuses.Dispatching, StringComparison.Ordinal)
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE operations_report_outbox
                SET status = 'dispatched',
                    generation_id = $generation,
                    parameters_json = NULL,
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    last_error_code = NULL,
                    dispatched_at = $now,
                    updated_at = $now
                WHERE organization_id = $organization AND outbox_id = $outbox;
                """;
            Add(update, "$generation", generationId);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$outbox", outboxId);
            update.ExecuteNonQuery();
            var updated = ReadReportOutboxRow(
                connection, transaction, organizationId, outboxId);
            transaction.Commit();
            return updated;
        }
    }

    public ReportOutboxFailure? FailReportOutboxDispatch(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string errorCode,
        bool retryable,
        int maxAttempts,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        if (string.IsNullOrWhiteSpace(errorCode)
            || errorCode.Length > 100
            || errorCode.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                  || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException("The report outbox error code is invalid.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadReportOutboxRow(
                connection, transaction, organizationId, outboxId);
            if (current is null
                || !string.Equals(
                    current.Status, OperationsOutboxStatuses.Dispatching, StringComparison.Ordinal)
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            var final = !retryable || current.Attempts >= Math.Max(1, maxAttempts);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = final
                    ? """
                      UPDATE operations_report_outbox
                      SET status = 'failed',
                          parameters_json = NULL,
                          last_error_code = $error,
                          lease_owner = NULL,
                          lease_expires_at = NULL,
                          next_attempt_at = $now,
                          updated_at = $now
                      WHERE organization_id = $organization AND outbox_id = $outbox;
                      """
                    : """
                      UPDATE operations_report_outbox
                      SET status = 'pending',
                          last_error_code = $error,
                          lease_owner = NULL,
                          lease_expires_at = NULL,
                          next_attempt_at = $next,
                          updated_at = $now
                      WHERE organization_id = $organization AND outbox_id = $outbox;
                      """;
                Add(update, "$error", errorCode);
                Add(update, "$next", Timestamp(nextAttemptAt));
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                update.ExecuteNonQuery();
            }

            var updated = ReadReportOutboxRow(
                connection, transaction, organizationId, outboxId)!;
            transaction.Commit();
            return new ReportOutboxFailure(updated, final);
        }
    }

    private static ReportOutboxRecord? ReadReportOutboxRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string outboxId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ReportOutboxColumns}
            FROM operations_report_outbox
            WHERE organization_id = $organization AND outbox_id = $outbox;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$outbox", outboxId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadReportOutbox(reader) : null;
    }

    private static ReportOutboxRecord? ReadReportOutboxByRequestKey(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string requestKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ReportOutboxColumns}
            FROM operations_report_outbox
            WHERE organization_id = $organization AND request_key = $key;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$key", requestKey);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadReportOutbox(reader) : null;
    }

    private static ReportOutboxRecord ReadReportOutbox(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt32(4),
            reader.GetInt32(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetString(8),
            reader.GetInt32(9),
            reader.GetString(10),
            reader.GetInt32(11),
            reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            ParseTimestamp(reader.GetString(16)),
            reader.GetString(17),
            reader.GetString(18),
            reader.GetInt32(19),
            reader.IsDBNull(20) ? null : reader.GetString(20),
            reader.IsDBNull(21) ? null : ParseTimestamp(reader.GetString(21)),
            ParseTimestamp(reader.GetString(22)),
            reader.IsDBNull(23) ? null : reader.GetString(23),
            reader.IsDBNull(24) ? null : reader.GetString(24),
            ParseTimestamp(reader.GetString(25)),
            ParseTimestamp(reader.GetString(26)),
            reader.IsDBNull(27) ? null : ParseTimestamp(reader.GetString(27)));
}
