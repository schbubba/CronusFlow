using System.Text.Json;

namespace StoryForge.Operations;

/// <summary>EF-free async contract for Operations definitions, operations, links, records and admin data.</summary>
public interface ICoreDefinitionsOperationsRepository
{
    Task<OperationTypeVersionRecord> CreateOperationTypeDraftAsync(
        string organizationId,
        OperationTypeDefinitionDraft draft,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<OperationTypeVersionRecord?> PublishOperationTypeAsync(
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<OperationTypeVersionRecord?> GetOperationTypeAsync(
        string organizationId,
        string typeKey,
        int? version = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DefinitionVersionSummary>> ListOperationTypesAsync(
        string organizationId,
        string? state = null,
        CancellationToken cancellationToken = default);

    Task<OperationRecord> CreateOperationAsync(
        string organizationId,
        string operationTypeKey,
        int? typeVersion,
        string? title,
        string? description,
        string? priority,
        string? coordinatorUserId,
        string? partyId,
        JsonElement? fields,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<OperationRecord?> GetOperationAsync(
        string organizationId,
        string operationId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OperationRecord>> ListOperationsAsync(
        string organizationId,
        string? state = null,
        string? operationTypeKey = null,
        int limit = 50,
        int offset = 0,
        CancellationToken cancellationToken = default);

    Task<OperationChangeResult?> UpdateOperationAsync(
        string organizationId,
        string operationId,
        OperationUpdateInput input,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<OperationChangeResult?> TransitionOperationAsync(
        string organizationId,
        string operationId,
        string? targetState,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<OperationChangeResult?> CloseOperationAsync(
        string organizationId,
        string operationId,
        string? outcomeCode,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<OperationChangeResult?> CancelOperationAsync(
        string organizationId,
        string operationId,
        string? reasonCode,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<PartyRecord> CreatePartyAsync(
        string organizationId,
        string? displayName,
        string? kind,
        string? contactReference,
        string? linkedRecordId,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<PartyRecord?> GetPartyAsync(
        string organizationId,
        string partyId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PartyRecord>> ListPartiesAsync(
        string organizationId,
        CancellationToken cancellationToken = default);

    Task<OperationLinkMutationResult?> CreateOperationLinkAsync(
        string organizationId,
        string operationId,
        string relation,
        string targetType,
        string targetId,
        string? createdByUserId,
        OperationsActor actor,
        DateTimeOffset now,
        int? targetVersion = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OperationLinkRecord>> ListOperationLinksAsync(
        string organizationId,
        string operationId,
        CancellationToken cancellationToken = default);

    Task<RecordCreateResult?> CreateRecordAsync(
        string organizationId,
        string operationId,
        string recordTypeKey,
        int? typeVersion,
        string? state,
        JsonElement? data,
        IReadOnlyList<RecordRelationInput>? relations,
        string? ownerUserId,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<RecordSnapshot?> GetRecordAsync(
        string organizationId,
        string operationId,
        string recordId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RecordSnapshot>> ListRecordsAsync(
        string organizationId,
        string operationId,
        string? recordTypeKey = null,
        string? state = null,
        int limit = 50,
        int offset = 0,
        IReadOnlyList<OperationsIndexFilter>? indexFilters = null,
        CancellationToken cancellationToken = default);

    Task<RecordChangeResult?> UpdateRecordAsync(
        string organizationId,
        string operationId,
        string recordId,
        JsonElement? data,
        string? state,
        IReadOnlyList<RecordRelationInput>? relations,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<OperationTimelinePageRecord> ListOrganizationTimelinePageAsync(
        string organizationId,
        int limit = 50,
        long? beforeSequence = null,
        string? operationId = null,
        CancellationToken cancellationToken = default);

    Task<int> PurgeOrganizationAsync(
        string organizationId,
        CancellationToken cancellationToken = default);

    Task<int> PurgeAllDataAsync(CancellationToken cancellationToken = default);
}
