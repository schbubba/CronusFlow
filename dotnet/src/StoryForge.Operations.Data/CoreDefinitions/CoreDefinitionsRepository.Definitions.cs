using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace StoryForge.Operations.Data;

internal sealed partial class CoreDefinitionsRepository
{
    public OperationTypeVersionRecord CreateOperationTypeDraft(
        string organizationId,
        OperationTypeDefinitionDraft draft,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var normalized = OperationsDefinitionValidator.NormalizeOperationType(draft);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var latest = context.OperationTypeVersions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.TypeKey == normalized.TypeKey)
                .OrderByDescending(item => item.Version)
                .Select(item => new { item.Version, item.State })
                .FirstOrDefault();
            var version = NextDraftVersion(latest?.Version, latest?.State);
            var entity = new OperationTypeVersionEntity
            {
                OrganizationId = organizationId,
                TypeKey = normalized.TypeKey,
                Version = version,
                Label = normalized.Label,
                Description = normalized.Description,
                SchemaJson = JsonSerializer.Serialize(normalized.Schema, OperationsJson.Options),
                State = OperationsDefinitionStates.Draft,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            };
            context.OperationTypeVersions.Add(entity);
            context.SaveChanges();
            transaction.Commit();
            return ToOperationTypeRecord(entity, normalized.Schema);
        }
    }

    public RecordTypeVersionRecord CreateRecordTypeDraft(
        string organizationId,
        RecordTypeDefinitionDraft draft,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var normalized = OperationsDefinitionValidator.NormalizeRecordType(draft);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var latest = context.RecordTypeVersions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.TypeKey == normalized.TypeKey)
                .OrderByDescending(item => item.Version)
                .Select(item => new { item.Version, item.State })
                .FirstOrDefault();
            var version = NextDraftVersion(latest?.Version, latest?.State);
            var entity = new RecordTypeVersionEntity
            {
                OrganizationId = organizationId,
                TypeKey = normalized.TypeKey,
                Version = version,
                Label = normalized.Label,
                Description = normalized.Description,
                SchemaJson = JsonSerializer.Serialize(normalized.Schema, OperationsJson.Options),
                State = OperationsDefinitionStates.Draft,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            };
            context.RecordTypeVersions.Add(entity);
            context.SaveChanges();
            transaction.Commit();
            return ToRecordTypeRecord(entity, normalized.Schema);
        }
    }

    private static int NextDraftVersion(int? latestVersion, string? latestState)
    {
        if (latestVersion is null)
        {
            return 1;
        }

        if (latestState == OperationsDefinitionStates.Draft)
        {
            throw new OperationsConflictException(
                "A draft version already exists. Publish or disable it before creating a new version.");
        }

        return latestVersion.Value + 1;
    }

    public OperationTypeVersionRecord? PublishOperationType(
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireTypeKeyValue(typeKey);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = FindOperationType(context, organizationId, typeKey, version);
            if (entity is null)
            {
                return null;
            }

            if (entity.State != OperationsDefinitionStates.Draft)
            {
                throw new OperationsConflictException("Only a draft definition version can be published.");
            }

            entity.State = OperationsDefinitionStates.Published;
            entity.UpdatedAt = Timestamp(now);
            entity.PublishedAt = Timestamp(now);
            context.SaveChanges();
            transaction.Commit();
            return ToOperationTypeRecord(entity);
        }
    }

    public RecordTypeVersionRecord? PublishRecordType(
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireTypeKeyValue(typeKey);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = FindRecordType(context, organizationId, typeKey, version);
            if (entity is null)
            {
                return null;
            }

            if (entity.State != OperationsDefinitionStates.Draft)
            {
                throw new OperationsConflictException("Only a draft definition version can be published.");
            }

            entity.State = OperationsDefinitionStates.Published;
            entity.UpdatedAt = Timestamp(now);
            entity.PublishedAt = Timestamp(now);
            context.SaveChanges();
            transaction.Commit();
            return ToRecordTypeRecord(entity);
        }
    }

    public OperationTypeVersionRecord? DisableOperationType(
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireTypeKeyValue(typeKey);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = FindOperationType(context, organizationId, typeKey, version);
            if (entity is null)
            {
                return null;
            }

            if (entity.State != OperationsDefinitionStates.Published)
            {
                throw new OperationsConflictException("Only a published definition version can be disabled.");
            }

            entity.State = OperationsDefinitionStates.Disabled;
            entity.UpdatedAt = Timestamp(now);
            entity.DisabledAt = Timestamp(now);
            context.SaveChanges();
            transaction.Commit();
            return ToOperationTypeRecord(entity);
        }
    }

    public RecordTypeVersionRecord? DisableRecordType(
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireTypeKeyValue(typeKey);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = FindRecordType(context, organizationId, typeKey, version);
            if (entity is null)
            {
                return null;
            }

            if (entity.State != OperationsDefinitionStates.Published)
            {
                throw new OperationsConflictException("Only a published definition version can be disabled.");
            }

            entity.State = OperationsDefinitionStates.Disabled;
            entity.UpdatedAt = Timestamp(now);
            entity.DisabledAt = Timestamp(now);
            context.SaveChanges();
            transaction.Commit();
            return ToRecordTypeRecord(entity);
        }
    }

    public IReadOnlyList<DefinitionVersionSummary> ListOperationTypes(
        string organizationId,
        string? state = null)
    {
        RequireOrganization(organizationId);
        if (state is not null && !IsDefinitionState(state))
        {
            throw new OperationsValidationException("state must be draft, published or disabled.");
        }

        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            return context.OperationTypeVersions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && (state == null || item.State == state))
                .OrderBy(item => item.TypeKey)
                .ThenByDescending(item => item.Version)
                .ToList()
                .Select(item => ToSummary(item, OperationsDefinitionKinds.OperationType))
                .ToArray();
        }
    }

    public IReadOnlyList<DefinitionVersionSummary> ListRecordTypes(
        string organizationId,
        string? state = null)
    {
        RequireOrganization(organizationId);
        if (state is not null && !IsDefinitionState(state))
        {
            throw new OperationsValidationException("state must be draft, published or disabled.");
        }

        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            return context.RecordTypeVersions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && (state == null || item.State == state))
                .OrderBy(item => item.TypeKey)
                .ThenByDescending(item => item.Version)
                .ToList()
                .Select(item => ToSummary(item, OperationsDefinitionKinds.RecordType))
                .ToArray();
        }
    }

    private static DefinitionVersionSummary ToSummary(OperationTypeVersionEntity entity, string kind) =>
        new(
            entity.OrganizationId,
            kind,
            entity.TypeKey,
            entity.Version,
            entity.Label,
            entity.Description,
            entity.State,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            ParseNullableTimestamp(entity.PublishedAt),
            ParseNullableTimestamp(entity.DisabledAt));

    private static DefinitionVersionSummary ToSummary(RecordTypeVersionEntity entity, string kind) =>
        new(
            entity.OrganizationId,
            kind,
            entity.TypeKey,
            entity.Version,
            entity.Label,
            entity.Description,
            entity.State,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            ParseNullableTimestamp(entity.PublishedAt),
            ParseNullableTimestamp(entity.DisabledAt));

    public OperationTypeVersionRecord? GetOperationType(
        string organizationId,
        string typeKey,
        int? version = null)
    {
        RequireOrganization(organizationId);
        RequireTypeKeyValue(typeKey);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var entity = context.OperationTypeVersions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.TypeKey == typeKey)
                .OrderByDescending(item => item.Version)
                .FirstOrDefault(item => version == null || item.Version == version);
            return entity is null ? null : ToOperationTypeRecord(entity);
        }
    }

    public RecordTypeVersionRecord? GetRecordType(
        string organizationId,
        string typeKey,
        int? version = null)
    {
        RequireOrganization(organizationId);
        RequireTypeKeyValue(typeKey);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var entity = context.RecordTypeVersions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.TypeKey == typeKey)
                .OrderByDescending(item => item.Version)
                .FirstOrDefault(item => version == null || item.Version == version);
            return entity is null ? null : ToRecordTypeRecord(entity);
        }
    }

    public bool DeleteDefinitionVersion(
        string organizationId,
        string definitionKind,
        string typeKey,
        int version)
    {
        RequireOrganization(organizationId);
        RequireTypeKeyValue(typeKey);
        if (!OperationsDefinitionKinds.IsValid(definitionKind))
        {
            throw new ArgumentException("Unsupported definition kind.");
        }

        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            if (definitionKind == OperationsDefinitionKinds.OperationType)
            {
                return context.OperationTypeVersions
                    .Where(item => item.OrganizationId == organizationId
                        && item.TypeKey == typeKey
                        && item.Version == version
                        && item.State == OperationsDefinitionStates.Draft)
                    .ExecuteDelete() > 0;
            }

            return context.RecordTypeVersions
                .Where(item => item.OrganizationId == organizationId
                    && item.TypeKey == typeKey
                    && item.Version == version
                    && item.State == OperationsDefinitionStates.Draft)
                .ExecuteDelete() > 0;
        }
    }

    public void RestoreDefinitionState(
        string organizationId,
        string definitionKind,
        string typeKey,
        int version,
        string state,
        DateTimeOffset updatedAt,
        DateTimeOffset? publishedAt,
        DateTimeOffset? disabledAt)
    {
        RequireOrganization(organizationId);
        RequireTypeKeyValue(typeKey);
        if (!OperationsDefinitionKinds.IsValid(definitionKind) || !IsDefinitionState(state))
        {
            throw new ArgumentException("Unsupported definition state.");
        }

        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            if (definitionKind == OperationsDefinitionKinds.OperationType)
            {
                var entity = context.OperationTypeVersions.SingleOrDefault(item =>
                    item.OrganizationId == organizationId && item.TypeKey == typeKey && item.Version == version);
                if (entity is null)
                {
                    return;
                }

                entity.State = state;
                entity.UpdatedAt = Timestamp(updatedAt);
                entity.PublishedAt = TimestampOrNull(publishedAt);
                entity.DisabledAt = TimestampOrNull(disabledAt);
            }
            else
            {
                var entity = context.RecordTypeVersions.SingleOrDefault(item =>
                    item.OrganizationId == organizationId && item.TypeKey == typeKey && item.Version == version);
                if (entity is null)
                {
                    return;
                }

                entity.State = state;
                entity.UpdatedAt = Timestamp(updatedAt);
                entity.PublishedAt = TimestampOrNull(publishedAt);
                entity.DisabledAt = TimestampOrNull(disabledAt);
            }

            context.SaveChanges();
        }
    }

    private static OperationTypeVersionEntity? FindOperationType(
        OperationsDbContext context,
        string organizationId,
        string typeKey,
        int? version) =>
        context.OperationTypeVersions
            .Where(item => item.OrganizationId == organizationId && item.TypeKey == typeKey)
            .OrderByDescending(item => item.Version)
            .FirstOrDefault(item => version == null || item.Version == version);

    private static RecordTypeVersionEntity? FindRecordType(
        OperationsDbContext context,
        string organizationId,
        string typeKey,
        int? version) =>
        context.RecordTypeVersions
            .Where(item => item.OrganizationId == organizationId && item.TypeKey == typeKey)
            .OrderByDescending(item => item.Version)
            .FirstOrDefault(item => version == null || item.Version == version);

    private static OperationTypeVersionRecord ToOperationTypeRecord(OperationTypeVersionEntity entity)
    {
        var schema = JsonSerializer.Deserialize<OperationTypeDefinitionSchema>(
            entity.SchemaJson,
            OperationsJson.Options)
            ?? throw new InvalidOperationException("Stored operation type schema is invalid.");
        return ToOperationTypeRecord(entity, schema);
    }

    private static OperationTypeVersionRecord ToOperationTypeRecord(
        OperationTypeVersionEntity entity,
        OperationTypeDefinitionSchema schema) =>
        new(
            entity.OrganizationId,
            entity.TypeKey,
            entity.Version,
            entity.Label,
            entity.Description,
            schema,
            entity.State,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            ParseNullableTimestamp(entity.PublishedAt),
            ParseNullableTimestamp(entity.DisabledAt));

    private static RecordTypeVersionRecord ToRecordTypeRecord(RecordTypeVersionEntity entity)
    {
        var schema = JsonSerializer.Deserialize<RecordTypeDefinitionSchema>(
            entity.SchemaJson,
            OperationsJson.Options)
            ?? throw new InvalidOperationException("Stored record type schema is invalid.");
        return ToRecordTypeRecord(entity, schema);
    }

    private static RecordTypeVersionRecord ToRecordTypeRecord(
        RecordTypeVersionEntity entity,
        RecordTypeDefinitionSchema schema) =>
        new(
            entity.OrganizationId,
            entity.TypeKey,
            entity.Version,
            entity.Label,
            entity.Description,
            schema,
            entity.State,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            ParseNullableTimestamp(entity.PublishedAt),
            ParseNullableTimestamp(entity.DisabledAt));

    private static bool IsDefinitionState(string state) =>
        state is OperationsDefinitionStates.Draft
            or OperationsDefinitionStates.Published
            or OperationsDefinitionStates.Disabled;

    private OperationTypeVersionRecord? GetPublishedOperationTypeVersion(
        OperationsDbContext context,
        string organizationId,
        string typeKey,
        int? version)
    {
        var entity = context.OperationTypeVersions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.TypeKey == typeKey
                && item.State == OperationsDefinitionStates.Published)
            .OrderByDescending(item => item.Version)
            .FirstOrDefault(item => version == null || item.Version == version);
        return entity is null ? null : ToOperationTypeRecord(entity);
    }

    private RecordTypeVersionRecord? GetPublishedRecordTypeVersion(
        OperationsDbContext context,
        string organizationId,
        string typeKey,
        int? version)
    {
        var entity = context.RecordTypeVersions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.TypeKey == typeKey
                && item.State == OperationsDefinitionStates.Published)
            .OrderByDescending(item => item.Version)
            .FirstOrDefault(item => version == null || item.Version == version);
        return entity is null ? null : ToRecordTypeRecord(entity);
    }

    private RecordTypeVersionRecord? GetRecordTypeVersion(
        OperationsDbContext context,
        string organizationId,
        string typeKey,
        int? version)
    {
        var entity = context.RecordTypeVersions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.TypeKey == typeKey)
            .OrderByDescending(item => item.Version)
            .FirstOrDefault(item => version == null || item.Version == version);
        return entity is null ? null : ToRecordTypeRecord(entity);
    }

    private OperationTypeVersionRecord? GetOperationTypeVersion(
        OperationsDbContext context,
        string organizationId,
        string typeKey,
        int version)
    {
        var entity = context.OperationTypeVersions.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.TypeKey == typeKey && item.Version == version);
        return entity is null ? null : ToOperationTypeRecord(entity);
    }
}
