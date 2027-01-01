# Read-only database connectivity

Status: **approved design record for issue #1134**, amended after the
cross-architecture design review (2026-12) and maintainer decisions A1 and
A14–A19. Written against `main` at `3d064d8` on 2026-12-27; amended 2026-12-27.
This record is the approved design. Issues #1160–#1165 implement the API-first
foundation, bounded SQLite adapter and runner, optional PostgreSQL and SQL
Server adapters, `database.query` workflow step and saved-query reporting
providers. There is no `/databases` UI or generic SQL route. Opt-in local
integration tests are documented in `dotnet/README.md` and passed on 2026-12-28
against PostgreSQL 16.16 and SQL Server 2022 containers with trusted TLS. The
child issues are closed in `main`; issue #1134 is closed in the tracker on
2027-01-01. Live external PostgreSQL/SQL Server acceptance remains external
evidence and is not claimed.

Labels used below:

- **Existing**: present in the repository now, with the source named.
- **Proposed**: part of this design, not built.
- **Decision**: the design choice recorded in this amended, approved record. Implementation still requires explicit approval.

Related documents: [target architecture](architecture.md),
[document reporting services](document-reporting-services.md),
[declarative workflows](declarative-workflows.md),
[provider credentials](provider-credentials.md),
[organization and RBAC](organization-rbac.md),
[security overview](../security-overview.md),
[platform webhooks](platform-webhooks.md),
[platform calendar](platform-calendar.md),
[backlog index](../backlog/README.md), and
[documentation index](../README.md).

## 1. Summary

**Goal:** organization-owned, read-only access to approved external databases
through saved parameterized queries. The host owns connections, credentials,
validation, execution, limits and audit. Workflows and reports reference an
approved saved query; they never contain SQL, host names, connection strings or
credentials.

The first slice uses SQLite files owned by the operator. PostgreSQL is the first
optional network adapter. SQL Server is a later optional adapter because its
production licensing is a customer cost. All three adapters use the same
saved-query contract and security checks.

**Primary constraint:** the default install works without a paid service or an
external account. The SQLite first slice uses the existing
`Microsoft.Data.Sqlite` dependency. No adapter adds a paid dependency to the
repository. External PostgreSQL and SQL Server instances are optional and
customer-operated. Live checks against a real PostgreSQL or SQL Server instance
are external evidence; deterministic tests use SQLite and fake protocol
drivers.

Workflow packages and prompts cannot create or change SQL. A package names a
saved query id and typed parameter values. A report definition selects an
approved saved query as a provider and binds declared report parameters. Both
paths go through one host execution service.

**Non-goals:** a generic SQL console, database browser, data migration tool,
schema editor, write or DDL access, ORM, database-to-database copy, arbitrary
SQL from workflow packages or prompts, and connecting to CronusFlow's own
SQLite stores through this feature.

## 2. Existing evidence

Paths are relative to the repository root.

