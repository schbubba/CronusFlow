# Raw-store SQL Server provider foundation and phase 1 slices

This record covers issues #1343 through #1358. It adds the provider
foundation, schema and hosted lifecycle services for all 47 raw-store tables
across two SQL Server databases. Self-hosted SQLite remains the default and its schema and
authorization behavior stay unchanged. No pooled hosted route is enabled, no
customer traffic or UI is added, and no managed RDS, live IdP or customer
billing claim is made.

## Provider boundary (#1345)

`CronusFlow.RawStore.SqlServer` is a provider-boundary project with no
dependency on the self-hosted SQLite stores or EF Core. It owns:

- Options for two endpoints: a platform identity database and a tenant data
  database. The options reject `master` and reject the same database for both
  endpoints. Each endpoint has an explicit `pooling` option (default off for
  test isolation; hosts may enable it) and passwords stay inside the provider.
- A baseline runner with a transaction-scoped `sp_getapplock`. The platform
  lock (`storyforge_schema_raw_store_platform`, 10-second timeout) is held
  across both baseline applications, and the tenant baseline also takes its own
  lock (`storyforge_schema_raw_store_tenant`), so independent processes cannot
  split the work and both report `Created`. There is no in-process gate. The
  runner uses a `dbo.cronusflow_schema` ledger (module, version, applied time)
  and returns idempotent `Created` / `Current` results. Eight concurrent
  initializations with independent connections yield one `Created` and seven
  `Current`; a contended lock timeout fails closed with `schema_lock_timeout`
  before creating the ledger or any table.
- Role provisioning inside the same schema transaction and a catalog validator
  that fail closed.
- Tenant context set/clear helpers, the idempotency key helper and the hosted
  idempotency write/replay repository.

The application login for a role is separate from the owner/migration login.
The provider creates the database roles and permissions; the host or DBA
creates logins and maps users to the role in the database where that login
belongs. The live tests create separate logins for the platform role, tenant
role and owner role and verify that a tenant-only login cannot open or query
the platform database, and a platform-only login cannot open or query the
tenant database.

### Roles and permissions

| Database | Role | Grants and denials |
|---|---|---|
| Both | `storyforge_rawstore_owner` | `CONTROL` on the database for owner/migration and schema provisioning; only this role (or `db_owner`/`sysadmin`) can initialize, provision roles or validate schema ownership. |
| Platform | `storyforge_raw_platform_app` | `SELECT, INSERT, UPDATE, DELETE` on the 9 platform tables only; denies all DML on `dbo.cronusflow_schema`; denies table/schema DDL; no database-level grants. |
| Platform | `storyforge_raw_tenant_app` | Exists for role-boundary checks; denies DML on schema `dbo`. |
| Tenant | `storyforge_raw_tenant_app` | `SELECT, INSERT, UPDATE, DELETE` on the 38 tenant tables only; denies all DML on `dbo.cronusflow_schema`; denies table/schema DDL; no database-level grants. |
| Tenant | `storyforge_raw_platform_app` | Exists for role-boundary checks; denies DML on schema `dbo`. |

The validator checks the exact grant counts (36 platform table grants, 152
tenant table grants), ledger denials, cross-role schema denials, absence of
database-level grants to application roles, owner `CONTROL`, roles present in
both databases and the table split.

### Tenant isolation

The tenant database has a schema-bound predicate function
`dbo.fn_storyforge_raw_tenant_predicate` and a `RawStoreTenantIsolationPolicy`
that adds a filter predicate and `AFTER INSERT` / `AFTER UPDATE` block
predicates to all 38 tenant tables (114 predicates). The predicate compares
`organization_id` under BIN2 with `CAST(SESSION_CONTEXT(N'organization_id') AS
nvarchar(128))`. A null or empty context denies rows. The platform database has
no security policy.

