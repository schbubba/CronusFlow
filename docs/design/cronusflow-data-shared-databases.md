# CronusFlow.Data shared database boundaries and Operations migration slices

> **Implementation update (issue #1287/#1288):** The migration slices and
> ledger described in this historical design gate are superseded by model-based
> schema initialization. Module databases have no EF Core migrations,
> `schema_migrations` or `__EFMigrationsHistory`; each stores schema version `1`
> in `storyforge_schema` and is created from the current EF Core model on an
> empty database. Existing schemas are validated and preserved when current and
> fail closed when incompatible. Raw SQLite `runs.db`, `app.db`, security and
> audit stores no longer add columns with `ALTER TABLE` or rebuild tables at
> runtime; fresh creation uses the current base schema and existing current
> tables validate required columns. One physical database still has one owner.

Status: **design gate decision for issue #1198**, following the
[CronusFlow.Data and EF Core adoption](cronusflow-data-ef-core.md) record
(#1186). Written on 2026-12-28 against `main` after #1192 and #1194.

This is a design and backlog-planning record only. It does not change
production persistence, schemas, APIs, migrations or backup formats, and it
does not activate any follow-up issue. Decisions here are limited to the
local-first, single-host SQLite design; they do not claim hosted, multi-host,
multi-tenant or PostgreSQL readiness.

Related documents: [target architecture](architecture.md),
[CronusFlow.Data and EF Core adoption](cronusflow-data-ef-core.md),
[install, upgrade and roll back](../install-and-upgrade.md),
[compatibility policy](../compatibility.md) and
[documentation index](../README.md).

## 1. Decisions at a glance

| Id | Area | Decision |
| --- | --- | --- |
| D-SHARED-1 | `runs.db` | **Keep raw SQLite unchanged for this roadmap.** Do not add an EF Core context or split the file now. Revisit only after a single module owner, migration ledger and project-backup plan are approved. |
| D-SHARED-2 | `app.db` | **Keep raw SQLite unchanged for this roadmap.** Security credentials and connection metadata stay in the existing locked stores; no EF context is added while two security-domain owners share one file. |
| D-SHARED-3 | `operations.db` | **Plan a future module-owned EF Core migration in bounded slices, with one final cutover.** No EF/raw dual writers and no partial production cutover while `OperationsStore` remains the writer. |
| D-SHARED-4 | Slice order | Schema/model baseline (#1201) -> core repositories (#1202) and rules/triggers/resources/integrations/outbox repositories (#1203) -> single production cutover and raw-writer retirement (#1204). |
| D-SHARED-5 | Ownership | One physical database file has one schema owner and one schema-version record owner. A context never creates or validates another module's tables or adds cross-module navigations. |
| D-SHARED-6 | Backup and restore | Full-instance backup keeps the existing file-level snapshot and restore validation. Module databases reuse `CronusFlowModuleSchemaDescriptor`, model-based schema validation, integrity validation and rollback-by-pre-change-backup; incompatible pre-production schemas fail closed. |

No new implementation issue is created for `runs.db` or `app.db` by this gate
because the decision is to keep them unchanged. The Operations slices are
**#1201, #1202, #1203 and #1204** (implemented; see the notes below).

## 2. Current evidence

### 2.1 `runs.db`

`runs.db` is a shared project, run, artifact, QA, upload and batch database.
Its current schema is created by idempotent `CREATE TABLE IF NOT EXISTS`
statements in the store constructors and validated against required columns;
stores never run `ALTER TABLE` or rebuild tables at runtime. Incompatible
pre-production tables fail closed until recreated.

| Owner / writer | Location | Tables or schema it owns |
| --- | --- | --- |
| `ProjectStore` and `ProjectStorage` | `dotnet/src/CronusFlow.Conductor/Projects/` | `projects`, `project_milestones`, `project_deliverable_targets`, `project_subresource_idempotency`; shared `project_uploads` schema helper. |
| `WorkflowRunStore` and partial files | `dotnet/src/CronusFlow.Conductor/Workflows/Runs/` | `runs`, `run_steps`, `run_events`, `run_leases`, `run_feedback`, `approvals`, `approval_rounds`, `run_artifacts`, `project_artifacts`, `project_artifact_edges`, `artifact_decisions`, `artifact_ratings`, `artifact_revisions`, `artifact_active_versions`, `diagnostic_occurrences`. |
| `QaStore` | `dotnet/src/CronusFlow.Conductor/Workflows/Runs/QaStore.cs` | `qa_reports`, `qa_judgments`, `qa_calibrations`, `qa_reviews`. |
| `ProjectUploadStore` | `dotnet/src/CronusFlow.App/Web/Uploads/` | `project_uploads` rows using the shared upload schema helper and file storage under `projects/`. |
| `BatchStore` | `dotnet/src/CronusFlow.App/Web/Batches/BatchStore.cs` | `batches`, `batch_runs`. |

Current tables are approximately 26 active tables after constructor migrations
(plus the intermediate `approvals_round` rebuild name used by the legacy
migration path). Project and run rows carry organization/project scope through
caller checks and nullable columns; there is no single repository-wide scope
guard or one file-wide concurrency convention. `WorkflowRunStore` has a
per-store gate and transactions for run/approval/workflow state, while
`ProjectStore` uses explicit immediate transactions for project changes. File
bytes for artifacts and uploads are written before or alongside row updates;
this file/row protocol is outside a database transaction.

`ProjectBackup` (format `storyforge-project` version 1) couples directly to the
shared file. It exports a fixed list of 13 tables (`projects`,
`project_milestones`, `project_deliverable_targets`, `runs`, `run_steps`,
`run_feedback`, `run_events`, `approvals`, `approval_rounds`, `run_artifacts`,
`project_artifacts`, `project_artifact_edges`, `project_uploads`) by
`ATTACH`-ing a small backup SQLite file and copying rows inside a transaction.
Restore creates the current schema through the existing store constructors,
refuses to adopt archive DDL, deletes existing project rows when overwriting,
and copies columns shared by the archive and target with `INSERT OR REPLACE`.
`diagnostic_occurrences` is intentionally excluded from project backups.
Project archives also carry project files, package snapshots and artifact
bytes. Full-instance backup snapshots `runs.db` and restore validates
organization references against other databases.

### 2.2 `app.db`

`app.db` is shared by security/RBAC and connection metadata. Neither store has a
version ledger; both use per-store gates, constructor-time table creation and
ad-hoc additive column checks.

| Owner / writer | Location | Tables |
| --- | --- | --- |
| `SecurityStore` | `dotnet/src/CronusFlow.App/Security/` | `users`, `owners`, `sessions`, `api_tokens`, `pairing_codes`, `user_preferences`, `user_logins`, `user_active_organizations`, `organizations`, `role_assignments`, `service_identities`, `service_identity_tokens`, `organization_invitations`, `organization_agents`, `organization_agent_revisions`, `oauth_authorization_codes`, `oauth_mcp_tokens`, `mcp_delegations`. |
| `ConnectionStore` | `dotnet/src/CronusFlow.App/Web/Connections/ConnectionStore.cs` | `service_connections`, `project_connection_grants`, `project_connection_defaults`. |

The security tables hold hashed credentials, session/token material, OAuth/MCP
records, organization membership and role assignments. Connection rows hold
opaque vault secret references only; no secret values are stored in rows.
Partial unique indexes include active role assignments, active organization
invitations and active project connection grants. Separate partial host backups
scrub host-owned backups and full-instance restore validates organization
references and restores credentials in disabled/unverified states.

### 2.3 `operations.db`

`operations.db` is a single-owner module database owned by
`CronusFlow.Operations` (`OperationsStore` and its partial files) and persisted
through `CronusFlow.Operations.Data` (`OperationsDbContext`). Its current schema
has **49 entity tables plus `storyforge_schema` (50 tables total)** and schema
version `1`; fresh initialization creates the whole model in one transaction,
and repeat initialization validates and preserves data without migration files
or migration-history tables.
Key behavior that a future EF migration must preserve includes:

- Strict organization scope and organization/project IDs on most entities;
  unique keys such as `(organization_id, outbox_id)`,
  `(organization_id, request_key)` and external event keys.
- Immutability and append triggers: published
  `operation_type_versions` and `record_type_versions`, recorded
  `work_item_decisions`, `business_events` immutability/append-only behavior
  (with controlled maintenance exception), and `rule_versions`
  immutability/append-only behavior.
- CHECK constraints for status sets, positive versions/attempt counts, outbox
  lease fields, source/actor kinds, JSON payloads and time-window bounds.
- Lease/outbox state machines in `operations_outbox`,
  `integration_action_outbox` and `operations_report_outbox` (claim owner,
  lease expiry, next-attempt time, retries, terminal states and idempotency
  keys), plus `operation_run_inbox` and `operation_run_states` observation
  cursors.
- Rule/time-trigger runtime state in `rules`, `rule_versions`, `triggers`,
  `rule_runs`, `rule_run_actions`, `rule_event_cursors` and `trigger_fires`,
  with automation identity designations and organization time zones.
- Resource/calendar conflict and reservation rules in `resource_types`,
  `resources`, `reservation_sets`, `reservations`, `calendars`,
  `commitment_risk_policies` and `commitment_breaches`.
- Integration metadata and vault-reference-only connections, inbound endpoint
  limits/rate limits/replay windows, inbound receipts and action exceptions.
- JSON columns, UTC timestamp text, sorted timeline/event ordering, saved-view
  definitions and retention/cleanup behavior.

`OperationsStore` was the sole production writer before #1204. After #1204 the
EF-backed compatibility facade in `CronusFlow.Operations.Data` is the single
writer, constructed at host startup, owner reset and operations routes/workers.
Full-instance backup snapshots `operations.db`; restore validates its integrity,
schema, migration history and organization references and leaves existing
operational state in place according to host rules. Existing Operations tests
cover domain, API, rules, time triggers, rule runs, outbox, integrations, audit,
backup and exit proofs.

## 3. `runs.db` decision

### Options compared

| Option | Advantages | Costs and risks |
| --- | --- | --- |
| **Keep raw SQLite (chosen)** | No data-layout or project-backup change; preserves atomic in-file run/approval/artifact transactions and current observers; zero migration risk for core project/run paths. | Leaves mixed persistence technology and no shared scope/concurrency conventions in this file; future EF coverage is deferred. |
| One context for the physical file with one owning module | A single migration history and one owner; strongest long-term consistency. | Requires moving or subordinating five writers across Conductor and App, rewriting 26 tables and raw SQL paths, replacing `ProjectBackup` `ATTACH` export/import and file/row orchestration, and adding explicit scopes to nullable legacy columns. Very high risk in one migration. |
| Split into project/run/artifact/batch files and contexts | Smaller bounded contexts and clearer ownership. | Breaks the existing project backup format and restore contract, changes data-directory layout and full-instance backup membership, and turns current in-file transactions and artifact/file protocols into cross-file workflows. Rejected for this roadmap. |

### Decision

Keep `runs.db`, `ProjectStore`, `WorkflowRunStore`, `QaStore`,
`ProjectUploadStore`, `BatchStore` and `ProjectBackup` on raw SQLite. Do not add
a `runs.db` `DbContext`, migration descriptor or EF repository slice in this
roadmap. The existing project backup format, full-instance backup snapshot,
lifecycle observers and file/row consistency rules stay unchanged.

### What would have to be true before revisiting

1. One owning module/context is selected for the whole physical file (or a
   separate approved split design changes the data layout and backup format).
2. `ProjectBackup` export/import and restore have an explicit plan that keeps
   format version 1 compatibility, archive table filtering, file bytes,
   overwrite semantics and cross-database organization/project checks.
3. A single migration ledger/baseline strategy replaces constructor-time
   additive checks without two schema owners, and nullable legacy scope columns
   are backfilled or explicitly governed before scoped writes are added.
4. Run leases/observers, immediate transactions, artifact graph writes, upload
   rows and diagnostics retention have parity tests against real files.

## 4. `app.db` decision

### Options compared

| Option | Advantages | Costs and risks |
| --- | --- | --- |
| **Keep raw SQLite (chosen)** | Preserves security-critical credential/session/token/OAuth code and connection-grant transactions with the least change; no new secret-handling path. | Leaves `SecurityStore`/`ConnectionStore` on hand-written SQL and deferred EF coverage. |
| One security context for the physical file | Single schema/history owner; explicit scopes and mapping conventions for RBAC data. | Requires resolving two current owners (`SecurityStore` and `ConnectionStore`), mapping 21 security/connection tables, migrating hashed credentials and OAuth/session state, and a dedicated security review; high blast radius for little immediate product value. |
| Move only `ConnectionStore` to a new file/context | Smaller bounded connection slice; keeps security identity store untouched. | Splits one physical `app.db` file, changes backup/restore membership and owner-reset behavior, and requires a data migration for existing connection rows and grants. Not justified now. |

### Decision

Keep `app.db`, `SecurityStore` and `ConnectionStore` on raw SQLite. Do not add an
`app.db` `DbContext` or EF migration slice in this roadmap. Preserve hashed
credential storage, session/token/OAuth record handling, vault-reference-only
connection rows, RBAC organization isolation, partial host backup scrubbing,
full-instance restore validation and owner-reset purge behavior.

### What would have to be true before revisiting

1. One owner is assigned for the physical file, or an approved split design
   defines a new file, migration and backup/restore plan.
2. A security review confirms credential hashing/salting, token/session
   expiry, OAuth/MCP state, connection secret references and restore-disabled
   semantics under the new context.
3. An explicit schema baseline/ledger and parity tests cover all 21 tables,
   partial unique indexes and organization boundaries.

## 5. `operations.db` decision and bounded slices

### Options compared

| Option | Advantages | Costs and risks |
| --- | --- | --- |
| Keep all of Operations raw | Lowest immediate risk. | Leaves the largest single-owner database and its 15-step migration writer outside the module-owned EF pattern; manual schema/mapping drift remains. |
| **Bounded preparation slices then one module cutover (chosen)** | Uses the existing single owner and ledger; lets schema parity and repositories mature against real files before changing production callers; keeps one final cutover and rollback boundary. | Large total effort; requires disciplined no-dual-writer rule and a complete final cutover. |
| Table-by-table production EF/raw coexistence | Smaller individual PRs. | Violates one migration owner/single-writer rule for the file and creates ambiguous schema ownership. Rejected. |

### Decision

Plan a future `CronusFlow.Operations.Data` migration using the reference
pattern, but **do not run EF and `OperationsStore` as production schema writers
at the same time**. The work is split into four dependency-ordered issues:

| Slice | Issue | Scope | Dependency | Exit gate |
| --- | --- | --- | --- | --- |
| 1 | **#1201** | Add `CronusFlow.Operations.Data` with explicit mappings for all 49 entity tables plus the ledger, the EF migration set representing v15, descriptor/legacy/current schema validation, reviewed raw-SQLite allowlist and real-file parity tests. No production host wiring or writer cutover. | #1192, #1198 | Build/locks/licence checks; 50-table schema parity, trigger/index/constraint parity, fresh/baseline/newer-history/backup-failure tests pass; `OperationsStore` remains sole production writer at this slice (superseded by #1204). |
| 2 | **#1202** | Add EF-free core repository/read-model contracts and `.Data` implementations for definitions, operations, records, links, timeline, parties, commitments, teams/queues/work items, dependencies, events and decisions. Test only; no production caller changes. | #1201 | Contract/scope/concurrency/cancellation/transaction tests; immutable and ordering semantics match `OperationsStore`; no production writer or API change. |
| 3 | **#1203** | Add repositories/read models and parity tests for business events, rules/versions/triggers, automation/rule runs, time triggers, calendars/risk, resources/reservations, integrations, saved views and all three outbox families plus run observation state. Test only. | #1201 | Outbox/lease claiming/retry, append/immutable triggers, integration vault-reference and retention/cleanup parity tests pass; no production writer or API change. |
| 4 | **#1204** | Single cutover: register descriptor/coordinator in host startup/reset and full-instance backup/restore, migrate callers to module contracts, retire raw `OperationsStore` writer and legacy migration writer, preserve purge/retention/diagnostics/audit and document rollback. | #1202, #1203 | Existing Operations/API/OpenAPI tests pass; fresh/baseline/upgrade/backup-failure/newer-history/restore/purge/owner-reset tests pass; architecture guards and documentation updated. |

**Implemented (#1201–#1204, updated by #1287/#1288):** `CronusFlow.Operations.Data` owns `OperationsDbContext`, explicit mappings for all 49 entity tables plus `storyforge_schema`, model-based schema initialization with provider extensions, `OperationsModuleDatabase` and model-based schema validation. There are no EF Core migration files, `schema_migrations` table or migration-history APIs. `CronusFlow.Operations` keeps EF-free contracts, read models and `IOperationsStore`; the synchronous `OperationsStore` compatibility facade lives in `.Data` and delegates to the area repositories after host migration. Host startup, owner reset and full-instance backup/restore use the descriptor/coordinator; old archives without `operations.db` restore an empty current schema; organization purge and owner reset remain in the facade/repositories; the raw SQLite writer and legacy migration writer are retired.

### Required parity and verification inventory for Operations

The completed parity tests cover:

- **Schema:** all 49 entity tables plus `storyforge_schema` (50 tables total, schema version `1`), every column,
  primary key, unique key, CHECK constraint, index, unique/partial index,
  trigger body and default. Fresh initialization from the current model is
  compared with the reviewed descriptor and validator expectations, including
  the `operation_links` shape and `rule_versions`, `business_events`, published
  type-version and recorded decision triggers.
- **Scoping and security:** organization/project denial for reads, inserts,
  updates, deletes and cross-organization purge; trusted host scopes only
  through the allowlisted source; no secret values, vault references, SQL
  parameters or row values in diagnostics/logs.
- **State machines:** `operations_outbox`, `integration_action_outbox` and
  `operations_report_outbox` claim/lease/retry/completion/unknown-failure
  paths; rule and time trigger claiming/completion; idempotency replay and
  conflict paths; inbound receipt deduplication; resource reservation conflict
  paths.
- **Lifecycle:** organization removal purge, owner reset, retention/cleanup,
  pre-migration backup failure abort, newer/unknown history refusal, restore
  integrity and restore into an empty current schema for archives without
  `operations.db`.
- **Behavior:** existing Operations domain/API/exit-proof tests, OpenAPI drift
  unchanged, audit behavior and background workers/reconciliation unchanged.
- **Documentation and supply chain:** migration/rollback note, lock files,
  licence/SBOM/notices, compatibility and design implementation notes.

### Schema initialization and rollback rules

Module schemas initialize only through `CronusFlowSchemaCoordinator` during
host startup/reset after the data-directory lock. Empty databases are created
from the current EF Core model and provider extensions inside a transaction;
existing databases validate `storyforge_schema`, provider, version and model
objects and are preserved without mutation. Older, newer, partial or
unrecognized pre-production schemas fail closed. Rollback across an incompatible
change is: stop the host, restore the pre-change backup with the older build,
then point `current` at the older build. `CronusFlow.Data` owns generic
coordination only; no domain entities enter it.

## 6. Shared rules preserved by this gate

- `audit.db`, its hash chain and triggers remain isolated; `rate-limits.db`,
  the runtime vault, file/blob storage, `inference.db` and external read-only
  SQL database adapters remain outside this work.
- Workflow YAML remains the source of truth for workflow definitions; no
  persistence migration changes workflow package behavior.
- Full-instance backup format version `1`, file-level snapshot membership,
  restore staging/validation and disabled/unverified restored state rules stay
  unchanged unless a future approved issue explicitly changes them.
- No cross-database transactions are introduced. Existing outbox, lifecycle
  observer, idempotency and reconciliation patterns remain the consistency
  mechanism.
- Artifact/document bytes stay in file storage; row changes and file writes
  keep their existing ordering protocol.
- Local-first single-host operation is the supported baseline; no hosted,
  multi-host, RLS or SaaS readiness is claimed.

## 7. Unresolved questions

| Id | Question | Decision point |
| --- | --- | --- |
| QS1 | Is there a product or performance need that justifies a future `runs.db` owner/context or file split? | Revisit only after a concrete requirement; requires a new design gate, not this roadmap. |
| QS2 | Does `app.db` need a separate connection-metadata file if connection ownership grows beyond the current small store? | Future security/connection design; current decision keeps it raw. |
| QS3 | Should the eventual Operations cutover keep a synchronous compatibility facade for a short window or migrate all callers directly to async contracts? | **Resolved in #1204:** callers depend on EF-free `IOperationsStore`; a single synchronous compatibility facade in `CronusFlow.Operations.Data` delegates to area repositories and is the only writer. |
| QS4 | How much Operations history/retention cleanup should run in the same cutover versus a separate cleanup issue? | **Resolved in #1204:** preserve existing retention, prune, purge and owner-reset behavior without adding new automatic deletion rules. |
| QS5 | Are PostgreSQL variants of any Operations migration needed? | Optional #1193 provider verification plus separate approval; SQLite remains default and no provider compatibility is claimed here. |

## 8. Follow-up issue map

Created by this gate and implemented in #1201–#1204:

- **#1201** — Add Operations EF Core schema model, baseline migration and parity
  harness (#1198 slice 1).
- **#1202** — Add Operations core aggregate repositories and read models
  (#1198 slice 2).
- **#1203** — Add Operations rules, triggers, resources, integrations and
  outbox repositories with parity tests (#1198 slice 3).
- **#1204** — Cut over `OperationsStore` to module-owned EF Core persistence and
  retire the raw writer (#1198 slice 4).

`runs.db` and `app.db` have no implementation issue from this gate because the
decision is to keep them unchanged; QS1/QS2 define the conditions for a future
gate.

The design gate itself stopped after recording these decisions and issues;
the follow-up implementation (#1201–#1204) then landed the Operations EF Core
persistence cutover described above.
