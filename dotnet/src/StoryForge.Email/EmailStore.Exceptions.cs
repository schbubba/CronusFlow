using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

public sealed partial class EmailStore
{
    public EmailSendExceptionRecord? GetException(string organizationId, string exceptionId)
    {
        organizationId = RequireOrganization(organizationId);
        exceptionId = RequireId(exceptionId, "exceptionId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ExceptionColumns}
                FROM email_send_exceptions
                WHERE organization_id = $organization AND exception_id = $exception;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$exception", exceptionId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? MapException(reader) : null;
        }
    }

    public IReadOnlyList<EmailSendExceptionRecord> ListExceptions(
        string organizationId,
        string? status = null,
        int limit = 50)
    {
        organizationId = RequireOrganization(organizationId);
        limit = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ExceptionColumns}
                FROM email_send_exceptions
                WHERE organization_id = $organization
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at DESC, exception_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", status);
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailSendExceptionRecord>();
            while (reader.Read())
            {
                rows.Add(MapException(reader));
            }

            return rows;
        }
    }

    public EmailSendExceptionRecord ResolveException(
        string organizationId,
        string exceptionId,
        string actorUserId,
        string note,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        exceptionId = RequireId(exceptionId, "exceptionId");
        actorUserId = RequireId(actorUserId, "actorUserId");
        note = (note ?? string.Empty).Trim();
        if (note.Length is < 1 or > 500 || note.Any(char.IsControl))
        {
            throw new EmailValidationException("resolutionNote must be bounded printable text.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = GetExceptionInTransaction(connection, transaction, organizationId, exceptionId)
                ?? throw new EmailNotFoundException("The email send exception was not found.");
            if (current.Status != EmailSendExceptionStatuses.Open)
            {
                throw new EmailStateException(
                    "email.send_exception.already_resolved",
                    "The email send exception is already resolved.");
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE email_send_exceptions
                SET status = 'resolved',
                    resolution_note = $note,
                    resolved_by_user_id = $actor,
                    resolved_at = $now,
                    updated_at = $now
                WHERE organization_id = $organization AND exception_id = $exception;
                """;
            Add(update, "$note", note);
            Add(update, "$actor", actorUserId);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$exception", exceptionId);
            update.ExecuteNonQuery();
            transaction.Commit();
            return GetException(organizationId, exceptionId)!;
        }
    }

    public EmailSendExceptionRecord OpenAuditGapException(
        string organizationId,
        string sendId,
        DateTimeOffset now) =>
        OpenExceptionInternal(
            organizationId,
            sendId,
            EmailSendReasonCodes.AuditGap,
            "The provider-accepted send could not be recorded in the audit trail.",
            retryable: false,
            now);

    public EmailSendExceptionRecord OpenExceptionInternal(
        string organizationId,
        string sendId,
        string reasonCode,
        string detail,
        bool retryable,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        sendId = RequireId(sendId, "sendId");
        reasonCode = RequireErrorCode(reasonCode);
        detail = BoundError(detail);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var send = ReadSend(connection, transaction, organizationId, sendId)
                ?? throw new EmailNotFoundException("The email send was not found.");
            var record = OpenException(
                connection,
                transaction,
                organizationId,
                sendId,
                send.ConnectionId,
                reasonCode,
                detail,
                retryable,
                now);
            transaction.Commit();
            return record;
        }
    }

    private EmailSendExceptionRecord OpenException(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string sendId,
        string connectionId,
        string reasonCode,
        string detail,
        bool retryable,
        DateTimeOffset now)
    {
        using (var existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = $"""
                SELECT {ExceptionColumns}
                FROM email_send_exceptions
                WHERE organization_id = $organization AND send_id = $send
                  AND status = 'open'
                LIMIT 1;
                """;
            Add(existing, "$organization", organizationId);
            Add(existing, "$send", sendId);
            using var reader = existing.ExecuteReader();
            if (reader.Read())
            {
                return MapException(reader);
            }
        }

        var record = new EmailSendExceptionRecord(
            organizationId,
            EmailIds.NewExceptionId(),
            sendId,
            connectionId,
            EmailSendExceptionStatuses.Open,
            reasonCode,
            detail,
            retryable,
            null,
            null,
            now,
            now,
            null);
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"""
            INSERT INTO email_send_exceptions ({ExceptionColumns})
            VALUES ($organization, $exception, $send, $connection, $status, $code,
                $detail, $retryable, $note, $resolvedBy, $createdAt, $updatedAt, $resolvedAt);
            """;
        BindException(insert, record);
        insert.ExecuteNonQuery();
        return record;
    }

    private static EmailSendExceptionRecord? GetExceptionInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string exceptionId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ExceptionColumns} FROM email_send_exceptions
            WHERE organization_id = $organization AND exception_id = $exception;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$exception", exceptionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? MapException(reader) : null;
    }

    private static EmailSendExceptionRecord MapException(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetInt32(7) == 1,
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)),
            reader.IsDBNull(12) ? null : ParseTimestamp(reader.GetString(12)));

    private static void BindException(SqliteCommand command, EmailSendExceptionRecord exception)
    {
        Add(command, "$organization", exception.OrganizationId);
        Add(command, "$exception", exception.ExceptionId);
        Add(command, "$send", exception.SendId);
        Add(command, "$connection", exception.ConnectionId);
        Add(command, "$status", exception.Status);
        Add(command, "$code", exception.ReasonCode);
        Add(command, "$detail", exception.Detail);
        Add(command, "$retryable", exception.Retryable ? 1 : 0);
        Add(command, "$note", exception.ResolutionNote);
        Add(command, "$resolvedBy", exception.ResolvedByUserId);
        Add(command, "$createdAt", Timestamp(exception.CreatedAt));
        Add(command, "$updatedAt", Timestamp(exception.UpdatedAt));
        Add(command, "$resolvedAt", exception.ResolvedAt is null
            ? null
            : Timestamp(exception.ResolvedAt.Value));
    }

    private static string RequireErrorCode(string? value)
    {
        var code = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (code.Length is < 1 or > 64
            || code.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new EmailValidationException("errorCode must be a safe error code.");
        }

        return code;
    }

    private static string BoundError(string? value)
    {
        var text = (value ?? "The email operation failed.").Trim();
        if (text.Length is < 1 or > 500 || text.Any(char.IsControl))
        {
            return "The email operation failed.";
        }

        return text;
    }

    private static string? BoundOptional(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length > max || text.Any(char.IsControl))
        {
            throw new EmailValidationException("Provider identifier is not valid.");
        }

        return text;
    }

    private static TimeSpan BackoffFor(int attempts)
    {
        var seconds = 30 * Math.Pow(2, Math.Max(0, attempts - 1));
        return TimeSpan.FromSeconds(Math.Min(seconds, 15 * 60));
    }
}
