# SaaS platform module lifecycle and object-storage contracts

Status: **Phase 1 contract record, 2027-01-01.** This record defines the
module provisioning/purge hook contract and object-storage contract created by
`P1CP-06` (#1366). It is consumed by the hosted lifecycle issues `P1RAW-13` to
`P1RAW-16` (#1355–#1358). It does not enable hosted traffic, billing, a
customer UI, managed RDS/RLS or a live identity provider, and the full hosted
object-storage adapter remains future infrastructure work.

Related records:
[SaaS domain model](saas-domain-model.md),
[SaaS Phase 0 decision log](saas-phase0-decision-log.md),
[control-plane operator runbook](../saas-control-plane-runbook.md),
[Phase 1 acceptance evidence](../reports/saas-phase1-control-plane-evidence-2027-01-01.md)
and [documentation index](../README.md).

## 1. Module provision and purge hooks

Domain modules stay EF-free and own their data. The control plane never reads
or writes customer tables directly. It calls module-owned hooks with an
explicit `PlatformModuleScope` (`AccountId`, `OrganizationId`) and an
idempotency key:

```csharp
public interface IPlatformModuleHook
{
    string ModuleName { get; }
    Task<PlatformModuleOperationEvidence> ProvisionAsync(
        PlatformModuleScope scope, string idempotencyKey, CancellationToken ct);
    Task<PlatformModuleOperationEvidence> PurgeAsync(
        PlatformModuleScope scope, string idempotencyKey, CancellationToken ct);
}
```

Contract rules:

- The scope is always explicit. There is no ambient tenant scope and no
  global/default account or organization. An invalid scope fails before any
  hook runs.
- `ModuleName` must be one of the reviewed module names in
  `PlatformModuleNames` (`organization`, `workforce`, `projects`, `workflows`,
  `runs`, `artifacts`, `operations`, `databases`, `reporting`, `calendar`,
  `email`, `webhooks`). Duplicate registration fails closed.
- Each hook reports `PlatformModuleOperationEvidence` with module name,
  operation (`provision` or `purge`), scope, idempotency key, success flag,
  non-negative `RecordsProcessed` count, and optional failure code/message.
  The registry verifies the evidence matches the requested module, operation,
  scope and key; mismatched or negative evidence is treated as a failed
  `invalid_module_evidence` result.
- Hooks must be idempotent for a given operation, scope and idempotency key.
  The registry does not re-invoke a module whose evidence for that
  operation/scope/key already succeeded, and retries failed modules only.
  Failed modules are returned in `FailedModules` with their evidence; modules
  without a registered hook are listed in `PendingModules` and do not make the
  report fail by themselves.
- `PurgeAllAsync` and `ProvisionAllAsync` return a `PlatformModuleOperationReport`
  with per-module counts, failure evidence, failed module names, pending module
  names, the explicit scope/idempotency key used, and `Complete`. `Succeeded`
  is true when all registered hooks succeeded; `Complete` is true only when
  every reviewed module hook is registered and no hook failed. Deletion and
  export flows must fail closed unless `Complete` is true and must not issue a
  deletion certificate while any module hook is pending or failed.
- No hook receives an EF `DbContext`, a SQLite connection or a raw customer
  data store. The control-plane contract tests enforce EF-free contract types.

## 2. Object-storage contract

The object-storage port stores opaque bytes under an explicit tenant scope:

```csharp
public interface IObjectStorage
{
    Task<ObjectStorageObject> PutAsync(ObjectStoragePutRequest request,
        string idempotencyKey, CancellationToken ct);
    Task<ObjectStorageObject?> GetMetadataAsync(ObjectStorageScope scope,
        string relativeKey, CancellationToken ct);
    Task<ObjectStorageRead?> GetAsync(ObjectStorageScope scope,
        string relativeKey, CancellationToken ct);
    Task<bool> DeleteAsync(ObjectStorageScope scope,
        string relativeKey, CancellationToken ct);
}
```

Contract rules:

- `ObjectStorageScope` contains bounded account and organization IDs. The
  adapter builds the stored key as
  `tenants/{accountId}/{organizationId}/{relativeKey}`; the relative key is
  validated as forward-slash path segments with no leading slash, no
  backslash, no empty segments and no `.`/`..` traversal. Callers cannot write
  outside their tenant prefix.
- `ObjectStorageObject` returns the scope IDs, relative key, full key, byte
  size, SHA-256 digest, content type, retention class
  (`export`, `certificate`, `diagnostic`, `temporary`), creation time, optional
  expiry and metadata. Metadata is bounded and control-character free.
- `PutAsync` requires a bounded idempotency key. A retry with the same object
  key, idempotency key and content hash returns the existing object metadata.
  Reusing an idempotency key or object key with different content fails closed
  with `object_conflict`.
- `GetAsync`, `GetMetadataAsync` and `DeleteAsync` require the same explicit
  scope and validated relative key. `DeleteAsync` returns false when the
  object is already absent; deletion is idempotent.
- Retention class and expiry are part of the stored metadata. The control
  plane's `DataExportJob` and `DeletionJob` contracts reference object keys and
  SHA-256 evidence but do not embed a production storage adapter.

## 3. Consumer contract notes for #1355–#1358

- **`P1RAW-13` (#1355), organization export (`.sfexport` v1):** use
  `DataExportJob` states (`queued` → `running` → `ready`, or failed/cancelled/
  expired) and write the archive through `IObjectStorage.PutAsync` with an
  explicit `ObjectStorageScope(accountId, organizationId)`. Record the returned
  full object key, size and SHA-256 on the export job, then complete the job
  with `CompleteDataExportJobRequest`. Use retention class `export` and an
  expiry. Support-grant exports require an active organization-scoped grant
  and a platform operator actor. The export implementation must not read the
  control-plane database for customer data; it uses module-owned export
  hooks/contracts.
- **`P1RAW-14` (#1356), `DeletionJob` and module purge hooks:** drive the
  deletion state machine (`queued` → `running` → `verifying` → `succeeded`,
  or failed with retry to queued) and call each module's `PurgeAsync` through
  `PlatformModuleRegistry` with the explicit scope and a stable idempotency
  key. Collect per-module counts and failure evidence; retry only failed
  modules. Store the deletion certificate through `IObjectStorage.PutAsync`
  with retention class `certificate`, then complete with the certificate key
  and SHA-256. The deletion job must not report success without the
  certificate evidence and must not delete another tenant's data.
- **`P1RAW-15` (#1357), retention jobs (P0-RAW-2):** use `DeletionJob` kind
  `retention_purge` (or the job contract it spawns) with an explicit
  organization scope and scheduled time. Object expiry/retention follows the
  `ObjectStorageRetentionClass` stored with each object. Retention work must
  not reuse an export or certificate object key, and must preserve audit and
  lifecycle evidence according to the retention decision log.
- **`P1RAW-16` (#1358), hosted `ProjectBackup` and overwrite cleanup
  (P0-RAW-3):** store project backup archives through the object-storage
  contract using an explicit account/organization scope and scoped relative
  key (`projects/{projectId}/...`). Overwrite cleanup must delete only keys
  under that tenant prefix, use the idempotent `DeleteAsync` result as
  evidence, and never use the control-plane database or a shared `org_local`
  path for hosted project storage.

## 4. Boundary checks

- Control-plane tables are limited to control-plane entities; customer
  business tables remain module-owned. Boundary tests assert no `organizations`,
  `projects`, `runs`, `artifacts`, `org_local` or other customer tables in the
  platform model.
- `StoryForge.Platform` has no EF Core or customer-module references.
  `StoryForge.Platform.Data` references only `StoryForge.Data` and
  `StoryForge.Platform`; it never references a customer domain module.
- Module hooks, provisioning port, object storage and platform contracts do
  not leak EF or SQLite types.
- The self-hosted web host does not create or read `platform.db`; hosted
  startup refuses a directory with self-hosted `app.db`, `runs.db` or an
  `org_local` directory marker. The platform schema has no organization or
  `org_local` table, and the future hosted host composition must never seed
  the self-hosted shared `org_local` organization.
