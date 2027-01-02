using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Calendar.Data;

public sealed partial class CalendarDbContext
{
    partial void ConfigureSchema(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<PlatformCalendarEntity>(entity =>
        {
            entity.ToTable("platform_calendars", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_calendars_1", "scope IN ('personal', 'organization', 'project')");
                tableBuilder.HasCheckConstraint("ck_platform_calendars_2", "status IN ('active', 'archived')");
                tableBuilder.HasCheckConstraint("ck_platform_calendars_3", "version > 0");
                tableBuilder.HasCheckConstraint("ck_platform_calendars_4", "(scope = 'personal' AND owner_user_id IS NOT NULL AND project_id IS NULL) OR (scope = 'organization' AND owner_user_id IS NULL AND project_id IS NULL) OR (scope = 'project' AND owner_user_id IS NULL AND project_id IS NOT NULL)");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.Scope, e.Status, e.CalendarId }).HasDatabaseName("platform_calendars_org_scope_status");
        });

        modelBuilder.Entity<PlatformConnectionEntity>(entity =>
        {
            entity.Property(e => e.GrantedScopesJson).HasDefaultValueSql("'[]'");
            entity.ToTable("platform_connections", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_connections_1", "owner_type IN ('user', 'organization')");
                tableBuilder.HasCheckConstraint("ck_platform_connections_2", "provider = 'google'");
                tableBuilder.HasCheckConstraint("ck_platform_connections_3", "status IN ('connected', 'needs_reauth', 'disabled', 'revoked')");
                tableBuilder.HasCheckConstraint("ck_platform_connections_4", "secret_reference IS NULL OR secret_reference LIKE 'vault://%'");
                tableBuilder.HasCheckConstraint("ck_platform_connections_5", "version > 0");
                tableBuilder.HasCheckConstraint("ck_platform_connections_6", "(status IN ('connected', 'needs_reauth') AND secret_reference IS NOT NULL) OR (status IN ('disabled', 'revoked') AND secret_reference IS NULL)");
                tableBuilder.HasCheckConstraint("ck_platform_connections_7", "(status = 'revoked' AND revoked_at IS NOT NULL) OR (status <> 'revoked' AND revoked_at IS NULL)");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.ConnectionId }).HasDatabaseName("platform_connections_org_status");
        });

        modelBuilder.Entity<PlatformEventOccurrenceEntity>(entity =>
        {
            entity.ToTable("platform_event_occurrences", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_event_occurrences_1", "action IN ('modified', 'cancelled')");
                tableBuilder.HasCheckConstraint("ck_platform_event_occurrences_2", "replacement_all_day IS NULL OR replacement_all_day IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_platform_event_occurrences_3", "version > 0");
                tableBuilder.HasCheckConstraint("ck_platform_event_occurrences_4", "(action = 'cancelled' AND replacement_all_day IS NULL AND replacement_start_at IS NULL AND replacement_end_at IS NULL AND replacement_start_date IS NULL AND replacement_end_date_exclusive IS NULL AND replacement_title IS NULL AND replacement_description IS NULL AND replacement_location IS NULL AND replacement_meeting_url IS NULL AND replacement_reminders_json IS NULL) OR (action = 'modified' AND replacement_all_day IS NOT NULL AND ( (replacement_all_day = 1 AND replacement_start_date IS NOT NULL AND replacement_end_date_exclusive IS NOT NULL AND replacement_start_date < replacement_end_date_exclusive AND replacement_start_at IS NULL AND replacement_end_at IS NULL) OR (replacement_all_day = 0 AND replacement_start_at IS NOT NULL AND replacement_end_at IS NOT NULL AND replacement_start_at < replacement_end_at AND replacement_start_date IS NULL AND replacement_end_date_exclusive IS NULL) ))");
            });
            entity.HasAlternateKey(e => new { e.EventId, e.OccurrenceKey });
            entity.HasIndex(e => new { e.EventId, e.OccurrenceKey }).HasDatabaseName("platform_event_occurrences_event");
            entity.HasIndex(e => new { e.OrganizationId, e.EventId }).HasDatabaseName("platform_event_occurrences_org");
        });

        modelBuilder.Entity<PlatformEventParticipantEntity>(entity =>
        {
            entity.ToTable("platform_event_participants", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_event_participants_1", "role IN ('organizer', 'attendee')");
                tableBuilder.HasCheckConstraint("ck_platform_event_participants_2", "response IN ('pending', 'accepted', 'tentative', 'declined')");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.EventId, e.UserId }).HasDatabaseName("platform_event_participants_org");
        });

        modelBuilder.Entity<PlatformEventReminderEntity>(entity =>
        {
            entity.Property(e => e.DisplayMethod).HasDefaultValueSql("'display'");
            entity.ToTable("platform_event_reminders", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_event_reminders_1", "minutes_before_start BETWEEN 0 AND 10080");
                tableBuilder.HasCheckConstraint("ck_platform_event_reminders_2", "display_method = 'display'");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.EventId }).HasDatabaseName("platform_event_reminders_org");
        });

        modelBuilder.Entity<PlatformEventEntity>(entity =>
        {
            entity.Property(e => e.RecurrenceByDayJson).HasDefaultValueSql("'[]'");
            entity.ToTable("platform_events", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_events_1", "visibility IN ('default', 'private')");
                tableBuilder.HasCheckConstraint("ck_platform_events_2", "status IN ('tentative', 'confirmed', 'cancelled')");
                tableBuilder.HasCheckConstraint("ck_platform_events_3", "all_day IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_platform_events_4", "recurrence_frequency IS NULL OR recurrence_frequency IN ('daily', 'weekly')");
                tableBuilder.HasCheckConstraint("ck_platform_events_5", "recurrence_interval IS NULL OR recurrence_interval BETWEEN 1 AND 52");
                tableBuilder.HasCheckConstraint("ck_platform_events_6", "recurrence_count IS NULL OR recurrence_count BETWEEN 1 AND 500");
                tableBuilder.HasCheckConstraint("ck_platform_events_7", "recurrence_until_kind IS NULL OR recurrence_until_kind IN ('local_date', 'utc_instant')");
                tableBuilder.HasCheckConstraint("ck_platform_events_8", "sequence >= 0");
                tableBuilder.HasCheckConstraint("ck_platform_events_9", "version > 0");
                tableBuilder.HasCheckConstraint("ck_platform_events_10", "(all_day = 1 AND start_at IS NULL AND end_at IS NULL AND start_date IS NOT NULL AND end_date_exclusive IS NOT NULL AND end_date_exclusive > start_date) OR (all_day = 0 AND start_at IS NOT NULL AND end_at IS NOT NULL AND start_date IS NULL AND end_date_exclusive IS NULL AND end_at > start_at)");
                tableBuilder.HasCheckConstraint("ck_platform_events_11", "(status = 'cancelled' AND cancelled_at IS NOT NULL) OR (status <> 'cancelled' AND cancelled_at IS NULL)");
                tableBuilder.HasCheckConstraint("ck_platform_events_12", "(recurrence_frequency IS NULL AND recurrence_interval IS NULL AND recurrence_by_day_json = '[]' AND recurrence_count IS NULL AND recurrence_until_kind IS NULL AND recurrence_until_value IS NULL) OR (recurrence_frequency IS NOT NULL AND recurrence_interval BETWEEN 1 AND 52 AND ( (recurrence_count BETWEEN 1 AND 500 AND recurrence_until_kind IS NULL AND recurrence_until_value IS NULL) OR (recurrence_count IS NULL AND recurrence_until_kind IS NOT NULL AND recurrence_until_value IS NOT NULL) ))");
            });
            entity.HasIndex(e => new { e.Status, e.CancelledAt, e.OrganizationId, e.EventId }).HasDatabaseName("platform_events_cancelled_retention");
            entity.HasIndex(e => new { e.OrganizationId, e.CalendarId, e.StartDate, e.EndDateExclusive }).HasDatabaseName("platform_events_org_calendar_all_day");
            entity.HasIndex(e => new { e.OrganizationId, e.CalendarId, e.StartAt, e.EndAt }).HasDatabaseName("platform_events_org_calendar_start_end");
            entity.HasIndex(e => new { e.OrganizationId, e.CalendarId, e.Status, e.EventId }).HasDatabaseName("platform_events_org_calendar_status");
        });

        modelBuilder.Entity<PlatformFeedEntity>(entity =>
        {
            entity.ToTable("platform_feeds", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_feeds_1", "scope IN ('personal', 'organization', 'project')");
                tableBuilder.HasCheckConstraint("ck_platform_feeds_2", "token_version > 0");
                tableBuilder.HasCheckConstraint("ck_platform_feeds_3", "status IN ('active', 'revoked')");
                tableBuilder.HasCheckConstraint("ck_platform_feeds_4", "version > 0");
                tableBuilder.HasCheckConstraint("ck_platform_feeds_5", "(status = 'revoked' AND revoked_at IS NOT NULL) OR (status = 'active' AND revoked_at IS NULL)");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.CalendarId, e.Status, e.FeedId }).HasDatabaseName("platform_feeds_org_calendar_status");
            entity.HasIndex(e => new { e.Status, e.RevokedAt, e.OrganizationId, e.FeedId }).HasDatabaseName("platform_feeds_revoked_retention");
            entity.HasIndex(e => e.TokenSelector).HasDatabaseName("platform_feeds_token_selector").IsUnique();
        });

        modelBuilder.Entity<PlatformSyncBindingEntity>(entity =>
        {
            entity.ToTable("platform_sync_bindings", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_sync_bindings_1", "direction IN ('outbound', 'two_way')");
                tableBuilder.HasCheckConstraint("ck_platform_sync_bindings_2", "status IN ('active', 'paused', 'disabled')");
                tableBuilder.HasCheckConstraint("ck_platform_sync_bindings_3", "version > 0");
            });
            entity.HasIndex(e => new { e.ConnectionId, e.CalendarId }).HasDatabaseName("platform_sync_bindings_connection_calendar").IsUnique();
            entity.HasIndex(e => new { e.OrganizationId, e.CalendarId, e.Status, e.BindingId }).HasDatabaseName("platform_sync_bindings_org_calendar");
            entity.HasIndex(e => new { e.OrganizationId, e.ConnectionId, e.Status, e.BindingId }).HasDatabaseName("platform_sync_bindings_org_connection");
        });

        modelBuilder.Entity<PlatformSyncConflictEntity>(entity =>
        {
            entity.ToTable("platform_sync_conflicts", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_sync_conflicts_1", "local_version > 0");
                tableBuilder.HasCheckConstraint("ck_platform_sync_conflicts_2", "state IN ('open', 'resolved_local', 'resolved_external')");
                tableBuilder.HasCheckConstraint("ck_platform_sync_conflicts_3", "version > 0");
                tableBuilder.HasCheckConstraint("ck_platform_sync_conflicts_4", "(state = 'open' AND resolved_at IS NULL) OR (state IN ('resolved_local', 'resolved_external') AND resolved_at IS NOT NULL)");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.State, e.CreatedAt, e.ConflictId }).HasDatabaseName("platform_sync_conflicts_org_state");
            entity.HasIndex(e => new { e.State, e.ResolvedAt, e.OrganizationId, e.ConflictId }).HasDatabaseName("platform_sync_conflicts_retention");
        });

        modelBuilder.Entity<PlatformSyncMappingEntity>(entity =>
        {
            entity.Property(e => e.LastSyncedLocalVersion).HasDefaultValueSql("0");
            entity.ToTable("platform_sync_mappings", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_sync_mappings_1", "last_synced_local_version >= 0");
            });
            entity.HasIndex(e => new { e.BindingId, e.EventId }).HasDatabaseName("platform_sync_mappings_binding_event").IsUnique();
            entity.HasIndex(e => new { e.OrganizationId, e.EventId, e.BindingId }).HasDatabaseName("platform_sync_mappings_org_event");
            entity.HasIndex(e => new { e.OrganizationId, e.BindingId, e.ExternalEventId }).HasDatabaseName("platform_sync_mappings_org_binding_external");
            entity.HasIndex(e => new { e.LocalTombstoneAt, e.ExternalTombstoneAt, e.OrganizationId, e.MappingId }).HasDatabaseName("platform_sync_mappings_tombstones");
        });

        modelBuilder.Entity<PlatformSyncOutboxEntity>(entity =>
        {
            entity.Property(e => e.Attempts).HasDefaultValueSql("0");
            entity.ToTable("platform_sync_outbox", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_platform_sync_outbox_1", "event_version > 0");
                tableBuilder.HasCheckConstraint("ck_platform_sync_outbox_2", "operation IN ('upsert', 'delete')");
                tableBuilder.HasCheckConstraint("ck_platform_sync_outbox_3", "status IN ('pending', 'dispatching', 'succeeded', 'failed', 'unknown')");
                tableBuilder.HasCheckConstraint("ck_platform_sync_outbox_4", "attempts >= 0");
                tableBuilder.HasCheckConstraint("ck_platform_sync_outbox_5", "(status = 'dispatching' AND lease_owner IS NOT NULL AND lease_expires_at IS NOT NULL) OR (status <> 'dispatching' AND lease_owner IS NULL AND lease_expires_at IS NULL)");
                tableBuilder.HasCheckConstraint("ck_platform_sync_outbox_6", "(status IN ('succeeded', 'failed') AND completed_at IS NOT NULL) OR (status IN ('pending', 'dispatching', 'unknown') AND completed_at IS NULL)");
            });
            entity.HasAlternateKey(e => new { e.BindingId, e.IdempotencyKey });
            entity.HasIndex(e => new { e.OrganizationId, e.BindingId, e.EventId, e.CreatedAt, e.OutboxId }).HasDatabaseName("platform_sync_outbox_binding_event");
            entity.HasIndex(e => new { e.Status, e.NextAttemptAt, e.CreatedAt }).HasDatabaseName("platform_sync_outbox_due");
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.UpdatedAt, e.OutboxId }).HasDatabaseName("platform_sync_outbox_org_status");
        });
    }

    internal static readonly string[] SqliteSchemaExtensions =
    [
    ];
}
