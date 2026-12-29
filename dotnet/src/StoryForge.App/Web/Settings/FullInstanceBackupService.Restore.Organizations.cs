using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Core.Organizations;
using StoryForge.Calendar.Data;
using StoryForge.Data;
using StoryForge.Databases;
using StoryForge.Databases.Data;
using StoryForge.Email.Data;
using StoryForge.Operations.Data;
using StoryForge.Organization.Data;
using StoryForge.Reporting.Data;
using StoryForge.Webhooks.Data;
using StoryForge.Workforce.Data;

namespace StoryForge.App.Web.Settings;

internal sealed partial class FullInstanceBackupService
{
    private static void AddProjectOrganizationIds(
        string payload,
        HashSet<string> organizationIds)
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
        if (!TableExists(runs, "projects")
            || !ColumnExists(runs, "projects", "organization_id"))
        {
            return;
        }

        using var command = runs.CreateCommand();
        command.CommandText =
            "SELECT DISTINCT organization_id FROM projects "
            + "WHERE organization_id IS NOT NULL AND trim(organization_id) != '';";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            organizationIds.Add(reader.GetString(0));
        }
    }

    private static void AddCalendarOrganizationIds(
        string payload,
        HashSet<string> organizationIds)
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
        foreach (var table in CalendarOrganizationTables)
        {
            if (!TableExists(calendar, table)
                || !ColumnExists(calendar, table, "organization_id"))
            {
                continue;
            }

            using var command = calendar.CreateCommand();
            command.CommandText =
                $"SELECT DISTINCT organization_id FROM {table} "
                + "WHERE organization_id IS NOT NULL AND trim(organization_id) != '';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                organizationIds.Add(reader.GetString(0));
            }
        }
    }

    private static void AddWorkforceOrganizationIds(
        string payload,
        HashSet<string> organizationIds)
    {
        var workforcePath = Path.Combine(payload, WorkforceModuleDatabase.DatabaseFileName);
        if (!File.Exists(workforcePath))
        {
            return;
        }

        using var workforce = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = workforcePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        workforce.Open();
        var tables = new List<string>();
        using (var command = workforce.CreateCommand())
        {
            command.CommandText =
                "SELECT name FROM sqlite_master WHERE type = 'table' "
                + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(0))
                {
                    tables.Add(reader.GetString(0));
                }
            }
        }

        foreach (var table in tables)
        {
            if (!ColumnExists(workforce, table, "organization_id"))
            {
                continue;
            }

            using var command = workforce.CreateCommand();
            command.CommandText =
                $"SELECT DISTINCT organization_id FROM \"{table.Replace("\"", "\"\"")}\" "
                + "WHERE organization_id IS NOT NULL AND trim(organization_id) != '';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                organizationIds.Add(reader.GetString(0));
            }
        }
    }

    private static void AddWebhookOrganizationIds(
        string payload,
        HashSet<string> organizationIds)
    {
        var webhooksPath = Path.Combine(payload, "webhooks.db");
        if (!File.Exists(webhooksPath))
        {
            return;
        }

        using var webhooks = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = webhooksPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        webhooks.Open();
        foreach (var table in WebhookOrganizationTables)
        {
            if (!TableExists(webhooks, table)
                || !ColumnExists(webhooks, table, "organization_id"))
            {
                continue;
            }

            using var command = webhooks.CreateCommand();
            command.CommandText =
                $"SELECT DISTINCT organization_id FROM {table} "
                + "WHERE organization_id IS NOT NULL AND trim(organization_id) != '';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                organizationIds.Add(reader.GetString(0));
            }
        }
    }

    /// <summary>
    /// Validates restored databases.db integrity and EF migration history,
    /// applies any pending migrations through the coordinator, and leaves
    /// restored connections disabled and unverified. Older archives without
    /// databases.db restore with an empty current-schema store.
    /// </summary>
    private static void PrepareRestoredDatabases(string payload)
    {
        StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                DatabasesModuleDatabase.CreateDescriptor(),
                payload,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
        var path = Path.Combine(payload, DatabasesModuleDatabase.DatabaseFileName);
        IDatabasesStore store = new DatabasesStore(path);
        store.DisableAllForRestore(DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Validates restored organization.db integrity, schema compatibility and EF
    /// migration history, and applies pending migrations through the shared
    /// coordinator. Older archives without organization.db restore an empty
    /// current-schema store.
    /// </summary>
    private static void PrepareRestoredOrganization(string payload)
    {
        StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                OrganizationModuleDatabase.CreateDescriptor(),
                payload,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>
    /// Validates restored workforce.db integrity, schema compatibility and EF
    /// migration history, and applies pending migrations through the shared
    /// coordinator. Older archives without workforce.db restore an empty schema.
    /// </summary>
    private static void PrepareRestoredWorkforce(string payload)
    {
        StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                WorkforceModuleDatabase.CreateDescriptor(),
                payload,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>
    /// Validates restored webhooks.db integrity, schema compatibility and EF
    /// migration history, and applies pending migrations through the shared
    /// coordinator. Older archives without webhooks.db restore an empty schema.
    /// </summary>
    private static void PrepareRestoredWebhooks(string payload)
    {
        StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                WebhooksModuleDatabase.CreateDescriptor(),
                payload,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>
    /// Validates restored operations.db integrity, v15 compatibility and EF
    /// migration history, and applies pending migrations through the shared
    /// coordinator. Older archives without operations.db restore an empty schema.
    /// </summary>
    private static void PrepareRestoredOperations(string payload)
    {
        StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                OperationsModuleDatabase.CreateDescriptor(),
                payload,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>
    /// Validates restored calendar.db integrity, schema compatibility and EF
    /// migration history, and applies pending migrations through the shared
    /// coordinator. Older archives without calendar.db restore an empty schema.
    /// </summary>
    private static void PrepareRestoredCalendar(string payload)
    {
        StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                CalendarModuleDatabase.CreateDescriptor(),
                payload,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>
    /// Validates restored reporting.db integrity, schema compatibility and EF
    /// migration history, and applies pending migrations through the shared
    /// coordinator. Older archives without reporting.db restore an empty schema.
    /// </summary>
    private static void PrepareRestoredReporting(string payload)
    {
        StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                ReportingModuleDatabase.CreateDescriptor(),
                payload,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
    }

    private static void AddOperationsOrganizationIds(
        string payload,
        HashSet<string> organizationIds)
    {
        var path = Path.Combine(payload, OperationsModuleDatabase.DatabaseFileName);
        if (!File.Exists(path))
        {
            return;
        }

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        var tables = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                "SELECT name FROM sqlite_master WHERE type = 'table' "
                + "AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(0))
                {
                    tables.Add(reader.GetString(0));
                }
            }
        }

        foreach (var table in tables)
        {
            if (!ColumnExists(connection, table, "organization_id"))
            {
                continue;
            }

            using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT DISTINCT organization_id FROM \"{table.Replace("\"", "\"\"")}\" "
                + "WHERE organization_id IS NOT NULL AND trim(organization_id) != '';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                organizationIds.Add(reader.GetString(0));
            }
        }
    }

    private static void AddDatabaseOrganizationIds(
        string payload,
        HashSet<string> organizationIds)
    {
        var path = Path.Combine(payload, "databases.db");
        if (!File.Exists(path))
        {
            return;
        }

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        foreach (var table in DatabaseOrganizationTables)
        {
            if (!TableExists(connection, table)
                || !ColumnExists(connection, table, "organization_id"))
            {
                continue;
            }

            using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT DISTINCT organization_id FROM {table} "
                + "WHERE organization_id IS NOT NULL AND trim(organization_id) != '';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                organizationIds.Add(reader.GetString(0));
            }
        }
    }

    private static readonly string[] DatabaseOrganizationTables =
    [
        "database_connections",
        "database_saved_queries",
        "database_saved_query_versions",
        "database_idempotency_keys",
    ];

    private static void ValidateEmailSchemaVersion(SqliteConnection email)
    {
        if (!TableExists(email, "schema_migrations"))
        {
            if (TableExists(email, "email_connections"))
            {
                throw new InvalidDataException(
                    "The restored email data has no schema version.");
            }

            return;
        }

        using var command = email.CreateCommand();
        command.CommandText = "SELECT version FROM schema_migrations;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var version = reader.GetInt32(0);
            if (version < 1 || version > StoryForge.Email.EmailLimits.SchemaVersion)
            {
                throw new InvalidDataException(
                    $"The restored email data uses unsupported schema version {version}; "
                    + $"this host reads version {StoryForge.Email.EmailLimits.SchemaVersion}.");
            }
        }
    }

    private static void VerifyEmailReferences(string payload)
    {
        var emailPath = Path.Combine(payload, "email.db");
        if (!File.Exists(emailPath))
        {
            return;
        }

        var references = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var email = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = emailPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()))
        {
            email.Open();
            ValidateEmailSchemaVersion(email);
            using (var foreignKeys = email.CreateCommand())
            {
                foreignKeys.CommandText = "PRAGMA foreign_key_check;";
                using var reader = foreignKeys.ExecuteReader();
                if (reader.Read())
                {
                    throw new InvalidDataException(
                        "The restored email data contains orphaned draft, approval or send rows.");
                }
            }

            if (!TableExists(email, "email_connection_grants"))
            {
                return;
            }

            if (TableExists(email, "email_connections"))
            {
                EnsureNoOrphanRows(
                    email,
                    """
                    SELECT COUNT(*) FROM email_connection_grants g
                    WHERE NOT EXISTS (
                        SELECT 1 FROM email_connections c
                        WHERE c.organization_id = g.organization_id
                          AND c.connection_id = g.connection_id);
                    """,
                    "The restored email data contains a grant whose connection is missing.");
            }

            using (var command = email.CreateCommand())
            {
                command.CommandText =
                    "SELECT DISTINCT organization_id, project_id FROM email_connection_grants;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
                    {
                        references[reader.GetString(1)] = reader.GetString(0);
                    }
                }
            }

            if (TableExists(email, "email_drafts"))
            {
                using var drafts = email.CreateCommand();
                drafts.CommandText =
                    "SELECT DISTINCT organization_id, project_id FROM email_drafts;";
                using var reader = drafts.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
                    {
                        references[reader.GetString(1)] = reader.GetString(0);
                    }
                }
            }
        }

        if (references.Count == 0)
        {
            return;
        }

        var runsPath = Path.Combine(payload, "runs.db");
        if (!File.Exists(runsPath))
        {
            throw new InvalidDataException(
                "The restored email data contains project grants whose project database is missing.");
        }

        var projects = new Dictionary<string, string?>(StringComparer.Ordinal);
        using (var runs = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = runsPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()))
        {
            runs.Open();
            if (!TableExists(runs, "projects"))
            {
                throw new InvalidDataException(
                    "The restored email data contains project grants whose project table is missing.");
            }

            using var command = runs.CreateCommand();
            command.CommandText = "SELECT project_id, organization_id FROM projects;";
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

        foreach (var (projectId, organizationId) in references)
        {
            if (!projects.TryGetValue(projectId, out var projectOrganizationId))
            {
                throw new InvalidDataException(
                    "The restored email data contains a grant whose project is missing.");
            }

            var ownerOrganizationId = string.IsNullOrWhiteSpace(projectOrganizationId)
                ? OrganizationIds.LocalOrganization
                : projectOrganizationId;
            if (!string.Equals(ownerOrganizationId, organizationId, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "The restored email data contains a grant whose project is outside its organization.");
            }
        }
    }

    private static readonly string[] EmailOrganizationTables =
    [
        "email_send_exceptions",
        "email_send_outbox",
        "email_draft_approvals",
        "email_draft_versions",
        "email_drafts",
        "email_connections",
        "email_connection_grants",
        "email_idempotency",
    ];

    private static void PrepareEmailAfterRestore(string payload)
    {
        StoryForgeDatabaseMaintenance.ValidateRestoreAsync(
                EmailModuleDatabase.CreateDescriptor(),
                payload,
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
        var emailPath = Path.Combine(payload, "email.db");
        StoryForge.Email.IEmailStore email;
        try
        {
            email = new StoryForge.Email.EmailStore(emailPath, ensureMigrated: false);
        }
        catch (StoryForge.Email.EmailSchemaVersionException exception)
        {
            throw new InvalidDataException(exception.Message, exception);
        }

        email.DisableAllForRestore(DateTimeOffset.UtcNow);
    }

    private static readonly string[] ReportingOrganizationTables =
    [
        "report_branding",
        "report_definition_versions",
        "report_definitions",
        "report_generation_audit_outbox",
        "report_generation_jobs",
        "report_generation_requests",
        "report_generation_triggers",
        "report_project_template_overrides",
        "report_snapshots",
        "report_source_references",
        "report_template_versions",
        "report_templates",
        "report_trigger_rejected_audit_outbox",
    ];

    private static void AddReportingOrganizationIds(
        string payload,
        HashSet<string> organizationIds)
    {
        var path = Path.Combine(payload, ReportingModuleDatabase.DatabaseFileName);
        if (!File.Exists(path))
        {
            return;
        }

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        foreach (var table in ReportingOrganizationTables)
        {
            if (!TableExists(connection, table)
                || !ColumnExists(connection, table, "organization_id"))
            {
                continue;
            }

            using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT DISTINCT organization_id FROM \"{table}\" "
                + "WHERE organization_id IS NOT NULL AND trim(organization_id) != '';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                organizationIds.Add(reader.GetString(0));
            }
        }
    }

    private static void AddEmailOrganizationIds(
        string payload,
        HashSet<string> organizationIds)
    {
        var emailPath = Path.Combine(payload, "email.db");
        if (!File.Exists(emailPath))
        {
            return;
        }

        using var email = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = emailPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        email.Open();
        foreach (var table in EmailOrganizationTables)
        {
            if (!TableExists(email, table)
                || !ColumnExists(email, table, "organization_id"))
            {
                continue;
            }

            using var command = email.CreateCommand();
            command.CommandText =
                $"SELECT DISTINCT organization_id FROM {table} "
                + "WHERE organization_id IS NOT NULL AND trim(organization_id) != '';";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                organizationIds.Add(reader.GetString(0));
            }
        }
    }

    private static readonly string[] WebhookOrganizationTables =
    [
        "webhook_subscriptions",
        "webhook_inbound_endpoints",
        "webhook_inbound_triggers",
        "webhook_inbound_receipts",
        "webhook_events",
        "webhook_deliveries",
        "webhook_delivery_exceptions",
        "webhook_event_cursors",
        "webhook_idempotency_keys",
    ];

    private static readonly string[] CalendarOrganizationTables =
    [
        "platform_calendars",
        "platform_events",
        "platform_event_occurrences",
        "platform_event_participants",
        "platform_event_reminders",
        "platform_feeds",
        "platform_connections",
        "platform_sync_bindings",
        "platform_sync_mappings",
        "platform_sync_conflicts",
        "platform_sync_outbox",
    ];

    private static bool ColumnExists(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }
}
