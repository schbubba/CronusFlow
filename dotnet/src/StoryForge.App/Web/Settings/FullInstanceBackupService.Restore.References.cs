using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Core.Organizations;

namespace StoryForge.App.Web.Settings;

internal sealed partial class FullInstanceBackupService
{
    /// <summary>
    /// Verifies that every restored project, calendar and webhook row still
    /// points at an organization in the restored security database, so a
    /// backup cannot mix records into an unknown ownership scope. Older
    /// databases without these tables are skipped.
    /// </summary>
    private static void VerifyOrganizationReferences(string payload)
    {
        var referencedOrganizationIds = new HashSet<string>(StringComparer.Ordinal);
        AddProjectOrganizationIds(payload, referencedOrganizationIds);
        AddCalendarOrganizationIds(payload, referencedOrganizationIds);
        AddWebhookOrganizationIds(payload, referencedOrganizationIds);
        AddDatabaseOrganizationIds(payload, referencedOrganizationIds);
        AddEmailOrganizationIds(payload, referencedOrganizationIds);
        AddOperationsOrganizationIds(payload, referencedOrganizationIds);
        AddReportingOrganizationIds(payload, referencedOrganizationIds);
        AddWorkforceOrganizationIds(payload, referencedOrganizationIds);
        VerifyRunsReferences(payload);
        VerifyCalendarReferences(payload);
        VerifyEmailReferences(payload);
        VerifyProjectDatedReferences(payload);
        if (referencedOrganizationIds.Count == 0)
        {
            return;
        }

        var appPath = Path.Combine(payload, "app.db");
        var organizations = new HashSet<string>(StringComparer.Ordinal);
        if (File.Exists(appPath))
        {
            using var app = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = appPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            app.Open();
            if (TableExists(app, "organizations"))
            {
                using var command = app.CreateCommand();
                command.CommandText = "SELECT organization_id FROM organizations;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                    {
                        organizations.Add(reader.GetString(0));
                    }
                }
            }
        }

        if (referencedOrganizationIds.Any(id => !organizations.Contains(id)))
        {
            throw new InvalidDataException(
                "The restored data contains records whose organization is missing.");
        }
    }

    private static void VerifyRunsReferences(string payload)
    {
        var runsPath = Path.Combine(payload, "runs.db");
        if (!File.Exists(runsPath))
        {
            return;
        }

        using var runs = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = runsPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        runs.Open();
        if (TableExists(runs, "approval_rounds"))
        {
            if (TableExists(runs, "runs"))
            {
                EnsureNoOrphanRows(
                    runs,
                    """
                    SELECT COUNT(*) FROM approval_rounds a
                    WHERE NOT EXISTS (
                        SELECT 1 FROM runs r WHERE r.run_id = a.run_id);
                    """,
                    "The restored runs data contains an approval round whose run is missing.");
            }
            else
            {
                EnsureNoOrphanRows(
                    runs,
                    "SELECT COUNT(*) FROM approval_rounds;",
                    "The restored runs data contains an approval round whose run is missing.");
            }
        }
    }

    private static void VerifyCalendarReferences(string payload)
    {
        var calendarPath = Path.Combine(payload, CalendarDatabaseName);
        if (!File.Exists(calendarPath))
        {
            return;
        }

        using var calendar = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = calendarPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        calendar.Open();
        if (!TableExists(calendar, "platform_calendars"))
        {
            return;
        }

        VerifyProjectCalendarReferences(payload, calendar);
        if (TableExists(calendar, "platform_events"))
        {
            EnsureNoOrphanRows(
                calendar,
                """
                SELECT COUNT(*) FROM platform_events e
                WHERE NOT EXISTS (
                    SELECT 1 FROM platform_calendars c
                    WHERE c.organization_id = e.organization_id
                      AND c.calendar_id = e.calendar_id);
                """,
                "The restored calendar data contains an event whose calendar is missing.");
            foreach (var table in new[]
                     {
                         "platform_event_occurrences",
                         "platform_event_participants",
                         "platform_event_reminders",
                     })
            {
                if (!TableExists(calendar, table))
                {
                    continue;
                }

                EnsureNoOrphanRows(
                    calendar,
                    $"""
                    SELECT COUNT(*) FROM {table} child
                    WHERE NOT EXISTS (
                        SELECT 1 FROM platform_events e
                        WHERE e.organization_id = child.organization_id
                          AND e.event_id = child.event_id);
                    """,
                    "The restored calendar data contains event children whose event is missing.");
            }
        }

        if (TableExists(calendar, "platform_connections")
            && TableExists(calendar, "platform_sync_bindings"))
        {
            EnsureNoOrphanRows(
                calendar,
                """
                SELECT COUNT(*) FROM platform_sync_bindings b
                WHERE NOT EXISTS (
                    SELECT 1 FROM platform_calendars c
                    WHERE c.organization_id = b.organization_id
                      AND c.calendar_id = b.calendar_id)
                  OR NOT EXISTS (
                    SELECT 1 FROM platform_connections k
                    WHERE k.organization_id = b.organization_id
                      AND k.connection_id = b.connection_id);
                """,
                "The restored calendar data contains a sync binding whose calendar or connection is missing.");
        }

        if (TableExists(calendar, "platform_events")
            && TableExists(calendar, "platform_sync_bindings")
            && TableExists(calendar, "platform_sync_mappings"))
        {
            EnsureNoOrphanRows(
                calendar,
                """
                SELECT COUNT(*) FROM platform_sync_mappings m
                WHERE m.local_tombstone_at IS NULL AND m.external_tombstone_at IS NULL
                  AND (NOT EXISTS (
                        SELECT 1 FROM platform_sync_bindings b
                        WHERE b.organization_id = m.organization_id
                          AND b.binding_id = m.binding_id)
                    OR NOT EXISTS (
                        SELECT 1 FROM platform_events e
                        WHERE e.organization_id = m.organization_id
                          AND e.event_id = m.event_id));
                """,
                "The restored calendar data contains a sync mapping whose binding or event is missing.");
        }

        if (TableExists(calendar, "platform_events")
            && TableExists(calendar, "platform_sync_bindings")
            && TableExists(calendar, "platform_sync_conflicts"))
        {
            EnsureNoOrphanRows(
                calendar,
                """
                SELECT COUNT(*) FROM platform_sync_conflicts f
                WHERE f.state = 'open'
                  AND (NOT EXISTS (
                        SELECT 1 FROM platform_sync_bindings b
                        WHERE b.organization_id = f.organization_id
                          AND b.binding_id = f.binding_id)
                    OR NOT EXISTS (
                        SELECT 1 FROM platform_events e
                        WHERE e.organization_id = f.organization_id
                          AND e.event_id = f.event_id));
                """,
                "The restored calendar data contains an open sync conflict whose binding or event is missing.");
        }

        if (TableExists(calendar, "platform_events")
            && TableExists(calendar, "platform_sync_bindings")
            && TableExists(calendar, "platform_sync_outbox"))
        {
            EnsureNoOrphanRows(
                calendar,
                """
                SELECT COUNT(*) FROM platform_sync_outbox o
                WHERE NOT EXISTS (
                    SELECT 1 FROM platform_sync_bindings b
                    WHERE b.organization_id = o.organization_id
                      AND b.binding_id = o.binding_id)
                  OR NOT EXISTS (
                    SELECT 1 FROM platform_events e
                    WHERE e.organization_id = o.organization_id
                      AND e.event_id = o.event_id);
                """,
                "The restored calendar data contains a sync outbox item whose binding or event is missing.");
        }
    }

    private static void VerifyProjectDatedReferences(string payload)
    {
        var runsPath = Path.Combine(payload, "runs.db");
        if (!File.Exists(runsPath))
        {
            return;
        }

        using var runs = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = runsPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        runs.Open();
        if (!TableExists(runs, "projects"))
        {
            return;
        }

        if (TableExists(runs, "project_milestones"))
        {
            EnsureNoOrphanRows(
                runs,
                """
                SELECT COUNT(*) FROM project_milestones m
                WHERE NOT EXISTS (
                    SELECT 1 FROM projects p WHERE p.project_id = m.project_id);
                """,
                "The restored runs database contains a project milestone whose project is missing.");
        }

        if (TableExists(runs, "project_deliverable_targets"))
        {
            EnsureNoOrphanRows(
                runs,
                """
                SELECT COUNT(*) FROM project_deliverable_targets t
                WHERE NOT EXISTS (
                    SELECT 1 FROM projects p WHERE p.project_id = t.project_id);
                """,
                "The restored runs database contains a deliverable target whose project is missing.");
        }
    }

    private static void VerifyProjectCalendarReferences(
        string payload,
        SqliteConnection calendar)
    {
        if (!ColumnExists(calendar, "platform_calendars", "scope")
            || !ColumnExists(calendar, "platform_calendars", "project_id"))
        {
            return;
        }

        var references = new List<(string OrganizationId, string ProjectId)>();
        using (var command = calendar.CreateCommand())
        {
            command.CommandText = """
                SELECT organization_id, project_id FROM platform_calendars
                WHERE scope = 'project'
                  AND project_id IS NOT NULL AND trim(project_id) != '';
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                references.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        if (references.Count == 0)
        {
            return;
        }

        var projects = new Dictionary<string, string?>(StringComparer.Ordinal);
        var runsPath = Path.Combine(payload, "runs.db");
        if (File.Exists(runsPath))
        {
            using var runs = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = runsPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            runs.Open();
            if (TableExists(runs, "projects") && ColumnExists(runs, "projects", "project_id"))
            {
                var hasOrganization = ColumnExists(runs, "projects", "organization_id");
                using var command = runs.CreateCommand();
                command.CommandText = hasOrganization
                    ? "SELECT project_id, organization_id FROM projects;"
                    : "SELECT project_id, NULL FROM projects;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0))
                    {
                        projects[reader.GetString(0)] = reader.IsDBNull(1)
                            ? null
                            : reader.GetString(1);
                    }
                }
            }
        }

        foreach (var (organizationId, projectId) in references)
        {
            if (!projects.TryGetValue(projectId, out var projectOrganizationId))
            {
                throw new InvalidDataException(
                    "The restored calendar contains a project calendar whose project is missing.");
            }

            var ownerOrganizationId = string.IsNullOrWhiteSpace(projectOrganizationId)
                ? OrganizationIds.LocalOrganization
                : projectOrganizationId;
            if (!string.Equals(ownerOrganizationId, organizationId, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "The restored calendar contains a project calendar whose project is outside its organization.");
            }
        }
    }

    private static void EnsureNoOrphanRows(
        SqliteConnection calendar,
        string sql,
        string message)
    {
        using var command = calendar.CreateCommand();
        command.CommandText = sql;
        if (Convert.ToInt64(command.ExecuteScalar()) != 0)
        {
            throw new InvalidDataException(message);
        }
    }

}