`RawStoreTenantContext.SetAsync` and `ClearAsync` set and clear
`organization_id` and `actor_user_id` session context keys. The live test
checks: no-context reads return zero rows; no-context inserts are blocked;
context A sees only A rows; an insert with another organization is blocked;
a same-context update that tries to move a row to another organization is
blocked; cross-tenant update/delete affect zero rows; changing context
exchanges the visible rows; clearing context returns to zero rows; a
cross-tenant parent reference fails with SQL Server 547.

### Catalog validator

`RawStoreSqlServerDatabase.ValidateCurrentSchemaAsync` opens both databases and
checks, failing closed with a reason on the first mismatch:

- ledger module and version;
- exact table sets (9 platform + ledger, 38 tenant + ledger) and no cross-set
  tables;
- identifier lengths at most 128 characters;
- explicit character collations (BIN2; `user_logins.login_name` CI_AS_SC,
  including the trailing-space CHECK);
- every index key width (clustered at most 900 bytes, nonclustered at most
  1700 bytes, no `nvarchar(max)` key columns);
- exact foreign-key count (36 tenant, 0 platform), CHECK count (15 tenant,
  2 platform) and filtered-index set (5 tenant, 0 platform);
- every tenant table has an organization-leading index and direct non-null
  `organization_id nvarchar(128) BIN2`;
- schema-bound predicate function with a BIN2 `SESSION_CONTEXT(N'organization_id')`
  comparison, enabled security policy, and one filter plus two block
  predicates per tenant table checked by `sys.security_predicates.predicate_type`
  (38 filter + 76 block);
- the idempotency surrogate primary key and `(organization_id, key_version,
  key_hash)` unique index;
- roles, grants, ledger denials, cross-role denials, owner `CONTROL` and no
  database-level application grants.

Live drift tests drop the security policy, idempotency hash index, a foreign
key, a CHECK constraint and a filtered index; change a column collation; revoke
an application table grant; and attempt an over-limit key index. Each mutation
must make validation invalid with the matching reason (or an over-limit index
is rejected by SQL Server itself).

## Typed schema catalogue

`RawStoreSqlServerCatalogue.cs` is the single typed source for the 47 hosted
tables: columns (type, length, nullability, collation, identity and default),
primary keys, unique and non-unique indexes, filters, foreign keys, check
constraints, key-width calculations and the documentation slice. The schema
generator (`RawStoreSqlServerSchema.cs`) renders its DDL from this catalogue.
The validator reads its table, column, collation, index, constraint, filtered
index and idempotency rules from the same catalogue. It validates every
column type, nullability, identity, default constraint name and expression and
column order; the full index definition (clustering, uniqueness, filter flag,
normalized filter predicate, ordered key columns and no unexpected included
columns); foreign-key names, parent columns, reference table and reference
columns; and check names and expressions normalized by `RawStoreSqlExpression`.
That parser preserves AND/OR precedence and parenthesis grouping, so a
same-token expression with different logic does not compare equal. Catalogue
validation
fails closed on duplicate names, missing keys, `nvarchar(max)` key columns,
over-limit key widths, cross-database references or tenant tables without a
direct organization key and organization-leading index.

`RawStoreSqlServerCatalogueTests` checks the catalogue invariants (9 platform
and 38 tenant tables, 36 foreign keys, 17 check constraints, 5 filtered
indexes, a 900-byte maximum clustered key and a 1600-byte maximum
nonclustered key) and regenerates the 47 implemented rows of
`docs/design/raw-store-sqlserver-key-widths.md` from the catalogue, so the
documentation fails the test when it drifts. The test also pins implemented
row order, the planned QA/batch row widths and order, and the maximum-width
prose. The six planned QA/batch rows remain explicitly marked planned for
#1353.

## Table slices (#1347–#1352)

All tenant tables have a direct, non-null `organization_id`, composite
foreign keys where a parent is tenant-owned, organization-leading indexes and
the RLS policy. All platform tables live only in the platform database.

