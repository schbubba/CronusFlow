using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using CronusFlow.Core.Time;

namespace CronusFlow.Conductor.Workflows.Runs;

public partial class WorkflowRunStore
{
    public const int MinimumApprovalDueSeconds = 60;

    public const int MaximumApprovalDueSeconds = 2_592_000;

    /// <summary>Creates the additive approval-round table and indexes.</summary>
    private static void EnsureApprovalRounds(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS approval_rounds (
                approval_round_id TEXT PRIMARY KEY,
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                round INTEGER NOT NULL CHECK (round > 0),
                opened_at TEXT NOT NULL,
                due_at TEXT NULL,
                time_zone TEXT NULL,
                closed_at TEXT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS approval_rounds_run_step_round
                ON approval_rounds (run_id, step_id, round);
            CREATE INDEX IF NOT EXISTS approval_rounds_open_due
                ON approval_rounds (closed_at, due_at, run_id);
            """;
        command.ExecuteNonQuery();
    }

    private static WorkflowApprovalRecord ReadApprovalRecord(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            ParseTimestamp(reader.GetString(5)),
            reader.GetInt32(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : ParseTimestamp(reader.GetString(8)),
            reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)),
            reader.IsDBNull(10) ? null : reader.GetString(10));

    private static WorkflowApprovalRoundRecord ReadApprovalRoundRecord(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            ParseTimestamp(reader.GetString(4)),
            reader.IsDBNull(5) ? null : ParseTimestamp(reader.GetString(5)),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)));

    private static WorkflowApprovalRoundRecord? ReadOpenApprovalRound(
        SqliteConnection connection,
        string runId,
        string stepId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT approval_round_id, run_id, step_id, round, opened_at,
                   due_at, time_zone, closed_at
            FROM approval_rounds
            WHERE run_id = $id AND step_id = $step AND closed_at IS NULL
            ORDER BY round DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$step", stepId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadApprovalRoundRecord(reader) : null;
    }

    /// <summary>The open approval interval for one pending step, or null for an old run.</summary>
    public WorkflowApprovalRoundRecord? GetOpenApprovalRound(string runId, string stepId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(stepId);
        using var connection = Open();
        return ReadOpenApprovalRound(connection, runId, stepId);
    }

    /// <summary>Every approval interval for a run, oldest round first.</summary>
    public IReadOnlyList<WorkflowApprovalRoundRecord> GetApprovalRounds(string runId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT approval_round_id, run_id, step_id, round, opened_at,
                   due_at, time_zone, closed_at
            FROM approval_rounds
            WHERE run_id = $id
            ORDER BY opened_at, step_id, round;
            """;
        command.Parameters.AddWithValue("$id", runId);
        using var reader = command.ExecuteReader();
        var rounds = new List<WorkflowApprovalRoundRecord>();
        while (reader.Read())
        {
            rounds.Add(ReadApprovalRoundRecord(reader));
        }

        return rounds;
    }

    /// <summary>
    /// Moves a run to waiting_for_approval, appends the event and opens exactly
    /// one approval_rounds interval in one transaction.
    /// </summary>
    public void OpenApprovalGate(
        string runId,
        string stepId,
        int? dueInSeconds,
        string? dueTimeZone,
        string? fallbackTimeZone)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(stepId);

        DateTimeOffset openedAt = DateTimeOffset.UtcNow;
        DateTimeOffset? dueAt = null;
        string? timeZone = null;
        if (dueInSeconds is { } seconds)
        {
            if (seconds is < MinimumApprovalDueSeconds or > MaximumApprovalDueSeconds)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(dueInSeconds),
                    $"dueInSeconds must be between {MinimumApprovalDueSeconds} and {MaximumApprovalDueSeconds}.");
            }

            if (!string.IsNullOrWhiteSpace(dueTimeZone))
            {
                timeZone = PlatformTimeZones.RequireIana(dueTimeZone);
            }
            else
            {
                try
                {
                    timeZone = PlatformTimeZones.RequireIana(fallbackTimeZone);
                }
                catch (ArgumentException)
                {
                    timeZone = PlatformTimeZones.Default;
                }
            }

