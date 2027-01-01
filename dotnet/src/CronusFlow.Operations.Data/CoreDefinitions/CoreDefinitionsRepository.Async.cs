namespace CronusFlow.Operations.Data;

internal sealed partial class CoreDefinitionsRepository
{
    private static Task<T> Run<T>(CancellationToken cancellationToken, Func<T> operation)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(operation, cancellationToken);
    }

    public Task<OperationTypeVersionRecord> CreateOperationTypeDraftAsync(
        string organizationId,
        OperationTypeDefinitionDraft draft,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => CreateOperationTypeDraft(organizationId, draft, now));

    public Task<OperationTypeVersionRecord?> PublishOperationTypeAsync(
        string organizationId,
        string typeKey,
        int? version,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => PublishOperationType(organizationId, typeKey, version, now));

    public Task<OperationTypeVersionRecord?> GetOperationTypeAsync(
        string organizationId,
        string typeKey,
        int? version = null,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => GetOperationType(organizationId, typeKey, version));

    public Task<IReadOnlyList<DefinitionVersionSummary>> ListOperationTypesAsync(
        string organizationId,
        string? state = null,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => ListOperationTypes(organizationId, state));

    public Task<OperationRecord> CreateOperationAsync(
        string organizationId,
        string operationTypeKey,
        int? typeVersion,
        string? title,
        string? description,
        string? priority,
        string? coordinatorUserId,
        string? partyId,
        System.Text.Json.JsonElement? fields,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => CreateOperation(
            organizationId, operationTypeKey, typeVersion, title, description, priority,
            coordinatorUserId, partyId, fields, actor, now));

    public Task<OperationRecord?> GetOperationAsync(
        string organizationId,
        string operationId,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => GetOperation(organizationId, operationId));

    public Task<IReadOnlyList<OperationRecord>> ListOperationsAsync(
        string organizationId,
        string? state = null,
        string? operationTypeKey = null,
        int limit = 50,
        int offset = 0,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => ListOperations(organizationId, state, operationTypeKey, limit, offset));

    public Task<OperationChangeResult?> UpdateOperationAsync(
        string organizationId,
        string operationId,
        OperationUpdateInput input,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => UpdateOperation(
            organizationId, operationId, input, expectedUpdatedAt, actor, now));

    public Task<OperationChangeResult?> TransitionOperationAsync(
        string organizationId,
        string operationId,
        string? targetState,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => TransitionOperation(
            organizationId, operationId, targetState, expectedUpdatedAt, actor, now));

    public Task<OperationChangeResult?> CloseOperationAsync(
        string organizationId,
        string operationId,
        string? outcomeCode,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => CloseOperation(
            organizationId, operationId, outcomeCode, expectedUpdatedAt, actor, now));

    public Task<OperationChangeResult?> CancelOperationAsync(
        string organizationId,
        string operationId,
        string? reasonCode,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => CancelOperation(
            organizationId, operationId, reasonCode, expectedUpdatedAt, actor, now));

    public Task<PartyRecord> CreatePartyAsync(
        string organizationId,
        string? displayName,
        string? kind,
        string? contactReference,
        string? linkedRecordId,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => CreateParty(
            organizationId, displayName, kind, contactReference, linkedRecordId, actor, now));

    public Task<PartyRecord?> GetPartyAsync(
        string organizationId,
        string partyId,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => GetParty(organizationId, partyId));

    public Task<IReadOnlyList<PartyRecord>> ListPartiesAsync(
        string organizationId,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => ListParties(organizationId));

    public Task<OperationLinkMutationResult?> CreateOperationLinkAsync(
        string organizationId,
        string operationId,
        string relation,
        string targetType,
        string targetId,
        string? createdByUserId,
        OperationsActor actor,
        DateTimeOffset now,
        int? targetVersion = null,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => CreateOperationLink(
            organizationId, operationId, relation, targetType, targetId, createdByUserId,
            actor, now, targetVersion));

    public Task<IReadOnlyList<OperationLinkRecord>> ListOperationLinksAsync(
        string organizationId,
        string operationId,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => ListOperationLinks(organizationId, operationId));

    public Task<RecordCreateResult?> CreateRecordAsync(
        string organizationId,
        string operationId,
        string recordTypeKey,
        int? typeVersion,
        string? state,
        System.Text.Json.JsonElement? data,
        IReadOnlyList<RecordRelationInput>? relations,
        string? ownerUserId,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => CreateRecord(
            organizationId, operationId, recordTypeKey, typeVersion, state, data, relations,
            ownerUserId, actor, now));

    public Task<RecordSnapshot?> GetRecordAsync(
        string organizationId,
        string operationId,
        string recordId,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => GetRecord(organizationId, operationId, recordId));

    public Task<IReadOnlyList<RecordSnapshot>> ListRecordsAsync(
        string organizationId,
        string operationId,
        string? recordTypeKey = null,
        string? state = null,
        int limit = 50,
        int offset = 0,
        IReadOnlyList<OperationsIndexFilter>? indexFilters = null,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => ListRecords(
            organizationId, operationId, recordTypeKey, state, limit, offset, indexFilters));

    public Task<RecordChangeResult?> UpdateRecordAsync(
        string organizationId,
        string operationId,
        string recordId,
        System.Text.Json.JsonElement? data,
        string? state,
        IReadOnlyList<RecordRelationInput>? relations,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => UpdateRecord(
            organizationId, operationId, recordId, data, state, relations, expectedUpdatedAt,
            actor, now));

    public Task<OperationTimelinePageRecord> ListOrganizationTimelinePageAsync(
        string organizationId,
        int limit = 50,
        long? beforeSequence = null,
        string? operationId = null,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => ListOrganizationTimelinePage(
            organizationId, limit, beforeSequence, operationId));

    public Task<int> PurgeOrganizationAsync(
        string organizationId,
        CancellationToken cancellationToken = default) =>
        Run(cancellationToken, () => PurgeOrganization(organizationId));

    public Task<int> PurgeAllDataAsync(CancellationToken cancellationToken = default) =>
        Run(cancellationToken, PurgeAllData);
}