| Slice | Tables | Key additions |
|---|---|---|
| #1347 | `users`, `user_logins`, `owners`, `user_preferences`, `sessions`, `api_tokens`, `pairing_codes`, `user_active_organizations`, `organizations` | Platform role only; tenant role denied; no RLS; `user_logins.login_name` CI_AS_SC unique. |
| #1348 | `role_assignments`, `service_identities`, `service_identity_tokens`, `organization_invitations`, `organization_agents`, `organization_agent_revisions`, `oauth_authorization_codes`, `oauth_mcp_tokens`, `mcp_delegations` | Direct org keys and composite primary keys on agent revisions; composite FKs from tokens/agents/revisions; filtered active role-assignment and pending-invitation unique indexes. |
| #1349 | `service_connections`, `project_connection_grants`, `project_connection_defaults` | Hosted `service_connections` is organization-scoped (unique org + secret ref); grants/defaults have direct org keys and project/connection composite FKs; filtered active grant unique index. |
| #1350 | `projects`, `project_milestones`, `project_deliverable_targets`, `project_subresource_idempotency`, `project_uploads` | Hosted non-null org keys; project composite FKs; idempotency surrogate key, version and SHA-256 hash unique index with full natural key and collision check; uploads keyed by org + project + artifact. |
| #1351 | `runs`, `run_steps`, `run_events`, `run_leases`, `run_feedback`, `approvals`, `approval_rounds`, `run_artifacts` | Direct org keys, composite run FKs, deterministic keys/order, filtered request-key unique index, filtered artifact slot index later on `project_artifacts`, and explicit ordering keys instead of SQLite `rowid`. |
| #1352 | `project_artifacts`, `project_artifact_edges`, `artifact_decisions`, `artifact_ratings`, `artifact_revisions`, `artifact_active_versions`, `diagnostic_occurrences` | Hosted `project_artifacts` keeps org non-null and allows project_id NULL for organization-level artifacts; the old exclusive project/organization CHECK is replaced. Owner unique index `(org, project_id, artifact_id, version)` plus filtered run/step/attempt/slot unique index, and report-generation/workflow-step CHECK constraints remain. Direct org keys and composite project/run FKs on diagnostics and review tables. |

### Decision: unscoped diagnostics (#1352)

The owner decision for unscoped diagnostics is recorded here: **the hosted
tenant database rejects diagnostics without an organization key.**
`diagnostic_occurrences.organization_id` is `NOT NULL` in the tenant database;
rows with `run_id`/`project_id` NULL are allowed only when an explicit
organization key is assigned, and attempts to insert a NULL organization fail
at the database boundary. Process-level diagnostics that cannot be attributed
to a tenant do not enter the tenant raw store; the host routes them to a
non-tenant operational log path. This keeps the tenant RLS predicate total on
every row and avoids a global-table exception. The live test inserts an
explicit-org diagnostic and rejects a NULL-org diagnostic.

## SQLite construct removal (#1346)

The new provider path has no SQLite constructs: no `INSERT OR REPLACE`, no
`rowid`, no `last_insert_rowid()`, no `ATTACH`, no `PRAGMA table_info`. The hosted catalog validator uses `sys.tables`, `sys.columns`, `sys.indexes`,
`sys.index_columns`, `sys.foreign_keys`, `sys.check_constraints`,
`sys.security_policies`, `sys.security_predicates`, `sys.sql_modules` and
`sys.database_permissions`.

The self-hosted SQLite stores keep their schema and behavior but were changed
at the construct sites so the same logic can be ported without SQLite-only
ordering or upsert assumptions:

- `ProjectStore` active-run ordering uses `created_at, run_id`.
- `WorkflowRunStore` run ordering uses `created_at, run_id` and `updated_at, run_id`;
  step ordering uses `COALESCE(started_at, finished_at), step_id, attempt`;
  artifact ordering uses `created_at, step_id, attempt, slot`; edge ordering
  uses the five natural key columns; `AddArtifactRating` uses
  `INSERT ... RETURNING rating_id` instead of `last_insert_rowid()`.