            dueAt = openedAt.AddSeconds(seconds);
        }

        var now = Timestamp(openedAt);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var round = NextApprovalRound(connection, transaction, runId, stepId);
        var approvalRoundId = "apr_" + Guid.NewGuid().ToString("N");
        using (var insertRound = connection.CreateCommand())
        {
            insertRound.Transaction = transaction;
            insertRound.CommandText = """
                INSERT INTO approval_rounds (
                    approval_round_id, run_id, step_id, round, opened_at,
                    due_at, time_zone, closed_at)
                VALUES ($roundId, $runId, $stepId, $round, $openedAt,
                    $dueAt, $timeZone, NULL);
                """;
            insertRound.Parameters.AddWithValue("$roundId", approvalRoundId);
            insertRound.Parameters.AddWithValue("$runId", runId);
            insertRound.Parameters.AddWithValue("$stepId", stepId);
            insertRound.Parameters.AddWithValue("$round", round);
            insertRound.Parameters.AddWithValue("$openedAt", now);
            insertRound.Parameters.AddWithValue(
                "$dueAt",
                dueAt is { } due ? Timestamp(due) : (object)DBNull.Value);
            insertRound.Parameters.AddWithValue(
                "$timeZone",
                (object?)timeZone ?? DBNull.Value);
            insertRound.ExecuteNonQuery();
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE runs SET status = $status, error = NULL, updated_at = $now
                WHERE run_id = $id;
                """;
            update.Parameters.AddWithValue("$status", WorkflowRunStatuses.WaitingForApproval);
            update.Parameters.AddWithValue("$now", now);
            update.Parameters.AddWithValue("$id", runId);
            update.ExecuteNonQuery();
        }

        var transitionPayload = new { stepId };
        var transitionSequence = InsertEvent(
            connection,
            transaction,
            runId,
            "run.waiting_for_approval",
            transitionPayload);
        var scope = ReadRunScope(connection, transaction, runId);
        transaction.Commit();
        NotifyCommitted(new WorkflowRunLifecycleNotification(
            runId,
            scope.OrganizationId,
            scope.ProjectId,
            WorkflowRunStatuses.WaitingForApproval,
            null,
            transitionSequence,
            "run.waiting_for_approval",
            JsonSerializer.Serialize(transitionPayload, Json),
            DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Records a real pending-gate decision, closes its open approval round and
    /// applies the resulting run transition and change-request resets in one
    /// transaction. Returns false when that round already has a decision.
    /// </summary>
    public bool DecideApproval(
        string runId,
        string stepId,
        int round,
        string decision,
        string actor,
        string? note,
        IReadOnlyList<string>? resetSteps = null,
        string? reviseStepId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(stepId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        if (decision is not ("approved" or "rejected" or "changes_requested"))
        {
            throw new ArgumentException(
                "decision must be 'approved', 'rejected' or 'changes_requested'.",
                nameof(decision));
        }

        if (round <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(round));
        }

        if (decision == "changes_requested" && string.IsNullOrWhiteSpace(note))
        {
            throw new ArgumentException("A change request needs a note.", nameof(note));
        }

        var decidedAt = DateTimeOffset.UtcNow;
        var now = Timestamp(decidedAt);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using (var insertApproval = connection.CreateCommand())
        {
            insertApproval.Transaction = transaction;
            insertApproval.CommandText = """
                INSERT OR IGNORE INTO approvals (
                    run_id, step_id, round, decision, actor, note, decided_at)
                VALUES ($id, $step, $round, $decision, $actor, $note, $now);
                """;
            insertApproval.Parameters.AddWithValue("$id", runId);
            insertApproval.Parameters.AddWithValue("$step", stepId);
            insertApproval.Parameters.AddWithValue("$round", round);
            insertApproval.Parameters.AddWithValue("$decision", decision);
            insertApproval.Parameters.AddWithValue("$actor", actor);
            insertApproval.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
            insertApproval.Parameters.AddWithValue("$now", now);
            if (insertApproval.ExecuteNonQuery() == 0)
            {
                transaction.Rollback();
                return false;
            }
        }

        InsertEvent(
            connection,
            transaction,
            runId,
            "approval.recorded",
            new { stepId, round, decision, actor });
        using (var closeRound = connection.CreateCommand())
        {
            closeRound.Transaction = transaction;
            closeRound.CommandText = """
                UPDATE approval_rounds SET closed_at = $now
                WHERE run_id = $id AND step_id = $step AND round = $round
                  AND closed_at IS NULL;
                """;
            closeRound.Parameters.AddWithValue("$id", runId);
            closeRound.Parameters.AddWithValue("$step", stepId);
            closeRound.Parameters.AddWithValue("$round", round);
            closeRound.Parameters.AddWithValue("$now", now);
            closeRound.ExecuteNonQuery();
        }

        var reset = new List<string>();
        if (decision == "changes_requested")
        {
            var reason = $"Step '{stepId}' asked for changes: {note}";
            foreach (var resetStep in resetSteps ?? [])
            {
                var attempt = LatestStepAttempt(connection, transaction, runId, resetStep);
                if (attempt is null)
                {
                    continue;
                }

                using (var supersede = connection.CreateCommand())
                {
                    supersede.Transaction = transaction;
                    supersede.CommandText = """
                        UPDATE run_steps
                        SET status = $status, diagnostics_json = $diagnostics
                        WHERE run_id = $id AND step_id = $step AND attempt = $attempt;
                        """;
                    supersede.Parameters.AddWithValue(
                        "$status",
                        WorkflowRunStatuses.Superseded);
                    supersede.Parameters.AddWithValue(
                        "$diagnostics",
                        JsonSerializer.Serialize(new[] { reason }, Json));
                    supersede.Parameters.AddWithValue("$id", runId);
                    supersede.Parameters.AddWithValue("$step", resetStep);
                    supersede.Parameters.AddWithValue("$attempt", attempt.Value);
                    supersede.ExecuteNonQuery();
                }

                InsertEvent(
                    connection,
                    transaction,
                    runId,
                    "step.superseded",
                    new
                    {
                        stepId = resetStep,
                        attempt = attempt.Value,
                        diagnostics = new[] { reason },
                    });
                reset.Add(resetStep);

                var nextRound = NextApprovalRoundAfterHistory(
                    connection,
                    transaction,
                    runId,
                    resetStep);
                if (nextRound is null)
                {
                    continue;
                }

                using (var synthetic = connection.CreateCommand())
                {
                    synthetic.Transaction = transaction;
                    synthetic.CommandText = """
                        INSERT INTO approvals (
                            run_id, step_id, round, decision, actor, note, decided_at)
                        VALUES ($id, $step, $round, 'changes_requested',
                            'system', $note, $now);
                        """;
                    synthetic.Parameters.AddWithValue("$id", runId);
                    synthetic.Parameters.AddWithValue("$step", resetStep);
                    synthetic.Parameters.AddWithValue("$round", nextRound.Value);
                    synthetic.Parameters.AddWithValue(
                        "$note",
                        $"Re-opened by the change request on step '{stepId}'.");
                    synthetic.Parameters.AddWithValue("$now", now);
                    synthetic.ExecuteNonQuery();
                }

                InsertEvent(
                    connection,
                    transaction,
                    runId,
                    "approval.recorded",
                    new
                    {
                        stepId = resetStep,
                        round = nextRound.Value,
                        decision = "changes_requested",
                        actor = "system",
                    });
            }
        }

        string status;
        string? error;
        string eventType;
        object payload;
        if (decision == "approved")
        {
            status = WorkflowRunStatuses.Running;
            error = null;
            eventType = "run.resumed";
            payload = new { stepId, actor };
        }
        else if (decision == "rejected")
        {
            status = WorkflowRunStatuses.Cancelled;
            error = "approval.rejected";
            eventType = "run.cancelled";
            payload = new { stepId, reason = "approval.rejected", actor };
        }
        else
        {
            status = WorkflowRunStatuses.Running;
            error = null;
            eventType = "run.changes_requested";
            payload = new
            {
                stepId,
                reviseStep = reviseStepId,
                note,
                resetSteps = reset.ToArray(),
            };
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE runs SET status = $status, error = $error, updated_at = $now
                WHERE run_id = $id;
                """;
            update.Parameters.AddWithValue("$status", status);
            update.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
            update.Parameters.AddWithValue("$now", now);
            update.Parameters.AddWithValue("$id", runId);
            update.ExecuteNonQuery();
        }

        var transitionSequence = InsertEvent(
            connection,
            transaction,
            runId,
            eventType,
            payload);
        var scope = ReadRunScope(connection, transaction, runId);
        transaction.Commit();
        NotifyCommitted(new WorkflowRunLifecycleNotification(
            runId,
            scope.OrganizationId,
            scope.ProjectId,
            status,
            error,
            transitionSequence,
            eventType,
            JsonSerializer.Serialize(payload, Json),
            DateTimeOffset.UtcNow));
        return true;
    }

    private static int NextApprovalRound(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId,
        string stepId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COALESCE(MAX(round), 0) + 1 FROM approvals
            WHERE run_id = $id AND step_id = $step;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$step", stepId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static int? NextApprovalRoundAfterHistory(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId,
        string stepId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(*), COALESCE(MAX(round), 0) FROM approvals
            WHERE run_id = $id AND step_id = $step;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$step", stepId);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetInt64(0) == 0)
        {
            return null;
        }

        return checked(reader.GetInt32(1) + 1);
    }

    private static int? LatestStepAttempt(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId,
        string stepId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT attempt FROM run_steps
            WHERE run_id = $id AND step_id = $step
            ORDER BY attempt DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$step", stepId);
        var value = command.ExecuteScalar();
        return value is null or DBNull
            ? null
            : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }
}
