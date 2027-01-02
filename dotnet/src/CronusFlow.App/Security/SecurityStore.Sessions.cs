namespace CronusFlow.App.Security;

internal sealed partial class SecurityStore
{
    public void CreateSession(SessionRecord session)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO sessions
                    (id_hash, actor, scopes, csrf_hash, kind, created_at, expires_at, user_id, organization_id)
                VALUES ($id, $actor, $scopes, $csrf, $kind, $created, $expires, $user, $org)
                """;
            Add(command, "$id", session.IdHash);
            Add(command, "$actor", session.Actor);
            Add(command, "$scopes", string.Join(' ', session.Scopes));
            Add(command, "$csrf", session.CsrfHash);
            Add(command, "$kind", session.Kind);
            Add(command, "$created", session.CreatedAt);
            Add(command, "$expires", session.ExpiresAt);
            Add(command, "$user", UserId(session.UserId));
            Add(command, "$org", session.OrganizationId);
            command.ExecuteNonQuery();
        }
    }

    public SessionRecord? FindSession(string idHash, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id_hash, actor, scopes, csrf_hash, kind, created_at,
                    expires_at, revoked_at, user_id, organization_id
                FROM sessions WHERE id_hash = $id
                """;
            Add(command, "$id", idHash);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var session = ReadSession(reader);
            return session.RevokedAt is null && session.ExpiresAt > now ? session : null;
        }
    }

    public bool RevokeSession(string idHash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE sessions SET revoked_at = $now WHERE id_hash = $id AND revoked_at IS NULL";
            Add(command, "$now", DateTimeOffset.UtcNow);
            Add(command, "$id", idHash);
            return command.ExecuteNonQuery() > 0;
        }
    }

    public IReadOnlyList<SessionRecord> ListDevices()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id_hash, actor, scopes, csrf_hash, kind, created_at,
                    expires_at, revoked_at, user_id, organization_id
                FROM sessions WHERE kind = 'device' ORDER BY created_at DESC
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<SessionRecord>();
            while (reader.Read())
            {
                rows.Add(ReadSession(reader));
            }

            return rows;
        }
    }

    public void RestoreSession(string idHash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE sessions SET revoked_at = NULL WHERE id_hash = $id";
            Add(command, "$id", idHash);
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<string> SnapshotActiveSessions()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT id_hash FROM sessions WHERE revoked_at IS NULL";
            using var reader = command.ExecuteReader();
            var ids = new List<string>();
            while (reader.Read())
            {
                ids.Add(reader.GetString(0));
            }

            return ids;
        }
    }
}