- `ProjectStore.PurgeExpiredIdempotency` deletes by the natural key tuple ordered
  by `expires_at` and the key columns, not `rowid`.
- `ProjectStore.DatedRecords.Support` restore paths use
  `INSERT ... ON CONFLICT (...) DO UPDATE SET ...` instead of
  `INSERT OR REPLACE`.
- Self-hosted `ProjectBackup` remains a SQLite-only backup/restore path with
  its `ATTACH` implementation; no hosted path calls it. Hosted export/backup is implemented by #1355 and #1358.

Timestamps in the provider baseline are bounded ISO-8601 `nvarchar(33)` BIN2
text so lexical and chronological order agree. Identifier fields are bounded
and validated; the idempotency helper validates 128/200-character limits before
hashing.

## Hosted idempotency and key bounds (#1343)

The hosted `RawStoreIdempotencyRepository` writes the surrogate row with the
292-byte `(organization_id, key_version, key_hash)` unique index. On a hash
conflict it reads the stored row and compares the complete natural key and
request fingerprint before replay; a mismatch throws
`RawStoreIdempotencyCollisionException`. Eight concurrent repository writes
produce one `Created` and seven `Replayed` rows. A live tamper test changes the
stored project beside the hash and verifies replay fails closed.

Domain limits are preserved: organization keys are `nvarchar(128)`; project,
milestone, target, artifact/family, edge artifact, workflow/output, actor,
route, resource and idempotency key columns are `nvarchar(200)` where the
domain permits 200 characters. This is why `project_uploads`,
`project_artifacts`, `project_artifact_edges`, `artifact_decisions`,
`artifact_ratings` and `artifact_active_versions` use bigint identity
surrogates with bounded natural unique indexes. A live max-length test inserts
200-character project, milestone, artifact, upload, edge, decision and active
version values.

## Hosted lifecycle services (#1354-#1358)

The hosted lifecycle services are additive provider code. Self-hosted SQLite
stores keep their schema and behavior. Every hosted area remains disabled by
default and no hosted route or pooled mode is enabled.

- **#1354 tenant scope and route gate:** `RawStoreHostedAreaGate` lists every
  hosted area as disabled unless explicitly enabled and rejects unknown areas.
  `RawStoreTenantScope` has a private constructor, is created from a platform
  scope with `FromPlatformScope` (or internally), and rejects a
  client-supplied organization id. `RawStoreScopedSession` opens a transaction,
  sets `SESSION_CONTEXT` inside that transaction and clears it on commit,
  rollback, exception, cancellation and dispose. `RawStoreHostedRoute.OpenAsync`
  combines the area gate, verified scope and scoped session. New hosted writers
  implement the `IRawStoreScopedWriter` marker, checked by a test.
- **#1355 organization export:** `RawStoreExportService` writes a `.sfexport`
  v1 ZIP (`cronusflow-sfexport`) under the tenant export prefix and integrates
  with `DataExportJobService` (`Queued` to `Ready`, object key, size, SHA-256
  and expiry). It includes 30 tenant tables; the 8 excluded tables are
  credentials/secrets (`service_connections`, `service_identity_tokens`,
  `oauth_authorization_codes`, `oauth_mcp_tokens`, `mcp_delegations`), raw
  diagnostics, leases and idempotency. The archive contains a manifest,
  per-module JSONL files and content-addressed artifact/upload   files with SHA-256 and size checks (one content-addressed entry per unique
  SHA-256 with all source paths listed), an audit checkpoint and isolated
  verification of table/module row counts, hashes, scope, archive bounds and
  exported artifact/upload paths. Missing or mismatched source paths fail
  closed. A tampered manifest fails closed and another tenant's export is
  isolated.
