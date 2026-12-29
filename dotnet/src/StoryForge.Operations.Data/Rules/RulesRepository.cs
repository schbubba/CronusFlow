using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;
using StoryForge.Operations;

namespace StoryForge.Operations.Data;

internal sealed partial class RulesRepository : IRulesOperationsRepository
{
    private readonly string _databasePath;
    private readonly object _gate = new();

    public RulesRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
    }

    private string DatabasePath => _databasePath;

    private OperationsDbContext CreateContext(string? organizationId = null, bool trusted = false)
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        if (trusted)
        {
            context.UseScope(OperationsModuleDatabase.CreateHostTrustedScopeSource()
                .CreateScope("background-worker"));
        }
        else if (organizationId is not null)
        {
            context.UseScope(DataScope.ForOrganization(organizationId));
        }

        return context;
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static string? TimestampOrNull(DateTimeOffset? value) =>
        value is { } item ? Timestamp(item) : null;

    private static DateTimeOffset? ParseTimestampOrNull(string? value) =>
        value is null ? null : ParseTimestamp(value);

    private static void RequireOrganization(string organizationId)
    {
        if (string.IsNullOrWhiteSpace(organizationId) || organizationId.Length > 128)
        {
            throw new OperationsValidationException("organizationId is invalid.");
        }
    }

    private static void RequireIdentifier(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 200))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }
    }

    private static string? OptionalIdentifier(string? value, string name)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!OperationsDefinitionValidator.IsSafeToken(text, 128))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }

        return text;
    }

    private static string RequireRunToken(string? value, string name)
    {
        var text = value?.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(text, 200))
        {
            throw new OperationsValidationException($"{name} is required and must be a safe identifier.");
        }

        return text!;
    }

    private static string? NormalizeRunJson(string? json, string name, bool allowNull)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            if (allowNull)
            {
                return null;
            }

            throw new OperationsValidationException($"{name} must be a JSON object.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new OperationsValidationException($"{name} must be a JSON object.");
            }

            return document.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            throw new OperationsValidationException($"{name} must be valid JSON.");
        }
    }

    private static void RequireEventReference(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 128
            || value.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException($"{name} is invalid.");
        }
    }

    private static void RequireEventKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 256
            || value.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException("eventKey is invalid.");
        }
    }

    private static string? OptionalEventFilter(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var clean = value.Trim();
        if (clean.Length > 128
            || clean.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException($"{name} is invalid.");
        }

        return clean;
    }

    private static void EnsureUpdatedAt(DateTimeOffset current, DateTimeOffset? expected)
    {
        if (expected is not null && expected.Value != current)
        {
            throw new OperationsPreconditionFailedException(
                "The resource changed since it was read. Reload and try again.");
        }
    }

    private static BusinessEventRecord ToBusinessEvent(BusinessEventEntity entity) =>
        new(
            entity.Sequence ?? 0,
            entity.EventId,
            entity.OrganizationId,
            entity.EventType,
            entity.SubjectType,
            entity.SubjectId,
            entity.Source,
            entity.CorrelationId,
            entity.EventKey,
            entity.PayloadJson,
            ParseTimestamp(entity.OccurredAt),
            ParseTimestamp(entity.CreatedAt));

    private static string? InsertBusinessEvent(
        OperationsDbContext context,
        string organizationId,
        string eventType,
        string subjectType,
        string subjectId,
        string source,
        string? correlationId,
        string eventKey,
        string payloadJson,
        DateTimeOffset occurredAt,
        DateTimeOffset? createdAt = null,
        bool countDuplicates = true)
    {
        if (!BusinessEventTypes.IsValid(eventType))
        {
            throw new OperationsValidationException(
                $"Business event type '{eventType}' is not in the approved registry.");
        }

        if (!BusinessEventSources.IsValid(source))
        {
            throw new OperationsValidationException(
                $"Business event source '{source}' is not valid.");
        }

        RequireEventReference(subjectType, "subjectType");
        RequireEventReference(subjectId, "subjectId");
        RequireEventKey(eventKey);
        if (correlationId is not null && correlationId.Length > 256)
        {
            throw new OperationsValidationException(
                "correlationId is too long for a business event.");
        }

        BusinessEventPayloadValidator.Validate(payloadJson);
        var recordedAt = createdAt ?? DateTimeOffset.UtcNow;
        if (context.BusinessEvents.Any(item =>
                item.OrganizationId == organizationId && item.EventKey == eventKey))
        {
            if (countDuplicates)
            {
                CountDuplicate(context, organizationId, eventKey, eventType, recordedAt);
            }

            return null!;
        }

        var eventId = OperationsIds.NewBusinessEvent();
        context.BusinessEvents.Add(new BusinessEventEntity
        {
            EventId = eventId,
            OrganizationId = organizationId,
            EventType = eventType,
            SubjectType = subjectType,
            SubjectId = subjectId,
            Source = source,
            CorrelationId = correlationId,
            EventKey = eventKey,
            PayloadJson = payloadJson,
            OccurredAt = Timestamp(occurredAt),
            CreatedAt = Timestamp(recordedAt),
        });
        try
        {
            context.SaveChanges();
            return eventId;
        }
        catch (DbUpdateException)
        {
            context.ChangeTracker.Clear();
            if (countDuplicates
                && context.BusinessEvents.Any(item =>
                    item.OrganizationId == organizationId && item.EventKey == eventKey))
            {
                CountDuplicate(context, organizationId, eventKey, eventType, recordedAt);
                return null!;
            }

            throw;
        }
    }

    private static void CountDuplicate(
        OperationsDbContext context,
        string organizationId,
        string eventKey,
        string eventType,
        DateTimeOffset now)
    {
        var duplicate = context.BusinessEventDuplicates.Find(organizationId, eventKey);
        if (duplicate is null)
        {
            context.BusinessEventDuplicates.Add(new BusinessEventDuplicateEntity
            {
                OrganizationId = organizationId,
                EventKey = eventKey,
                EventType = eventType,
                DuplicateCount = 1,
                FirstDuplicateAt = Timestamp(now),
                LastDuplicateAt = Timestamp(now),
            });
        }
        else
        {
            duplicate.DuplicateCount += 1;
            duplicate.LastDuplicateAt = Timestamp(now);
        }

        context.SaveChanges();
    }

    public IReadOnlyList<string> ListBusinessEventOrganizationIds()
    {
        using var context = CreateContext(trusted: true);
        return context.BusinessEvents
            .AsNoTracking()
            .Select(item => item.OrganizationId)
            .Distinct()
            .OrderBy(item => item)
            .ToArray();
    }

    public BusinessEventPageRecord ListBusinessEventsPage(
        string organizationId,
        string? eventType = null,
        string? subjectType = null,
        string? subjectId = null,
        string? source = null,
        DateTimeOffset? occurredAfter = null,
        DateTimeOffset? occurredBefore = null,
        long? afterSequence = null,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        var cleanType = OptionalEventFilter(eventType, "type");
        var cleanSubjectType = OptionalEventFilter(subjectType, "subjectType");
        var cleanSubjectId = OptionalEventFilter(subjectId, "subjectId");
        var cleanSource = OptionalEventFilter(source, "source");
        if (cleanSource is not null && !BusinessEventSources.IsValid(cleanSource))
        {
            throw new OperationsValidationException(
                $"source '{cleanSource}' is not a valid business event source.");
        }

        if (occurredAfter is not null && occurredBefore is not null && occurredAfter > occurredBefore)
        {
            throw new OperationsValidationException(
                "occurredAfter must not be later than occurredBefore.");
        }

        if (afterSequence is not null && afterSequence < 0)
        {
            throw new OperationsValidationException("afterSequence must not be negative.");
        }

        var bounded = Math.Clamp(limit, 1, 200);
        using var context = CreateContext(organizationId);
        var query = context.BusinessEvents.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (cleanType is not null) query = query.Where(item => item.EventType == cleanType);
        if (cleanSubjectType is not null) query = query.Where(item => item.SubjectType == cleanSubjectType);
        if (cleanSubjectId is not null) query = query.Where(item => item.SubjectId == cleanSubjectId);
        if (cleanSource is not null) query = query.Where(item => item.Source == cleanSource);
        if (afterSequence is not null) query = query.Where(item => item.Sequence > afterSequence);
        if (occurredAfter is not null)
        {
            var after = Timestamp(occurredAfter.Value);
            query = query.Where(item => string.Compare(item.OccurredAt, after) >= 0);
        }

        if (occurredBefore is not null)
        {
            var before = Timestamp(occurredBefore.Value);
            query = query.Where(item => string.Compare(item.OccurredAt, before) <= 0);
        }

        var rows = query.OrderBy(item => item.Sequence).Take(bounded + 1).ToList();
        var items = rows.Take(bounded).Select(ToBusinessEvent).ToList();
        if (rows.Count <= bounded)
        {
            return new BusinessEventPageRecord(items, null);
        }

        return new BusinessEventPageRecord(items, BusinessEventCursor.Encode(items[^1].Sequence));
    }

    public IReadOnlyList<BusinessEventRecord> ListBusinessEvents(
        string organizationId,
        string? eventType = null,
        string? subjectType = null,
        string? subjectId = null,
        string? source = null,
        DateTimeOffset? occurredAfter = null,
        DateTimeOffset? occurredBefore = null,
        long? afterSequence = null,
        int limit = 200) =>
        ListBusinessEventsPage(
            organizationId, eventType, subjectType, subjectId, source,
            occurredAfter, occurredBefore, afterSequence, limit).Items;

    public IReadOnlyList<BusinessEventDuplicateRecord> ListBusinessEventDuplicates(
        string organizationId,
        string? eventKey = null)
    {
        RequireOrganization(organizationId);
        var cleanKey = OptionalEventFilter(eventKey, "eventKey");
        using var context = CreateContext(organizationId);
        var query = context.BusinessEventDuplicates.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (cleanKey is not null) query = query.Where(item => item.EventKey == cleanKey);
        return query.OrderBy(item => item.EventKey).ToList()
            .Select(item => new BusinessEventDuplicateRecord(
                item.OrganizationId,
                item.EventKey,
                item.EventType,
                item.DuplicateCount,
                ParseTimestamp(item.FirstDuplicateAt),
                ParseTimestamp(item.LastDuplicateAt)))
            .ToArray();
    }

    public long GetBusinessEventDuplicateCount(string organizationId, string eventKey)
    {
        RequireOrganization(organizationId);
        RequireEventKey(eventKey);
        using var context = CreateContext(organizationId);
        var row = context.BusinessEventDuplicates.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.EventKey == eventKey);
        return row?.DuplicateCount ?? 0;
    }

    public BusinessEventRecord? GetBusinessEvent(string organizationId, string eventId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(eventId, "eventId");
        using var context = CreateContext(organizationId);
        var row = context.BusinessEvents.AsNoTracking().SingleOrDefault(
            item => item.OrganizationId == organizationId && item.EventId == eventId);
        return row is null ? null : ToBusinessEvent(row);
    }

    public RuleRecord CreateRule(
        string organizationId,
        RuleDraft draft,
        string? ownerUserId,
        DateTimeOffset now,
        string? reportingAuthorityUserId = null)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(draft);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var normalized = RuleDefinitionValidator.Normalize(draft, LoadRecordFieldLookup(context, organizationId));
            var authority = ReportingAuthorityFor(normalized, reportingAuthorityUserId);
            var ruleId = OperationsIds.NewRule();
            var triggerId = OperationsIds.NewTrigger();
            var name = normalized.Name ?? "Rule";
            context.Rules.Add(new RuleEntity
            {
                RuleId = ruleId,
                OrganizationId = organizationId,
                OwnerUserId = ownerUserId,
                Name = name,
                Description = normalized.Description,
                Status = RuleStates.Disabled,
                CurrentVersion = 1,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            });
            context.RuleVersions.Add(NewRuleVersion(
                organizationId, ruleId, 1, name, normalized.Description, normalized, authority, now));
            context.Triggers.Add(NewTrigger(
                triggerId, organizationId, ruleId, 1, normalized.Trigger!.Kind!, false, now));
            context.SaveChanges();
            return ReadRule(context, organizationId, ruleId, null)
                ?? throw new OperationsConflictException("The rule could not be read after creation.");
        }
    }

    public RuleRecord? CreateRuleVersion(
        string organizationId,
        string ruleId,
        RuleDraft draft,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now,
        string? reportingAuthorityUserId = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        ArgumentNullException.ThrowIfNull(draft);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var current = context.Rules.SingleOrDefault(
                item => item.OrganizationId == organizationId && item.RuleId == ruleId);
            if (current is null)
            {
                return null;
            }

            EnsureUpdatedAt(ParseTimestamp(current.UpdatedAt), expectedUpdatedAt);
            var normalized = RuleDefinitionValidator.Normalize(draft, LoadRecordFieldLookup(context, organizationId));
            var authority = ReportingAuthorityFor(normalized, reportingAuthorityUserId);
            var version = current.CurrentVersion + 1;
            var name = normalized.Name ?? current.Name;
            var description = normalized.Description ?? current.Description;
            context.RuleVersions.Add(NewRuleVersion(
                organizationId, ruleId, version, name, description, normalized, authority, now));
            var newTriggerId = OperationsIds.NewTrigger();
            var enabled = string.Equals(current.Status, RuleStates.Enabled, StringComparison.Ordinal);
            var trigger = NewTrigger(newTriggerId, organizationId, ruleId, version,
                normalized.Trigger!.Kind!, enabled, now);
            context.Triggers.Add(trigger);
            InitializeTriggerSchedule(context, trigger, normalized.Trigger!,
                normalized.Actions ?? [], normalized.Conditions ?? [], enabled, now);
            foreach (var old in context.Triggers.Where(item =>
                         item.OrganizationId == organizationId && item.RuleId == ruleId
                         && item.RuleVersion != version))
            {
                old.Enabled = 0;
                old.Status = old.Status is TriggerStatuses.Due or TriggerStatuses.Running
                    ? TriggerStatuses.Cancelled
                    : TriggerStatuses.Disabled;
                old.NextDueAt = null;
                old.LeaseToken = null;
                old.LeaseExpiresAt = null;
                old.UpdatedAt = Timestamp(now);
            }

            current.Name = name;
            current.Description = description;
            current.CurrentVersion = version;
            current.UpdatedAt = Timestamp(now);
            context.SaveChanges();
            return ReadRule(context, organizationId, ruleId, version)
                ?? throw new OperationsConflictException("The rule version could not be read after creation.");
        }
    }

    public RuleRecord? SetRuleStatus(
        string organizationId,
        string ruleId,
        bool enabled,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var current = ReadRule(context, organizationId, ruleId, null);
            if (current is null)
            {
                return null;
            }

            EnsureUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            var target = enabled ? RuleStates.Enabled : RuleStates.Disabled;
            if (string.Equals(current.Status, target, StringComparison.Ordinal))
            {
                throw new OperationsConflictException(
                    $"The rule is already {(enabled ? "enabled" : "disabled")}.");
            }

            var rule = context.Rules.Single(item =>
                item.OrganizationId == organizationId && item.RuleId == ruleId);
            rule.Status = target;
            rule.UpdatedAt = Timestamp(now);
            var triggerEntity = context.Triggers.Single(item =>
                item.OrganizationId == organizationId && item.RuleId == ruleId
                && item.RuleVersion == current.CurrentVersion);
            triggerEntity.Enabled = enabled ? 1 : 0;
            triggerEntity.UpdatedAt = Timestamp(now);
            InitializeTriggerSchedule(context, triggerEntity, current.Trigger.Definition,
                current.Actions, current.Conditions, enabled, now);
            context.SaveChanges();
            return ReadRule(context, organizationId, ruleId, null)
                ?? throw new OperationsConflictException("The rule could not be read after its state changed.");
        }
    }

    public RuleRecord? GetRule(string organizationId, string ruleId, int? version = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        if (version is not null and <= 0)
        {
            throw new OperationsValidationException("version must be positive.");
        }

        using var context = CreateContext(organizationId);
        return ReadRule(context, organizationId, ruleId, version);
    }

    public IReadOnlyList<RuleSummaryRecord> ListRules(string organizationId, string? status = null)
    {
        RequireOrganization(organizationId);
        var cleanStatus = string.IsNullOrWhiteSpace(status) ? null : status.Trim();
        if (cleanStatus is not null && !RuleStates.IsValid(cleanStatus))
        {
            throw new OperationsValidationException("status must be enabled or disabled.");
        }

        using var context = CreateContext(organizationId);
        var query =
            from r in context.Rules.AsNoTracking()
            from t in context.Triggers.AsNoTracking()
            from v in context.RuleVersions.AsNoTracking()
            where r.OrganizationId == organizationId
                && t.OrganizationId == r.OrganizationId
                && t.RuleId == r.RuleId
                && t.RuleVersion == r.CurrentVersion
                && v.OrganizationId == r.OrganizationId
                && v.RuleId == r.RuleId
                && v.Version == r.CurrentVersion
            select new { r, t, v };
        if (cleanStatus is not null) query = query.Where(item => item.r.Status == cleanStatus);
        return query.OrderBy(item => item.r.CreatedAt).ThenBy(item => item.r.RuleId).ToList()
            .Select(item => new RuleSummaryRecord(
                item.r.RuleId!,
                item.r.OrganizationId,
                item.r.OwnerUserId,
                item.r.Name,
                item.r.Description,
                item.r.Status,
                item.r.CurrentVersion,
                item.t.TriggerId!,
                item.t.Kind,
                item.v.AutomationIdentityId,
                ParseTimestamp(item.r.CreatedAt),
                ParseTimestamp(item.r.UpdatedAt)))
            .ToArray();
    }

    public IReadOnlyList<RuleTriggerRecord> ListTriggers(
        string organizationId,
        string? ruleId = null,
        string? kind = null)
    {
        RequireOrganization(organizationId);
        if (!string.IsNullOrWhiteSpace(ruleId))
        {
            RequireIdentifier(ruleId.Trim(), "ruleId");
        }

        var cleanKind = string.IsNullOrWhiteSpace(kind) ? null : kind.Trim();
        if (cleanKind is not null && !RuleTriggerKinds.IsValid(cleanKind))
        {
            throw new OperationsValidationException("kind must be event or time.");
        }

        using var context = CreateContext(organizationId);
        var cleanRule = string.IsNullOrWhiteSpace(ruleId) ? null : ruleId.Trim();
        var query =
            from t in context.Triggers.AsNoTracking()
            join v in context.RuleVersions.AsNoTracking()
                on new { t.OrganizationId, t.RuleId, Version = t.RuleVersion }
                equals new { v.OrganizationId, v.RuleId, v.Version }
            where t.OrganizationId == organizationId
            select new { t, v };
        if (cleanRule is not null) query = query.Where(item => item.t.RuleId == cleanRule);
        if (cleanKind is not null) query = query.Where(item => item.t.Kind == cleanKind);
        return query.OrderBy(item => item.t.CreatedAt).ThenBy(item => item.t.TriggerId).ToList()
            .Select(item => ToTrigger(item.t, ParseTrigger(item.v.TriggerJson)))
            .ToArray();
    }

    public RuleTriggerRecord? GetTrigger(string organizationId, string triggerId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        using var context = CreateContext(organizationId);
        return ReadTriggerById(context, organizationId, triggerId);
    }

    public RuleRecord ValidateRuleDraft(
        string organizationId,
        RuleDraft draft,
        string? reportingAuthorityUserId = null)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(draft);
        using var context = CreateContext(organizationId);
        var normalized = RuleDefinitionValidator.Normalize(
            draft, LoadRecordFieldLookup(context, organizationId));
        var authority = ReportingAuthorityFor(normalized, reportingAuthorityUserId);
        var now = DateTimeOffset.UtcNow;
        return new RuleRecord(
            string.Empty,
            organizationId,
            null,
            normalized.Name ?? "Rule",
            normalized.Description,
            RuleStates.Disabled,
            1,
            1,
            new RuleTriggerRecord(
                string.Empty,
                organizationId,
                string.Empty,
                1,
                normalized.Trigger!.Kind!,
                false,
                normalized.Trigger!,
                now,
                now),
            normalized.Conditions ?? [],
            normalized.Actions ?? [],
            normalized.AutomationIdentityId!,
            normalized.CatalogueVersion!,
            now,
            now,
            now,
            authority);
    }

    private static string? ReportingAuthorityFor(RuleDraft normalized, string? reportingAuthorityUserId)
    {
        var hasReport = (normalized.Actions ?? []).Any(action =>
            string.Equals(action.Kind, RuleCatalogue.ReportGenerateAction, StringComparison.Ordinal));
        var authority = string.IsNullOrWhiteSpace(reportingAuthorityUserId)
            ? null
            : reportingAuthorityUserId.Trim();
        if (!hasReport)
        {
            return null;
        }

        if (authority is null
            || authority.Length > 128
            || authority.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '_' or '-' or '.'))
            || authority.StartsWith("svc_", StringComparison.Ordinal)
            || authority.StartsWith("agent_", StringComparison.Ordinal))
        {
            throw new OperationsValidationException(
                "report.generate rules require the publishing human reporting authority.",
                "report.generation.forbidden");
        }

        return authority;
    }

    public RuleDryRunResult? DryRunRule(
        string organizationId,
        string ruleId,
        int? version,
        RuleSampleEvent sampleEvent,
        DateTimeOffset? evaluationNow,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        var rule = GetRule(organizationId, ruleId, version);
        if (rule is null)
        {
            return null;
        }

        var normalized = RuleDefinitionValidator.NormalizeSampleEvent(sampleEvent);
        var state = BuildRuleSampleState(organizationId, normalized);
        return RuleDryRunEvaluator.Evaluate(
            rule, normalized, (evaluationNow ?? now).ToUniversalTime(), state);
    }

    public bool RuleOperationTransitionAllowed(string organizationId, string operationId, string targetState)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        using var context = CreateContext(organizationId);
        var operation = context.Operations.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.OperationId == operationId);
        if (operation is null)
        {
            return false;
        }

        var definition = context.OperationTypeVersions.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId
            && item.TypeKey == operation.OperationTypeKey
            && item.Version == operation.OperationTypeVersion);
        if (definition is null
            || !string.Equals(definition.State, OperationsDefinitionStates.Published, StringComparison.Ordinal))
        {
            return false;
        }

        var schema = JsonSerializer.Deserialize<OperationTypeDefinitionSchema>(
            definition.SchemaJson, OperationsJson.Options);
        return targetState is not (OperationStates.Closed or OperationStates.Cancelled)
            && schema is not null
            && schema.Transitions.TryGetValue(operation.State, out var targets)
            && targets.Contains(targetState, StringComparer.Ordinal);
    }

    public bool RuleRecordTransitionAllowed(string organizationId, string recordId, string targetState)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(recordId, "recordId");
        using var context = CreateContext(organizationId);
        var record = context.Records.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RecordId == recordId);
        if (record is null)
        {
            return false;
        }

        var definition = context.RecordTypeVersions.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId
            && item.TypeKey == record.RecordTypeKey
            && item.Version == record.RecordTypeVersion);
        if (definition is null
            || !string.Equals(definition.State, OperationsDefinitionStates.Published, StringComparison.Ordinal))
        {
            return false;
        }

        var schema = JsonSerializer.Deserialize<RecordTypeDefinitionSchema>(
            definition.SchemaJson, OperationsJson.Options);
        return schema is not null
            && schema.Transitions.TryGetValue(record.State, out var targets)
            && targets.Contains(targetState, StringComparer.Ordinal);
    }

    private static string? ExtractCorrelationId(string metadataJson)
    {
        try
        {
            using var document = JsonDocument.Parse(metadataJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var name in new[] { "correlationId", "requestKey", "outboxId" })
            {
                if (document.RootElement.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(value.GetString()))
                {
                    return value.GetString();
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }
}
