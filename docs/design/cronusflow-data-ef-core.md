# CronusFlow.Data and Entity Framework Core adoption

> **Implementation update (issue #1287/#1288):** CronusFlow is still in active
> development and has no production schema history to preserve. The EF Core
> migration files, snapshots, migration-history APIs and pre-migration backup
> machinery have been removed. `CronusFlow.Data` now initializes an empty
> module database transactionally from the current EF Core model and its
> provider schema extensions, and records `module_name`, `schema_version`,
> `provider` and `initialized_at` in `storyforge_schema`. Existing databases
> are validated against the model (tables, columns, primary and alternate keys,
> check constraints, foreign keys, indexes and triggers) and against the
> recorded version/provider; repeat initialization is idempotent and
> non-destructive, while older, newer, partial or unrecognized pre-production
> schemas fail closed without runtime DDL mutation. Raw SQLite host stores
> create current tables when absent and validate required columns instead of
> running `ALTER TABLE` upgrades. Provider-specific schema extensions remain
> behind module persistence abstractions, so future platform-, organization-,
> unit- or audit-scoped databases can use the same coordinator and descriptor
> model without moving module entities into shared projects. See
> [docs/compatibility.md](../compatibility.md) for the current compatibility
> contract.

Status: **proposed design record for issue #1186**. Written against `main` at
`4033e208` on 2026-12-28. This is an architecture and backlog-planning record
only. It does not implement `CronusFlow.Data`, add Entity Framework Core
packages, migrate a store or change behavior. Child issues #1188–#1198 are
created and inactive until this record is approved and each issue is explicitly
activated.

Labels used below:

- **Existing**: present in the repository now, with the source named.
- **Proposed**: part of this design, not built.
- **Decision**: the recommended design choice for review. Approval and
  implementation still require explicit action.

Related documents: [target architecture](architecture.md),
[deployment topologies](deployment-topologies.md),
[organization and RBAC](organization-rbac.md),
[workflow organization scoping](workflow-organization-scoping.md),
[security audit](security-audit.md),
[provider credentials](provider-credentials.md),
[read-only database connectivity](read-only-databases.md),
[dated source records](dated-source-records.md),
[compatibility policy](../compatibility.md),
[backlog index](../backlog/README.md), and
[documentation index](../README.md).

## 1. Summary

**Goal:** define a shared .NET persistence library, `CronusFlow.Data`, and a
consistent repository pattern so CronusFlow can adopt Entity Framework Core
(EF Core) module by module without weakening its local-first deployment,
organization/project boundaries, security, backup or workflow behavior.

A **repository pattern is a required architectural boundary**. Domain and
application consumers use module-owned repository and read-model contracts.
EF Core `DbContext` instances, entity configurations, migrations and repository
implementations stay in a module-owned data layer. No consumer receives
`IQueryable`, `DbSet`, a `DbContext` or a provider type.

**Primary constraints:**

- Keep the default SQLite local-first install working with no new service,
  account or paid dependency.
- Preserve module ownership, existing APIs, workflow execution behavior and
  YAML as the source of truth for workflow definitions.
- Do not couple domain models or repository contracts to EF Core or database
  providers.
- Preserve organization/project scoping, managed-vault secret rules, the
  isolated audit trail, retention, backup/restore and migration/rollback rules.
- Prefer incremental, reversible module migrations over a big-bang rewrite.
- Do not claim PostgreSQL, SQL Server or hosted readiness before implementation
  and provider-backed tests verify it.

**Key decisions at a glance:**

| Id | Decision |
| --- | --- |
| D1 | `CronusFlow.Data` is shared EF Core infrastructure only. It contains no domain entities, repository contracts, module `DbContext` instances or module migrations. |
| D2 | Each module owns its domain types and repository/read contracts. EF Core implementations live in a module-owned data project (`CronusFlow.<Module>.Data`), not in the domain module or a central data project. |
| D3 | Repositories are module-specific and aggregate-oriented. Do not add a generic `IRepository<T>` CRUD abstraction. Read models use explicit query contracts. |
| D4 | A scoped `DbContext` is the EF Core unit of work. Single-aggregate repository operations save atomically; multi-aggregate operations use a small module-owned transaction port. No global ambient unit of work and no transactions across module databases. |
| D5 | Organization and project scope is explicit on every migrated repository operation. Query filters and save interceptors are defense-in-depth. Trusted recovery/operator scope is allowlisted, never ambient. |
| D6 | SQLite is the only initial supported provider. PostgreSQL is an optional provider verified by a later issue; SQL Server stays a future, unverified option. Provider-specific migrations and behavior are validated separately. |
| D7 | One module `DbContext` owns one physical database. Start with the dedicated single-owner `databases.db`. Do not create a platform-wide `DbContext`; defer the legacy shared files `runs.db` and `app.db` to a dedicated boundary design gate. |
| D8 | Model-based schema initialization replaces both raw migration writers and EF Core migration files. An empty module database is created transactionally from the current EF Core model and provider extensions; `storyforge_schema` records the module schema version and provider. Repeat initialization validates and preserves data, and incompatible or unknown pre-production schemas fail closed without mutation. Rollback is restore the pre-change backup with the previous build. |
| D9 | Migrate one single-owner module at a time. Preserve tables, constraints, indexes, triggers, transactions, concurrency, leases, org scoping, retention, audit and backup behavior. Retire the old writer; never run dual writers. |
| D10 | `audit.db`, the runtime vault, file/blob storage and workflow YAML stay outside EF Core. The Python inference database, `rate-limits.db` and the external read-only database adapters are out of scope. |
| D11 | Host-owned connection configuration, bounded connection lifecycle and sanitized diagnostics live in `CronusFlow.Data`. Never put connection strings, credentials or sensitive EF logging in contracts or user configuration. |
| D12 | Database rows and file blobs keep their existing consistency protocol. EF Core persists metadata only; artifact and document bytes stay in file storage. Full-instance backup/restore discovers migrated databases through module descriptors. |
| D13 | Local-first single-host deployment remains the supported baseline. PostgreSQL verification is portability evidence only; multi-host/SaaS tenancy, shared-state coordination and RLS are not claimed. |
| D14 | Repository contract tests run against real temporary SQLite files, not `:memory:`. PostgreSQL tests are opt-in and skipped without an operator-supplied server. CPU-heavy persistence tests must not destabilize existing timing-sensitive tests. |
| D15 | Optional providers live in separate, explicitly selected packages or assemblies. The default local-first install does not require PostgreSQL or SQL Server, and SQL Server adoption needs a separate approval and licensing/demand gate. |

**Non-goals:** a generic CRUD framework, a platform-wide `DbContext`, moving
workflow YAML into a database, storing file blobs or secrets in EF entities,
migrating `audit.db`, changing external read-only database query paths, adding
a SQL console, or implementing a hosted multi-tenant deployment in this plan.
The existing [read-only database design](read-only-databases.md) explicitly
keeps ORM use as a non-goal for external databases. `CronusFlow.Data` is about
CronusFlow's own metadata stores only; the two features must not be conflated.

## 2. Existing evidence

Paths are relative to the repository root. The facts below come from the
current code on `main` at `4033e208`.

| Existing piece | What exists now | Planning impact |
| --- | --- | --- |
| Host data directory | `dotnet/src/CronusFlow.App/Web/WebCommand.cs` defaults to `data`, builds SQLite paths from the host data directory and opens stores. Internal connection strings are host-owned; API/YAML/package input cannot supply them. | Keep path and connection ownership in host composition. `CronusFlow.Data` accepts host-built options, not user connection strings. |
| Shared `runs.db` | `ProjectStore`, `WorkflowRunStore`, `QaStore`, `ProjectUploadStore` in `CronusFlow.Conductor` and `BatchStore` in `CronusFlow.App` share `runs.db`. It holds projects, runs, steps, events, approvals, artifact graph, uploads, batches, QA and dated-record tables. `ProjectBackup` exports/imports project-scoped tables plus files; `ProjectStore`/`ArtifactSchema` validate required columns and base schema objects without runtime `ALTER TABLE` upgrades. It has no migration-history table. | Do not assign independent EF contexts to pieces of the same file. Keep it unchanged until the shared-file boundary gate decides on one owner or a file split. |
| Shared `app.db` | `SecurityStore` (users, organizations, roles, memberships, invitations, sessions, tokens, pairing, service identities, agents, OAuth) and `ConnectionStore` (service connections, project grants/defaults) share `app.db`. It uses `_gate` locks, transactions and required-column validation, with no migration-history table. | Security-critical shared schema. Keep unchanged until a dedicated boundary/security design decides whether either store moves. Preserve hashed credentials and vault-reference-only columns. |
| Isolated audit database | `AuditStore` and `AuditTokenStore` use `audit.db` with WAL, append-only triggers, a SHA-256 hash chain, head checkpoint and retention anchor. `AuditBackup` verifies the chain before and after backup. | Do not model audit rows as mutable EF entities or let generic migrations bypass triggers. Keep `audit.db` outside EF Core in this roadmap. |
| Rate-limit database | `LoginLimiter` stores `limiter_state` in `rate-limits.db` with a small `CREATE TABLE IF NOT EXISTS` schema. | Not worth an EF context; leave unchanged. |
| Versioned single-owner modules | Each owns a separate file and a `storyforge_schema` version record (schema version `1`). Counts below are entity tables; the metadata table is separate: `CalendarStore` (`calendar.db`, 11 entity tables + metadata), `DatabasesStore` (`databases.db`, 4 entity tables + metadata), `EmailStore` (`email.db`, 12 entity tables + metadata), `OperationsStore` (`operations.db`, 49 entity tables + metadata, 50 tables total), `ReportingStore` (`reporting.db`, 14 entity tables + metadata) and `WebhookStore` (`webhooks.db`, 9 entity tables + metadata). Most use WAL, `busy_timeout=5000`, `deferred:false` transactions, model-based initialization and validation, CHECK constraints, partial indexes, triggers, leases/outboxes and organization-scoped APIs. | These were the incremental migration candidates. `Databases` was the reference module; Databases, Webhooks, Operations, Calendar, Email and Reporting are now implemented; runs.db and app.db stay raw. |
| Python inference store | `src/inference/storage/database.py` owns `inference.db` with `PRAGMA user_version = 3`; secrets live in the AES-256-GCM vault under `data/secrets/`. | Python/inference persistence is outside the .NET `CronusFlow.Data` library. Keep the vault and runtime database behavior separate. |
| File and blob storage | Artifact blobs, manifests, package snapshots, project files and organization documents live under the data directory (`ProjectStorage`, `OrganizationStorage`). Existing protocols stage/fsync/hash/rename files before committing rows; startup reconciliation handles mismatches. | EF Core changes metadata rows only. Keep file protocols and backup membership unchanged; do not store blobs in EF entities. |
| Configuration and secrets | Host settings live in `app.db`/`host-settings.json`; runtime managed keys live in the encrypted vault; user connection, calendar, webhook, email, Operations and read-only database secrets are vault-only references (`docs/design/provider-credentials.md`). `SecurityStore` stores hashes only; `ConnectionStore` stores `secret_ref`/public config only. | Preserve vault-only/fail-closed secret handling. No secrets in EF entities, migration files, connection strings exposed to users or diagnostics. |
| Organization/project scoping | `organization-rbac.md` makes the organization the tenant boundary; RBAC resolves resources and hides cross-organization access with 404. Projects have `organization_id` and owner; some legacy columns are nullable/backfilled (`ProjectStore`, `WorkflowRunStore`). Module stores use explicit `organizationId` checks, while shared `runs.db`/`app.db` rely more on host RBAC and callers. Background workers, CLI, MCP and restore paths bypass route middleware. | A repository layer must enforce explicit scope itself, not rely only on route checks or ambient state. Migrated tables must avoid nullable organization scope for new writes and fail closed on legacy gaps. |
| Migrations, backup and restore | `FullInstanceBackupService` snapshots 11 databases (`runs`, `app`, `operations`, `reporting`, `calendar`, `email`, `webhooks`, `databases`, `audit`, `inference`, `rate-limits`), copies the rest of the data directory, hashes/encrypts the archive and restores into an empty directory with validation. `HostBackupService` is a legacy partial backup. `ProjectBackup` is a project-scoped archive. Calendar/Email/Operations/Reporting/Webhooks/Databases have ordered module migrations; Email rejects newer/unknown schema versions, while several other stores silently skip unknown versions. | EF migrations must integrate with backup/restore membership, fail closed on newer history, back up before migration and preserve old-archive restore. The rollback path is backup plus previous build. |
| External read-only databases | `CronusFlow.Databases` owns `databases.db` metadata and optional SQLite/PostgreSQL/SQL Server query adapters. Its approved design lists ORM, write/DDL access and connecting to CronusFlow's own stores as non-goals. | Never route external customer queries through `CronusFlow.Data` or EF Linq/SQL. Do not change query adapters in the reference migration. |
| Build and supply chain | `dotnet/Directory.Build.props` pins `net8.0`, C# 12, nullable, warnings-as-errors, deterministic builds and locked restore (`RestoreLockedMode=true` in CI). Packages are pinned per project, with committed `packages.lock.json` files and `Microsoft.Data.Sqlite` 8.0.34 / `SQLitePCLRaw.bundle_e_sqlite3` 2.1.14. CI checks licence policy, SBOM, notices and vulnerable packages. | Adding EF Core needs compatible 8.0.x packages, lock-file refreshes, licence/SBOM/notice updates and a zero-warning build. No existing EF Core package or `DbContext` exists. |
| Architecture guards and tests | `ArchitectureBoundaryTests` guards module references and SQLite writer files. Existing persistence tests use real temp SQLite files, `SqliteConnection.ClearAllPools()` and temp-directory cleanup; migration/upgrade/backup/restore tests are extensive. Calendar timing tests are sensitive to parallel CPU load. | Add EF boundary guards deliberately and update SQLite-writer guards per migrated module. Reuse real-file test patterns and isolate heavy tests from timing-sensitive tests. |

### 2.1 Existing persistence-test and database-lifecycle coverage

| Area and existing test files | Current coverage | Gap for this design |
| --- | --- | --- |
| Shared files and Conductor projects (`ProjectStoreTests`, `LegacyArtifactSchemaTests`, `WorkflowDataMigrationTests`, `ProjectBackupDiagnosticsTests`) | Project store behavior, legacy artifact schema rebuilds/backfills, legacy data migration, project backup/restore diagnostics and additive schema checks. | No single `schema_migrations` ledger or EF migration history for `runs.db`/`app.db`; shared-file ownership and project-backup coupling need the #1198 gate. |
| Calendar (`CalendarStoreTests`, `CalendarStoreSyncTests`, `CalendarStoreSyncMaintenanceTests`, `CalendarStoreEventsMaintenanceTests`, `CalendarStoreBackupTests`) | Migrations v1–v3, idempotent reopen/upgrade, organization scope, sync/outbox/conflict behavior, maintenance and backup checks. | No repository contract suite, EF migration/baseline or provider tests; some Calendar tests are timing-sensitive under parallel load. |
| Databases (`DatabasesFoundationTests`, `DatabasesApiTests`, `DatabasesSqliteAdapterTests`, `DatabasesNetworkAdapterTests`, `DatabasesNetworkIntegrationTests`) | Schema v1, constraints/immutability triggers, organization scope, idempotency, API behavior, external adapter tests and opt-in local PostgreSQL/SQL Server adapter checks. | No EF Core/repository contract tests for `databases.db`; external read-only adapter coverage must stay separate. |
| Webhooks (`WebhooksDomainTests`, `WebhooksDeliveryTests`, `WebhooksInboundTests`, `WebhooksInboundHostTests`, `WebhooksApiTests`, `WebhooksEfCoreTests`) | Migrations v1–v3, delivery/inbound behavior, leases, idempotency, retention and organization scope; full-backup membership; EF migration/baseline, repository, concurrency and restore validation. | Host callers still use the synchronous `IWebhooksStore` facade; async repository callers, aggregate-split repository cleanup and genuine historical schema fixtures remain follow-up work. |
| Email (`EmailFoundationTests`, `EmailBackupLifecycleTests`, `EmailInboundTests`, `EmailWorkflowTests`, `EmailApiTests`, `EmailRbacTests`) | Migrations v1–v3, newer-schema rejection, connection/consent rules, draft/approval/outbox behavior, retention, backup/restore lifecycle and RBAC. | No repository contract/EF tests; restore validators assume direct SQLite inspection and must be kept equivalent. |
| Reporting (`ReportingStoreTests`, `ReportingStoreBackupTests`, `ReportingGenerationTests`, `ReportingPublicationTests`, `ReportingTriggerTests`) | Migrations v1–v5, draft/published immutability, generation/leases, publication, triggers, snapshots/cleanup and backup coverage. | No repository contract/EF migration tests; need parity for triggers, leases, snapshots and retention. |
| Operations (`OperationsFoundationTests`, `OperationsDomainTests`, `OperationsRuleRunsTests`, `OperationsTimeTriggersTests`, `OperationsRunOutboxTests`, `OperationsEventsTests`, `OperationsAuditTests`, `OperationsApiTests`, plus the Operations EF Core foundation and repository tests) | Migrations v1–v15, domain/store rules, rule runs, time triggers, outbox, events, audit and API coverage across the largest schema; EF Core schema/repository parity tests added in #1201–#1204. | EF-backed module landed; callers use EF-free contracts and the raw SQLite writer is retired. |
| Backup/restore and host lifecycle (`FullInstanceBackupTests`, `FullInstanceBackupApiTests`, `CalendarStoreBackupTests`, `EmailBackupLifecycleTests`, `ReportingStoreBackupTests`, `HostBackupServiceTests`, `ProjectBackupDiagnosticsTests`) | Full-instance encrypted round trip, tamper/traversal/audit-chain/reference validation, restore startup, partial host backup and project backup checks. | No EF migration-history/descriptor validation or backup registration tests for migrated databases; old archives missing a database need explicit coverage. |
| Boundaries and test isolation (`ArchitectureBoundaryTests`, `DatabasesNetworkAdapterTests`) | Module reference guards, SQLite-writer allowlists and a non-parallel collection for CPU-heavy network adapter tests. | No shared EF contract harness or EF boundary guards; new heavy persistence tests must avoid destabilizing timing-sensitive tests. |

## 3. Repository investigation findings and constraints

### 3.1 What must be preserved

1. **Local-first behavior and data ownership.** All state stays under one host
   data directory; the host owns paths and schema initialization. A default
   install still works offline without PostgreSQL, SQL Server or a paid service.
2. **Module boundaries.** A module that owns a store is its only writer.
   Other modules use host-mediated contracts, not direct database access or
   cross-module SQL. Cross-module references are logical IDs; there are no
   foreign keys across database files.
3. **Existing public behavior.** API routes, DTOs, OpenAPI, error codes,
   workflow execution, artifact graph semantics, project export/import and
   backup formats remain compatible during an internal persistence migration.
4. **Security invariants.** Organization/project authorization, soft-removed
   organization behavior, hashed credentials, vault-only secrets, audit chain
   isolation and no secret leakage into logs/backups/exports must not weaken.
5. **SQLite invariants.** WAL/busy-timeout/lock behavior, CHECK constraints,
   partial unique indexes, immutability/append triggers, foreign keys, JSON
   columns, outbox/lease state machines, idempotency and retention windows are
   behavior, not legacy decoration. EF migrations must preserve them explicitly
   and tests must prove parity.
6. **Schema upgrade and rollback rules.** Migrations are forward-only. A
   pre-migration backup is mandatory. Unknown newer schema history must not be
   silently used. Rollback across schema changes restores the pre-upgrade
   backup with the previous version. Fresh installs create the current schema
   through the same migration path; restore creates the current schema and
   validates data instead of trusting archive table definitions.
7. **File/row consistency.** Existing artifact/document protocols commit file
   bytes before the related row and reconcile on startup. Database transactions
   cannot include file writes atomically; keep orchestration in the owning
   module and do not move blobs into EF entities or hide file I/O inside a
   repository transaction.

### 3.2 Current gaps and risks to resolve in the design

- **Model-based schema initialization.** Legacy migration mechanisms were removed; module stores record schema version `1` in `storyforge_schema` and shared
  files use ad hoc additive checks without a version ledger. EF Core needs one
  migration history owner per migrated physical database. Multiple contexts
  must never independently migrate the same file.
- **Inconsistent newer-version handling.** Only Email rejects newer schema
  versions. The EF-backed path should fail closed on newer/unknown migration
  history so an older build cannot run against a newer schema.
- **Synchronous stores versus asynchronous repositories.** Most current store
  APIs are synchronous, while request handling and background workers are
  asynchronous. New repository contracts should be async with cancellation;
  migrate callers per module instead of wrapping synchronous calls in
  `Task.Run` or blocking threads. This is a module-local change, not a
  solution-wide rewrite.
- **Cross-store coupling in shared files.** `runs.db` integrates projects,
  runs, artifacts, uploads, batches and project backup; `app.db` integrates
  security and connections. Splitting or assigning ownership needs a dedicated
  decision before any EF migration touches them.
- **SQLite-specific query behavior.** EF Core LINQ and SQLite migrations do not
  automatically reproduce raw triggers, partial indexes, `COLLATE NOCASE`,
  JSON extraction or provider-specific DDL. Keep reviewed raw SQL migrations
  where required and test the resulting schema, not just LINQ queries.
- **Scoping relies on callers for some legacy paths.** Background workers,
  CLI, MCP, restore and purge paths do not pass through route middleware.
  Repository scope must be explicit and testable on every path.
- **Backup enumeration is manual.** New database files must be registered with
  full-instance backup, restore validation and internal-database denylists.
  The reference migration reuses `databases.db`, so it adds no new data file,
  but later splits or new modules must update these lists and tests.
- **Full-instance backup and vault keys.** The encrypted full-instance backup
  intentionally includes runtime vault files, while the vault key may live in
  the OS credential store rather than under the data directory. Restoring
  managed credentials on another machine/user needs an explicit key recovery
  policy; `CronusFlow.Data` must not silently change vault backup behavior.
- **Supply-chain and test load.** EF Core adds packages, lock-file entries and
  possibly CPU-heavy test setup. Follow the licence/SBOM policy and keep heavy
  tests from interfering with existing timing-sensitive tests.

## 4. Proposed architecture

### 4.1 Components and dependency direction

```text
dotnet/src/
  CronusFlow.Core/                  # shared contracts and primitives; no EF Core, no CronusFlow.Data
  CronusFlow.<Module>/              # owning module: domain records, services, repository/read contracts
  CronusFlow.<Module>.Data/         # module EF Core context, configurations, repositories, read queries, migrations
  CronusFlow.Data/                  # shared EF Core infrastructure only
  CronusFlow.App/                   # composition root, API, host lifecycle, backup orchestration
```

The dependency direction is:

```text
CronusFlow.App ----------------> CronusFlow.<Module> ---------> CronusFlow.Core
      |                                   ^
      |                                   |
      +--------------------> CronusFlow.<Module>.Data
                                      |
                                      v
                           CronusFlow.Data ---------> EF Core / SQLite provider
```

Rules for the direction:

- `CronusFlow.<Module>` (domain/application) and `CronusFlow.Core` never
  reference EF Core, a provider, `CronusFlow.Data` or `CronusFlow.<Module>.Data`.
- `CronusFlow.<Module>.Data` references its owning module and
  `CronusFlow.Data`. It owns that module's `DbContext`, entity configurations,
  migrations, repository implementations and read-query implementations.
- `CronusFlow.Data` has no project reference to any domain module and contains
  no domain entity types, repository contracts, module contexts or migrations.
- `CronusFlow.App` is the only composition root. It references modules and
  their `.Data` projects to register providers, contexts, repositories,
  scopes, transaction ports and migration descriptors. Endpoints and
  application services consume module contracts, not `DbContext`.
- A module `.Data` project is created only when that module is migrated. The
  first one is `CronusFlow.Databases.Data`; later migrations add the matching
  `.Data` project without duplicating entity definitions in `CronusFlow.Data`.
- Tests may reference `.Data` and `CronusFlow.Data` to run contract and
  migration tests. Production domain projects do not.

The module-owned `.Data` project layout is a deliberate tradeoff. Putting EF
Core directly in an existing module project would be fewer projects, but it
would make EF Core a transitive dependency of every consumer of the module's
contracts. Splitting one small data project per migrated module keeps the
contract boundary enforceable and keeps provider choice out of the domain.

#### `CronusFlow.Data` responsibilities

| Responsibility | Proposed content | Boundary |
| --- | --- | --- |
| EF Core integration conventions | Base module context type/utilities, explicit mapping conventions, value-converter helpers for UTC timestamps/JSON/strings, concurrency-token convention, query-tag helpers. | No module entity classes. Module `.Data` supplies configurations and model. |
| Provider registration and connection lifecycle | Host-owned options/descriptor, SQLite provider registration (phase 1), connection factory and per-operation scope, SQLite pragmas, pooling and disposal conventions. | No user-supplied connection strings and no default PostgreSQL/SQL Server packages. Optional providers live in separate, explicitly referenced assemblies. |
| Organization/project scope | Scope value/types, query-filter and save-interceptor helpers, trusted-scope validation and diagnostics hooks. | Module `.Data` maps its entities; no ambient or default scope; no silent bypass. |
| Transaction helper | Small transaction coordinator that runs a delegate in one EF transaction for a module's scoped context and commits/rolls back atomically. | No global unit of work, no cross-`DbContext` or cross-database transaction, no external calls inside the helper contract. |
| Migration coordination | Module migration descriptors, startup migration runner, legacy baseline validation, pre-migration module-database backup, unknown/newer-history refusal, restore/backup membership hooks. | No request-path migrations, no automatic down migrations, no vault/backup-policy change. |
| Diagnostics | EF logging/event hooks, sanitized query tags/metrics, slow-command reporting, migration/scope violation events integrated with existing host diagnostics. | Sensitive data logging and detailed errors disabled; no SQL parameters, row values, paths or secrets in logs. |
| Persistence test support | Only small production-justified, framework-agnostic helpers/interfaces if needed; no test framework, fixtures or contract suite. | The full test harness, fixtures and repository contract suite live in the test project (#1191). `CronusFlow.Data` has no xUnit/test-fixture dependency; optional providers skip without environment configuration. |

`CronusFlow.Data` does **not** own domain behavior, API DTOs, authorization
policies, repository interfaces, file/blob storage, secret resolution, audit
records, workflow YAML, the Python inference database or read-only external
database execution.

#### Proposed provider registration model

The host creates a provider descriptor from host-owned configuration (for the
initial local-first release, a SQLite data-directory path) and registers
`CronusFlow.Data` plus each migrated module's `.Data` extension. Module
`.Data` code never reads environment variables, CLI arguments or arbitrary
configuration files to find a database path. This keeps connection ownership
in the composition root and makes tests use explicit temp paths.

#### Minimal provider and module descriptor seams (illustrative)

The exact public types are finalized by #1188/#1190. The ownership boundary is:

```csharp
// CronusFlow.Data: host-owned provider options and module descriptor contract;
// no module types, no EF types in the descriptor signature.
public enum CronusFlowDataProvider { Sqlite }

public sealed record CronusFlowDataOptions(
    CronusFlowDataProvider Provider,
    string DataDirectory);

public interface ICronusFlowModuleDatabase
{
    string ModuleId { get; }
    string DatabaseName { get; }
    bool IncludeInFullInstanceBackup { get; }
    Task MigrateAsync(IServiceProvider services, CancellationToken cancellationToken);
    Task ValidateRestoredSchemaAsync(IServiceProvider services, CancellationToken cancellationToken);
}
```

`CronusFlow.<Module>.Data` implements the descriptor and registers its context,
repositories and migrations through a module DI extension. The host composition
root supplies the data directory/provider and invokes migration descriptors at
startup, after the data-directory lock and the backup gate. `CronusFlow.Data`
holds provider mechanics and the coordinator; module `.Data` holds the EF model
and migration implementation. For a future remote provider, host-owned options
carry a closed provider/configuration reference or secret resolver supplied by
the host, never a raw user-supplied connection string.

### 4.2 EF Core model and configuration conventions

- **Entities stay in the owning module.** Domain records/types and business
  rules remain in `CronusFlow.<Module>`. EF Core maps them or module-internal
  persistence entities through `IEntityTypeConfiguration<T>` in
  `CronusFlow.<Module>.Data`; domain types do not carry EF attributes,
  `DbContext` references or provider types.
- **Preserve existing schema shape during migration.** Table and column names,
  key shapes, check constraints, indexes, partial indexes, triggers and
  serialized formats stay compatible with existing `databases.db`/module data
  unless an issue explicitly migrates the schema. New EF tables use explicit
  snake_case names and explicit column names rather than provider defaults.
- **Preserve constraints and triggers.** Security- or integrity-critical
  checks stay in reviewed migration SQL (CHECK, partial unique index,
  immutability or append triggers, foreign keys where appropriate). The
  `DbContext` model validates normal use; it is not the only enforcement.
  `Database.EnsureCreated` is forbidden; all schema changes use migrations.
- **Explicit value conversions.** UTC timestamps, JSON columns, closed status
  strings and identifiers use explicit converters configured in the module
  `.Data` project. Preserve existing storage text/format during migration so
  old rows and backup/restore validation continue to work. Do not store secrets,
  credentials or provider connection details in any mapped property.
- **Concurrency is explicit.** Use the existing module concurrency field
  (`version`/`row_version` or an equivalent token) as an EF concurrency token
  where it exists. Map `DbUpdateConcurrencyException` to the module's existing
  conflict result/error code inside `.Data`; never leak EF exceptions to
  callers. Do not rely on provider-specific `rowversion` types in domain
  contracts.
- **No lazy loading or proxies.** Use explicit loading/projections. Avoid
  returning tracked navigation graphs from repositories. Enable cascade delete
  only where the owning aggregate and existing behavior require it; soft
  deletion and cross-module references stay explicit module rules.
- **Provider-specific SQL is isolated.** SQLite migrations that need triggers,
  partial indexes or table rebuilds use reviewed raw SQL in the SQLite
  migration. PostgreSQL/SQL Server migrations, when approved, have their own
  provider migration set and snapshots. Never assume one provider's migration
  SQL runs unchanged on another provider.
- **No automatic schema work in repositories.** Repositories and endpoints do
  not call `Migrate`, create tables or repair schemas. The host migration
  coordinator owns startup/restore migration through module descriptors.

### 4.3 Repository pattern conventions

The repository pattern is a deliberate boundary, not a generic data-access
wrapper. Module-specific contracts describe domain operations and explicit
read models. Shared infrastructure supplies mechanics without hiding EF Core
behind an indiscriminate CRUD interface.

#### Ownership and placement

| Piece | Placement | Dependency rule |
| --- | --- | --- |
| Aggregate/domain records and domain services | `CronusFlow.<Module>` | No EF Core, provider, `DbContext` or `IQueryable`. |
| Repository interfaces | `CronusFlow.<Module>` (for example `Contracts`/`Repositories`/`Queries`) | Use module types, explicit IDs, `CancellationToken` and module-owned filter/page types. No EF types. |
| Read-model contracts and DTOs | `CronusFlow.<Module>` | Return bounded projections/DTOs, never `IQueryable` or tracked entities. |
| EF Core repository/query implementations | `CronusFlow.<Module>.Data` | Reference the owning module and `CronusFlow.Data`; keep implementations internal where possible. |
| Transaction port (only if needed) | Module contracts; implementation in `.Data` | Small module-specific interface for multi-aggregate transactions; no generic shared unit-of-work surface. |
| DbContext, configurations, migrations | `CronusFlow.<Module>.Data` | Owned by the module; one context owns one physical database in migrated modules. |
| Composition and lifetime registration | `CronusFlow.App` + `.Data` extension | Host owns options/paths and provider selection; endpoints/services use module contracts. |

#### Interface and implementation rules

1. **Aggregate-oriented methods.** A repository exposes intention-revealing
   operations such as create/load/save/publish/archive for one aggregate or
   aggregate family. It must not expose a generic `IRepository<TEntity>` with
   `Add/Update/Delete/FindAll` that lets callers bypass invariants. Shared code
   may supply internal base mechanics, not a public generic CRUD API.
2. **Read models are separate.** Query-specific use cases use an explicit
   read-query interface and projection DTO with bounded page/filter inputs.
   They do not return entities for editing and never expose `IQueryable`,
   `DbSet`, `DbContext`, expression trees or EF exceptions.
3. **Async and cancellation.** New repository/read contracts use asynchronous
   methods and accept `CancellationToken`. Pass the token to EF Core async APIs
   and provider calls. Never use `Task.Run` or synchronous EF calls to wrap old
   callers; migrate callers in the owning module. Do not catch cancellation as
   a domain failure.
4. **Paging, filtering and ordering.** Use typed module filter/request objects,
   an explicit maximum page size and deterministic ordering. Use keyset or a
   documented bounded query for hot/large lists; do not add unbounded list
   methods. Read queries use `AsNoTracking` and project only needed columns.
   No dynamic LINQ string parsing or caller-supplied sort/property names.
5. **Concurrency and idempotency.** Preserve existing optimistic concurrency
   fields/ETags and idempotency rules in repositories/services. Conflicts map
   to module errors/codes. An idempotency record and its result are committed
   atomically with the operation they protect, as required by the module.
6. **Errors stay typed.** Map provider/EF exceptions inside `.Data` to existing
   module validation/conflict/not-found errors or a bounded data-layer error
   that does not expose SQL, paths, secrets or provider details.
7. **No secret or query logging.** Repositories do not log parameter values,
   row data, connection strings or secrets. Diagnostics use query tags and
   operation metadata only.

#### Illustrative contract and implementation shape

The following is an **illustrative proposed shape**, not an API to add in this
planning issue. It uses the `Databases` module to show placement; existing
record names can be adapted during #1192.

```csharp
// CronusFlow.Databases (contracts; no EF Core or CronusFlow.Data reference)
public interface ISavedQueryRepository
{
    Task<SavedQuery?> FindAsync(
        OrganizationId organizationId,
        SavedQueryId savedQueryId,
        CancellationToken cancellationToken);

    Task<SavedQueryVersion> AddDraftVersionAsync(
        OrganizationId organizationId,
        SavedQueryId savedQueryId,
        SavedQueryDraft draft,
        CancellationToken cancellationToken);

    Task PublishVersionAsync(
        OrganizationId organizationId,
        SavedQueryId savedQueryId,
        int version,
        CancellationToken cancellationToken);
}

public interface ISavedQueryReadQueries
{
    Task<PageResult<SavedQuerySummary>> ListAsync(
        OrganizationId organizationId,
        SavedQueryListFilter filter,
        PageRequest page,
        CancellationToken cancellationToken);
}

// Declared only because a use case spans more than one aggregate/repository.
public interface IDatabasesTransactionRunner
{
    Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken);
}
```

```csharp
// CronusFlow.Databases.Data (EF Core implementation)
internal sealed class SavedQueryRepository : ISavedQueryRepository
{
    private readonly DatabasesDbContext _context;

    public SavedQueryRepository(DatabasesDbContext context) => _context = context;

    public async Task<SavedQuery?> FindAsync(
        OrganizationId organizationId,
        SavedQueryId savedQueryId,
        CancellationToken cancellationToken)
    {
        var entity = await _context.SavedQueries
            .SingleOrDefaultAsync(
                query => query.OrganizationId == organizationId.Value
                    && query.SavedQueryId == savedQueryId.Value,
                cancellationToken);
        return entity is null ? null : MapToDomain(entity);
    }

    public async Task<SavedQueryVersion> AddDraftVersionAsync(
        OrganizationId organizationId,
        SavedQueryId savedQueryId,
        SavedQueryDraft draft,
        CancellationToken cancellationToken)
    {
        // Validate domain rules, add the new version to this aggregate and
        // commit one aggregate operation atomically.
        var entity = await _context.SavedQueries
            .Include(query => query.Versions)
            .SingleAsync(
                query => query.OrganizationId == organizationId.Value
                    && query.SavedQueryId == savedQueryId.Value,
                cancellationToken);
        var version = ApplyDraftVersion(entity, draft);
        await _context.SaveChangesAsync(cancellationToken);
        return MapToDomain(version);
    }

    // PublishVersionAsync follows the same aggregate boundary and maps
    // DbUpdateConcurrencyException to the module conflict result.
}

internal sealed class SavedQueryReadQueries : ISavedQueryReadQueries
{
    private readonly DatabasesDbContext _context;

    public SavedQueryReadQueries(DatabasesDbContext context) => _context = context;

    public Task<PageResult<SavedQuerySummary>> ListAsync(
        OrganizationId organizationId,
        SavedQueryListFilter filter,
        PageRequest page,
        CancellationToken cancellationToken)
    {
        var query = _context.SavedQueries
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId.Value);
        // Apply only typed, server-translated filter/page rules and project
        // to SavedQuerySummary; never return IQueryable or tracked entities.
        return ProjectPageAsync(query, filter, page, cancellationToken);
    }
}
```

#### Consumption and dependency-injection shape

Application services and endpoints consume module contracts, not EF Core. The
host composition root is the only place that registers `.Data`:

```csharp
// CronusFlow.Databases: an application service that consumes contracts
public sealed class SavedQueryService
{
    private readonly ISavedQueryRepository _queries;
    private readonly ISavedQueryReadQueries _reads;
    private readonly IDatabasesTransactionRunner _transactions;

    public SavedQueryService(
        ISavedQueryRepository queries,
        ISavedQueryReadQueries reads,
        IDatabasesTransactionRunner transactions)
    {
        _queries = queries;
        _reads = reads;
        _transactions = transactions;
    }

    public Task<PageResult<SavedQuerySummary>> ListAsync(
        OrganizationId organizationId,
        SavedQueryListFilter filter,
        PageRequest page,
        CancellationToken cancellationToken) =>
        _reads.ListAsync(organizationId, filter, page, cancellationToken);

    public Task PublishAsync(
        OrganizationId organizationId,
        SavedQueryId savedQueryId,
        int version,
        CancellationToken cancellationToken) =>
        _transactions.ExecuteAsync(async ct =>
        {
            await _queries.PublishVersionAsync(organizationId, savedQueryId, version, ct);
            return true;
        }, cancellationToken);
}
```

```csharp
// CronusFlow.App composition root (startup only; host-owned path)
var dataDirectory = options.DataDirectory;
services.AddCronusFlowData(new CronusFlowDataOptions(
    CronusFlowDataProvider.Sqlite,
    dataDirectory));
services.AddDatabasesData(Path.Combine(dataDirectory, "databases.db"));
services.AddScoped<SavedQueryService>();

// Request scope: resolve SavedQueryService. Background job scope:
using var scope = scopeFactory.CreateScope();
var service = scope.ServiceProvider.GetRequiredService<SavedQueryService>();
```

Endpoints or workers call a module application service or contract. They never
inject `DatabasesDbContext`, a repository implementation or `IQueryable`.
Hosted singletons create a scope per work unit and never hold a scoped service.

#### Transactions and unit of work

**Decision D4:** EF Core's scoped `DbContext` and change tracker provide the
unit-of-work mechanics. CronusFlow does **not** add a global ambient
`IUnitOfWork`, a shared generic `IRepository<T>` or a `TransactionScope`
abstraction across modules.

- A repository method that changes one aggregate calls `SaveChangesAsync` and
  commits that aggregate operation atomically. The module's concurrency and
  idempotency rules still apply.
- A use case that must change more than one aggregate/repository in the same
  module database uses a small module-owned transaction port such as
  `IDatabasesTransactionRunner`. The implementation starts one EF transaction
  on the scoped context, runs the delegate, and commits once or rolls back on
  any exception/cancellation. Repositories on the same scoped context
  participate; callers never see EF transaction or `DbContext` types.
- Do not hold a database transaction open across runtime HTTP calls, file
  writes or other external I/O. File/row protocols and outbox/lifecycle
  observers remain explicit application-service steps; post-commit effects run
  after commit and are retryable through existing outbox patterns.
- Do not span transactions across module contexts or database files. The
  existing cross-module consistency patterns (outbox, lifecycle observers,
  replay/reconciliation) stay in place.
- Scoped contexts are created per request or per background work unit. Hosted
  singleton services create an `IServiceScope` per job; a singleton never
  captures a scoped repository or `DbContext`.
- EF retry/execution strategy is not enabled blindly around caller-owned
  transactions. The module `.Data` project must define any retry behavior so it
  cannot duplicate non-idempotent writes or re-run side effects.

### 4.4 Module and domain ownership

**Decision D7:** one module `DbContext` owns the persistence model for one
physical database in a migrated module. A single platform-wide `DbContext` is
rejected. It would couple every module's model and migrations, make independent
review and rollback hard, create cross-module query/navigation shortcuts and
weaken organization/project and module boundaries.

| Store or area | Owning context / plan | Status in this roadmap |
| --- | --- | --- |
| `databases.db` | `CronusFlow.Databases.Data` (`DatabasesDbContext`) | First reference migration, #1192. External read-only adapters stay unchanged. |
| `webhooks.db` | `CronusFlow.Webhooks.Data` (`WebhooksDbContext`; contracts in `CronusFlow.Webhooks`) | Implemented in #1194: EF migration set beginning at `20261228000002_WebhooksInitialCreate` through `20261228000004_WebhooksInboundReceiptsTriggers`, v1–v3 legacy baseline adoption and upgrade, host startup/reset and backup/restore validation; raw SQLite writer retired. |
| `calendar.db` | `CronusFlow.Calendar.Data` (`CalendarDbContext`; contracts in `CronusFlow.Calendar`) | Implemented in #1195: 11 entity tables plus the ledger, EF migrations `20261228000021_CalendarCore` through `20261228000023_CalendarSyncState` matching legacy v1–v3, v1–v3 legacy baseline adoption/upgrade, host startup/reset and backup/restore validation; raw SQLite writer retired. |
| `email.db` | `CronusFlow.Email.Data` (`EmailDbContext`; contracts in `CronusFlow.Email`) | Implemented in #1196: 12 entity tables plus the ledger, EF migrations `20261228000031_EmailFoundation` through `20261228000033_EmailInboundIngestion` matching legacy v1–v3, v1–v3 legacy baseline adoption/upgrade, host startup/reset and backup/restore validation including restore-disabled connections; raw SQLite writer retired. |
| `reporting.db` | `CronusFlow.Reporting.Data` (`ReportingDbContext`; contracts in `CronusFlow.Reporting`) | Implemented in #1197: 14 entity tables plus the ledger, EF migrations `20261228000034_ReportingFoundation` through `20261228000038_ReportingTriggersAndCleanup` matching legacy v1–v5, v1–v5 legacy baseline adoption/upgrade, host startup/reset and backup/restore validation; raw SQLite writer retired. |
| `operations.db` | `CronusFlow.Operations.Data` (`OperationsDbContext`; contracts in `CronusFlow.Operations`) | Implemented in #1201–#1204: explicit mappings for 49 entity tables plus the ledger (50 tables total), EF migrations `20261228000006_OperationsFoundation` through `20261228000020_OperationsReportOutbox` matching legacy v1–v15, v1–v15 legacy baseline adoption/upgrade, host startup/reset and backup/restore validation; raw SQLite writer retired. |
| `runs.db` | Keep raw SQLite in this roadmap | Shared by Conductor projects/runs/QA/uploads and App batches, with project backup coupling. #1198 decision D-SHARED-1 keeps the file unchanged; revisit only with a single owner, ledger and project-backup plan in [shared database boundaries](cronusflow-data-shared-databases.md). |
| `app.db` | Keep raw SQLite in this roadmap | Shared by security/RBAC and connection metadata. #1198 decision D-SHARED-2 keeps both stores unchanged for security and ownership reasons; see [shared database boundaries](cronusflow-data-shared-databases.md). |
| `audit.db` | No EF Core context | Keep isolated hash-chain/append-only storage and triggers outside EF Core. |
| `rate-limits.db` | Existing `LoginLimiter` | Leave unchanged; too small and concurrency-specific for this roadmap. |
| `inference.db` and runtime vault | Python runtime | Outside the .NET solution and `CronusFlow.Data`. |

#### Cross-module interaction rules

- Modules do not share EF entities, configurations, `DbContext` instances or
  tables. Each module keeps its own domain types and repository contracts.
- Cross-module references remain logical IDs. No cross-module EF navigations or
  foreign keys are added, and a module `.Data` project never references another
  module's database.
- Interactions use the owning module's public contracts or host-mediated
  services. Reads for another module's views use named bounded read contracts,
  as existing dated-record/calendar and reporting providers already do.
- There is no atomic transaction across module databases. Existing outbox,
  lifecycle observer, idempotency and reconciliation patterns remain the
  consistency mechanism. An EF transaction port is strictly module-local.
- Migrated tables store explicit organization scope. Project-scoped writes
  also store/validate project scope against the owning project contract; a
  repository cannot accept a caller-supplied project ID without checking that
  it belongs to the active organization. Legacy nullable columns must be
  backfilled and constrained before EF maps them for new writes.

#### Legacy shared files

`runs.db` and `app.db` are not migrated in phase 1 for concrete reasons:
multiple stores write the same file with independent connections/locks and no
single migration-history ledger; `ProjectBackup` exports/imports a fixed table
list with project files; and `app.db` contains security-critical identity and
connection data. Running two contexts with independent EF migration histories
against one file would let one context modify/drop another context's schema and
make locks, backup and rollback ambiguous.

The design gate #1198 compares three options: keep the file/store on raw SQLite
longer, assign one explicit owning context per physical file, or split files by
bounded context. Until that decision is approved, no EF migration touches either
file. This is a deliberate “not all existing storage must be replaced” decision,
not an assumption that every store will move.

### 4.5 Provider strategy

**Decision D6/D15:** SQLite is the initial and only supported EF Core provider.
Repository contracts and `CronusFlow.Data` stay provider-neutral. PostgreSQL is
an optional later provider verified by #1193; SQL Server remains a future,
unverified option.

| Provider | Status | Package and placement | Verification gate | Claim |
| --- | --- | --- | --- | --- |
| SQLite | Initial supported provider for local-first story. | EF Core 8.0.x SQLite provider aligned to existing `Microsoft.Data.Sqlite` 8.0.34 / `SQLitePCLRaw.bundle_e_sqlite3` 2.1.14; referenced by `CronusFlow.Data` initially. | Always-on contract, migration, migration-parity, backup/restore and concurrency tests on real temp files. | Local-first supported after each module migration passes its gates. |
| PostgreSQL | Proposed optional remote/hosted provider. | Isolated optional provider assembly/project with Npgsql EF Core 8 package added by #1193; not a requirement of default SQLite install. | Opt-in local server/container tests with `CRONUSFLOW_TEST_POSTGRES_*`; provider-specific migrations and parity tests. | Portability evidence only; no hosted, multi-host or SaaS readiness claim. |
| SQL Server | Possible future provider. | No package or provider project in this roadmap. | None scheduled. Requires separate approval, licensing/demand decision and full provider tests. | Unverified and unsupported. |

Provider-specific rules:

- **SQLite.** Configure WAL, `busy_timeout=5000`, foreign keys and connection
  pooling consistently through host-owned options. Keep one writer per file and
  short per-operation contexts. SQLite's table-rebuild migration behavior and
  raw SQL requirements for partial indexes, triggers, `COLLATE NOCASE` and
  constraints must be tested for schema parity, not assumed from EF model
  annotations.
- **PostgreSQL.** Treat it as a separate provider, not a connection-string
  switch over SQLite migrations. Use provider-specific migration sets/snapshots,
  translate or replace SQLite-specific DDL, test triggers/constraints,
  case-insensitive names, JSON, timestamps, concurrency, cancellation and
  migration locking. Host-owned credentials/TLS and least-privilege runtime vs
  migration roles need a separate hosted-deployment decision; repository scope
  guards remain mandatory even if database RLS is added later.
- **SQL Server.** Do not claim compatibility from EF Core provider support
  alone. Future work must address customer licensing, schema/collation
  behavior, concurrency tokens, triggers, provider migrations, TLS and parity
  tests. It is not in the active backlog.
- **No provider types outside `.Data`.** Repository/domain contracts use BCL,
  module types and explicit IDs. Provider selection and connection details are
  host-owned and closed; no public API accepts arbitrary connection strings.
- **No external database scope creep.** The optional read-only PostgreSQL/SQL
  Server adapters for customer databases in `CronusFlow.Databases` remain a
  separate feature. `CronusFlow.Data` does not replace their SQL policy,
  adapters, read-only sessions or query runner.

### 4.6 Security and hosted-deployment considerations

#### Tenant and organization/project isolation

- The organization is the security tenant. Every migrated repository contract
  requires an explicit organization ID; project-scoped contracts also require
  and validate project ownership. No ambient/current-organization lookup and no
  default organization may authorize a repository call.
- **Defense-in-depth layers:** (1) explicit scope in contract signatures and
  application checks; (2) EF global query filters for scoped root entities;
  (3) a save interceptor rejecting missing/null/mismatched organization or
  project IDs in added, modified and deleted entities; (4) database constraints
  (non-null scope, CHECK/unique keys, and triggers where needed); (5) contract
  tests proving cross-tenant denial. Any one layer failing must fail closed.
- Soft-removed organizations stay hidden from normal reads and writes. Trusted
  system/operator scope for restore, purge, recovery and scoped background jobs
  is an allowlisted host-owned scope, not a request flag. Privileged operations
  keep their existing audit/diagnostic requirements and tests.
- `IgnoreQueryFilters`, raw SQL and scope overrides are banned outside a small
  reviewed allowlist in module `.Data` projects. Read models project only
  permitted fields and never return `IQueryable` or cross-module data.
- Hosted PostgreSQL RLS, separate databases/schemas per tenant or connection
  routing are future defense-in-depth options, not a substitute for repository
  guards and not part of this plan. Multi-host/SaaS isolation requires a new
  deployment/security design and tests before any claim.

#### Configuration, connection strings and credentials

- All internal connection paths/options are built by the host from its
  data-directory/provider configuration. They never appear in module contracts,
  workflow YAML, packages, project settings, API DTOs, logs, diagnostics or
  backups of configuration.
- Preserve the managed vault and `vault://` reference rules. EF entities may
  hold hashes or vault references only, never raw credentials, passwords,
  tokens or provider API keys. Do not add environment fallback paths.
- `CronusFlow.Data` disables EF sensitive-data logging and detailed errors by
  default. Query tags, operation names and sanitized timing/count diagnostics
  are allowed; SQL parameters, row values, paths and exception details with
  secrets are not.
- Connection pools are bounded and per-operation lifecycle is respected. Future
  remote providers must document TLS/credential rotation and least-privilege
  runtime/migration roles before hosted use. Local SQLite remains protected by
  file permissions and the single-host data-directory lock.

#### Auditability and retention

- `audit.db`, its append-only triggers, hash chain, head checkpoint and retention
  anchor stay isolated. `CronusFlow.Data` never maps or writes audit tables;
  migrations and repositories must not bypass the audit boundary. Existing
  audit categories/events and the audit contract stay compatible.
- Keep existing module retention and cleanup behavior (Webhooks/Email/Reporting/
  Calendar/audit maintenance and snapshot cleanup) unless a dedicated issue
  changes it. Repository migrations must not add EF cascade deletion across
  module boundaries or turn soft removal into hard deletion.
- Organization removal, owner reset and host purge behavior remain module-owned
  operations. Each migration keeps those paths and their backup/restore and
  audit tests; privileged purge stays behind the existing authorization.

#### Backup, restore and migration permissions

- Full-instance backup stays the encrypted archive built by
  `FullInstanceBackupService`: consistent SQLite snapshots of the 11 configured
  databases, integrity/audit checks, manifest hashes and restore into an empty
  directory. EF-hosted databases must be registered through the module schema
  descriptor so their snapshots, schema version/object validation and restore
  checks are included. The reference migration reuses the existing
  `databases.db`, so it adds no new file name to the backup list.
- Schema initialization runs only at host startup or restore under the
  single-host data-directory lock; request handlers/repositories have no DDL
  permission. An empty module database is created transactionally from the
  current model plus provider extensions; an existing database is validated
  against `storyforge_schema` and the model and fails closed when incompatible.
  Future PostgreSQL deployments require separate runtime and schema-owner roles
  and documented advisory locking before hosted use.
- Restore creates the current schema through model-based initialization when the
  database is absent, never from archive table definitions, and validates
  `storyforge_schema`, integrity, model objects and cross-database organization
  references for restored databases.
  Restored unverified connections/credentials/automations stay disabled or
  unverified under existing rules. An older archive missing a module database
  restores that module empty with the current schema.
- Partial `HostBackupService` stays a legacy partial backup (its existing
  databases/settings/projects only); encrypted full-instance backup membership
  and format version remain unchanged in this design unless a later approved
  change bumps them. Any new/split database file must update snapshot lists,
  restore validation, internal-database denylists and tests.
- The encrypted full-instance backup includes the runtime encrypted vault files,
  but a vault key held in the OS credential store is not in the archive. A
  cross-host/user credential restore policy remains an unresolved owner decision
  (Q1 below); `CronusFlow.Data` does not change vault backup behavior.

#### Hosted deployment boundary

This design keeps the current single-host, single-data-directory assumption.
The data-directory lock, SQLite backup API, file-based permits/pools and
outbox workers do not coordinate multiple host processes. PostgreSQL provider
support would not make CronusFlow multi-tenant SaaS by itself. A hosted
multi-instance design must separately cover shared-state leases, migration
locking, connection secret rotation, backup/restore, tenant isolation
(possibly RLS) and operational verification before any claim.

### 4.7 Migration strategy and phased roadmap

> **Superseded implementation note (#1287/#1288):** This section records the
> original phased migration plan. The implemented strategy is model-based
> schema initialization: no EF Core migration files or migration-history tables
> remain. Empty databases are created transactionally from the current model;
> existing current databases are validated and preserved, and incompatible
> pre-production schemas fail closed without runtime schema mutation. The
> phased cutover principles below remain useful history for module boundaries
> and backup/restore ownership.

#### Principles

1. **Incremental, single-owner modules first.** Migrate one dedicated module
   database at a time. Do not start with `runs.db`, `app.db`, `operations.db` or a
   platform-wide rewrite.
2. **One database, one schema owner.** A module physical database has one
   module `DbContext` and one `storyforge_schema` version record. Never let a raw
   writer and EF initialization both own schema changes, and never let two
   contexts initialize the same file.
3. **Preserve behavior and schema parity.** Tables, keys, constraints, partial
   indexes, triggers, status machines, leases/outboxes, concurrency, organization
   scoping, retention, audit and backup/restore behavior must match existing
   tests. New EF features must not quietly become product behavior changes.
4. **Current schema, fail closed.** Empty databases are created transactionally
   from the current model and provider extensions. Existing databases are
   validated and preserved when current; incompatible pre-production schemas
   fail closed without mutation. Rollback is restoring the pre-change backup
   with the previous build.
5. **Public behavior stays compatible.** Internal persistence replacement must
   not change routes, DTOs, error codes, workflow execution or OpenAPI. Any
   intentional contract change needs its own approval and compatibility note.
6. **Retire the old path cleanly.** Once a module is cut over, remove or retire
   the old raw SQLite writer. Do not leave two write paths for convenience.
7. **Each module is a separate review and deployment gate.** Do not bundle
   unrelated modules just to reduce PR count. Related foundation issues may be
   sequenced tightly, but each retains its own acceptance criteria and tests.

#### First reference module: `CronusFlow.Databases` (#1192)

`CronusFlow.Databases` is the recommended first EF Core and repository
reference implementation:

- It has a dedicated `databases.db` file, four entity tables plus its migration
  ledger and a single versioned migration (`v1`), so baseline and parity work
  is bounded.
- It already exercises organization scoping, strict CHECK constraints, partial
  unique indexes, published/archived immutability triggers, optimistic row
  versions, request idempotency, soft deletion and vault-reference-only rules.
- It has existing foundation/API/backup tests and a clear boundary: external
  read-only database adapters and the query runner must remain untouched.
- Its code is recent and small enough to be a clear example of contracts in the
  module, implementation/migrations in `CronusFlow.Databases.Data`, and host
  composition only.

Alternatives considered:

| Alternative first module | Why not first |
| --- | --- |
| Calendar | 11 entity tables with recurrence, sync bindings/conflicts/outbox, strict timing tests and more migration history (v1–v3). Implemented after the reference pattern in #1195. |
| Email | 12 entity tables with approvals, outbox, inbound processing, retention and dedicated restore validators. Implemented in #1196. |
| Webhooks | 9 entity tables with leases/outbox and delivery history. Implemented as the second module (#1194). |
| Reporting | 14 entity tables plus `storyforge_schema`, current model-based schema initialization, immutable versioning and job leases. Implemented in #1197. |
| Operations | 49 entity tables plus `storyforge_schema`; current model-based schema initialization and validation implemented through #1201–#1204 slices and cutover. |
| Shared `runs.db` or `app.db` | Multiple writers and project/backup coupling; requires boundary design first. |
| A new greenfield module | Not representative of existing schema constraints, backup/restore and migration behavior, and adds product scope. |

#### Implemented reference pattern (#1188–#1194)

The foundation and the first migrated modules now follow this record. Decisions for the shared files and Operations slices are recorded in
[shared database boundaries](cronusflow-data-shared-databases.md) (#1198).

- `CronusFlow.Data` owns provider options, fail-closed organization/project
  scope guards (`DataScope` and trusted host scopes), diagnostics, raw-SQLite/
  EF bypass guardrails, model-based schema descriptors and coordinator,
  SQLite schema validation and restore validation. There are no EF Core
  migration files, `__EFMigrationsHistory` or `schema_migrations` tables. An
  empty module database is created transactionally from the current model plus
  provider extensions; an existing database is validated and preserved, and an
  incompatible or different-version schema fails closed without mutation. It
  references no domain module and maps no domain entities.
- `CronusFlow.Databases` keeps entity contracts and rules with no EF Core or
  `CronusFlow.Data` reference; `IDatabasesStore` preserves the existing
  synchronous compatibility surface and exposes async repositories, read models
  and `IDatabasesTransactionRunner`. During #1192 existing host callers use the
  synchronous facade, which resolves a fresh context per operation and calls
  the async repositories; later module migrations should migrate callers to
  async contracts directly instead of copying this compatibility facade.
- `CronusFlow.Databases.Data` owns `DatabasesDbContext`, explicit entity
  mappings, repositories, read queries, transaction runner, model-based schema
  configuration and the EF-backed `DatabasesStore`. Raw SQLite/ADO is limited to
  the reviewed allowlist: connection factory, diagnostics, coordinator state and
  restore validation in `CronusFlow.Data`; schema compatibility validation in
  `DatabasesModuleDatabase`/`DatabasesSchemaObjects`; and rollback-only trigger
  restoration in `DatabasesRollbackOperations`. Repository, read-model and
  transaction paths use EF Core only, and the architecture test enforces the
  allowlist and EF bypass-token ban.
- Host startup and reset call `EnsureDatabasesInitializedAsync`; full-instance
  backups include `databases.db` through the module descriptor, validate its
  schema compatibility and integrity, and restore validates the schema before
  the current schema is ensured. Old archives without `databases.db` restore an
  empty current schema.

- `CronusFlow.Operations` keeps operations records, validation, link rules and EF-free repository/read contracts; `CronusFlow.Operations.Data` owns `OperationsDbContext`, explicit mappings for all 49 entity tables plus `storyforge_schema`, area repositories, `OperationsModuleDatabase`, model-based schema initialization/validation and the EF-backed `OperationsStore` compatibility facade. Raw SQLite is limited to the reviewed allowlist (connection/coordinator infrastructure plus `OperationsModuleDatabase`/`OperationsSchemaObjects` validation). Host startup/reset call `EnsureOperationsInitializedAsync`; full-instance backup/restore validate `operations.db` compatibility and schema, and old archives without `operations.db` restore an empty current schema. Organization purge and owner reset use the EF repositories; the old raw SQLite writers are retired.
- `CronusFlow.Webhooks` keeps webhook records, validation and EF-free repository/read contracts; `CronusFlow.Webhooks.Data` owns `WebhooksDbContext`, explicit mappings for all nine entity tables plus `storyforge_schema`, `WebhooksRepository`/transaction runner, model-based schema validation and the EF-backed `WebhookStore` compatibility facade. Raw SQLite is limited to the reviewed allowlist (connection/coordinator infrastructure plus `WebhooksModuleDatabase`/`WebhooksSchemaObjects` validation and any reviewed rollback helper). Host startup/reset call `EnsureWebhooksInitializedAsync`; full-instance backup/restore validate `webhooks.db` compatibility and schema, and old archives without `webhooks.db` restore an empty current schema. The old raw SQLite writers are retired.
- `CronusFlow.Calendar` keeps calendar records, validation, recurrence/retention rules and EF-free repository/read contracts; `CronusFlow.Calendar.Data` owns `CalendarDbContext`, explicit mappings for all 11 entity tables plus `storyforge_schema`, repositories, transaction runner, model-based schema validation and the EF-backed `CalendarStore` facade. Raw SQLite is limited to the reviewed allowlist (`CalendarModuleDatabase`/`CalendarSchemaObjects`). Host startup/reset call `EnsureCalendarInitializedAsync`; full-instance backup/restore validate `calendar.db` compatibility and schema; organization purge and owner reset use EF repositories. The old raw SQLite writers are retired.
- `CronusFlow.Email` keeps email records, validation and EF-free repository/read contracts; `CronusFlow.Email.Data` owns `EmailDbContext`, explicit mappings for all 12 entity tables plus `storyforge_schema`, repositories, transaction runner, model-based schema validation and the EF-backed `EmailStore` facade. Raw SQLite is limited to the reviewed allowlist (`EmailModuleDatabase`/`EmailSchemaObjects`). Host startup/reset call `EnsureEmailInitializedAsync`; full-instance backup/restore validate `email.db` compatibility and schema, and restore still disables restored connections; organization purge and owner reset use EF repositories. The old raw SQLite writers are retired.
- `CronusFlow.Reporting` keeps reporting records, validation and EF-free repository/read contracts; `CronusFlow.Reporting.Data` owns `ReportingDbContext`, explicit mappings for all 14 entity tables plus `storyforge_schema`, repositories, transaction runner, model-based schema validation and the EF-backed `ReportingStore` facade. Raw SQLite is limited to the reviewed allowlist (`ReportingModuleDatabase`/`ReportingSchemaObjects`). Host startup, CLI cleanup, owner reset and full-instance backup/restore use `EnsureReportingInitializedAsync`/the shared coordinator; old archives without `reporting.db` restore an empty current schema. The old raw SQLite writers are retired.

Example repository shape (module contract, implementation internal):

```csharp
// CronusFlow.Databases.Data (implementation; repositories always set an explicit scope)
internal sealed class DatabasesRepository
{
    private readonly DatabasesDbContext _context;

    public async Task<DatabaseConnectionRecord?> GetAsync(
        string organizationId, string connectionId, CancellationToken cancellationToken)
    {
        var org = DatabaseStoreRules.RequireOrganization(organizationId);
        var id = DatabaseStoreRules.RequireSafeId(connectionId, "connectionId");
        _context.UseScope(DataScope.ForOrganization(org));
        var entity = await _context.Connections.AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == org && item.ConnectionId == id,
                cancellationToken)
            .ConfigureAwait(false);
        return entity?.ToRecord();
    }
}
```

Schema and rollback note: initialize schemas only through the model-based
`CronusFlowSchemaCoordinator`; it validates version, provider and the current
schema, fails closed on newer/unknown/incompatible schemas without mutation,
and never alters an existing database. Rolling back across a schema change
requires stopping the host, restoring the pre-upgrade backup with the older
build, and then pointing `current` at that build. Do not edit
`storyforge_schema` by hand.

#### Roadmap and dependency order

| Phase | Issue | Scope | Depends on | Gate to exit phase |
| --- | --- | --- | --- | --- |
| 0 | #1186 | This design record and inactive backlog. | None | Independent review and explicit approval. |
| 1 | #1188 | Shared `CronusFlow.Data` foundation and dependency guardrails. | #1186 approval | Build/lock/licence/SBOM/boundary tests pass; no module migrated. |
| 1 | #1189 | Fail-closed organization/project scope guards. | #1188 | Cross-org/project denial tests and trusted-scope allowlist pass. |
| 1 | #1190 | Migration coordinator, pre-migration backup and compatibility gates. | #1188 | Fresh/baseline/upgrade/backup-failure/newer-history/restore tests pass. |
| 1 | #1191 | Persistence test harness and repository contract test suite. | #1188–#1190 | Real-file SQLite contract/migration tests pass; optional PG seam skips cleanly. |
| 2 | #1192 | Reference migration of `databases.db` to `CronusFlow.Databases.Data` and repository contracts. | #1189–#1191 | Full parity, contract, backup/restore/purge, trigger/constraint, API and OpenAPI tests pass; old writer retired. |
| 3 | #1193 | Optional PostgreSQL provider verification. | #1188, #1190–#1192 | Opt-in PostgreSQL tests pass or limitations are recorded; SQLite remains default; no hosted claim. |
| 4 | #1194 | Webhooks module migration (`webhooks.db`). | #1192 | **Completed:** contract, parity, outbox/lease, retention, backup/restore/purge tests pass; raw SQLite writer retired. |
| 4 | #1195 | Calendar module migration (`calendar.db`). | #1192 | **Completed:** contract, parity, sync/outbox, retention, backup/restore, host/reset and architecture guards pass; raw SQLite writer retired. |
| 4 | #1196 | Email module migration (`email.db`). | #1192 | **Completed:** contract, parity, approvals/outbox, retention, restore validation, backup/purge and architecture guards pass; raw SQLite writer retired. |
| 4 | #1197 | Reporting module migration (`reporting.db`). | #1192 | **Completed:** contract, parity, immutability, leases, snapshots/retention, backup/restore and architecture guards pass; raw SQLite writer retired. |
| 5 | #1198 | Design gate for shared `runs.db`/`app.db` and Operations migration slices. | #1192, #1194 | **Completed:** decisions and follow-up issues #1201-#1204 are recorded in [shared database boundaries](cronusflow-data-shared-databases.md); no production change in the gate. |
| 5 | #1201–#1204 | Operations module EF Core schema, core/rules/resources/integrations/outbox repositories and persistence cutover (`operations.db`). | #1192, #1194, #1198 | **Completed:** 50-table schema parity, area repository parity, host startup/reset, backup/restore, purge/owner reset, API/OpenAPI compatibility and architecture guards pass; raw SQLite writer retired. |

Recommended sequencing within phase 4 is #1194, #1195, #1196, #1197 to gain outbox,
calendar, retention/restore and large-module experience in that order. The
issues have no hard dependency on each other because each owns a separate file;
they may be batched only when changes to shared `CronusFlow.Data` remain
reviewable and all individual gates still pass. #1193 is optional and does not
block SQLite module migrations.

#### #1193 optional PostgreSQL provider evidence (2026-12-30)

`CronusFlow.Data` now exposes the host-owned `ICronusFlowDbContextProvider` seam
and `CronusFlowDbContextOptions.Apply` overload without adding a provider
dependency. The optional `CronusFlow.Data.PostgreSql` assembly owns the Npgsql
EF Core 8.0.11 provider, redacting connection options, advisory-lock migration
runner and diagnostics-safe configuration. `CronusFlow.Databases.Data.PostgreSql`
owns the separate PostgreSQL migration assembly, translated schema constraints,
partial case-insensitive indexes and PL/pgSQL triggers/functions for the
reference `databases.db` model; SQLite remains the only host-wired provider.
The shared `DatabasesRollbackOperations` helper selects PostgreSQL trigger
statements only when the context provider is Npgsql.

The opt-in `PostgresFact` tests use `CRONUSFLOW_TEST_POSTGRES_HOST`, `_PORT`,
`_DATABASE`, `_USERNAME`, `_PASSWORD` and optional `_TLS=require`, create and
drop an isolated schema per test, and skip cleanly without those variables.
No local PostgreSQL server was supplied in this verification environment, so
those tests were skipped and PostgreSQL compatibility is not claimed as verified.
The resolved test dependency graph contains Npgsql 10.0.4 from the read-only
adapter alongside the EF provider 8.0.11; live verification must confirm that
combination before any hosted or production use. Only fresh install, rerun and
unknown-history checks are encoded for the current single PostgreSQL migration;
a future second migration must add the upgrade test. SQLite pre-migration file
backups, file startup locks and restore integrity validation remain SQLite-only;
PostgreSQL uses a session advisory lock and documented runtime/migration roles,
TLS expectations and single-host limits in `dotnet/README.md`. No SQL Server
provider, RLS, multi-host coordination or hosted/SaaS claim is added.

Phase 5 implementation issues for `operations.db` were created by #1198 as
#1201-#1204 and completed with the module-owned EF Core cutover. #1198 decided
to keep `runs.db` and `app.db` raw SQLite for this roadmap and to use bounded
preparation slices plus one final cutover for Operations; see
[shared database boundaries](cronusflow-data-shared-databases.md).
SQL Server, multi-host hosting, Python inference persistence and changes to
audit storage are not scheduled by this roadmap.

#### Fresh install, upgrade, baseline and rollback

| Situation | Required behavior |
| --- | --- |
| Fresh install | Empty data directory; host startup creates each module's current schema from the EF Core model in a transaction, records schema version `1` in `storyforge_schema`, and keeps setup/owner bootstrap, file layout and health checks unchanged. |
| Existing current database | Validate `storyforge_schema`, provider, schema version and all model objects (tables, columns, keys, checks, foreign keys, indexes and triggers). Repeat initialization does not mutate the database or data and succeeds when current. |
| Older, newer or partial pre-production database | Fail closed before serving requests; do not apply `ALTER TABLE`, rebuild tables or record migration history. Recreate the pre-production database or restore a compatible backup with the matching build. Incompatible schemas are never silently operated against. |
| Restore | Restore validates the archive, integrity, `storyforge_schema`, model objects and cross-database references; restored module data must satisfy current compatibility rules. Old archives missing a module database restore it empty with the current schema created from the model. Unverified connections/credentials/automations stay disabled/unverified. |
| Rollback across a schema change | Stop the host, restore the pre-upgrade backup, then run the previous build. Do not add automatic down migrations or destructive reset. The pre-upgrade backup and migration/rollback note are release requirements. |

#### What stays unchanged in this roadmap

- Existing public APIs, DTOs, OpenAPI, workflow behavior and YAML workflow
  source-of-truth rules.
- External read-only SQLite/PostgreSQL/SQL Server query adapters, SQL policy,
  query runner, workflow step and saved-query reporting providers. ORM remains a
  non-goal for external customer databases.
- `audit.db`, its triggers/hash chain and audit contract; `rate-limits.db` and
  `LoginLimiter`; the Python inference service, `inference.db` and the managed
  vault format/storage.
- Artifact/document/blob files, package snapshots, manifests and file/row
  consistency protocols.
- `runs.db` and `app.db` implementation until their design gate
  and approved child issues; all existing stores remain active until their own
  migration issue retires them.
- Partial `HostBackupService` behavior and encrypted full-instance backup format
  version `1`, except required module/migration descriptor registration.
- Local-first default install and single-host, single-data-directory
  assumptions.

#### Verification gates for every module migration

A module migration is not complete until all of these are reviewed and tested:

1. **Boundary gate:** module contracts contain no EF Core/provider/`DbContext`/
   `IQueryable` types; `.Data` owns context/configurations/migrations; host
   composition registers it; architecture boundary tests are updated
   deliberately.
2. **Migration gate:** fresh install, legacy baseline, data-preserving upgrade,
   idempotent re-run, backup-failure abort, unknown/newer-history refusal and
   pre-migration backup behavior pass using the shared coordinator.
3. **Schema parity gate:** all existing tables, keys, CHECK constraints, unique/
   partial indexes, triggers, foreign keys/file boundaries, JSON serialization,
   timestamps and defaults are verified against the legacy schema.
4. **Repository/security gate:** real-file contract tests prove aggregate
   writes, read models, paging/filtering, cancellation, concurrency conflict
   mapping, transaction commit/rollback, organization/project denial and no
   secret/parameter logging.
5. **Lifecycle gate:** module retention/cleanup, soft deletion, organization
   removal purge, owner reset, full-instance backup/restore, restore validation
   and disabled/unverified state rules pass. Restored rows are not trusted more
   than existing rules allow.
6. **Behavior/API gate:** existing module/API tests pass unchanged; `OpenAPI
   drift` shows no unintended change; route/RBAC/audit behavior stays compatible;
   any intentional change is explicitly approved and documented.
7. **Dependency gate:** lock files, licence scan, SBOM, notices and vulnerability
   audit pass for exact added packages; no unapproved proprietary dependency.
8. **Stability gate:** relevant tests (including timing-sensitive Calendar/UI
   checks where applicable) stay stable; CPU-heavy tests are isolated as needed;
   no test is weakened or skipped to hide a failure.
9. **Release/documentation gate:** design implementation notes, module
   documentation, migration/rollback notes and changelog (when a migration or
   user-visible contract changes) are updated; full required CI checks pass.

### 4.8 Diagnostics and persistence testing

- **Diagnostics:** use query tags for module/repository/use-case names, log
  operation duration/row-count/error category without SQL text, parameter
  values, row values, file paths or secrets. Keep EF sensitive-data logging and
  detailed errors off. Migration start/completion/failure, backup success/failure,
  scope guard violations and restore validation results go through existing
  host diagnostics patterns; they are not a substitute for audit events.
- **SQLite test strategy:** use real temporary SQLite files with the existing
  `TempDirectory`/pool-cleanup pattern, never `:memory:`. Test migrations from
  legacy fixtures, triggers/constraints at the database level, concurrency
  conflicts, rollback and backup/restore. Keep tests deterministic and bounded.
- **PostgreSQL test strategy:** opt-in environment-supplied local server/
  container tests documented in `dotnet/README.md`; default CI skips them and
  makes no PostgreSQL claim. Results are provider evidence only, not a hosted/
  SaaS acceptance claim.
- **Test code is not shared into domain assemblies.** The shared helpers live
  in `CronusFlow.Tests/PersistenceTestSupport.cs` (`SqliteTestDatabase`,
  `PersistenceTestSupport`, `TempDirectory` and `[PostgresFact]`), not in
  production `CronusFlow.Data`; module `.Data` projects get contract coverage
  without a test framework dependency in production packages. The SQLite and
  optional PostgreSQL provider matrix is documented in `dotnet/README.md`.
  Module contract tests use `[Collection("EfCorePersistenceSequential")]` so
  heavy EF/SQLite work does not run in parallel with timing-sensitive tests.
  `WebhooksEfCoreTests` covers fresh migration/parity, v1–v3 legacy baselines and
  upgrades, newer-history refusal, schema/restore corruption, repositories, concurrency,
  scoping, cancellation, paging, transactions, purge and diagnostics;
  `PersistenceTestSupport.CreateWebhookStore` adapts existing webhook tests to
  the EF-backed store.
- **Timing stability:** EF/SQL-parser/model-building tests can use CPU and thread
  time. Place such classes outside parallel collections with timing-sensitive
  tests, using the existing xUnit `DisableParallelization` pattern where needed.

## 5. Alternatives, tradeoffs and unresolved questions

### 5.1 Alternatives compared

| Alternative | Advantages | Why it is not chosen |
| --- | --- | --- |
| Single platform-wide `DbContext` with a generic `IRepository<T>` and global unit of work | Less project/DI plumbing; one model and migration stream. | Couples every module, hides ownership and security scope, makes independent review/rollback hard, creates cross-module navigation shortcuts and conflicts with existing separate databases and shared-file constraints. Rejected. |
| Keep raw `Microsoft.Data.Sqlite` everywhere; add hand-written repositories only | No new ORM dependency; full SQL control. | Does not address manual mapping/migration drift, duplicated change tracking/concurrency plumbing or the requested standardized EF Core evaluation. Raw SQL is still allowed for triggers/constraints and stores that stay outside EF Core, but universal raw persistence is rejected as the default direction. |
| Introduce a different micro-ORM (for example Dapper) | Lightweight mapping for SQL-heavy stores. | Adds another third-party dependency and manual migration/change-tracking work; the repository already standardizes on Microsoft/.NET packages and EF Core is the requested evaluation. Provider-specific raw SQL remains the escape hatch. |
| Put EF Core directly in each existing module project | Fewer projects. | Makes EF Core transitively visible to every consumer of module contracts and weakens the “domain contracts stay EF-free” rule. Rejected in favor of module `.Data` projects. |
| Use EF Core's `DbContext` as the unit of work but add a global ambient `IUnitOfWork`/`TransactionScope` across modules | Familiar service-layer pattern. | It hides transaction boundaries, encourages cross-database transactions that cannot be atomic and makes scope/outbox behavior harder to test. Scoped context + module transaction port is chosen. |
| Implement SQLite, PostgreSQL and SQL Server support together | One provider abstraction pass. | Produces unverified compatibility claims, larger dependency/licence surface and provider migration complexity. SQLite first; PostgreSQL verification is separate; SQL Server has no scheduled work. |
| Put all modules in one database and split/migrate everything at once | One file/backup unit. | Big-bang rewrite risks data loss, breaks project backup and shared-file behavior, and violates incremental migration. `runs.db`/`app.db` get a dedicated boundary gate instead. |
| Keep all existing stores untouched and create `CronusFlow.Data` unused | Lowest risk. | Does not deliver a usable repository reference, migration path or verification of the architecture. The incremental roadmap is chosen instead. |

### 5.2 Tradeoffs accepted by this design

- **Extra projects and registration:** module `.Data` projects and explicit host composition add ceremony. The payoff is an enforceable EF-free contract boundary, independent migrations and module ownership.
- **Repository abstraction versus direct EF:** aggregate repositories hide EF Core and protect invariants, but can add mapping code. Read-model query contracts avoid forcing complex projections through aggregate repositories.
- **Raw SQL in migrations:** reviewed SQL for constraints, partial indexes and triggers is less “pure EF model” than annotations, but preserves existing security and database behavior.
- **Baseline transitions:** validating legacy schemas and recording an EF baseline adds one transition path. It protects existing data and avoids pretending a fresh create equals an upgrade.
- **SQLite migration rebuilds:** EF Core SQLite can rebuild tables for schema changes. Parity tests and pre-migration backups are required; no provider-portability claim is made from SQLite behavior.
- **Deferred shared files:** leaving `runs.db`, `app.db` and `operations.db` unchanged slows total coverage but avoids the highest-risk migrations before the pattern is proven.

### 5.3 Unresolved questions

| Id | Question | Owner/decision point |
| --- | --- | --- |
| Q1 | The encrypted full-instance backup includes runtime vault files, but a vault key held in the OS credential store is not in the archive. What key recovery/export policy is required for restore on another host/user? | Owner/security decision before relying on cross-host restore of managed credentials; not changed by #1186. |
| Q2 | Should `runs.db` stay one physical file with one owning context, or split into project/run/artifact/batch files/contexts? How does that affect `ProjectBackup` format/restore and cross-store transactions? | **Resolved by #1198:** keep raw SQLite in this roadmap; revisit only under the prerequisites in [shared database boundaries](cronusflow-data-shared-databases.md). |
| Q3 | Should `app.db` security/connection tables remain raw SQLite or move? What boundary and security verification would be required? | **Resolved by #1198:** keep both security and connection stores raw SQLite in this roadmap; see [shared database boundaries](cronusflow-data-shared-databases.md). |
| Q4 | Which `operations.db` tables move first, stay raw or need a different boundary, given 49 entity tables, its ledger (50 tables total) and 15 migrations? | **Resolved by #1198 and implemented in #1201–#1204:** bounded preparation slices followed by a single cutover; no dual production writers. |
| Q5 | Which PostgreSQL EF Core provider package/version and licence notice are approved, and what hosted credential/role/migration-lock/RLS model is required before any hosted claim? | Provider verification #1193 plus a separate hosted-deployment decision; SQLite remains default until then. |
| Q6 | Is there demand and an approved licensing position for SQL Server as a future provider? | Owner product/licensing decision; no work scheduled by #1186. |
| Q7 | For each pre-production module database, should an incompatible schema be rebuilt fresh instead of carrying any legacy schema ledger window or be retired after baseline adoption? | Module migration issue (starting with #1192) decides and tests the transition/rollback note. |
| Q8 | Are EF Core SQLite transaction latency, locking and memory acceptable for each module's workload once measured? | Each module migration measures relevant behavior and gates on tests; no blanket performance claim. |
| Q9 | Will all remaining modules move to EF Core, or will some stay raw for ownership/size reasons? | Review after #1192–#1197 and the #1198 gate; no forced uniformity. |

## 6. Mapping to child implementation issues

All child issues link back to #1186 and are **inactive**. None has
`status:in-progress`; creating this backlog does not authorize implementation.
An issue may start only after this record is approved and that issue is
explicitly activated. Each issue body contains its own scope, acceptance
criteria, tests, documentation, security/migration requirements and blocking
note; shared verification gates are defined once in §4.7.

| Issue | Title and scope | Depends on |
| --- | --- | --- |
| **#1188** | Add `CronusFlow.Data` shared EF Core foundation and dependency guardrails. | #1186 approval |
| **#1189** | Add fail-closed organization and project scope guards to `CronusFlow.Data`. | #1188 |
| **#1190** | Add model-based schema coordinator with version and compatibility gates (migration infrastructure later removed in #1287/#1288). | #1188 |
| **#1191** | Add persistence test harness and repository contract test suite. | #1188–#1190 |
| **#1192** | Migrate `Databases` module internal store to `CronusFlow.Data` and repository pattern. | #1189–#1191 |
| **#1193** | Verify `CronusFlow.Data` provider portability with PostgreSQL. | #1188, #1190–#1192 |
| **#1194** | Migrate Webhooks module internal store to module-owned EF Core persistence. | #1192 |
| **#1195** | Migrate Calendar module internal store to module-owned EF Core persistence. | #1192 |
| **#1196** | Migrate Email module internal store to module-owned EF Core persistence. | #1192 |
| **#1197** | Migrate Reporting module internal store to module-owned EF Core persistence. | #1192 |
| **#1198** | Design shared `runs.db`/`app.db` boundaries and Operations EF Core migration slices. | #1192, #1194 |
| **#1201** | Add Operations EF Core schema model, baseline migration and parity harness (#1198 slice 1). | #1192, #1198 |
| **#1202** | Add Operations core aggregate repositories and read models (#1198 slice 2). | #1201 |
| **#1203** | Add Operations rules, triggers, resources, integrations and outbox repositories with parity tests (#1198 slice 3). | #1201 |
| **#1204** | Cut over `OperationsStore` to module-owned EF Core persistence and retire the raw writer (#1198 slice 4). | #1202, #1203 |

## 7. Summary of findings, decisions, created issues and open questions

### 7.1 Repository-backed findings

- CronusFlow has 11 host/runtime SQLite databases plus file stores and a Python
  inference database. Single-owner module files (Calendar, Databases, Email,
  Operations, Reporting, Webhooks) have ordered schema migrations, while shared
  `runs.db`/`app.db` and `audit.db` use ad hoc checks without one migration
  ledger.
- Shared-file coupling, project backup `ATTACH`/export behavior, SQLite-specific
  constraints/triggers, mixed sync/async store APIs and inconsistent newer-
  schema handling are the main migration risks.
- The existing repository has no EF Core dependency, `DbContext` or repository
  contract source. It has strong architecture boundary tests, real-file SQLite
  test patterns, locked package files, licence/SBOM/vulnerability checks and
  comprehensive backup/restore tests that the new layer must preserve.
- Security relies on explicit organization/project scoping, RBAC and vault-only
  secret references. Some background/CLI/MCP/restore paths bypass route checks,
  so persistence scope guards must be explicit and tested at the repository
  layer.
- Open and closed GitHub issues were searched on 2026-12-28; no duplicate
  EF Core, `CronusFlow.Data` or repository-pattern planning item exists. #1186
  is the only such issue; historical closed SQLite/schema issues are complete,
  and #1134 (read-only external database adapters) is a separate boundary.
- `audit.db`, the runtime vault, file blobs and external read-only database
  adapters are separate boundaries and should not be folded into EF Core.

### 7.2 Decisions

Decisions D1–D15 are defined in §1 and applied throughout §4; this summary adds
no separate decisions.

### 7.3 Created issues

Created and linked to #1186: **#1188, #1189, #1190, #1191, #1192, #1193, #1194,
#1195, #1196, #1197, #1198**. They are dependency-ordered as shown in §4.7 and
§6, have no active status, and must not be started until this design is approved
and each issue is explicitly activated. The #1198 design gate created inactive
follow-up issues **#1201-#1204** for the Operations slices; `runs.db` and
`app.db` stay raw SQLite for this roadmap.

### 7.4 Unresolved questions and completion boundary

Open questions Q1–Q9 are recorded in §5.3. In particular, the vault key recovery
policy for full-instance backups, shared `runs.db`/`app.db` boundaries,
Operations slicing, PostgreSQL provider/hosted assumptions and SQL Server
licensing remain unresolved and require explicit future decisions.

The original planning issue stopped after this architecture record, roadmap and
linked backlog issues were created and independently reviewed. Follow-up
implementation is tracked by the linked issues; the #1198 gate records decisions
and inactive Operations slices in [shared database boundaries](cronusflow-data-shared-databases.md)
without changing production persistence in the gate itself.