- **#1356 deletion job and module purge hooks:** `RawStoreDeletionService` and
  `RawStoreModulePurgeHook` implement all 12 platform modules in dependency
  order, report per-module and per-table counts, delete tenant object keys,
  verify zero rows and zero objects, and store a deletion certificate at
  `certificates/{deletionId}.json` in the tenant prefix. The job state machine
  supports failure/retry idempotency and resume from `verifying`, a repeat purge
  reports zero processed rows, and `ReapplyAfterRestoreAsync` deletes restored
  rows and objects (including the certificate) before customer access. The
  worker requires an object catalog, accepts only `organization_hard_delete`
  (other kinds fail closed), validates an existing certificate before reuse
  after a partial retry, and rejects a corrupt/mismatched certificate.
- **#1357 retention jobs:** `RawStoreRetentionService` deletes raw diagnostics
  older than 30 days and trims each organization to 50,000 rows, deletes
  leases and idempotency rows older than 24 hours, deletes credentials 30 days
  after expiry or revocation, pairing codes after 7 days, OAuth authorization
  codes and MCP delegations after 1 hour, MCP tokens after 1 day, and platform
  sessions, API tokens and pairing codes by organization scope. Each
  organization run uses a transaction-scoped SQL Server `sp_getapplock`
  (`rawstore_retention:{org}`, timeout 0); a busy lease returns
  `worker_lease_busy`. The applock is held across both tenant and platform
  cleanup. `RawStoreRetentionService.RunJobAsync` drives a `DeletionJob` of
  kind `retention_purge` (with scheduled time), writes retention evidence under
  `retention/{deletionId}.json` and completes the job; `RawStoreRetentionWorker`
  runs `retention_purge` DeletionJob ids through `RunJobsAsync` and reports
  per-organization results without crossing tenant RLS.
- **#1358 hosted project backup:** `RawStoreProjectBackupService` writes
  `cronusflow-hosted-project` v2 with 23 included tables and 3 excluded tables
  (`diagnostic_occurrences`, `run_leases`,
  `project_subresource_idempotency`). It restores legacy v1 archives with 13
  tables. Overwrite clears included rows plus stale leases and idempotency
  rows, preserves live diagnostics (clearing a diagnostic's `run_id` when that
  live run is not in the archive) and connection grants/defaults across the
  project parent delete, verifies archive hashes, project/run/batch membership
  (including `batch_runs.run_id`), tenant scope and archive entry/size bounds
  in isolated staging (tampered membership is rejected), and rejects cleanup keys outside
  `projects/{projectId}/`. Self-hosted `ProjectBackup` is unchanged.
- **#1359 backup/PITR restore proof:** closed as deferred on 2027-01-02 with
  #1360; the remaining AWS/Azure-gated acceptance moved to
  [SaaS roadmap](saas-implementation-roadmap.md) Phase 9. It remains blocked
  on the approved AWS account and budget tracked in the external-dependency
  backlog. No managed RDS, PITR, encrypted snapshot or deletion-reapply drill
  result is claimed here. Pooled hosted enablement stays disabled until Phase
  9 passes.

## Key widths and collation

The 47-table key catalogue and #1298 slice 0 status are in
[raw-store key widths](raw-store-sqlserver-key-widths.md). The full character
column, comparison and RLS collation audit is in
[raw-store collation audit](raw-store-sqlserver-collation-audit.md). These
slices apply a fresh hosted baseline only; a hosted data backfill from SQLite
is not part of #1343-#1352 and is kept with the later migration issues.

## Verification

Local SQL Server 2022 containers and focused test results are recorded in the
[phase 1 raw-store SQL Server evidence report](../reports/raw-store-sqlserver-evidence-2027-01-01.md)
and the [phase 1 raw-store lifecycle evidence report](../reports/raw-store-sqlserver-phase1-lifecycle-evidence-2027-01-01.md).
The dedicated CI job `raw-store-sqlserver` runs the live suite against SQL
Server 2022, fails when any test is skipped or zero tests execute, and runs the
SQLite raw-store and architecture boundary regression tests.