| Existing piece | What exists now | Use in this design |
| --- | --- | --- |
| Reporting provider boundary | `dotnet/src/CronusFlow.Reporting/ReportDataProviderContracts.cs` defines `IReportDataProvider`, `ReportProviderRequest`, and `IReportDataAuthorizer`. `ReportDataProviderRegistry.cs` validates provider metadata, request scope, parameters, row limits, field projection and typed datasets. `ReportDatasetProjector.cs` removes restricted and ungranted confidential fields. | Reuse the `IReportDataProvider` boundary and host-owned authorization for saved-query report providers (#1165). Templates bind to declared fields and never execute SQL. |
| Reporting data catalog and limits | `ReportCatalogDefaults.cs` describes allowlisted datasets and fields. `ReportingLimits.cs` sets `DefaultRowLimit = 1000`, `MaxRowsPerTable = 5000`, `MaxTableColumns = 50`, `MaxTextLength = 20000`, `MaxSnapshotBytes = 16 MiB` and `SnapshotRetentionDays = 30`. `ReportDataProviderParameters.cs` validates parameter identifiers and values. `ReportGenerationRequestValidator.cs` validates definition parameters and computes request fingerprints. | Reuse parameter, field, sensitivity, snapshot and retention limits. A saved-query provider maps declared query columns to `ReportFieldDescriptor` metadata; it does not expose raw schema or driver values. |
| Host reporting providers | `dotnet/src/CronusFlow.App/Web/Reporting/ReportingDataProviders.cs` builds the host provider set. `ReportingDataAuthorizer.cs` (`ReportingRbacDataAuthorizer`) checks organization or project reporting permissions. `ReportingOperationsDataProviders.cs` and `ReportingProjectDataProviders.cs` call module services and never query another module's SQLite database directly. `ReportingGenerationService.cs` runs the durable report worker with the initiating caller's authority. | Extend the host provider set with saved-query providers. Re-check reporting permission, organization/project scope and database execute permission at data resolution. Reuse the worker, snapshots, lineage and audit patterns; do not add a second reporting store. |
| Reporting catalog routes | `dotnet/src/CronusFlow.App/Web/Reporting/ReportingCatalogEndpoints.cs` exposes organization and project catalogs from `ReportCatalogDefaults.Create()`. Route policy is in `RbacAuthorization.Reporting.cs`, with human-only writes. | Saved-query providers require a per-organization/project catalog view for #1165. Keep catalog metadata safe and permission checked. |
| Workflow step contracts | `dotnet/src/CronusFlow.Core/Workflows/WorkflowStepTypes.cs` declares the platform step types and ports. `WorkflowStepTypeCatalog.cs` validates their contracts. `WorkflowCapabilities.cs` declares platform capabilities. `WorkflowPackageValidator.cs` checks capability declarations and rejects a package that mixes runtime names. `WorkflowRunService.cs` executes steps and has host-owned handling for `human.approval`. `dotnet/src/CronusFlow.App/Workflows/WorkflowStepRuntimeClient.cs` sends ordinary steps to the Python runtime. `src/inference/workflow/handlers.py` registers `human.approval` as a contract-complete runtime handler. | Add `database.query@1.0.0` as a host-mediated step on the one shared Conductor/Core host-step contract owned by #1148 (decision A1). Keep the platform one-runtime package rule by using the existing `python` runtime label for catalog compatibility, while the shared host contract intercepts execution before any runtime call. The Python handler is a fail-closed stub and never receives SQL or credentials. |
| Managed vault and runtime secret routes | `dotnet/src/CronusFlow.App/Web/Webhooks/WebhooksSecretVault.cs`, `CalendarSecretVault.cs`, `OperationsIntegrationModels.cs` (`IntegrationSecretReferences`) and `ProviderSettingsTransport.cs` show the host boundary. `src/inference/storage/connections.py` defines hashed, fixed-length vault entries for calendar, Operations integration and webhook secrets. `src/inference/api/routes.py` exposes admin-only secret `PUT`/`DELETE`/resolve routes with `require_scope(ApiScope.ADMIN)` and no secret in responses. `docs/design/provider-credentials.md` records the managed-vault policy and no-environment fallback for user connections. | Add a fourth vault namespace, `vault://databases/{organizationId}/{connectionId}`, with a hashed entry name. Reuse the admin runtime transport, status-only responses, fail-closed behavior, rotation and audit under `credentials`. Do not add a plaintext store or environment fallback. |
| Public egress policy | `PublicWebhookPolicy` in `dotnet/src/CronusFlow.Core/Webhooks/WebhookTransport.cs` classifies public addresses, validates HTTPS destinations, re-resolves DNS and supports attached public-socket checks. `PublicWebhookPolicy.IsPublicAddress` maps IPv4-mapped IPv6 to IPv4 and accepts public mapped forms. `dotnet/src/CronusFlow.App/Web/Operations/WebhookDestinationPolicy.cs` is an Operations adapter over that policy. | Do not use `PublicWebhookPolicy` as the database authority. Reuse only resolver/transport seams. The database egress policy has a database-specific blocked-address classifier, operator-owned target allowlists, mandatory TLS with hostname/certificate validation, and pinned destination addresses. Do not weaken the webhook policy or silently treat private database hosts as public. |
| Operations integration boundary | `dotnet/src/CronusFlow.Operations/OperationsIntegrationModels.cs` defines a closed adapter catalogue (`webhook`, `signed_webhook`), closed operations (`notification.deliver`, `webhook.post`) and inbound mapping types. `OperationsStore.Schema.cs` stores `integration_connections`, grants, endpoints and `integration_action_outbox`. `OperationsIntegrationService.cs` runs inbound checks and outbound actions. `IntegrationSecretReferences.cs` stores `vault://integrations/...` only. | Keep Operations unchanged. Its closed adapter catalogue and action outbox are for business operations, not arbitrary read-only SQL, typed datasets, workflow input bindings or report provider descriptors. |
| Calendar provider connection pattern | `dotnet/src/CronusFlow.Calendar/CalendarStore.Schema.cs` has `platform_connections` with a `vault://` reference and status checks. `CalendarSecretVault.cs` and `RuntimeCalendarSecretVault.cs` use admin runtime secret routes. | Follow the same ownership and vault-reference discipline for network database credentials. Do not reuse Google OAuth connection rows or scopes. |
| SQLite store conventions | `dotnet/src/CronusFlow.Reporting.Data/ReportingDbContext.cs` owns `reporting.db` through model-based EF Core schema initialization with reviewed schema validation, transactions and a single-writer store; its predecessor used `SqliteConnectionStringBuilder`, WAL, `PRAGMA busy_timeout = 5000` and a schema ledger. `WebhookStore.cs` followed the same pattern before its model-based EF Core schema initialization. `FullInstanceBackupService.cs` snapshots host databases, and `FullInstanceBackupService.Restore.cs` validates organization ids. `RbacEndpoints.Lifecycle.cs` purges organization data for Operations, calendar and webhooks; `WebCommand.cs` owns the `--reset-owner` lifecycle. | Add a separate `databases.db` metadata store with consistent lifecycle requirements (ownership, purge, reset-owner, backup, restore, migration, retention and old-archive compatibility), using the same SQLite conventions where appropriate. External SQLite source files are read-only inputs and are never copied into `databases.db`. |
| RBAC and audit | `dotnet/src/CronusFlow.App/Security/RbacCatalog.cs` defines stable permissions, built-in roles and organization/project scoped permissions. `RbacAuthorization.cs`, `RbacAuthorization.Reporting.cs` and route policy helpers require an explicit policy for every route. `AuditContract.cs` defines a closed category list and redaction is applied by the audit service. | Add database permissions and an explicit route policy for every route. Add a `databases` audit category and use `credentials` for secret changes. Never put SQL text, parameter values, row values or credentials in audit metadata. |

## 3. Boundary decision

### 3.1 Options compared

| Option | Advantages | Why it is not chosen |
| --- | --- | --- |
| Extend the Operations integration catalogue with a database adapter | Reuses connection grants, action outbox, audit and vault reference patterns. | Operations is an automation surface with a closed adapter catalogue and business-operation grants. It has no saved-query model, typed result contract, schema bounds, read-only query validator, report provider descriptor or workflow typed step. Widening its closed catalogue breaks its current contract and still needs new platform tables and UI. |
| Let workflow packages or the Python runtime call databases directly | Short path for a package author. | Gives packages network access and credentials; bypasses host RBAC, audit and limits; conflicts with the declarative package model and the host vault boundary. Rejected. |
| Put query SQL in report templates or workflow prompts | No management API. | Templates and prompts are data, not code. They cannot be validated as read-only SQL and would turn prompt injection into database access. Rejected. |
| Add a standalone SQL console and generic query endpoint | Flexible for operators. | A generic endpoint is an unrestricted read surface and a high-risk SSRF/credential boundary. It bypasses typed saved queries, declared columns and reporting workflow validation. Rejected. |
| Host-owned database module with saved parameterized queries and adapters | One validation, execution, audit and limits path; SQLite first; optional adapters; packages and reports reference only saved query ids and typed values. | Chosen. It adds one module and new contracts, but keeps the security boundary in one place. |

### 3.2 Decision: host-owned database module and query service

**Decision:** add a host-owned database module, separate from Reporting,
Operations, Calendar and workflow packages.

- New library `dotnet/src/CronusFlow.Databases` owns organization-scoped
  connection records, saved-query records and immutable query versions, the
  SQLite metadata store `databases.db`, validation, policy contracts, adapter
  contracts and safe error codes.
- New host layer `dotnet/src/CronusFlow.App/Web/Databases` owns HTTP management
  routes, vault adapters, egress and file-path policy adapters, secret
  resolution, adapter composition, the bounded query runner, audit and DTOs.
- `CronusFlow.Databases` never reads another module's SQLite database and never
  opens an external database as a side effect of metadata validation. Only the
  host adapter layer opens an external database, through a saved query version
  and the query runner.
- The query runner is the only internal execution entry point. The workflow
  step (#1164) and reporting data provider (#1165) call it. There is no public
  generic SQL execution route.
- PostgreSQL and SQL Server drivers are optional adapter packages added only by
  their approved child issues, after licence and supply-chain review. The
  adapter interface stays provider-neutral. The SQLite adapter ships in the
  first implementation slice; PostgreSQL and SQL Server adapters are added in
  #1162/#1163.
- Workflow packages contain no SQL, host names, connection strings, secrets or
  database driver code. They name a saved query and typed values. Report
  definitions bind a saved-query provider and declared fields.

## 4. Architecture, storage and lifecycle

### 4.1 Components

| Component | Responsibility |
| --- | --- |
| `DatabaseConnectionService` (host) | Creates, validates, updates, disables and deletes connections. Validates engine-specific configuration against host-operator target/private-range policy, egress allowlists and approved SQLite targets. Writes safe audit and stores only a vault reference for network credentials. |
| `DatabaseVault` adapter (host) | Stores, resolves and removes one connection secret through admin-only runtime routes. Returns status only; never exposes a stored secret to management routes. |
| `DatabasePathPolicy` (host) | Resolves SQLite files under the configured operator-owned root, rejects traversal, symlinks/reparse escapes, internal host databases and unsupported file types, and opens read-only. |
| `DatabaseEgressPolicy` (host) | Enforces operator-owned network targets, ports, address allowlists, TLS requirements and documented private-network exceptions. Resolves and pins an approved destination address for each connection while preserving TLS hostname/certificate validation. Re-validates on every new connection. Uses a database-specific blocked-address classifier. Fails closed if pinning is unavailable. |
| `DatabaseQueryCatalog` (host/domain) | Stores saved queries and immutable published versions. Validates SQL policy, parameter definitions, column descriptors, scope and allowed uses. |
| `DatabaseQueryService` (host) | Single internal execution path. Resolves active query version and connection, checks permissions and scope, binds typed parameters, enforces deadline and result caps, calls the selected adapter, maps safe errors, audits before returning data. |
| `IDatabaseAdapter` (domain contract) | Provider-neutral contract for `ValidateConfiguration`, `VerifyAsync`, `DiscoverSchemaAsync` and `ExecuteAsync`. Adapters receive only validated configuration and an in-memory secret accessor from the host runner. They never audit, log or format user-facing errors themselves. |
| `database.query` host step executor (host, #1164) | Implements `database.query@1.0.0` through the one shared Conductor/Core host-step contract (X1/A1). Reads only `connectionId`, `queryId`, optional `queryVersion` and `rowLimit` from step configuration, and typed parameters from the step input. Calls `DatabaseQueryService` with the resolved run principal and project scope. |
| Saved-query report provider (host, #1165) | Registers approved saved queries with `reporting` use through the dynamic, organization/project/principal-aware reporting provider catalog and resolver (X2/A17). Maps query columns to report descriptors and query parameters to bound report parameters, pinning provider version and descriptor hash. Calls `DatabaseQueryService` with the active human report-generation identity. |
| `DatabasesStore` (domain) | The only writer of `databases.db`. Uses WAL, `busy_timeout = 5000`, versioned migrations and transactional writes. It never stores result rows, parameter values or secret values. |

### 4.2 `databases.db` tables

**Decision:** metadata lives in a new `databases.db` under the host data
directory. The external SQLite source file is not copied, attached or stored in
this database.

| Table | Key fields and rules |
| --- | --- |
| `database_connections` | `organization_id`, `connection_id`, `name`, `engine` (`sqlite`, optional `postgresql`, optional `sqlserver`), `status` (`active`, `disabled`, `deleted`), `config_json`, `secret_reference` (nullable only for SQLite), `version`, `verified_at`, `created_at`, `updated_at`, `deleted_at`. Unique active name per organization. `config_json` has engine-specific non-secret fields only. |
| `database_saved_queries` | `organization_id`, `query_id`, `name`, `connection_id`, `status` (`draft`, `active`, `archived`, `deleted`), `published_version`, `project_id` (nullable for organization scope), `row_version`, `created_at`, `updated_at`, `deleted_at`. A saved query belongs to one organization and one connection. Unique keys are `(organization_id, query_id)` and active name per organization. |
| `database_saved_query_versions` | `organization_id`, `query_id`, `version`, `status` (`draft`, `published`, `archived`), `connection_id`, `project_id`, `descriptor_hash`, `sql_text`, `parameters_json`, `columns_json`, `allowed_uses_json` (`reporting`, `workflow`), `default_row_limit`, `max_row_limit`, `timeout_seconds`, `created_by`, `created_at`, `published_at`, `archived_at`. `connection_id` and `project_id` are pinned on every version; a published version is immutable and triggers reject edits, retargeting or deletes of a published version. `descriptor_hash` is the SHA-256 of the canonical declared descriptor (columns, types, sensitivity and parameters). Add `CHECK` constraints for statuses, limits and engine values, a unique `(organization_id, query_id, version)` key, and triggers that reject mutable field changes on published rows. Only the controlled archive transition may change `status` and `archived_at`. |

The first slice adds no query-check metadata table. Validation and policy
checks are recomputed deterministically on each save, publish or validation
request; no query rows, parameter values, schema cache or results are stored.

There is no execution queue or result table. Queries are synchronous read-only
operations with a short deadline. Results live only in the request or run and
in existing workflow run outputs, report snapshots or test response memory.
Audit records safe execution metadata only.

### 4.3 Transactions and cross-store consistency

- Management writes to `databases.db` use one transaction and the same
  idempotency and ETag/`If-Match` rules as other management APIs. A repeated
  `Idempotency-Key` returns the recorded outcome; a stale ETag returns `412`.
- A connection secret write goes to the runtime vault and then records audit.
  A failure removes or restores the prior vault value where possible and
  leaves the connection unusable rather than falling back to another secret.
- Saving a connection never connects to the external database. The explicit
  verify action opens a bounded read-only connection and records only a safe
  result and timestamp. A validation error never leaves a half-saved secret.
- A query execution re-reads the active connection and published query version
  immediately before execution and verifies the pinned connection, project and
  descriptor hash. A disable, delete, archive, secret rotation, target change
  or permission change in flight is observed by the next step; an in-flight
  query is cancelled on connection disable/delete where the adapter can cancel.
- Organization removal and `--reset-owner` purge the organization's database
  rows and remove each network connection vault entry, matching the existing
  webhook purge pattern in `RbacEndpoints.Lifecycle.cs` and `WebCommand.cs`.
  Vault entry removal happens before metadata row deletion. A vault failure
  blocks cleanup with a safe `503`, restores the lifecycle snapshot and leaves
  rows intact. The SQLite operator files remain outside CronusFlow and are
  never deleted by organization removal or reset-owner.

### 4.4 Backup, restore and schema compatibility

- `databases.db` is added to `FullInstanceBackupService.SnapshotDatabases` and
  to the restore organization-id validation tables. Partial host backups
  exclude `databases.db`; only a valid full-instance backup restores database
  metadata and encrypted vault entries together.
- Restore creates an empty `databases.db` from the current EF Core model or
  validates the restored schema and its `storyforge_schema` version; it never
  alters an existing table definition. It
  validates organization ids, then leaves every network connection `disabled`
  and unverified until a human explicitly runs verify and resolves the vault.
  A vault failure never enables a connection. No plaintext secret enters the
  archive.
- Old full-instance archives without `databases.db` restore with an empty
  `databases.db` and no database metadata. They do not fail the whole restore
  and do not create unverified connections.
- The encrypted full-instance archive already contains the runtime vault files
  and must be handled as credentials.
- Schema version `1` is recorded in `storyforge_schema`. Initialization is
  idempotent and non-destructive on a current database, and older, newer or
  incompatible schemas fail closed without runtime schema mutation.
- SQLite source files are operator-owned inputs. CronusFlow does not back them
  up, checkpoint WAL files or write to them. Docs state that the operator must
  provide a stable, readable file or quiescent copy and set file permissions.

### 4.5 Module store lifecycle and deployment limits

**Decision:** `CronusFlow.Databases` owns `databases.db`; the host layer owns
vault, egress and file-path adapters; the operator owns external SQLite source
files. Consistent lifecycle contracts apply even where a module uses a
different implementation:

- **Ownership:** `DatabasesStore` is the only writer of `databases.db`. External
  SQLite files and network databases remain operator or customer assets.
- **Purge and reset:** organization removal and `--reset-owner` remove network
  vault entries before metadata rows. A vault failure leaves rows intact and
  returns a safe error. External SQLite files are never deleted.
- **Backup and restore:** full-instance backup includes `databases.db` and the
  encrypted vault; partial host backup excludes `databases.db`. Restore uses
  model-based schema initialization/validation, leaves connections disabled and
  unverified, and restores old archives as an empty `databases.db`.
- **Schema and retention:** model-based schema initialization with schema version
  `1` in `storyforge_schema`; no result rows or parameter values are stored;
  audit follows existing retention; connection secrets are removed with the
  connection or organization lifecycle.
- **Old-archive compatibility:** archives without `databases.db` remain valid.
  Restored metadata never auto-enables a connection.
- **Deployment limits:** this first slice assumes one host process with local
  `databases.db` and per-host pools. It does not claim multi-instance,
  shared-state or SaaS readiness. Those capabilities require a future design
  and verification. Single-host limits are documented in
  `docs/design/architecture.md` and `docs/operator-guide.md`.

## 5. Connection and saved-query contracts

### 5.1 Connection configuration

**Decision:** connection configuration is a closed, engine-specific record.
Free-form connection strings and arbitrary driver options are rejected.

| Engine | Non-secret configuration | Secret and prerequisites |
| --- | --- | --- |
| SQLite | `targetId` selecting one operator-approved SQLite root/file target for the organization; `file` relative path under that target; `allowedTables` list of `main.<table-or-view>` names (no wildcard). | No vault secret. Host operator defines approved SQLite roots/targets in host configuration; the organization selects only from that list. Operator places a regular read-only file under the approved root. File mode, root ownership and read-only open are enforced by the host. |
| PostgreSQL | `host` (an operator-approved target hostname or IP), explicit `port` (default 5432 allowed), `database`, `username`, `tlsServerName` optional, `allowedSchemas` list of schema names and allowed relations. | Password string in the managed vault at `vault://databases/{organizationId}/{connectionId}`. Host operator defines approved targets, permitted addresses and any documented private ranges. TLS mode is fixed to `verify-full`; `sslmode` is not user-selectable. Operator creates a read-only role with `SELECT` on allowlisted ordinary tables and `default_transaction_read_only = on`; views and other relation kinds are rejected at execution by catalog check. |
| SQL Server | `host` (an operator-approved target hostname or IP), explicit `port` (default 1433 allowed), `database`, `username`, `tlsServerName` optional, `allowedSchemas` list and allowed relations. | Password string in the managed vault at the same namespace. Host operator defines approved targets, permitted addresses and any documented private ranges. TCP only. Encryption is mandatory, `TrustServerCertificate` is always false and `HostNameInCertificate` uses the declared TLS server name. No integrated authentication, named pipes, shared memory, LocalDB or instance-name syntax. Operator creates a read-only login with `SELECT` on allowlisted ordinary tables; views are rejected fail-closed at execution by catalog check (`sys.objects.type = 'U'`). |

- `organizationId` is always the active organization of the human caller for
  management and the owning organization of a run or report for execution.
  Cross-organization ids return `404`; foreign secrets are never resolved.
- Host-operator policy defines the approved network targets: hostnames/IPs,
  ports, allowed destination addresses, TLS trust roots and any documented
  private ranges. An organization connection selects only an approved target.
  `allowPrivateNetwork` is not a tenant-settable connection flag; private access
  requires explicit host-operator configuration and documented allowlists. No
  workflow package or organization user can override host network policy.
- On save and on every new connection, the host resolves `host` and requires
  every current answer to be in the operator allowlist. The host pins one
  approved destination address for the connection attempt while keeping normal
  TLS server-name and certificate validation against `host`/`tlsServerName`.
  A DNS answer change is revalidated before a new connection; an unapproved
  answer or a driver that cannot connect to the pinned address fails closed.
  Connection pooling never survives a configuration or pinned-address change.
  There is no accepted residual DNS-rebinding window.
- Loopback (`127.0.0.0/8`, `::1`), unspecified, link-local (`169.254.0.0/16`,
  `fe80::/10`), cloud metadata addresses, multicast, broadcast,
  documentation/reserved ranges and IPv4-mapped/6to4/Teredo or other mapped
  forms are always rejected by a database-specific blocked-address classifier.
  `PublicWebhookPolicy` is not used as the classification authority. RFC1918
  and IPv6 ULA addresses are rejected by default and accepted only through an
  explicit host-operator private-network configuration and documented
  allowlist. Public addresses are accepted only when explicitly allowlisted by
  the host operator.
- Unknown JSON fields, duplicate names, invalid ports, wildcard hosts, URL
  userinfo, fragments, redirects and arbitrary query parameters are rejected.
- Engine kind is immutable after create. Moving a connection to a different
  host, file or database requires a new connection id, so old audit and query
  versions cannot silently point at a different target.
- The management API never returns the password, any secret reference value,
  driver connection string, raw resolved addresses or raw database errors.
  It returns safe config fields, a secret status (`set`/`not set`), version and
  verification summary only.

### 5.2 Saved-query model and versioning

**Decision:** saved queries are SQL text owned by a human manager, versioned
like reporting definitions. Consumer packages and templates reference only a
saved query version.

A saved query version contains:

- `queryId`, `version`, pinned `connectionId` and optional `projectId` scope;
- `descriptorHash` over the canonical columns, types, sensitivity and parameter
  definitions, mutated only by publishing a new immutable version;
- `sqlText` (UTF-8, maximum 16 KiB);
- typed parameter definitions: name, type (`text`, `integer`, `number`,
  `boolean`, `date`, `timestamp`), required flag, default value, maximum text
  length (500 characters) and optional allowed-values list; maximum 20
  parameters;
- declared output columns: name, label, type, sensitivity (`public`,
  `internal`, `confidential`, `restricted`) and maximum text length; maximum
  50 columns; no `SELECT *`;
- `allowedUses`: subset of `reporting` and `workflow`; default empty and must
  be chosen explicitly;
- `defaultRowLimit` (1–1000, default 100), `maxRowLimit` (1–5000, at least the
  default) and `timeoutSeconds` (1–30, default 10).

Draft versions are editable by a human with `databases.manage` using ETag and
`If-Match` concurrency. Publishing freezes the version, including its
`connectionId`, `projectId` and descriptor hash. A later change, including a
connection or project retarget, creates a new draft version; published versions
stay immutable and readable for audit and report reproduction. A published
version cannot be edited, deleted or retargeted by changing the parent query.
Every management update uses a row version/ETag and returns `412` on conflict.
A query can be archived or disabled without deleting its published history.
Active queries must have exactly one active connection and all declared uses
must be allowed by the author.

Sensitivity labels are declared by the human manager who publishes the query.
They are metadata, not automatic data classification. In the first slice, a
query version with `workflow` in `allowedUses` may expose only `public` and
`internal` columns. Publication rejects `workflow` use when a declared column
is `confidential` or `restricted`. A future confidential workflow grant or
run-output visibility policy requires explicit approval and is not part of
this record.

| Saved-query type | Runner value type | Reporting value type |
| --- | --- | --- |
| `text` | `text` | `text` |
| `integer` | `integer` | `integer` |
| `number` | `number` | `number` |
| `boolean` | `boolean` | `boolean` |
| `date` | `date` | `date` |
| `timestamp` | `date_time` | `date_time` (`ReportValueTypes.DateTime`), never raw `timestamp` |
| `null` | `null` | `null` |

Canonical saved-query placeholders are `:name`. The adapter parser maps them to
engine-native bound parameters without concatenating values into SQL:

| Engine | Stored placeholder | Native binding contract |
| --- | --- | --- |
| SQLite | `:name` | `:name` bound parameter |
| PostgreSQL | `:name` | Adapter-native bound name mapping (for example `@name`); no text substitution |
| SQL Server | `:name` | `@name` bound parameter |

Workflow and report consumers never send SQL. A workflow step config names
`connectionId`, `queryId` and optional `queryVersion` plus typed parameters. A
report definition binds a saved-query provider id and declared report fields.
If `queryVersion` is omitted, the runner resolves the current published version
and records that version in audit and source references. A pinned version must
still be published and not archived.

### 5.3 Read-only SQL policy

**Decision:** read-only enforcement is defense in depth across engine
enforcement, SQL and function validation, relation allowlists and host
binding. The host never interpolates values into SQL. SQLite has no database
role; a role-only assumption is not valid.

1. **Engine enforcement.** Operator documentation requires a read-only database
   identity for network engines. PostgreSQL uses `SELECT` grants only and a
   read-only session (`default_transaction_read_only = on` and a read-only
   transaction). SQL Server uses `SELECT` grants on approved ordinary tables
   (views are rejected at execution) and a read-only login;
   `ApplicationIntent=ReadOnly` alone is not treated as enforcement. For SQLite, `Mode=ReadOnly` and `PRAGMA query_only = ON` prevent
   writes but do not restrict relation reads. The SQLite adapter must install a
   `sqlite3_set_authorizer` callback (through `Microsoft.Data.Sqlite`/
   `SQLitePCLRaw`), or an equally strong hard relation and function allowlist,
   on every prepared statement and schema read. It denies non-allowlisted
   relation and column reads, writes, DDL, `ATTACH`/`DETACH`, `PRAGMA`,
   `load_extension`, temp objects, unknown functions and side-effect functions.
   Extension loading is disabled. The authorizer is mandatory even when the
   parser also validated the SQL.
2. **Query validation and parser.** Each published version must contain one
   statement and must be a `SELECT` or `WITH` query. Multi-statement text,
   DML/DDL, comments containing hidden statements, parameter placeholders that
   do not match the declared parameters, and `SELECT *` are rejected.
   Validation must cover CTEs, subqueries, joins, derived tables, set operations
   and comments; a view is permitted only when every base relation it reads
   resolves to the allowlist, otherwise views are rejected. `allowedTables`/
   `allowedSchemas` relation allowlists are enforced by validation and, for
   SQLite, also at runtime by the authorizer. Unresolved or ambiguous relation
   references fail closed with `database.query_unresolved`; there is no
   fallback to a database role.
   - **SQLite:** SQLite's prepared-statement compiler plus the authorizer is the
     parser and runtime enforcement. No separate SQL parser dependency is
     required for SQLite.
   - **PostgreSQL and SQL Server:** each adapter child (#1162/#1163) selected,
     licence/SBOM reviewed and named a SQL parser dependency before enabling the
     engine: PgSqlParser 2.1.0 (embedded libpg_query 18.1.0) for PostgreSQL and
     Microsoft.SqlServer.TransactSql.ScriptDom 180.154.0 for SQL Server. Regex
     or keyword lists alone are not sufficient. If no parser is approved, the
     engine remains unavailable and fails closed.
   Dialect-specific blocks include SQLite `ATTACH`, `DETACH`, `PRAGMA`,
   `VACUUM`, `REINDEX` and `load_extension`; PostgreSQL `COPY`, `DO`, `SET`,
   `CALL`, `LISTEN`, `NOTIFY` and transaction control; SQL Server `EXEC`,
   `EXECUTE`, `USE`, `MERGE`, `SELECT INTO`, `OPENROWSET`, `OPENQUERY`, `BULK`,
   `xp_` and `sp_`. Validation is conservative: if the parser cannot prove a
   statement is a read-only single query under its dialect, it refuses the
   query.
3. **Function and side-effect policy.** Each engine has an explicit allowlist of
   read-only scalar/aggregate functions. Unknown functions and functions with
   side effects or host access are rejected. The deny policy includes SQLite
   extension/file functions and `load_extension`; PostgreSQL file, large-object,
   connection, sleep and state-changing functions such as `pg_read_file`,
   `pg_ls_dir`, `pg_stat_file`, `dblink`, `lo_import`, `lo_export`, `pg_sleep`,
   `set_config`, `nextval`, `setval` and advisory-lock functions; SQL Server
   extended procedures, `WAITFOR`, `OPENROWSET`, `OPENQUERY`, `OPENDATASOURCE`,
   `BULK` and external access functions. No temporary tables, stored procedures
   or multiple statements are allowed.
4. **Parameter binding.** Saved-query SQL stores canonical named placeholders
   (`:name`). The adapter's parser maps each canonical placeholder to its
   engine-native parameter spelling (for example SQL Server `@name`) and binds
   typed values; it never rewrites values by string concatenation. The host
   validates supplied values against the declared parameter types, rejects
   missing/unknown/overlong parameters and never allows dynamic identifiers from
   packages or prompts. Parameter values never appear in audit, logs, errors or
   URLs.
5. **No write side effects.** The runner uses a read-only database session or
   SQLite authorizer and never runs `BEGIN` for writes, DDL, temporary tables,
   stored procedures or multiple statements. A read-only query has no durable
   write outcome, so no unknown-outcome retry exception is needed.

### 5.4 Optional schema discovery

**Decision:** schema discovery is bounded metadata only and is available only
to a human manager with `databases.read` or `databases.manage`.

- Discovery lists only relations named in the connection's explicit allowlist,
  plus their column names, database types and nullability, limited to 100
  relations, 500 columns and 100 KiB of metadata.
- Discovery does not list all schemas, other databases, roles, users, system
  catalogs, triggers or stored code. It returns no row values, comments,
  defaults or host paths.
- The management UI uses discovery to help an author declare output columns
  and parameter types. A saved query remains valid only when its SQL policy and
  all declared columns are explicitly checked; discovery never auto-generates
  a `SELECT *` query.
- Discovery runs under the same connection pool, read-only session, timeout
  (5 seconds), cancellation and safe error mapping as query execution. It is
  audited only as safe metadata (`database.schema.discovered` with counts), not
  with column names or values.

## 6. Vault, secret rotation and lifecycle

**Decision:** network database passwords use the managed runtime vault under a
new namespace. SQLite files have no vault secret.

- Vault reference: `vault://databases/{organizationId}/{connectionId}`, using
  safe organization and connection segments. The runtime vault entry name is
  `database-<sha256("databases/{organizationId}/{connectionId}")>` with the
  existing fixed-length hashed-entry pattern in `src/inference/storage/connections.py`.
  No secret material enters the entry name.
- New runtime admin routes, following the calendar and webhook secret routes:
  - `GET /v1/admin/databases/connections/{organizationId}/{connectionId}/secret`
    returns only `secretSet`, `restartRequired` and warning/status metadata;
  - `PUT` sets or removes the secret and never returns the value;
  - `POST .../secret/resolve` returns the value only over the admin runtime
    transport for host query dispatch, never to browsers or packages.
  All admin routes require `ApiScope.ADMIN`; new Python response models and
  Kiota generated client models match the existing secret contract. The host
  `ProviderSettingsTransport` gains matching methods and fails closed.
- The host stores only the reference in `database_connections.secret_reference`.
  Secret values live only in the encrypted runtime vault and in transient host
  memory during a connect. They never enter `databases.db`, API responses,
  workflow inputs/outputs, reports, logs, audit, diagnostics, errors, URLs or
  the query runner result.
- Secret status is available to a human manager with `databases.read`/`manage`.
  Setting, rotating or removing a secret is human-only `databases.manage`,
  requires an idempotency key and current ETag where applicable, writes audit
  under `credentials` (`database.connection.secret.updated`) with safe ids and
  action only, and disposes all pooled connections for that connection.
- Rotation takes effect on the next connect. In-flight queries keep their
  current connection until completion or timeout; new queries use the new
  secret. Removal makes network connections fail closed with
  `database.secret_missing` or `database.vault_unavailable`.
- No environment fallback exists. A missing, corrupt or unavailable vault
  refuses verification and execution; it never falls back to another
  connection, host environment variable or previous cached credential.
- Connection delete removes the vault entry before marking the row deleted. If
  vault removal fails, the delete fails visibly and the row remains active or
  disabled according to the last committed state. Organization purge removes
  each entry as described in §4.3. The SQLite file itself is never removed.

## 7. Adapter boundary and execution contract

### 7.1 Provider-neutral adapter contract

**Decision:** all engines implement one small contract owned by
`CronusFlow.Databases`; only the host runner calls it.

- `ValidateConfiguration(config)` validates only closed, non-secret fields
  against host-operator target policy and returns normalized config or safe
  validation errors.
- `ValidateQueryAsync(queryVersion, connectionConfig, cancellationToken)` runs
  the engine-specific SQL and function validation required by §5.3 and returns
  resolved relations or a safe policy error. A parser that cannot prove the
  statement fails closed.
- `VerifyAsync(connection, secret, cancellationToken)` opens a bounded
  read-only, pinned connection and runs an engine-safe read-only probe (for
  example `SELECT 1`) with no schema or row data. It returns only a safe
  outcome code and duration; it never returns server version strings, raw
  driver errors or host paths.
- `DiscoverSchemaAsync(request, cancellationToken)` returns bounded
  allowlisted relation and column metadata as described in §5.4.
- `ExecuteAsync(execution, cancellationToken)` runs one validated saved-query
  version with typed bound parameters, a read-only session or SQLite
  authorizer, a pinned destination, command timeout and cancellation token.
  It returns an `IDatabaseResultReader`-like stream of rows with declared
  column indexes and `truncated` state. Network adapters must connect to the
  host-pinned destination address while validating TLS against the declared
  server name; if the driver cannot do both, the adapter returns
  `database.pinning_unavailable` and does not connect. The adapter never binds
  values from user text into SQL and never formats an API response.

The adapter receives the resolved secret only in memory from the host runner.
It must not log the secret, SQL text, parameter values, row values or raw
driver exception messages. Exception details stay inside the adapter boundary
and map to stable safe error codes before leaving it.

### 7.2 Query runner contract

`DatabaseQueryService` is the only code that combines a connection, saved-query
version, caller authority and request limits. Its internal request has:
organization id, optional project id, connection id, query id, optional query
version, typed parameter dictionary, requested row limit, use (`workflow`,
`reporting` or `test`), caller principal/run identity, request/trace id and a
cancellation token.

The runner performs checks in this order before opening a connection:

1. Validate that the caller identity is active and belongs to the organization.
   For a workflow step, resolve the principal through the shared host-step
   contract; for a report, require the active human initiating identity and
   reject service/agent identities.
2. Re-check organization permission `databases.execute` (and for a project
   scope, project permission `workflow.execute` or `reporting.generate` as
   appropriate). For reporting, use the frozen active human identity and
   re-check at data resolution. For workflow, the executing service identity is
   authoritative when present and must itself hold `databases.execute` and the
   project permission; the delegating human initiator is provenance only and
   is not a fallback. Agent-initiated database runs are denied in the first
   slice. Re-check before every attempt and resume.
3. Load the saved query and active published version. Reject unknown,
   archived, disabled or cross-organization ids with a safe not-found or
   disabled error. Check `allowedUses` includes the requested use, the optional
   project scope matches the request project (or the query is organization
   scoped), and a pinned provider version/descriptor hash still matches when
   supplied.
4. Load the connection and require the same organization, active status and
   engine support. Confirm the query version's pinned connection id and project
   id match. Apply operator target policy.
5. For SQLite, validate the path under the operator-approved target root and
   open read-only; install the SQLite authorizer before preparing the query.
   For network engines, resolve the secret from the vault, resolve and pin an
   operator-approved destination address, revalidate all DNS answers, reject
   blocked ranges and verify TLS hostname/certificate requirements. Pool keys
   include organization, connection id, config version, secret version and
   pinned destination address; a changed version or address creates a new pool
   and disposes the old pool. If pinning is unavailable, fail closed with
   `database.pinning_unavailable`.
6. Validate the statement and parameters against the version definition and
   engine policy; reject unresolved relations/functions, missing, unknown,
   overlong or out-of-range values without echoing them.
7. Run audit preflight. If audit is unavailable, fail closed before executing.
8. Execute with the effective deadline (minimum of the query version timeout,
   workflow step or reporting request bound, and caller cancellation). Enforce
   row, byte and text caps before projection or sensitivity filtering. A row
   cap returns at most the requested rows with `truncated = true` and safe
   counts. A byte cap, text value over 20,000 characters before projection,
   timeout, cancellation or driver failure returns a safe failure and no
   partial result. Column count and declared types are checked against the
   published query version; extra or missing columns fail closed.
9. Project values to typed output (`text`, `integer`, `number`, `boolean`,
   `date`, `date_time`, `null`). A database `timestamp` maps canonically to
   `ReportValueTypes.DateTime` (`date_time`), not a raw `timestamp` string.
   Never return raw driver objects or arbitrary JSON. Record the query id,
   version, connection id, use, actor class, outcome, row count, byte count,
   duration and safe error code in mandatory audit. If final audit fails,
   discard the result and return `database.audit_unavailable`.

### 7.3 Limits, pooling and cancellation

**Decision:** the following limits are fixed in the foundation and may only be
lowered by a deployment setting; they may not be raised above these caps.

| Limit | Decision |
| --- | --- |
| Query text | 16 KiB UTF-8; one statement; no comments that hide additional SQL. |
| Parameters | 20 maximum; text values 500 characters; typed values bounded; no arrays, JSON blobs or nested objects in the first slice. |
| Columns | 50 declared output columns; explicit names and types; `restricted` columns cannot be exposed to workflows or reports; workflow use in the first slice permits only `public` and `internal` columns. |
| Rows | Query version default 1–1000; absolute maximum 5000 per execution. Workflow step and test preview can request no more than 1000 rows. A lower reporting limit still applies. |
| Result bytes | 16 MiB per query execution; workflow step output 1 MiB; test preview 256 KiB and 100 rows. Byte overflow fails closed rather than returning a partial object. |
| Text cell | 20,000 characters after type conversion and before projection or sensitivity filtering, matching Reporting `MaxTextLength`; longer values fail with `database.result_too_large` rather than silently truncating. |
| Timeout | Default query timeout 10 seconds; maximum 30 seconds. Connection open timeout 5 seconds; verification and schema discovery timeout 5–10 seconds. `CancellationToken` from the HTTP request, run cancellation or report worker cancels the driver command. |
| Pooling | Per-connection pool only; network engines maximum 5 open connections and 5-second acquisition timeout; SQLite maximum 2 read-only connections; idle lifetime 5 minutes; no pool reuse across config or secret version changes. |
| Concurrency | Per-organization network query concurrency 4 and host-wide active query executions 16; excess work waits up to the acquire timeout and then returns `database.busy`. |
| Schema discovery | 100 relations, 500 columns, 100 KiB metadata, 5-second timeout. |

Connection disable prevents new executions and cancels tracked in-flight
commands where the driver supports cancellation; the connection is disposed
after in-flight requests end or their deadline passes. Delete does not remove
audit history. There is no automatic retry inside the runner: a read-only query
has no write outcome, and retry is the caller's decision (a workflow retry or
report retry records its own audit attempt). A repeated workflow attempt
re-executes the same query version and parameters and is bounded by the same
caps.

### 7.4 Safe error contract

All management and execution errors use the existing Problem Details envelope
with a stable code and safe generic message. Raw driver messages, SQL text,
parameter values, row values, host names, file paths, connection strings and
stack traces are never returned. Proposed codes:

`database.validation_failed`, `database.not_found`, `database.disabled`,
`database.unsupported_engine`, `database.adapter_unavailable`,
`database.path_blocked`, `database.destination_blocked`,
`database.tls_required`, `database.connection_unavailable`,
`database.authentication_failed`, `database.secret_missing`,
`database.vault_unavailable`, `database.query_invalid`,
`database.query_blocked`, `database.parameter_invalid`,
`database.timeout`, `database.cancelled`, `database.busy`,
`database.result_limit_exceeded`, `database.result_too_large`,
`database.schema_limit_exceeded`, `database.audit_unavailable`,
`database.pinning_unavailable`, `database.query_unresolved`,
`database.principal_denied` and `database.internal_error`.

The management API maps validation failures to `400`, auth/scope failures to
`403`/`404` as with other organization resources, stale version to `412`,
disabled/missing resources to `404` or `409` as appropriate, vault/audit
unavailability to `503`, and unexpected driver failures to a safe `502`.
Execution callers receive safe error codes; workflow step diagnostics map them
to non-retryable or retryable bounded failures as defined by the step contract.

## 8. Egress, file-path and TLS policy

### 8.1 SQLite file-path boundary

**Decision:** SQLite files are operator-owned inputs under operator-approved
roots and targets. CronusFlow does not accept arbitrary absolute paths from
users.

- Host-operator configuration defines one or more approved
  `Database:SqliteRoot` directories and the targets assigned to each
  organization. An organization connection selects only an operator-approved
  target and a relative file under that target. A shared global root without
  per-organization target assignment is not valid for a multi-organization
  host because an organization manager could select another tenant's file. A
  single-operator local install may use one root only when that single-tenant
  limitation is documented. A default under the host data directory is allowed
  only if it is a dedicated child root and internal `app.db`, `runs.db`,
  `reporting.db`, `operations.db`, `calendar.db`, `webhooks.db`, `audit.db`,
  `inference.db`, `rate-limits.db` and `databases.db` remain denied.
- A connection names a relative file path with allowed extension `.db`,
  `.sqlite` or `.sqlite3`. Absolute paths, `..`, percent-encoded traversal,
  `file:` URIs, UNC paths, device names, directories and empty files are
  rejected.
- The host canonicalizes the approved target and candidate path and requires
  the result to stay inside the target. It rejects symbolic links, junctions
  and other reparse points in the path and re-checks identity before open where
  the platform supports it. The operator sets root and file permissions so the
  host process can read but not write them.
- SQLite opens with `Mode=ReadOnly`, pooling bounded, `PRAGMA query_only = ON`
  and no write pragmas. CronusFlow never creates a SQLite file, WAL or SHM
  file. Docs tell the operator to supply a stable file or quiescent copy when
  a live source uses WAL mode.
- The SQLite authorizer and SQL validator enforce the `allowedTables`
  allowlist, the function policy, view base-relation validation and the
  view/subquery/CTE restrictions in §5.3. Internal CronusFlow databases are
  never valid SQLite sources.

### 8.2 Network database boundary

**Decision:** network adapters use an explicit host-operator allowlist policy,
not the webhook public-only policy and not unrestricted private access. DNS
rebinding and address changes between validation and connection are prevented
by pinning; there is no accepted residual rebinding window.

- Host and port are explicit. Host operator configuration defines approved
  target hostnames/IPs, ports, allowed destination addresses, TLS trust roots
  and any documented private ranges. An organization connection selects only
  an operator-approved target. Host names must resolve to at least one approved
  IP, and every current answer must be in the operator allowlist. Literal IP
  hosts must be approved. No wildcard, CIDR range substitution or wildcard DNS
  name is accepted in the first slice. A workflow package or organization user
  cannot override host policy.
- Always blocked by the database-specific classifier: loopback
  (`127.0.0.0/8`, `::1`), unspecified, link-local (`169.254.0.0/16`,
  `fe80::/10`), cloud metadata addresses, multicast, broadcast, reserved/
  documentation ranges, IPv4-mapped/6to4/Teredo and other mapped forms.
  `PublicWebhookPolicy` is not the authority. RFC1918 and IPv6 ULA addresses
  are rejected by default and accepted only when host-operator configuration
  explicitly enables that private range and documents the allowlist. Private
  access is never a tenant or workflow toggle.
- TLS is mandatory for both network engines; plaintext is never available.
  PostgreSQL uses `SslMode.VerifyFull` with the declared server name as the TLS
  `TargetHost` and host trust roots. SQL Server uses mandatory encryption with
  certificate validation, `TrustServerCertificate=false` and
  `HostNameInCertificate` set to the declared server name. The host validates
  the certificate against `tlsServerName` or `host`; it never sets
  `TrustServerCertificate=true` or `sslmode=require` as a fallback.
- On every new connection, the host resolves and validates addresses, pins one
  approved destination address, and connects to that pinned address while
  retaining normal TLS server-name and certificate validation. If the driver
  cannot connect to the pinned address while validating the hostname and
  certificate, the adapter returns `database.pinning_unavailable` and fails
  closed. The host revalidates addresses for each new connection and when a
  DNS answer changes; no connection uses an unvalidated or changed answer.
  Connection pools are keyed by configuration version and pinned address, and a
  changed address disposes the old pool.
- No redirects, HTTP proxies, custom dialers, `OPTIONS`/session settings from
  user config, linked servers, `OPENROWSET`, SQL Server integrated auth or
  PostgreSQL `COPY` streams are allowed. Only the TCP host/port path is
  supported in the first network slice.
- The egress policy is separate from Operations webhook destination policy. It
  reuses resolver/transport seams but has its own blocked-address classifier,
  operator-owned allowlists, pinned destinations and mandatory TLS. It does not
  use `PublicWebhookPolicy` as authority and does not change or weaken existing
  webhook egress behavior.

## 9. Permissions, audit, API and UI

### 9.1 RBAC and route policy

**Decision:** add three organization-scoped permissions to `RbacCatalog.cs`
and explicit route policies for every management route.

| Permission | Scope and human rule | Built-in role decision | Use |
| --- | --- | --- | --- |
| `databases.read` | Organization; human routes only in the first slice | Owner, administrator, manager and contributor (not viewer) | List safe connection/query metadata, schema discovery summaries, verification status and secret status (never values). |
| `databases.manage` | Organization; human-only | Owner and administrator | Create/edit/delete connections, set/rotate/remove secrets, create/edit/publish/archive query versions, enable reporting/workflow use and test queries. |
| `databases.execute` | Organization; internal execution check, not a public route | Owner, administrator, manager and contributor; service identities require an organization role that grants it | Authorize a saved-query execution for reporting, workflow step or test. A project-scoped run also requires the matching project permission (`workflow.execute` for workflow, `reporting.read`/`reporting.generate` for reporting). |

- All management routes under `/api/organizations/{organizationId}/databases`
  are human-only in route policy, like webhook management. Cross-organization
  ids return `404`; a caller without the permission gets `403` with a safe
  message.
- `databases.execute` is never granted to `viewer`; a viewer cannot list
  connections or run a query step. A service identity with only the default
  `viewer` organization role cannot execute a query; the operator must grant
  an approved organization role explicitly and scope the saved query to the
  project or organization. Agent-initiated database workflow runs are denied in
  the first slice. A delegating human initiator is not a fallback for an
  executing service identity.
- Host policy for SQLite roots/targets, network allowlists and private ranges is
  operator-only. `databases.manage` lets an organization human choose among
  approved targets; it does not allow adding an unapproved host, range, private
  network or filesystem path. No workflow package or organization user can
  override host network policy.
- There is no public database route, no generic SQL endpoint and no route that
  accepts arbitrary SQL. The only SQL input is a human management write to a
  saved-query version, protected by `databases.manage`, CSRF checks, audit and
  ETag/idempotency rules.
- `databases.read` and `databases.execute` are organization-scoped; project
  scope is checked against the saved query's `projectId` and the caller's
  project permissions at execution. Do not add these permissions to
  `ProjectScoped` in the first slice; project grants alone cannot widen
  organization database access.
- New route policy entries live beside reporting/webhook route policy. Every
  route, including reads, has a policy; missing policy is a test failure.

### 9.2 Audit and redaction

Add one category, `databases`, to `AuditContract.Categories`. Secret changes
stay in `credentials`, matching existing vault behavior. Proposed mandatory
events use safe metadata only:

| Event | Key safe metadata |
| --- | --- |
| `database.connection.created`, `.updated`, `.disabled`, `.enabled`, `.deleted` | `organizationId`, `connectionId`, `engine`, `status`, `configVersion`; no host/path/secret. |
| `database.connection.secret.updated` (category `credentials`) | `organizationId`, `connectionId`, action `set`/`rotate`/`remove`; no value or reference body. |
| `database.connection.verified` | `connectionId`, `engine`, `outcome`, safe error code, duration; no server details. |
| `database.schema.discovered` | `connectionId`, relation count, column count, outcome; no column names. |
| `database.query.created`, `.version.published`, `.archived`, `.deleted` | `organizationId`, `queryId`, `queryVersion`, `connectionId`, allowed uses, project scope; no SQL text or column values. |
| `database.query.executed` | `organizationId`, optional project id, `connectionId`, `queryId`, `queryVersion`, use, actor class/ids, outcome, row count, bytes, duration, safe error code; no SQL, parameter values, row values or raw errors. |

- Management writes use audit preflight and rollback-safe recording. Query
  execution fails closed if audit preflight or final audit recording is
  unavailable. Denied attempts record `outcome = denied` with safe ids and no
  data values.
- Logs use the same rule: structured fields contain ids, engine, outcome,
  counts, duration and safe error code. Never log SQL text, raw parameter
  values, row values, passwords, vault entries, connection strings, raw driver
  exceptions, host paths or certificate details.
- `AuditRedaction.cs` and diagnostics redaction apply to every new field. A
  test asserts that SQL, parameter values, row values, passwords and paths
  never appear in audit, logs or error responses.

### 9.3 Management API outline

**Decision:** the public host API is management-only. There is no public
execution route.

| Route | Method | Permission and rules |
| --- | --- | --- |
| `/api/organizations/{organizationId}/databases/connections` | `GET` | `databases.read`; paged safe metadata, no secret or path/host secrets. |
| `/api/organizations/{organizationId}/databases/connections` | `POST` | `databases.manage`, human-only; `Idempotency-Key`; create metadata and optional initial secret reference separately. |
| `/api/organizations/{organizationId}/databases/connections/{connectionId}` | `GET`, `PATCH`, `DELETE` | `databases.read` for GET; `databases.manage` for PATCH/DELETE; ETag/`If-Match`, `Idempotency-Key`; delete removes vault entry and requires no published queries to be active. |
| `.../connections/{connectionId}/secret` | `GET`, `PUT`, `DELETE` | `databases.read` for status; `databases.manage` human-only for set/rotate/remove; status-only response, ETag for mutation where supported. |
| `.../connections/{connectionId}/verify` | `POST` | `databases.manage`; bounded read-only probe; safe result; audit. |
| `.../connections/{connectionId}/schema` | `GET` | `databases.read`; bounded allowlisted metadata; no rows. |
| `/api/organizations/{organizationId}/databases/queries` | `GET`, `POST` | `databases.read` / `databases.manage`; create query identity and draft version; `Idempotency-Key`. |
| `/api/organizations/{organizationId}/databases/queries/{queryId}` | `GET`, `PATCH`, `DELETE` | `databases.read` / `databases.manage`; ETag/`If-Match`; archive/delete rules. |
| `.../queries/{queryId}/versions` | `POST` | `databases.manage`; create a new draft version from a previous version; `Idempotency-Key`. |
| `.../queries/{queryId}/versions/{version:int}` | `GET`, `PUT` | `databases.read` / `databases.manage`; draft edit only with ETag/`If-Match`. |
| `.../queries/{queryId}/versions/{version:int}/publish` | `POST` | `databases.manage`, human-only; validates SQL policy, parameters, columns, limits and connection; audit. |
| `.../queries/{queryId}/versions/{version:int}/archive` | `POST` | `databases.manage`, human-only; audit. |
| `.../queries/{queryId}/versions/{version:int}/test` | `POST` | `databases.manage`, human-only; bounded preview (100 rows, 256 KiB), parameter values in body never logged; audit with counts only. |

In #1160, verify and schema routes validate request shape, permissions, target
policy and configuration contracts only. Until #1161 implements the SQLite
adapter, they return a safe `database.adapter_unavailable` and never open a
database. #1161 wires SQLite verify, schema discovery and execution; #1162 and
#1163 wire their network verify/schema/execution paths. #1160 is API-first;
the `/databases` UI and accessibility scan are deferred to a separate approved
UI slice and are not acceptance criteria for #1160–#1165.

Management writes use the repository's `Idempotency-Key`, ETag/`If-Match`,
Problem Details and audit conventions. The host API, `openapi.app.json` and
generated UI schema change only in child issues that add these routes. The
runtime admin secret routes update `src/inference/api/schemas.py`,
`src/inference/api/routes.py`, `openapi.json` and the generated Kiota models as
required by the repository contract checks.

### 9.4 UI outline

**Decision:** the `/databases` administrator page is a later approved UI slice,
not part of #1160–#1165. When implemented, it appears in the primary
navigation for humans with `databases.read`; management controls require
`databases.manage`. No SQL console is exposed to workflow users or packages.

- **Connections** tab: list safe metadata and secret status; create/edit
  engine-specific fields; SQLite file picker limited to the operator-approved
  targets assigned to the organization; network target picker limited to
  operator-approved hosts/ports; TLS settings; read-only display of any
  operator-approved private-network option (no tenant opt-in); one-time masked
  secret set/rotate/remove with confirmation; verify; enable/disable; delete.
  No control lets a tenant add a private range, network target or filesystem
  root.
- **Saved queries** tab: list query versions and allowed uses; editor for SQL
  text, typed parameters, declared output columns and limits; bounded test
  preview; publish/archive with confirmation; project scope and
  reporting/workflow toggles. A query cannot be enabled for reporting or
  workflow until its version validates and its connection is active.
- Loading, empty, permission-denied, stale/ETag conflict, vault unavailable,
  path/egress blocked, result cap and general error states are rendered in
  place. Secret values are never shown after save, in HTML, in status or in
  test results. The preview shows only returned declared columns and explicit
  truncation metadata, with a notice that rows are not stored by the
  databases module.
- The page is keyboard-accessible, has labelled fields and dialogs, and adds a
  `/databases` scan to the existing accessibility test matrix. UI screenshots
  and help links update with the child UI slice.

## 10. Workflow step contract (#1164)

**Decision:** add `database.query@1.0.0` as a host-mediated platform step. It
calls only approved saved queries.

- **Catalog contract.** Add `database.query@1.0.0` to
  `CronusFlow.Core.Workflows.WorkflowStepTypes.Platform` and add the
  `database-query` 1.0.0 capability to `WorkflowCapabilities.Platform`. The step
  declares runtime `python` to keep the existing one-runtime package rule and
  keep it usable beside ordinary steps, but the one shared Conductor/Core
  host-step contract (X1/A1, first owned and used by #1148) intercepts it before
  `IWorkflowStepRuntime.ExecuteAsync`. #1164 reuses that contract and does not
  add a second seam. The Python handler registry gets a fail-closed handler
  that returns a safe failed result for host-only steps; it never accepts SQL,
  connection strings or credentials and never opens a database. Package
  validation and capability catalog tests cover the new type.
- **Configuration.** Required `connectionId` and `queryId`; optional
  `queryVersion` and `rowLimit` (1–1000). No `sql`, `sqlText`, `host`,
  `port`, `path`, `password`, connection string, driver or arbitrary config
  keys are allowed. Unknown keys fail package validation.
- **Inputs and outputs.** The only input port is `parameters` (object of
  declared query parameter values; absent or empty for no parameters). The
  output ports are `rows` (object with an array of declared column rows),
  `rowCount`, `truncated`, `queryId` and `queryVersion`. No database handle,
  connection object or raw driver value is exposed.
- **Host execution and shared seam.** `WorkflowRunService` receives the one
  shared host-step contract injected once (not a module-specific seam). The
  contract owns step start/finish, attempt key, lease heartbeat/recheck,
  cancellation, output commit and safe diagnostics. The host executor resolves
  the principal in this order: (1) an active `ExecutingServiceIdentityId` when
  present is the authoritative principal and must itself hold
  `databases.execute` and the matching project permission; (2) otherwise an
  active human `InitiatedByUserId` is the principal and must hold those
  permissions; (3) any `ExecutingAgentId` run is denied in the first slice with
  `database.principal_denied`. A delegating human initiator is provenance only
  and is not a fallback when the service principal fails authorization. The
  executor re-checks on every attempt, resume and lease renewal. A lost lease,
  cancellation or expired run aborts the database command and does not commit a
  partial result. Missing organization scope, missing permission, archived
  query, wrong project scope or disabled connection fails the step with a safe
  non-retryable diagnostic.
- **Workflow data visibility.** Sensitivity labels are manager-declared. A
  query version allowed for `workflow` may expose only `public` and `internal`
  columns in the first slice; `confidential` and `restricted` columns are
  rejected at publish and at execution. Because workflow outputs are stored in
  run outputs under existing run retention and visible to project run readers,
  no confidential grant or redaction path is added here. Allowing confidential
  workflow data requires a separately approved output-visibility design.
- **Retries and idempotency.** Read-only execution has no external write to
  repeat. Each workflow attempt executes the same immutable query version and
  parameter values under a fresh audit event and deadline. The runner does
  not retry automatically. The workflow retry policy controls repeated
  attempts; each output is bounded and stored in the run according to existing
  run retention. No row values, SQL or parameters are placed in audit metadata
  or diagnostics; row values exist only in bounded run outputs under their
  existing access and retention rules.
- **Runtime alignment.** `WorkflowApiService` exposes the new step type and
  capability in catalog metadata. Python runtime contract tests assert that
  the shared fail-closed handler exists for compatibility and refuses direct
  execution, and that no SQL or secret appears in the runtime request/response.
  A host-side failure before runtime dispatch never sends the step to Python.
  The shared contract keeps runtime compatibility bypass and one-runtime
  package validation consistent with #1148.

## 11. Reporting provider contract (#1165)

**Decision:** approved saved queries with `allowedUses` containing `reporting`
become explicit host `IReportDataProvider` entries through a dynamic,
organization/project/principal-aware reporting provider catalog and resolver.
Report definitions and templates never contain SQL or credentials.

- **Dynamic catalog and provider identity.** The first slice extends the
  reporting catalog path beyond the static `ReportCatalogDefaults` set. Add a
  dynamic provider resolver used by `ReportPublicationService`, the
  organization/project catalog routes, preview, provider registry and report
  binding validation. A published saved query that is active, connected to an
  active connection and allowed for reporting is exposed as provider id
  `database.<queryId>`. The published report binding persists `queryVersion`
  and `descriptorHash`; descriptor/version mismatch fails closed with a safe
  provider-changed error. Catalog routes include a provider only when the
  caller has the reporting and database permissions and organization/project
  scope in the matrix below; project-scoped queries appear only in that
  project's catalog. The catalog exposes declared labels, types, sensitivity
  and parameter definitions. It does not expose connection host/path, secret
  status, raw SQL or raw schema. Existing static providers keep their current
  contracts and permissions.
- **Descriptor and type mapping.** Saved-query column types map explicitly to
  existing `ReportValueTypes`: `text`→`text`, `integer`→`integer`,
  `number`→`number`, `boolean`→`boolean`, `date`→`date`, and database
  `timestamp`→`ReportValueTypes.DateTime` (`date_time`), never a raw
  `timestamp` string. Reporting parameter type `timestamp` is normalized to
  `date_time` at the provider boundary; saved-query parameters and report
  parameters use the same typed validation and allowed-values rules. Limits are
  the minimum of the query's 20 parameters, reporting's 50-parameter cap and
  the 500-character text parameter cap. Sensitivities map to existing report
  rules: `restricted` fields are never reportable; `confidential` fields require
  existing `GrantedConfidentialFields` authorization; `public` and `internal`
  fields project normally. Labels are manager-declared. A query column or
  parameter descriptor change requires a new query version and a new compatible
  report definition version.
- **Resolution and exact permission matrix.** `ReportingDataProviders` composes
  the saved-query provider with `ReportingRbacDataAuthorizer` and the existing
  reporting permissions. The frozen report-generation identity must be an
  active human; service and agent identities are rejected. Before query
  execution, re-check all permissions at data resolution:

  | Provider scope | Existing reporting checks preserved | Additional database check |
  | --- | --- | --- |
  | Organization | Organization `reporting.read` + `operations.read` in `DemandOrganization`; existing generation caller retains organization `reporting.generate` + `reporting.read` + `operations.read` | Organization `databases.execute` for the active human initiating identity |
  | Project | Project `reporting.read` + `project.read` in `DemandProject`; existing generation caller retains project `reporting.generate` + `reporting.read` + `project.read` | Organization `databases.execute` for the active human initiating identity, plus query `project_id` matching the report project |

  The provider calls `DatabaseQueryService` with use `reporting`, the query
  version's parameter values, report row limit and reporting timeout/byte caps.
  It returns a bounded typed `ReportDataset`, with source references containing
  the provider/query id, query version, descriptor hash, organization/project
  ids and `asOf`.
- **Caps and retention.** Effective limits are the minimum of the query
  version, `ReportingLimits`, the report definition's binding limits and
  `ReportLimits`. The database runner checks row, byte and text caps before
  projection or sensitivity filtering: any text value over 20,000 characters
  fails with `database.result_too_large` before a report projection can hide or
  truncate it. The existing report snapshot retention (30 days by default) and
  output limits apply; `databases.db` stores no result rows. Mandatory audit
  records safe execution metadata and provider errors map to existing
  reporting safe errors without SQL, parameters, row values or credentials.
- **No new reporting scheduler or renderer.** #1165 uses the existing durable
  reporting worker, preview, snapshot, lineage, render and download paths.
  Report definitions remain versions with explicit provider bindings and
  fields. No external delivery or arbitrary SQL is added.

## 12. Threat model and controls

| Threat | Example | Control | Residual risk |
| --- | --- | --- | --- |
| SQL injection or write through parameters | Prompt or upstream workflow data contains quotes, `; DROP`, or a subquery. | Typed parameter binding; no interpolation; single read-only statement validation; read-only database role/session where available; SQLite authorizer; query_only; no SQL from packages or prompts. | A compromised human with `databases.manage` can author a harmful read query; read-only engine controls, authorizer, allowlist, caps and audit limit impact. |
| Destructive SQL from a compromised manager | Manager saves `DELETE`, `EXEC`, `ATTACH`, a hidden view or a side-effect function. | Validation rejects non-read-only statements, non-allowlisted relations/functions and unresolved references; database role grants only `SELECT`; SQLite authorizer denies writes/DDL/ATTACH/PRAGMA/load_extension/temp/side effects; audit records publish/version. | A role misconfigured with write access could allow writes if validation is bypassed; operator prerequisite, SQLite authorizer and verification tests mitigate. |
| SSRF, DNS rebinding or internal service access | Connection points at metadata IP, localhost, private network, or DNS rebinds between validation and connect. | Operator-owned host/port/address allowlists; database-specific blocked-address classifier; private ranges only by documented host-operator configuration; resolve and pin an approved destination address while keeping TLS hostname/certificate validation; revalidate on new connections; fail closed if pinning is unavailable; TLS required; no redirects; no tenant or workflow override. | No residual DNS-rebinding window is accepted. If a driver cannot pin while validating TLS, it returns `database.pinning_unavailable` and does not connect; OS/resolver compromise remains outside the host trust boundary. |
| Workflow data exposure through run outputs | A query with a confidential/restricted column is attached to a workflow and rows persist in run outputs visible to project run readers. | `workflow` use permits only public/internal columns in the first slice; confidential/restricted columns rejected at publish and execution; manager-declared labels documented; bounded output and existing run retention. | Labels are manager-declared and can be incomplete; no confidential workflow grant exists until a separate output-visibility design is approved. |
| Credential disclosure | Password leaks through API, logs, audit, backup or query error. | Vault-only storage with hashed entry; admin-only runtime routes; host in-memory resolution only; status-only responses; redaction; no environment fallback; no secrets in generated packages or outputs. | Full-instance backup includes encrypted vault; host/OS compromise remains out of scope and requires backup and host protection. |
| Cross-organization data access | Caller uses another organization's connection, query or report id. | Organization-bound ids and `404`; re-check org/project scope at management and execution; no global connection pools or query cache. | A user with both org memberships can access both as authorized; audit identifies the scope. |
| SQLite path escape, cross-tenant file read or internal DB read | Path contains `..`, symlink or points at `reporting.db` or another organization's target. | Operator-approved per-organization SQLite roots/targets; organization selects only approved target; canonical containment; symlink/reparse rejection; internal DB deny list; read-only open; regular file check; authorizer limits relations. | TOCTOU on a malicious local filesystem actor is outside the host trust boundary; operator owns root permissions and target assignment. |
| Resource exhaustion | Huge result, long query, too many concurrent queries or schema dump. | Row/byte/column/time/parameter caps; streaming stop; timeouts and cancellation; bounded pool/concurrency; schema caps; audit fail-closed. | Large but within-cap queries consume bounded CPU/IO; operators can lower caps per deployment. |
| Audit or redaction bypass | SQL or row values included in metadata or logs. | Closed event metadata allowlist in `DatabaseQueryService`; audit redaction tests; no raw driver exceptions leave adapter. | Logs from third-party driver internals are suppressed by adapter exception mapping and logger configuration; dependency risk remains. |
| Malicious or vulnerable driver | Optional adapter package supply-chain issue. | Dependency review and lock file; adapters behind closed factory; no dynamic plugin loading; optional SQL Server adapter disabled until configured; SBOM checks. | Live driver vulnerabilities require normal dependency update process; no paid dependency added by default. |
| Denial of service through user test preview or reporting | Repeated test/report queries overload a source. | Human-only test with hard 100-row/256 KiB caps; organization/host concurrency limits; per-query timeout; audit; optional rate limiting at route. | External database load must be sized by operator; source-side role/resource limits remain operator responsibility. |

Additional invariants:

- Packages cannot contain database driver code, passwords, SQL or connection
  strings. Prompts cannot become SQL. Reports cannot bind arbitrary fields or
  issue SQL outside the dynamic provider catalog.
- No workflow package or organization user can override host network, private
  network or SQLite target policy.
- Workflow database steps deny agent identities in the first slice; an
  executing service identity is authoritative and must hold its own
  permissions. A delegating human initiator is not a fallback.
- Workflow-use queries expose only public/internal columns in the first slice;
  confidential/restricted columns require a separate approved output-visibility
  design.
- Read-only queries do not write to the external database. No outbox, durable
  job or unknown-write exception exists for this feature.
- The default SQLite slice needs no network egress, paid service or external
  account. A live external PostgreSQL or SQL Server check is not claimed until
  performed and recorded as external evidence.
- This slice assumes one host process with local stores and per-host pools. It
  does not claim multi-instance, shared-state or SaaS readiness.

## 13. Limits, non-goals and reopen conditions

**Non-goals for the approved first path:**

- No generic SQL console, ad hoc query API, database schema editor, table or
  row browser, database migration or ETL tool.
- No write, DDL, DML, stored procedure execution, temporary tables, linked
  servers or cross-database queries in the first slice.
- No Oracle, MySQL, MariaDB, cloud warehouse or vector database adapter in
  this design. Reopen with a new design record if needed.
- No arbitrary connection string or driver option; no Windows integrated auth,
  SSH tunnel, VPN management, client certificate or IAM token auth in the first
  slice. Add those only with a design amendment.
- No full schema crawl, system catalog browsing, result caching or result table
  in `databases.db`. No database-to-database copy.
- No external report delivery, new scheduler, new renderer or write-back from
  workflow packages.
- No live external database acceptance claim from deterministic tests. SQL
  Server Express/Developer licensing is not a production entitlement; customers
  must supply a production licence where required.

**Reopen conditions:** a request to execute arbitrary SQL or expose a SQL
console requires a new threat model and approval; an additional engine or
authentication method requires an adapter contract review; any need to store
result rows requires a retention and privacy design; any change to row/byte
caps above the fixed ceilings requires security review; any change to SQLite
root, network target, private-network or DNS-pinning defaults requires an
explicit policy decision; allowing confidential data in workflow outputs or
agent-initiated database steps requires a separately approved policy; a claim
of multi-instance, shared-state or SaaS readiness requires an implementation
and verification design.

## 14. Acceptance mapping

### 14.1 Mapping to issue #1134

| Acceptance criterion or question | Where addressed |
| --- | --- |
| Choose adapter boundary, query model and security controls; explain why existing provider/integration boundaries are or are not sufficient. | §2 evidence, §3 options/decision, §5 saved-query and SQL policy, §6 vault, §7 adapter/runner, §8 egress/path policy. Reporting providers are reusable for #1165 but have no general connection/vault/query lifecycle; Operations integrations are a closed automation catalogue, not a saved-query engine. |
| Organization-owned connection metadata and credentials only through managed vault. | §4 tables, §5.1 configuration, §6 vault namespace/status/rotation, §9 API/UI. |
| Connection pooling, timeout and lifecycle. | §6 rotation, §7.2 execution order, §7.3 pooling/limits, §4.3 disable/delete/org purge. |
| Read-only enforcement through database roles where available, SQLite authorizer, SQL/function validation and query validation; saved parameterized queries; no arbitrary SQL from packages or prompts. | §5.2 versioning, §5.3 SQL policy and parser/function rules, §7.2 binding and checks, §8.1 SQLite authorizer, §10 step contract, §11 reporting provider. |
| Result caps (rows, bytes, fields), cancellation/time bounds, schema discovery and error sanitization. | §5.4 schema discovery, §7.2 runner contract, §7.3 limits table, §7.4 safe errors, §9.2 redaction. |
| Egress/SSRF policy, pinned DNS destinations and network allowlists; SQLite approved target boundaries and operator ownership. | §5.1 operator targets, §8.1 SQLite path boundary, §8.2 network database boundary, §12 threat model. |
| Permission, audit and secret rotation model; reusable workflow step boundary. | §6 secrets, §9.1 RBAC, §9.2 audit, §10 workflow step, §11 reporting provider. |
| SQLite first slice, then PostgreSQL and SQL Server licensing constraints. | §1 constraints, §3.2 adapter scope, §8.2 TLS/egress, §13 non-goals, §15 child mapping. |
| Threat model, vault, RBAC, audit, limits, error and compatibility decisions. | §6–§9, §12–§13, §15 compatibility notes. |
| Follow-up issues split a read-only SQLite slice from additional adapters and include independent test criteria. | §15.1–§15.6. |

### 14.2 Compatibility and migration notes

- Additive only: new `databases.db`, new `CronusFlow.Databases` library and host
  module, new runtime admin routes and generated models, new host routes and
  OpenAPI/schema artifacts, new RBAC permissions and route policies, one audit
  category, one capability and one step type. No existing module database or
  table changes.
- Existing Operations integrations, calendar connections, webhooks and report
  providers keep their current contracts and behavior. Existing workflow
  packages remain valid because no required capability or step type changes.
- Full-instance backup format remains version-compatible; new `databases.db`
  snapshot and organization id validation are required before claiming backup
  coverage. Partial host backup excludes `databases.db`. Old backups without
  `databases.db` restore with an empty `databases.db` and no database metadata.
  Restore uses explicit schema migration and leaves every network connection
  disabled and unverified until a human runs verify. Full-instance restores
  with encrypted vault entries fail closed until the vault is available; they
  never fall back to environment secrets or auto-enable a connection.
- Existing `openapi.app.json`, `openapi.json`, generated C# client and generated
  UI schema drift checks require regeneration in the child issue that adds the
  routes. Existing docs links and provenance rules apply to any new docs; no
  new binary assets are introduced by #1160–#1165 unless a later UI slice adds
  screenshots.

## 15. Mapping to child implementation issues

Issue #1160 is implemented as the API-first foundation described below. Child
issues #1161–#1165 are implemented and closed in `main`. Each child is
independently testable and does not add workflow-package-specific database
code.

### 15.1 #1160 — Connection, saved-query and security policy foundation

**Scope:** create `CronusFlow.Databases` and the host Databases layer; define
and implement the `databases.db` schema/migrations with pinned version
targets/descriptor hash and concrete constraints/triggers; implement connection
metadata and validation against operator-owned target/private-range policy,
saved-query identities and immutable version records, SQL/parameter/column/
limits policy contracts, RBAC permissions and route policies, audit
category/events and redaction tests, the vault namespace and admin runtime
routes with host transport and generated models, SQLite approved-target path
policy, network egress policy contracts (database-specific blocked-address
classifier and destination pinning contract), and management CRUD routes plus
verify/schema route contracts that validate policy and return safe
`database.adapter_unavailable` until adapters exist. #1160 is API-first; the
`/databases` UI is deferred. Add `databases.db` to full-instance backup/restore
organization validation, reset-owner and organization purge with vault cleanup,
old-archive and restore-disabled rules. Add no engine execution or SQLite
verify/schema/execution; those belong to #1161 and #1162/#1163.

**Independent test criteria:** metadata round-trip and org isolation; schema
migration and backup/restore/purge/reset-owner tests, including vault-before-row
ordering, failed-vault preservation, old archive empty state and partial-backup
exclusion; published-version edit/delete/retarget rejection by database triggers
and ETag `412` conflict tests; vault set/rotate/remove/status and
unavailable/corrupt fail-closed
tests with no plaintext; RBAC route-policy and cross-org denial tests; SQL
policy rejects multi-statement/DML/DDL, function/relation violations and
parameter shape errors; path and egress policy rejection tests (traversal,
symlink, internal DB, operator target assignment, blocked/mapped addresses,
TLS/allowlist/private operator policy, pinning fail-closed); verify/schema routes
return `database.adapter_unavailable` without opening a database; audit/
redaction/log tests contain no secrets, SQL, values or paths; OpenAPI and
generated-type drift checks pass.

### 15.2 #1161 — Read-only SQLite adapter and bounded query runner

**Scope:** implement `IDatabaseAdapter` SQLite adapter, SQLite parser/authorizer
and `DatabaseQueryService` runner over #1160 records; implement SQLite verify and
schema discovery routes; read-only file open (`Mode=ReadOnly`, `query_only=ON`),
mandatory `sqlite3_set_authorizer` relation/column/function allowlist (or equally
strong control), view base-relation validation or view rejection, canonical
`:name` placeholder binding, operator-approved target enforcement, row/byte/
field/timeout/cancellation caps checked before projection, explicit truncation/
cap errors, bounded allowlisted schema discovery, safe error mapping, mandatory
execution audit, human-only test preview and shared contract tests for later
adapters. Enforce public/internal workflow sensitivity and reject confidential/
restricted workflow-use versions. No PostgreSQL/SQL Server driver, no workflow
step and no reporting provider.

**Independent test criteria:** temp SQLite database tests for read-only/write
rejection and non-allowlisted relation reads through views, subqueries, CTEs,
joins, derived tables and functions; `ATTACH`, `PRAGMA`, `load_extension`, temp
objects, DDL/DML and side-effect functions rejected; outside-target/traversal/
symlink/deny-list denial; typed parameter binding and injection attempts;
pre-projection caps and text/cell cap failure; timeout and cancellation; schema
metadata bounds and sanitized errors; audit contains no row values/parameters/
SQL; concurrent pool/disable/delete behavior; test preview caps and no stored
rows; SQLite verify/schema execution tests pass.

### 15.3 #1162 — Optional read-only PostgreSQL adapter

**Scope:** add an approved PostgreSQL client dependency and a licence/SBOM-
reviewed PostgreSQL SQL parser or bounded engine grammar after review; implement
the adapter contract with operator-approved targets, pinned destination address
while preserving `verify-full` TLS hostname/certificate validation, database-
specific blocked-address classifier, documented private-network policy,
read-only session/role expectations, function/side-effect allowlist, pooling and
lifecycle, parameter binding, caps checked before projection, verify/schema/
execution paths, bounded schema discovery and safe error mapping; document
self-hosted PostgreSQL prerequisites and least-privilege role setup. If the
driver cannot pin the destination while validating TLS, return
`database.pinning_unavailable` and do not connect. If no parser is approved,
the adapter remains unavailable. The adapter is optional and unavailable until a
PostgreSQL connection is configured. Deterministic fake-protocol/unit tests and
opt-in local PostgreSQL integration tests are required; live external
acceptance is external evidence and is not claimed.

**Independent test criteria:** shared adapter contract tests; TLS/auth failure,
wrong-server-certificate rejection and pinned-address TLS validation;
blocked/mapped/6to4/Teredo/loopback/metadata/private-policy/allowlist/DNS-change
cases; fail-closed pinning unavailability; read-only transaction and write
rejection with a limited role; parser/function policy rejects unresolved
relations, hidden view/subquery/CTE reads and side-effect functions; placeholder
mapping, caps, timeout/cancellation, schema bounds and sanitized errors; pool
disposal on config/secret/disable/delete/address change; no credential or row
value leaks; licence/SBOM checks pass; local integration tests pass when a
PostgreSQL server is available and are documented as required for adapter
verification.

**Implementation (2026-12-28):** added `Npgsql` 10.0.4 (PostgreSQL licence) and
`PgSqlParser` 2.1.0 (MIT; embedded libpg_query notices in
`docs/third-party-notices.md`). Saved-query `:name` placeholders validate as
PostgreSQL `$n` and bind as native `@name` parameters. Connections use the
pinned address with `SslMode.VerifyFull` and a TLS callback that sets
`TargetHost`, set `default_transaction_read_only=on` and
`search_path=pg_catalog`, and begin a read-only transaction. Execution checks allowlisted relations against
`pg_class.relkind` and permits only ordinary or partitioned tables (`r`/`p`);
views and other relation kinds fail closed with `database.query_unresolved`.
Pools are bounded, keyed by organization, connection, config version and pinned
target, and disposed on secret or connection changes, organization removal and
cancellation; verify, schema discovery and execution share the per-connection
cancellation gate. Opt-in local integration tests use
`CRONUSFLOW_TEST_POSTGRES_*` and skip without an operator-supplied server; live
external acceptance is not claimed.

### 15.4 #1163 — Optional read-only SQL Server adapter

**Scope:** add an approved SQL Server client dependency and a licence/SBOM-
reviewed T-SQL parser or bounded engine grammar after review; implement the same
adapter contract for TCP host/port only with operator-approved targets, pinned
destination address with mandatory encryption and certificate validation,
database-specific blocked-address classifier, documented private-network policy,
read-only login/role expectations, function/side-effect allowlist, pooling/
lifecycle, canonical `:name` to native placeholder binding, caps checked before
projection, verify/schema/execution paths, bounded schema discovery and safe
error mapping. If the driver cannot pin the destination while validating TLS,
return `database.pinning_unavailable` and do not connect. If no parser is
approved, the adapter remains unavailable. Keep the adapter optional and
disabled until configured. Document that production SQL Server licensing is a
customer cost, Express/Developer editions are not production-equivalent, and
live external SQL Server verification is external evidence. No Windows
integrated auth, named pipes, shared memory, LocalDB or arbitrary connection
strings.

**Independent test criteria:** shared adapter contract tests; TLS/auth failure,
certificate validation and pinned-address TLS; blocked/mapped/6to4/Teredo/
loopback/metadata/private-policy/allowlist/DNS-change cases; fail-closed pinning
unavailability; read-only role and write rejection; parser/function policy
rejects unresolved relations, hidden view/subquery/CTE reads, `xp_`/`sp_`,
`OPENROWSET`/`OPENQUERY`, `WAITFOR` and side-effect functions; placeholder
mapping, caps, timeout/cancellation, schema bounds and sanitized errors; pool
disposal and lifecycle; no credential/row value leaks; licence/SBOM checks and
docs cover customer licensing; opt-in local SQL Server integration tests pass
when available and are documented as required for adapter verification.

**Implementation (2026-12-28):** added `Microsoft.Data.SqlClient` 7.1.2 (MIT)
and `Microsoft.SqlServer.TransactSql.ScriptDom` 180.154.0 (MIT). The owner
approved a narrow exception on 2026-12-28 for the transitive proprietary Windows
native package `Microsoft.Data.SqlClient.SNI.runtime` 7.1.2; the exact entry
is in `docs/supply-chain/licence-exceptions.json` and is not legal clearance.
Connections use `tcp:<pinned>,<port>`, mandatory encryption,
`TrustServerCertificate=false`, `HostNameInCertificate`, no integrated
authentication and `ApplicationIntent=ReadOnly`; the configured login must be
read-only. ScriptDom validates single SELECT/CTE queries, allowlisted functions
and fully schema-qualified allowlisted relations, and canonical `:name`
placeholders bind as `@name`. Catalog checks permit only ordinary user tables
(`sys.objects.type = 'U'`, trimmed for fixed-width `char(2)`); views are
rejected fail-closed at execution. Each `OpenSessionAsync` creates an
independent `SqlConnection` from a source-scoped connection string, and source
`Dispose` calls `SqlConnection.ClearPool` for that connection string so changed
secrets/configurations or organization removal clear the old native pool.
Pools are bounded and disposed on secret or connection changes, organization
removal and cancellation; verify, schema discovery and execution share the
per-connection cancellation gate. The adapter is optional and fails closed until
configured. Operator docs cover least-privilege logins, TLS and customer SQL
Server licensing. Opt-in local integration tests use
`CRONUSFLOW_TEST_SQLSERVER_*` and skip without an operator-supplied server; live
external acceptance is not claimed.

### 15.5 #1164 — Host-mediated database query workflow step

**Scope:** add capability `database-query` and step type `database.query@1.0.0`
to the platform catalog, package validation and generated platform capability
metadata; reuse the one shared Conductor/Core host-step contract owned/first
used by #1148 and inject it once in `WorkflowRunService`; add the host executor,
runtime catalog alignment and fail-closed Python handler; enforce config keys
(`connectionId`, `queryId`, optional `queryVersion`, `rowLimit`), typed
`parameters` input only, declared output ports, project/organization scope,
principal resolution and permission re-checks at every attempt/resume, lease and
step start/finish lifecycle, cancellation, agent denial, public/internal
workflow sensitivity, bounded output, safe diagnostics, per-attempt audit and
documented retry/limit behavior. No SQL, host, connection string or secret may
cross the step contract. Add tests for package validation and host execution,
including mixed Python and host steps under the one-runtime rule.

**Independent test criteria:** packages cannot supply SQL/host/credentials;
only approved saved queries on active connections in the matching
organization/project run; executing service identity is authoritative and must
hold its own permissions; delegating human is not a fallback; agent-initiated
runs are denied; missing org/permission/archived query/disabled connection fails
closed; public/internal workflow policy rejects confidential/restricted columns;
row/column/byte caps, pre-projection text cap, truncation, timeout, cancellation
and lease loss tested; retry attempts execute the same immutable version and
record separate safe audit; runtime handler refuses direct execution and no
secret/row/SQL appears in runtime contracts or diagnostics; shared seam,
host/runtime catalog contract tests and docs example pass.

### 15.6 #1165 — Saved queries as reporting data providers

**Scope:** extend the reporting provider catalog path from static
`ReportCatalogDefaults` to a dynamic organization/project/principal-aware
resolver used by `ReportPublicationService`, organization/project catalog
endpoints, preview, provider registry and report binding validation; add
saved-query provider entries from active queries with `reporting` use; persist
pinned `queryVersion` and `descriptorHash` in the published report binding/store;
map declared columns/types/sensitivity and parameters to
`ReportDataProviderContracts` with canonical `timestamp`→`date_time`; call
`DatabaseQueryService` with reporting use and active human initiating identity;
enforce exact reporting permissions (`reporting.read` + `operations.read` at
organization or `reporting.read` + `project.read` at project) plus organization
`databases.execute` (and project/query match), org/project scope, reporting and
query limits checked before projection, sensitivity filtering, safe errors,
source references and execution audit; update preview/operator docs. No
arbitrary SQL, new renderer, scheduler or external delivery.

**Independent test criteria:** only active approved reporting queries appear in
the correct organization/project/principal-aware catalog; catalog metadata
excludes raw SQL/host/path/secrets; report definitions bind declared
fields/parameters only; parameter binding/type mapping (including
`timestamp`→`date_time`) and typed validation; pre-projection row/byte/column/
text/timeout/cancellation caps and truncation; restricted fields excluded and
confidential grants enforced; exact org/project permission matrix tests and
cross-organization/project denial; provider descriptor/version mismatch fails
closed; source refs and audit contain no row values/parameters/credentials;
reporting preview and generation tests pass; docs and help links update.

### 15.7 Dependency summary

- #1160 depends on this amended record, its review and explicit implementation
  approval, plus existing vault/RBAC/audit infrastructure. It is implemented.
- #1161 depends on #1160 and establishes the shared adapter contract tests and
  SQLite authorizer/parser tests.
- #1162 and #1163 depend on #1160 and #1161; each adds one optional dependency,
  an approved SQL parser and engine-specific policy/tests behind the same
  contract. They are implemented in this batch; #1163 documents the customer
  SQL Server licence cost and the narrow approved SNI runtime exception, and
  does not make production claims.
- #1164 depends on #1160, #1161 and the shared host-step contract from #1148;
  it does not add a module-specific seam. #1165 depends on #1160, #1161 and the
  dynamic reporting catalog/provider contract; it updates reporting publication,
  catalog, preview, registry and binding paths. Optional #1162/#1163 adapters
  enable additional engines without changing those contracts. #1164 and #1165
  can proceed independently after their prerequisites exist.
