using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CronusFlow.Platform;
using Microsoft.Data.Sqlite;

namespace CronusFlow.Identity;

/// <summary>
/// Shared hosted session store. Sessions and CSRF bindings are stored by hash
/// in a SQLite database so separate host instances can share and revoke them.
/// </summary>
public sealed class HostedSessionStore : IHostedSessionStore
{
    public const int SchemaVersion = 1;

    private const string SchemaTable = "hosted_session_schema";
    private const string SessionsTable = "hosted_sessions";
    private const string SessionColumns =
        "session_id, plane, issuer, subject, user_id, email, email_verified, display_name, "
        + "mfa_verified, auth_time, created_at, expires_at, last_rotated_at, revoked_at, rotation_count";

    private readonly IPlatformClock _clock;
    private readonly string _connectionString;

    public HostedSessionStore(string databasePath, IPlatformClock clock)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A session database path is required.", nameof(databasePath));
        }

        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        DatabasePath = Path.GetFullPath(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 5,
        }.ToString();
    }

    public string DatabasePath { get; }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteNonQueryAsync(
            connection,
            "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;",
            cancellationToken).ConfigureAwait(false);

        await using var transaction = connection.BeginTransaction(
            System.Data.IsolationLevel.Serializable,
            deferred: false);
        try
        {
            var schemaExists = await TableExistsAsync(connection, transaction, SchemaTable, cancellationToken)
                .ConfigureAwait(false);
            if (!schemaExists)
            {
                await ExecuteNonQueryAsync(
                    connection,
                    $"CREATE TABLE {SchemaTable} ("
                    + "id INTEGER PRIMARY KEY CHECK (id = 1), "
                    + "version INTEGER NOT NULL);",
                    cancellationToken,
                    transaction).ConfigureAwait(false);
                await ExecuteNonQueryAsync(
                    connection,
                    $"INSERT INTO {SchemaTable} (id, version) VALUES (1, @version);",
                    cancellationToken,
                    transaction,
                    ("@version", SchemaVersion)).ConfigureAwait(false);
            }
            else
            {
                var version = await ReadSchemaVersionAsync(connection, transaction, cancellationToken)
                    .ConfigureAwait(false);
                if (version != SchemaVersion)
                {
                    throw new HostedIdentityException(
                        HostedIdentityErrorCodes.InvalidConfiguration,
                        500,
                        $"Hosted session schema version {version} is not supported; expected {SchemaVersion}.");
                }
            }

            await ExecuteNonQueryAsync(
                connection,
                $"CREATE TABLE IF NOT EXISTS {SessionsTable} ("
                + "session_id TEXT PRIMARY KEY, "
                + "token_hash TEXT NOT NULL UNIQUE, "
                + "csrf_hash TEXT NOT NULL, "
                + "plane TEXT NOT NULL, "
                + "issuer TEXT NOT NULL, "
                + "subject TEXT NOT NULL, "
                + "user_id TEXT NOT NULL, "
                + "email TEXT NOT NULL, "
                + "email_verified INTEGER NOT NULL, "
                + "display_name TEXT NOT NULL, "
                + "mfa_verified INTEGER NOT NULL, "
                + "auth_time TEXT NULL, "
                + "created_at TEXT NOT NULL, "
                + "expires_at TEXT NOT NULL, "
                + "last_rotated_at TEXT NOT NULL, "
                + "revoked_at TEXT NULL, "
                + "rotation_count INTEGER NOT NULL);",
                cancellationToken,
                transaction).ConfigureAwait(false);
            await ExecuteNonQueryAsync(
                connection,
                $"CREATE INDEX IF NOT EXISTS ix_{SessionsTable}_principal "
                + "ON hosted_sessions (plane, user_id, expires_at);",
                cancellationToken,
                transaction).ConfigureAwait(false);
            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public async Task<HostedSessionTokens> CreateAsync(
        CreateHostedSessionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateCreateRequest(request);

        var now = _clock.UtcNow;
        var lifetime = request.Lifetime ?? TimeSpan.FromHours(12);
        if (lifetime <= TimeSpan.Zero)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                400,
                "A session lifetime must be greater than zero.");
        }

        var session = new HostedSessionRecord
        {
            SessionId = $"hsess_{Guid.NewGuid():N}",
            Plane = request.Plane,
            Issuer = request.Issuer,
            Subject = request.Subject,
            UserId = request.UserId,
            Email = request.Email,
            EmailVerified = request.EmailVerified,
            DisplayName = request.DisplayName,
            MfaVerified = request.MfaVerified,
            AuthTime = request.AuthTime,
            CreatedAt = now,
            ExpiresAt = now.Add(lifetime),
            LastRotatedAt = now,
            RotationCount = 0,
        };
        var sessionToken = CreateToken();
        var csrfToken = CreateToken();

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await EnsureInitializedAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(
            System.Data.IsolationLevel.Serializable,
            deferred: false);
        try
        {
            await ExecuteNonQueryAsync(
                connection,
                $"INSERT INTO {SessionsTable} ("
                + "session_id, token_hash, csrf_hash, plane, issuer, subject, user_id, email, "
                + "email_verified, display_name, mfa_verified, auth_time, created_at, expires_at, "
                + "last_rotated_at, revoked_at, rotation_count) "
                + "VALUES (@session_id, @token_hash, @csrf_hash, @plane, @issuer, @subject, @user_id, "
                + "@email, @email_verified, @display_name, @mfa_verified, @auth_time, @created_at, "
                + "@expires_at, @last_rotated_at, NULL, 0);",
                cancellationToken,
                transaction,
                ("@session_id", session.SessionId),
                ("@token_hash", HashToken(sessionToken)),
                ("@csrf_hash", HashToken(csrfToken)),
                ("@plane", session.Plane),
                ("@issuer", session.Issuer),
                ("@subject", session.Subject),
                ("@user_id", session.UserId),
                ("@email", session.Email),
                ("@email_verified", session.EmailVerified ? 1 : 0),
                ("@display_name", session.DisplayName),
                ("@mfa_verified", session.MfaVerified ? 1 : 0),
                ("@auth_time", FormatTime(session.AuthTime)),
                ("@created_at", FormatTime(session.CreatedAt)),
                ("@expires_at", FormatTime(session.ExpiresAt)),
                ("@last_rotated_at", FormatTime(session.LastRotatedAt))).ConfigureAwait(false);
            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }

        return new HostedSessionTokens(sessionToken, csrfToken, session);
    }

    public async Task<HostedSessionRecord?> GetByTokenAsync(
        string sessionToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
        {
            return null;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await EnsureInitializedAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SessionColumns} FROM {SessionsTable} WHERE token_hash = @token_hash;";
        command.Parameters.AddWithValue("@token_hash", HashToken(sessionToken));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var record = ReadRecord(reader);
        if (record.RevokedAt is not null || record.ExpiresAt <= _clock.UtcNow)
        {
            return null;
        }

        return record;
    }

    public async Task<HostedSessionTokens> RotateAsync(
        string sessionToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
        {
            throw SessionError(HostedIdentityErrorCodes.SessionInvalid, "The session is not valid.");
        }

        var now = _clock.UtcNow;
        var oldHash = HashToken(sessionToken);
        var newSessionToken = CreateToken();
        var newCsrfToken = CreateToken();

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await EnsureInitializedAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(
            System.Data.IsolationLevel.Serializable,
            deferred: false);
        try
        {
            HostedSessionRecord? current = null;
            await using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"SELECT {SessionColumns} FROM {SessionsTable} WHERE token_hash = @token_hash;";
                select.Parameters.AddWithValue("@token_hash", oldHash);
                await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    current = ReadRecord(reader);
                }
            }

            if (current is null)
            {
                throw SessionError(HostedIdentityErrorCodes.SessionInvalid, "The session is not valid.");
            }

            if (current.RevokedAt is not null)
            {
                throw SessionError(HostedIdentityErrorCodes.SessionRevoked, "The session has been revoked.");
            }

            if (current.ExpiresAt <= now)
            {
                throw SessionError(HostedIdentityErrorCodes.SessionExpired, "The session has expired.");
            }

            var rotated = current with
            {
                LastRotatedAt = now,
                RotationCount = current.RotationCount + 1,
            };
            int changed;
            await using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    $"UPDATE {SessionsTable} SET token_hash = @new_token_hash, csrf_hash = @new_csrf_hash, "
                    + "last_rotated_at = @last_rotated_at, rotation_count = @rotation_count "
                    + "WHERE session_id = @session_id AND token_hash = @old_token_hash AND revoked_at IS NULL;";
                update.Parameters.AddWithValue("@new_token_hash", HashToken(newSessionToken));
                update.Parameters.AddWithValue("@new_csrf_hash", HashToken(newCsrfToken));
                update.Parameters.AddWithValue("@last_rotated_at", FormatTime(now));
                update.Parameters.AddWithValue("@rotation_count", rotated.RotationCount);
                update.Parameters.AddWithValue("@session_id", current.SessionId);
                update.Parameters.AddWithValue("@old_token_hash", oldHash);
                changed = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (changed != 1)
            {
                throw SessionError(HostedIdentityErrorCodes.SessionInvalid, "The session is not valid.");
            }

            transaction.Commit();
            return new HostedSessionTokens(newSessionToken, newCsrfToken, rotated);
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public async Task<bool> ValidateCsrfAsync(
        string sessionToken,
        string csrfToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionToken) || string.IsNullOrWhiteSpace(csrfToken))
        {
            return false;
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await EnsureInitializedAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT csrf_hash, expires_at, revoked_at FROM {SessionsTable} WHERE token_hash = @token_hash;";
        command.Parameters.AddWithValue("@token_hash", HashToken(sessionToken));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var storedHash = reader.GetString(0);
        var expiresAt = ParseTime(reader.GetString(1));
        var revoked = !reader.IsDBNull(2);
        if (revoked || expiresAt <= _clock.UtcNow)
        {
            return false;
        }

        return FixedTimeEquals(HashToken(csrfToken), storedHash);
    }

    public async Task<bool> RevokeAsync(
        string sessionToken,
        CancellationToken cancellationToken = default)
    {
        if (!IsPlausibleToken(sessionToken))
        {
            return false;
        }

        var now = _clock.UtcNow;
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await EnsureInitializedAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(
            System.Data.IsolationLevel.Serializable,
            deferred: false);
        try
        {
            int changed;
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText =
                    $"UPDATE {SessionsTable} SET revoked_at = @revoked_at "
                    + "WHERE token_hash = @token_hash AND revoked_at IS NULL AND expires_at > @now;";
                command.Parameters.AddWithValue("@revoked_at", FormatTime(now));
                command.Parameters.AddWithValue("@token_hash", HashToken(sessionToken));
                command.Parameters.AddWithValue("@now", FormatTime(now));
                changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            transaction.Commit();
            return changed == 1;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public async Task<bool> RevokeByIdAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        var now = _clock.UtcNow;
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await EnsureInitializedAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(
            System.Data.IsolationLevel.Serializable,
            deferred: false);
        try
        {
            int changed;
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText =
                    $"UPDATE {SessionsTable} SET revoked_at = @revoked_at "
                    + "WHERE session_id = @session_id AND revoked_at IS NULL AND expires_at > @now;";
                command.Parameters.AddWithValue("@revoked_at", FormatTime(now));
                command.Parameters.AddWithValue("@session_id", sessionId);
                command.Parameters.AddWithValue("@now", FormatTime(now));
                changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            transaction.Commit();
            return changed == 1;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public async Task<int> RevokeAllForPrincipalAsync(
        string plane,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(plane) || string.IsNullOrWhiteSpace(userId))
        {
            return 0;
        }

        var now = _clock.UtcNow;
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await EnsureInitializedAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(
            System.Data.IsolationLevel.Serializable,
            deferred: false);
        try
        {
            int changed;
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText =
                    $"UPDATE {SessionsTable} SET revoked_at = @revoked_at "
                    + "WHERE plane = @plane AND user_id = @user_id AND revoked_at IS NULL AND expires_at > @now;";
                command.Parameters.AddWithValue("@revoked_at", FormatTime(now));
                command.Parameters.AddWithValue("@plane", plane);
                command.Parameters.AddWithValue("@user_id", userId);
                command.Parameters.AddWithValue("@now", FormatTime(now));
                changed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            transaction.Commit();
            return changed;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public async Task<IReadOnlyList<HostedSessionRecord>> ListActiveAsync(
        string plane,
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(plane) || string.IsNullOrWhiteSpace(userId))
        {
            return [];
        }

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await EnsureInitializedAsync(connection, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {SessionColumns} FROM {SessionsTable} "
            + "WHERE plane = @plane AND user_id = @user_id AND revoked_at IS NULL AND expires_at > @now "
            + "ORDER BY created_at, session_id;";
        command.Parameters.AddWithValue("@plane", plane);
        command.Parameters.AddWithValue("@user_id", userId);
        command.Parameters.AddWithValue("@now", FormatTime(_clock.UtcNow));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var records = new List<HostedSessionRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            records.Add(ReadRecord(reader));
        }

        return records;
    }

    private static void ValidateCreateRequest(CreateHostedSessionRequest request)
    {
        if (!IdentityPlanes.All.Contains(request.Plane, StringComparer.Ordinal)
            || string.IsNullOrWhiteSpace(request.Issuer)
            || string.IsNullOrWhiteSpace(request.Subject)
            || string.IsNullOrWhiteSpace(request.UserId)
            || string.IsNullOrWhiteSpace(request.Email)
            || string.IsNullOrWhiteSpace(request.DisplayName))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                400,
                "A hosted session requires a valid plane, issuer, subject, user, email and display name.");
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteNonQueryAsync(
            connection,
            "PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;",
            cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static async Task EnsureInitializedAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        if (!await TableExistsAsync(connection, transaction: null, SchemaTable, cancellationToken)
                .ConfigureAwait(false))
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                500,
                "The hosted session store is not initialized.");
        }

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT version FROM {SchemaTable} WHERE id = 1;";
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is not long version || version != SchemaVersion)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                500,
                "The hosted session store schema version is not supported.");
        }
    }

    private static async Task<bool> TableExistsAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string tableName,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name;";
        command.Parameters.AddWithValue("@name", tableName);
        var count = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return count is long value && value > 0;
    }

    private static async Task<long> ReadSchemaVersionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT version FROM {SchemaTable} WHERE id = 1;";
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is not long version)
        {
            throw new HostedIdentityException(
                HostedIdentityErrorCodes.InvalidConfiguration,
                500,
                "The hosted session store schema version is missing.");
        }

        return version;
    }

    private static async Task ExecuteNonQueryAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken,
        SqliteTransaction? transaction = null,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static HostedSessionRecord ReadRecord(SqliteDataReader reader) =>
        new()
        {
            SessionId = reader.GetString(0),
            Plane = reader.GetString(1),
            Issuer = reader.GetString(2),
            Subject = reader.GetString(3),
            UserId = reader.GetString(4),
            Email = reader.GetString(5),
            EmailVerified = reader.GetInt64(6) != 0,
            DisplayName = reader.GetString(7),
            MfaVerified = reader.GetInt64(8) != 0,
            AuthTime = reader.IsDBNull(9) ? null : ParseTime(reader.GetString(9)),
            CreatedAt = ParseTime(reader.GetString(10)),
            ExpiresAt = ParseTime(reader.GetString(11)),
            LastRotatedAt = ParseTime(reader.GetString(12)),
            RevokedAt = reader.IsDBNull(13) ? null : ParseTime(reader.GetString(13)),
            RotationCount = (int)reader.GetInt64(14),
        };

    private static string CreateToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static bool IsPlausibleToken(string? token) =>
        !string.IsNullOrWhiteSpace(token)
        && token.Length is >= 32 and <= 256
        && token.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static bool FixedTimeEquals(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return leftBytes.Length == rightBytes.Length
            && CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    private static object FormatTime(DateTimeOffset? value) =>
        value.HasValue
            ? value.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            : DBNull.Value;

    private static DateTimeOffset ParseTime(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static HostedIdentityException SessionError(string code, string message) =>
        new(code, 401, message);
}
