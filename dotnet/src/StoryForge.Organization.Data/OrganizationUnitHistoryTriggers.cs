namespace StoryForge.Organization.Data;

/// <summary>Shared append-only SQL triggers for organization_unit_history.</summary>
internal static class OrganizationUnitHistoryTriggers
{
    public const string NoDeleteTriggerName = "organization_unit_history_no_delete";
    public const string CloseOnlyTriggerName = "organization_unit_history_close_only";

    public const string CreateNoDeleteTriggerSql = $"""
        CREATE TRIGGER IF NOT EXISTS {NoDeleteTriggerName}
        BEFORE DELETE ON organization_unit_history
        BEGIN
            SELECT RAISE(ABORT, 'organization_unit_history rows are append-only');
        END;
        """;

    public const string CreateCloseOnlyTriggerSql = $"""
        CREATE TRIGGER IF NOT EXISTS {CloseOnlyTriggerName}
        BEFORE UPDATE ON organization_unit_history
        WHEN OLD.valid_to IS NOT NULL
            OR NEW.valid_to IS NULL
            OR NEW.history_id IS NOT OLD.history_id
            OR NEW.organization_id IS NOT OLD.organization_id
            OR NEW.unit_id IS NOT OLD.unit_id
            OR NEW.valid_from IS NOT OLD.valid_from
            OR NEW.parent_unit_id IS NOT OLD.parent_unit_id
            OR NEW.unit_type IS NOT OLD.unit_type
            OR NEW.name IS NOT OLD.name
            OR NEW.code IS NOT OLD.code
            OR NEW.status IS NOT OLD.status
            OR NEW.change_reason IS NOT OLD.change_reason
            OR NEW.changed_by_principal_id IS NOT OLD.changed_by_principal_id
            OR NEW.recorded_at IS NOT OLD.recorded_at
        BEGIN
            SELECT RAISE(ABORT, 'organization_unit_history rows are append-only');
        END;
        """;

    public const string CreateAllSql =
        CreateNoDeleteTriggerSql + "\n" + CreateCloseOnlyTriggerSql;

    public const string DropNoDeleteTriggerSql =
        $"DROP TRIGGER IF EXISTS {NoDeleteTriggerName};";
}
