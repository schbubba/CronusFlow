using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class ResourcesRepository
{
    public IReadOnlyList<ResourceTypeRecord> ListResourceTypes(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            return context.ResourceTypes.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToList()
                .Select(ToResourceTypeRecord)
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.ResourceTypeId, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public ResourceTypeRecord? GetResourceType(string organizationId, string resourceTypeId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceTypeId, "resourceTypeId");
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            return LoadResourceType(context, organizationId, resourceTypeId);
        }
    }

    public ResourceTypeChangeResult CreateResourceType(
        string organizationId,
        ResourceTypeWriteInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var key = RequireResourceTypeKey(input.Key);
        var name = RequireResourceName(input.Name);
        var description = NormalizeOptionalText(input.Description, "description", 1000);
        var shape = RequireCapacityShape(input.CapacityShape);
        var maxCapacity = input.MaxCapacity ?? Math.Max(1, input.DefaultCapacity ?? 1);
        RequireMaxCapacity(maxCapacity);
        var defaultCapacity = input.DefaultCapacity ?? Math.Min(1, maxCapacity);
        if (defaultCapacity < 1 || defaultCapacity > maxCapacity)
        {
            throw new OperationsValidationException(
                "defaultCapacity must be between 1 and maxCapacity.");
        }

        var sameOperation = input.AllowSameOperationOverlap ?? false;
        var setup = input.DefaultSetupBufferSeconds ?? 0;
        var teardown = input.DefaultTeardownBufferSeconds ?? 0;
        var minGap = input.DefaultMinGapSeconds ?? 0;
        RequireBufferSeconds(setup, "defaultSetupBufferSeconds");
        RequireBufferSeconds(teardown, "defaultTeardownBufferSeconds");
        RequireMinGapSeconds(minGap, "defaultMinGapSeconds");
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            if (context.ResourceTypes.Any(item =>
                    item.OrganizationId == organizationId && item.TypeKey == key))
            {
                throw new OperationsConflictException(
                    "A resource type with this key already exists in the organization.");
            }

            var record = new ResourceTypeRecord(
                OperationsIds.NewResourceType(), organizationId, key, name, description,
                shape, maxCapacity, defaultCapacity, sameOperation,
                setup, teardown, minGap, 1, now.ToUniversalTime(), now.ToUniversalTime());
            InsertResourceTypeRow(context, record);
            InsertTimeline(
                context, organizationId, null, "resource_type", record.ResourceTypeId,
                "resource.changed", actor, "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceTypeId"] = record.ResourceTypeId,
                    ["changeType"] = "created",
                    ["capacityShape"] = record.CapacityShape,
                    ["changedFields"] = new[] { "key", "name", "capacityShape" },
                }, now, writeBusinessEvent: false);
            SaveChanges(context);
            transaction.Commit();
            return new ResourceTypeChangeResult(null, record, ["created"], true);
        }
    }

    public ResourceTypeChangeResult? UpdateResourceType(
        string organizationId,
        string resourceTypeId,
        ResourceTypeWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceTypeId, "resourceTypeId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.ResourceTypes
                .SingleOrDefault(item => item.OrganizationId == organizationId
                    && item.ResourceTypeId == resourceTypeId);
            if (entity is null)
            {
                return null;
            }

            var current = ToResourceTypeRecord(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (input.Key is not null
                && !string.Equals(RequireResourceTypeKey(input.Key), current.Key, StringComparison.Ordinal))
            {
                throw new OperationsValidationException("key cannot be changed.");
            }

            if (input.CapacityShape is not null
                && !string.Equals(RequireCapacityShape(input.CapacityShape), current.CapacityShape, StringComparison.Ordinal))
            {
                throw new OperationsValidationException("capacityShape cannot be changed.");
            }

            var changed = new List<string>();
            var name = current.Name;
            if (input.Name is not null)
            {
                name = RequireResourceName(input.Name);
                if (!string.Equals(name, current.Name, StringComparison.Ordinal))
                {
                    changed.Add("name");
                }
            }

            var description = current.Description;
            if (input.DescriptionSpecified || input.Description is not null)
            {
                description = NormalizeOptionalText(input.Description, "description", 1000);
                if (!string.Equals(description, current.Description, StringComparison.Ordinal))
                {
                    changed.Add("description");
                }
            }

            var maxCapacity = input.MaxCapacity ?? current.MaxCapacity;
            RequireMaxCapacity(maxCapacity);
            var defaultCapacity = input.DefaultCapacity ?? current.DefaultCapacity;
            if (defaultCapacity < 1 || defaultCapacity > maxCapacity)
            {
                throw new OperationsValidationException(
                    "defaultCapacity must be between 1 and maxCapacity.");
            }

            var setup = input.DefaultSetupBufferSeconds ?? current.DefaultSetupBufferSeconds;
            var teardown = input.DefaultTeardownBufferSeconds ?? current.DefaultTeardownBufferSeconds;
            var minGap = input.DefaultMinGapSeconds ?? current.DefaultMinGapSeconds;
            RequireBufferSeconds(setup, "defaultSetupBufferSeconds");
            RequireBufferSeconds(teardown, "defaultTeardownBufferSeconds");
            RequireMinGapSeconds(minGap, "defaultMinGapSeconds");
            var sameOperation = input.AllowSameOperationOverlap ?? current.AllowSameOperationOverlap;
            if (maxCapacity != current.MaxCapacity)
            {
                if (context.Resources.Any(item =>
                        item.OrganizationId == organizationId
                        && item.ResourceTypeId == resourceTypeId
                        && item.Capacity > maxCapacity))
                {
                    throw new OperationsConflictException(
                        "A resource exceeds the new maximum capacity for this resource type.");
                }

                changed.Add("maxCapacity");
            }

            if (defaultCapacity != current.DefaultCapacity) changed.Add("defaultCapacity");
            if (sameOperation != current.AllowSameOperationOverlap)
            {
                changed.Add("allowSameOperationOverlap");
                var updatedAt = Timestamp(now.ToUniversalTime());
                var same = sameOperation ? 1 : 0;
                context.Resources
                    .Where(item => item.OrganizationId == organizationId && item.ResourceTypeId == resourceTypeId)
                    .ExecuteUpdate(setters => setters
                        .SetProperty(item => item.AllowSameOperationOverlap, same)
                        .SetProperty(item => item.Version, item => item.Version + 1)
                        .SetProperty(item => item.UpdatedAt, updatedAt));
            }

            if (setup != current.DefaultSetupBufferSeconds) changed.Add("defaultSetupBufferSeconds");
            if (teardown != current.DefaultTeardownBufferSeconds) changed.Add("defaultTeardownBufferSeconds");
            if (minGap != current.DefaultMinGapSeconds) changed.Add("defaultMinGapSeconds");
            if (changed.Count == 0)
            {
                return new ResourceTypeChangeResult(current, current, [], false);
            }

            var updated = current with
            {
                Name = name,
                Description = description,
                MaxCapacity = maxCapacity,
                DefaultCapacity = defaultCapacity,
                AllowSameOperationOverlap = sameOperation,
                DefaultSetupBufferSeconds = setup,
                DefaultTeardownBufferSeconds = teardown,
                DefaultMinGapSeconds = minGap,
                Version = current.Version + 1,
                UpdatedAt = now.ToUniversalTime(),
            };
            entity.Name = updated.Name;
            entity.Description = updated.Description;
            entity.MaxCapacity = updated.MaxCapacity;
            entity.DefaultCapacity = updated.DefaultCapacity;
            entity.AllowSameOperationOverlap = updated.AllowSameOperationOverlap ? 1 : 0;
            entity.DefaultSetupBufferSeconds = updated.DefaultSetupBufferSeconds;
            entity.DefaultTeardownBufferSeconds = updated.DefaultTeardownBufferSeconds;
            entity.DefaultMinGapSeconds = updated.DefaultMinGapSeconds;
            entity.Version = updated.Version;
            entity.UpdatedAt = Timestamp(updated.UpdatedAt);
            InsertTimeline(
                context, organizationId, null, "resource_type", resourceTypeId,
                "resource.changed", new OperationsActor("system", null), "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceTypeId"] = resourceTypeId,
                    ["changeType"] = "updated",
                    ["capacityShape"] = updated.CapacityShape,
                    ["changedFields"] = changed,
                }, now, writeBusinessEvent: false);
            SaveChanges(context);
            transaction.Commit();
            return new ResourceTypeChangeResult(current, updated, changed, true);
        }
    }

    public ResourceTypeChangeResult? DeleteResourceType(
        string organizationId,
        string resourceTypeId,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceTypeId, "resourceTypeId");
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.ResourceTypes
                .SingleOrDefault(item => item.OrganizationId == organizationId
                    && item.ResourceTypeId == resourceTypeId);
            if (entity is null)
            {
                return null;
            }

            var current = ToResourceTypeRecord(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (context.Resources.Any(item =>
                    item.OrganizationId == organizationId && item.ResourceTypeId == resourceTypeId))
            {
                throw new OperationsConflictException(
                    "The resource type is in use by a resource and cannot be deleted.");
            }

            context.ResourceTypes.Remove(entity);
            InsertTimeline(
                context, organizationId, null, "resource_type", resourceTypeId,
                "resource.changed", new OperationsActor("system", null), "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceTypeId"] = resourceTypeId,
                    ["changeType"] = "deleted",
                    ["capacityShape"] = current.CapacityShape,
                }, now, writeBusinessEvent: false);
            SaveChanges(context);
            transaction.Commit();
            return new ResourceTypeChangeResult(current, null, ["deleted"], true);
        }
    }

    public void RemoveResourceTypeForRollback(string organizationId, string resourceTypeId)
    {
        RequireOrganization(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceTypeId);
        lock (_gate)
        {
            using var context = TrustedContext();
            var entity = context.ResourceTypes.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.ResourceTypeId == resourceTypeId);
            if (entity is not null)
            {
                context.ResourceTypes.Remove(entity);
                SaveChanges(context);
            }
        }
    }

    public void RestoreResourceType(string organizationId, ResourceTypeRecord previous)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var context = TrustedContext();
            using var transaction = context.Database.BeginTransaction();
            var entity = context.ResourceTypes.SingleOrDefault(item =>
                item.ResourceTypeId == previous.ResourceTypeId);
            if (entity is not null)
            {
                context.ResourceTypes.Remove(entity);
                SaveChanges(context);
            }

            InsertResourceTypeRow(context, previous with { OrganizationId = organizationId });
            SaveChanges(context);
            transaction.Commit();
        }
    }

    private static ResourceTypeRecord? LoadResourceType(
        OperationsDbContext context,
        string organizationId,
        string resourceTypeId)
    {
        var entity = context.ResourceTypes.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.ResourceTypeId == resourceTypeId);
        return entity is null ? null : ToResourceTypeRecord(entity);
    }

    private static void InsertResourceTypeRow(OperationsDbContext context, ResourceTypeRecord record)
    {
        context.ResourceTypes.Add(new ResourceTypeEntity
        {
            ResourceTypeId = record.ResourceTypeId,
            OrganizationId = record.OrganizationId,
            TypeKey = record.Key,
            Name = record.Name,
            Description = record.Description,
            CapacityShape = record.CapacityShape,
            MaxCapacity = record.MaxCapacity,
            DefaultCapacity = record.DefaultCapacity,
            AllowSameOperationOverlap = record.AllowSameOperationOverlap ? 1 : 0,
            DefaultSetupBufferSeconds = record.DefaultSetupBufferSeconds,
            DefaultTeardownBufferSeconds = record.DefaultTeardownBufferSeconds,
            DefaultMinGapSeconds = record.DefaultMinGapSeconds,
            Version = record.Version,
            CreatedAt = Timestamp(record.CreatedAt),
            UpdatedAt = Timestamp(record.UpdatedAt),
        });
    }

    private static string RequireResourceTypeKey(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrWhiteSpace(text)
            || text.Length > MaxResourceTypeKeyLength
            || !char.IsAsciiLetterLower(text[0])
            || text.Any(character =>
                !(char.IsAsciiLetterLower(character)
                    || char.IsAsciiDigit(character)
                    || character is '_' or '-')))
        {
            throw new OperationsValidationException(
                "key must start with a lowercase letter and contain only lowercase letters, digits, '_' or '-'.");
        }

        return text;
    }

    private static string RequireResourceName(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrWhiteSpace(text)
            || text.Length > 160
            || text.Any(char.IsControl))
        {
            throw new OperationsValidationException(
                "name is required and must be at most 160 characters without control characters.");
        }

        return text;
    }

    private static string? NormalizeOptionalText(string? value, string name, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > maxLength || text.Any(char.IsControl))
        {
            throw new OperationsValidationException(
                $"{name} must be at most {maxLength} characters without control characters.");
        }

        return text;
    }

    private static string RequireCapacityShape(string? value)
    {
        var text = value?.Trim();
        if (!OperationsResourceCapacityShapes.IsValid(text))
        {
            throw new OperationsValidationException(
                "capacityShape must be calendar_time, quantity or external_slot.");
        }

        return text!;
    }

    private static string RequireResourceStatus(string? value)
    {
        var text = value?.Trim();
        if (!OperationsResourceStatuses.IsValid(text))
        {
            throw new OperationsValidationException("status must be active or disabled.");
        }

        return text!;
    }

    private static void RequireMaxCapacity(int value)
    {
        if (value < 1 || value > 1000000)
        {
            throw new OperationsValidationException("maxCapacity must be between 1 and 1000000.");
        }
    }

    private static void ValidateCapacity(int capacity, ResourceTypeRecord type)
    {
        if (type.CapacityShape == OperationsResourceCapacityShapes.Quantity)
        {
            if (capacity < 0 || capacity > type.MaxCapacity)
            {
                throw new OperationsValidationException(
                    $"capacity must be between 0 and {type.MaxCapacity} for quantity resources.");
            }

            return;
        }

        if (capacity < 1 || capacity > type.MaxCapacity)
        {
            throw new OperationsValidationException(
                $"capacity must be between 1 and {type.MaxCapacity} for {type.CapacityShape} resources.");
        }
    }
}
