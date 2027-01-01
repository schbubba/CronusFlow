using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class ResourcesRepository
{
    public IReadOnlyList<ResourceRecord> ListResources(
        string organizationId,
        string? status = null)
    {
        RequireOrganization(organizationId);
        var cleanStatus = string.IsNullOrWhiteSpace(status) ? null : RequireResourceStatus(status);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            var types = context.ResourceTypes.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToDictionary(item => item.ResourceTypeId!, StringComparer.Ordinal);
            return context.Resources.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && (cleanStatus == null || item.Status == cleanStatus))
                .ToList()
                .Where(item => types.ContainsKey(item.ResourceTypeId))
                .Select(item => ToResourceRecord(item, types[item.ResourceTypeId]))
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.ResourceId, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public ResourceRecord? GetResource(string organizationId, string resourceId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceId, "resourceId");
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            return LoadResource(context, organizationId, resourceId);
        }
    }

    public ResourceChangeResult CreateResource(
        string organizationId,
        ResourceWriteInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(input.ResourceTypeId))
        {
            throw new OperationsValidationException("resourceTypeId is required.");
        }

        var name = RequireResourceName(input.Name);
        var status = input.Status is null || string.IsNullOrWhiteSpace(input.Status)
            ? OperationsResourceStatuses.Active
            : RequireResourceStatus(input.Status);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var type = LoadResourceType(context, organizationId, input.ResourceTypeId!.Trim())
                ?? throw new OperationsNotFoundException("resource_type", input.ResourceTypeId);
            var timeZone = input.TimeZone is null || string.IsNullOrWhiteSpace(input.TimeZone)
                ? (ReadOrganizationTimeZone(context, organizationId)?.TimeZone ?? OperationsTimeZones.Default)
                : OperationsTimeZones.RequireIana(input.TimeZone);
            var calendarId = NormalizeOptionalId(input.CalendarId, "calendarId");
            if (calendarId is not null && LoadCalendar(context, organizationId, calendarId) is null)
            {
                throw new OperationsNotFoundException("calendar", calendarId);
            }

            var (referenceType, referenceId) = NormalizeReference(input.ReferenceType, input.ReferenceId);
            var capacity = input.Capacity ?? type.DefaultCapacity;
            ValidateCapacity(capacity, type);
            var exceptions = NormalizeResourceExceptions(input.Exceptions);
            var weekly = OperationsCalendarValidation.NormalizeWeeklyWindows(input.WeeklyWindows);
            var setup = input.SetupBufferSeconds ?? type.DefaultSetupBufferSeconds;
            var teardown = input.TeardownBufferSeconds ?? type.DefaultTeardownBufferSeconds;
            var minGap = input.MinGapSeconds ?? type.DefaultMinGapSeconds;
            RequireBufferSeconds(setup, "setupBufferSeconds");
            RequireBufferSeconds(teardown, "teardownBufferSeconds");
            RequireMinGapSeconds(minGap, "minGapSeconds");
            var record = new ResourceRecord(
                OperationsIds.NewResource(), organizationId, type.ResourceTypeId, type.Key,
                name, NormalizeOptionalText(input.Description, "description", 1000),
                status, type.CapacityShape, timeZone, calendarId, referenceType, referenceId,
                capacity, NormalizeOptionalText(input.Location, "location", 120),
                weekly, exceptions, setup, teardown, minGap, type.AllowSameOperationOverlap,
                1, now.ToUniversalTime(), now.ToUniversalTime());
            InsertResourceRow(context, record);
            InsertTimeline(
                context, organizationId, null, "resource", record.ResourceId,
                "resource.changed", actor, "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceId"] = record.ResourceId,
                    ["resourceTypeId"] = record.ResourceTypeId,
                    ["changeType"] = "created",
                    ["capacityShape"] = record.CapacityShape,
                    ["changedFields"] = new[] { "name", "resourceTypeId", "capacity" },
                }, now, writeBusinessEvent: false);
            SaveChanges(context);
            transaction.Commit();
            return new ResourceChangeResult(null, record, ["created"], true);
        }
    }

    public ResourceChangeResult? UpdateResource(
        string organizationId,
        string resourceId,
        ResourceWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceId, "resourceId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Resources
                .SingleOrDefault(item => item.OrganizationId == organizationId && item.ResourceId == resourceId);
            if (entity is null)
            {
                return null;
            }

            var current = LoadResource(context, organizationId, resourceId)!;
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (input.ResourceTypeId is not null
                && !string.Equals(input.ResourceTypeId.Trim(), current.ResourceTypeId, StringComparison.Ordinal))
            {
                throw new OperationsValidationException("resourceTypeId cannot be changed.");
            }

            var type = LoadResourceType(context, organizationId, current.ResourceTypeId)
                ?? throw new OperationsNotFoundException("resource_type", current.ResourceTypeId);
            var changed = new List<string>();
            var name = current.Name;
            if (input.Name is not null)
            {
                name = RequireResourceName(input.Name);
                if (!string.Equals(name, current.Name, StringComparison.Ordinal)) changed.Add("name");
            }

            var description = current.Description;
            if (input.DescriptionSpecified || input.Description is not null)
            {
                description = NormalizeOptionalText(input.Description, "description", 1000);
                if (!string.Equals(description, current.Description, StringComparison.Ordinal)) changed.Add("description");
            }

            var status = current.Status;
            if (input.Status is not null && !string.IsNullOrWhiteSpace(input.Status))
            {
                status = RequireResourceStatus(input.Status);
                if (!string.Equals(status, current.Status, StringComparison.Ordinal)) changed.Add("status");
            }

            var timeZone = current.TimeZone;
            if (input.TimeZone is not null)
            {
                timeZone = OperationsTimeZones.RequireIana(input.TimeZone);
                if (!string.Equals(timeZone, current.TimeZone, StringComparison.Ordinal)) changed.Add("timeZone");
            }

            var calendarId = current.CalendarId;
            if (input.CalendarIdSpecified || input.CalendarId is not null)
            {
                calendarId = NormalizeOptionalId(input.CalendarId, "calendarId");
                if (calendarId is not null && LoadCalendar(context, organizationId, calendarId) is null)
                {
                    throw new OperationsNotFoundException("calendar", calendarId);
                }

                if (!string.Equals(calendarId, current.CalendarId, StringComparison.Ordinal)) changed.Add("calendarId");
            }

            var referenceType = current.ReferenceType;
            var referenceId = current.ReferenceId;
            if (input.ReferenceSpecified || input.ReferenceType is not null || input.ReferenceId is not null)
            {
                (referenceType, referenceId) = NormalizeReference(input.ReferenceType, input.ReferenceId);
                if (!string.Equals(referenceType, current.ReferenceType, StringComparison.Ordinal)) changed.Add("referenceType");
                if (!string.Equals(referenceId, current.ReferenceId, StringComparison.Ordinal)) changed.Add("referenceId");
            }

            var capacity = input.Capacity ?? current.Capacity;
            ValidateCapacity(capacity, type);
            if (capacity != current.Capacity) changed.Add("capacity");
            var location = current.Location;
            if (input.LocationSpecified || input.Location is not null)
            {
                location = NormalizeOptionalText(input.Location, "location", 120);
                if (!string.Equals(location, current.Location, StringComparison.Ordinal)) changed.Add("location");
            }

            var weekly = input.WeeklyWindows is null
                ? current.WeeklyWindows
                : OperationsCalendarValidation.NormalizeWeeklyWindows(input.WeeklyWindows);
            if (!JsonEquals(weekly, current.WeeklyWindows)) changed.Add("weeklyWindows");
            var exceptions = input.Exceptions is null
                ? current.Exceptions
                : NormalizeResourceExceptions(input.Exceptions);
            if (!JsonEquals(exceptions, current.Exceptions)) changed.Add("exceptions");
            var setup = input.SetupBufferSeconds ?? current.SetupBufferSeconds;
            var teardown = input.TeardownBufferSeconds ?? current.TeardownBufferSeconds;
            var minGap = input.MinGapSeconds ?? current.MinGapSeconds;
            RequireBufferSeconds(setup, "setupBufferSeconds");
            RequireBufferSeconds(teardown, "teardownBufferSeconds");
            RequireMinGapSeconds(minGap, "minGapSeconds");
            if (setup != current.SetupBufferSeconds) changed.Add("setupBufferSeconds");
            if (teardown != current.TeardownBufferSeconds) changed.Add("teardownBufferSeconds");
            if (minGap != current.MinGapSeconds) changed.Add("minGapSeconds");
            if (changed.Count == 0)
            {
                return new ResourceChangeResult(current, current, [], false);
            }

            var updated = current with
            {
                Name = name,
                Description = description,
                Status = status,
                TimeZone = timeZone,
                CalendarId = calendarId,
                ReferenceType = referenceType,
                ReferenceId = referenceId,
                Capacity = capacity,
                Location = location,
                WeeklyWindows = weekly,
                Exceptions = exceptions,
                SetupBufferSeconds = setup,
                TeardownBufferSeconds = teardown,
                MinGapSeconds = minGap,
                Version = current.Version + 1,
                UpdatedAt = now.ToUniversalTime(),
            };
            entity.Name = updated.Name;
            entity.Description = updated.Description;
            entity.Status = updated.Status;
            entity.TimeZone = updated.TimeZone;
            entity.CalendarId = updated.CalendarId;
            entity.ReferenceType = updated.ReferenceType;
            entity.ReferenceId = updated.ReferenceId;
            entity.Capacity = updated.Capacity;
            entity.Location = updated.Location;
            entity.WeeklyWindowsJson = System.Text.Json.JsonSerializer.Serialize(
                updated.WeeklyWindows, OperationsJson.Options);
            entity.ExceptionsJson = System.Text.Json.JsonSerializer.Serialize(
                updated.Exceptions, OperationsJson.Options);
            entity.SetupBufferSeconds = updated.SetupBufferSeconds;
            entity.TeardownBufferSeconds = updated.TeardownBufferSeconds;
            entity.MinGapSeconds = updated.MinGapSeconds;
            entity.Version = updated.Version;
            entity.UpdatedAt = Timestamp(updated.UpdatedAt);
            InsertTimeline(
                context, organizationId, null, "resource", resourceId,
                "resource.changed", new OperationsActor("system", null), "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceId"] = resourceId,
                    ["resourceTypeId"] = updated.ResourceTypeId,
                    ["changeType"] = "updated",
                    ["capacityShape"] = updated.CapacityShape,
                    ["changedFields"] = changed,
                }, now, writeBusinessEvent: false);
            SaveChanges(context);
            transaction.Commit();
            return new ResourceChangeResult(current, updated, changed, true);
        }
    }

    public ResourceChangeResult? DeleteResource(
        string organizationId,
        string resourceId,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceId, "resourceId");
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Resources
                .SingleOrDefault(item => item.OrganizationId == organizationId && item.ResourceId == resourceId);
            if (entity is null)
            {
                return null;
            }

            var current = LoadResource(context, organizationId, resourceId)!;
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (context.Reservations.Any(item =>
                    item.OrganizationId == organizationId && item.ResourceId == resourceId))
            {
                throw new OperationsConflictException(
                    "The resource has reservations and cannot be deleted. Disable it instead.");
            }

            context.Resources.Remove(entity);
            InsertTimeline(
                context, organizationId, null, "resource", resourceId,
                "resource.changed", new OperationsActor("system", null), "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceId"] = resourceId,
                    ["resourceTypeId"] = current.ResourceTypeId,
                    ["changeType"] = "deleted",
                    ["capacityShape"] = current.CapacityShape,
                }, now, writeBusinessEvent: false);
            SaveChanges(context);
            transaction.Commit();
            return new ResourceChangeResult(current, null, ["deleted"], true);
        }
    }

    public void RemoveResourceForRollback(string organizationId, string resourceId)
    {
        RequireOrganization(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        lock (_gate)
        {
            using var context = TrustedContext();
            var entity = context.Resources.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.ResourceId == resourceId);
            if (entity is not null)
            {
                context.Resources.Remove(entity);
                SaveChanges(context);
            }
        }
    }

    public void RestoreResource(string organizationId, ResourceRecord previous)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var context = TrustedContext();
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Resources.SingleOrDefault(item => item.ResourceId == previous.ResourceId);
            if (entity is not null)
            {
                context.Resources.Remove(entity);
                SaveChanges(context);
            }

            InsertResourceRow(context, previous with { OrganizationId = organizationId });
            SaveChanges(context);
            transaction.Commit();
        }
    }

    private static ResourceRecord? LoadResource(
        OperationsDbContext context,
        string organizationId,
        string resourceId)
    {
        var entity = context.Resources.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.ResourceId == resourceId);
        if (entity is null)
        {
            return null;
        }

        var type = context.ResourceTypes.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.ResourceTypeId == entity.ResourceTypeId);
        return type is null ? null : ToResourceRecord(entity, type);
    }

    private static void InsertResourceRow(OperationsDbContext context, ResourceRecord record)
    {
        context.Resources.Add(new ResourceEntity
        {
            ResourceId = record.ResourceId,
            OrganizationId = record.OrganizationId,
            ResourceTypeId = record.ResourceTypeId,
            Name = record.Name,
            Description = record.Description,
            Status = record.Status,
            TimeZone = record.TimeZone,
            CalendarId = record.CalendarId,
            ReferenceType = record.ReferenceType,
            ReferenceId = record.ReferenceId,
            Capacity = record.Capacity,
            Location = record.Location,
            WeeklyWindowsJson = System.Text.Json.JsonSerializer.Serialize(record.WeeklyWindows, OperationsJson.Options),
            ExceptionsJson = System.Text.Json.JsonSerializer.Serialize(record.Exceptions, OperationsJson.Options),
            SetupBufferSeconds = record.SetupBufferSeconds,
            TeardownBufferSeconds = record.TeardownBufferSeconds,
            MinGapSeconds = record.MinGapSeconds,
            AllowSameOperationOverlap = record.AllowSameOperationOverlap ? 1 : 0,
            Version = record.Version,
            CreatedAt = Timestamp(record.CreatedAt),
            UpdatedAt = Timestamp(record.UpdatedAt),
        });
    }

    private static void RequireBufferSeconds(int value, string name)
    {
        if (value < 0 || value > 86400)
        {
            throw new OperationsValidationException($"{name} must be between 0 and 86400 seconds.");
        }
    }

    private static void RequireMinGapSeconds(int value, string name)
    {
        if (value < 0 || value > 604800)
        {
            throw new OperationsValidationException($"{name} must be between 0 and 604800 seconds.");
        }
    }

    private static (string? Type, string? Id) NormalizeReference(
        string? referenceType,
        string? referenceId)
    {
        var type = referenceType?.Trim();
        var id = referenceId?.Trim();
        if (string.IsNullOrEmpty(type)) type = null;
        if (string.IsNullOrEmpty(id)) id = null;
        if (type is null && id is null) return (null, null);
        if (type is null || id is null)
        {
            throw new OperationsValidationException(
                "referenceType and referenceId must be provided together.");
        }

        var normalizedType = type.ToLowerInvariant();
        if (!OperationsResourceReferenceTypes.IsValid(normalizedType))
        {
            throw new OperationsValidationException(
                "referenceType must be user, team, agent, equipment, room, vehicle, inventory or external.");
        }

        RequireIdentifier(id, "referenceId");
        return (normalizedType, id);
    }

    private static IReadOnlyList<ResourceExceptionRecord> NormalizeResourceExceptions(
        IReadOnlyList<ResourceExceptionInput>? inputs)
    {
        var source = inputs ?? [];
        if (source.Count > MaxResourceExceptions)
        {
            throw new OperationsValidationException(
                $"exceptions must contain at most {MaxResourceExceptions} entries.");
        }

        var normalized = new List<ResourceExceptionRecord>();
        foreach (var input in source)
        {
            if (input is null)
            {
                throw new OperationsValidationException("exceptions cannot contain null items.");
            }

            var start = input.StartsAt.ToUniversalTime();
            var end = input.EndsAt.ToUniversalTime();
            if (end <= start)
            {
                throw new OperationsValidationException("exception endsAt must be later than startsAt.");
            }

            if ((end - start).TotalDays > OperationsCalendarResolver.HorizonDays)
            {
                throw new OperationsValidationException("exception is too long.");
            }

            var reason = string.IsNullOrWhiteSpace(input.ReasonCode)
                ? OperationsResourceExceptionReasonCodes.Unavailable
                : input.ReasonCode.Trim().ToLowerInvariant();
            if (!OperationsResourceExceptionReasonCodes.IsValid(reason))
            {
                throw new OperationsValidationException(
                    "exception reasonCode must be vacation, maintenance, closure or unavailable.");
            }

            normalized.Add(new ResourceExceptionRecord(start, end, reason));
        }

        normalized.Sort((left, right) => left.StartsAt.CompareTo(right.StartsAt));
        for (var index = 1; index < normalized.Count; index++)
        {
            if (normalized[index].StartsAt < normalized[index - 1].EndsAt)
            {
                throw new OperationsValidationException("exceptions must not overlap.");
            }
        }

        return normalized.ToArray();
    }
}
