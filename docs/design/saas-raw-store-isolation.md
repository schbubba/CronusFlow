# SaaS raw-store isolation decision

> **Status:** Phase 0 decision record, updated 2027-01-01. The `D-SaaS-RAW-1`
> hosted raw-store boundary, `P0-RAW-1`, `P0-RAW-2`, `P0-RAW-3`, `P0-RAW-4`
> and `P0-RAW-6` outcomes are approved; the local #1298 raw-store slice proof
> and #1315 Organization collation audit are recorded, and pooled hosted
> enablement remains gated by open blockers. Other sections remain proposed
> unless the approval record says otherwise.
> Planning and design only. This record approves no application code, schema
> change, branch or commit. Its decision identifiers are `D-SaaS-RAW-1`
> (hosted boundary and split), `D-SaaS-RAW-2` (tenant keys), `D-SaaS-RAW-3`
> (deletion, export and retention) and `D-SaaS-RAW-4` (hosted database proof
> gate: SQL Server default, PostgreSQL option).

Related records: [SaaS architecture](saas-architecture.md),
[SaaS domain model](saas-domain-model.md),
[SaaS security model](saas-security-model.md),
[SaaS implementation roadmap](saas-implementation-roadmap.md),
[shared database boundaries](cronusflow-data-shared-databases.md),
[organization, workforce and governance architecture](organization-workforce-governance.md)
and [organization hierarchy](organization-hierarchy.md).

## 1. Context

The hosted SaaS design proposes a pooled SQL Server default with server-side
tenant isolation. PostgreSQL is an alternative hosted option, and SQLite
remains the self-hosted default and a single-tenant or dedicated option. The
design also keeps database-per-organization and dedicated tiers for stronger
isolation. Raw `app.db` and `runs.db` currently run as local SQLite files.
This record covers those two files because they are the largest unproven
boundary in the raw-store gate ([D-SaaS-SEC-2](saas-security-model.md)).

A read-only review of the current code found:

- `app.db` has 21 tables: 18 are owned by `SecurityStore` and 3 are owned by
  `ConnectionStore`.
- `runs.db` has 26 tables: 15 are owned by `WorkflowRunStore`, 4 by
  `ProjectStore`, 1 by `ProjectStorage`, 4 by `QaStore` and 2 by `BatchStore`.
- Only 4 of the 26 `runs.db` tables have an `organization_id` column:
  `projects`, `runs`, `project_artifacts` and
  `project_subresource_idempotency`.
- Nine of the 21 `app.db` tables have a non-null `organization_id`: seven
  organization security tables, `organizations` and
  `user_active_organizations`. Three user-level credential tables have a
  nullable organization reference. The inventory in §8 lists every table.
- Both files have several writers. Access checks live mostly in callers, not in
  one repository-wide tenant scope.
- Organization removal marks an organization `removed` and purges project dated
  records. It does not remove most raw-store customer rows.
- Backup membership, deletion, export and retention gaps are listed in §4.
- Live database integration tests are optional and skipped by default
  (`PostgresFactAttribute` requires `CRONUSFLOW_TEST_POSTGRES_*`; the network
  adapter checks require `CRONUSFLOW_TEST_SQLSERVER_*`). A green default CI
  run is not SQL Server or PostgreSQL host-store evidence.

### Relationship to earlier boundary decisions

`D-SaaS-RAW-1` records the approved separate hosted boundary decision required
before splitting raw files ([D-SHARED-1 and D-SHARED-2](cronusflow-data-shared-databases.md))
and the ownership table in the [domain model](saas-domain-model.md) §6. It
leaves the self-hosted SQLite layout unchanged. Hosted Customer business rows
stay in the customer data plane and never move into the control plane
([D-SaaS-DM-5](saas-domain-model.md)).

Approval of this record does not skip the earlier prerequisites. Before hosted
cutover, the team must assign one owner per hosted module area, approve a
forward schema baseline and ledger, and approve project and organization
export/restore behavior. Self-hosted removal and backup behavior stay
unchanged unless a separate approved change alters them.

## 2. Decision

### D-SaaS-RAW-1: hosted raw-store boundary — split by data class, not by file

| Data class | Tables | Store area | Rule |
|---|---|---|---|
| Platform identity and organization authorization projection | `users`, `user_logins`, `owners`, `user_preferences`, `sessions`, `api_tokens`, `pairing_codes`, `user_active_organizations`, `organizations` | Platform identity store | Platform-owned schema and role. The tenant application role has no access. An `organization_id` on a credential is an authorization reference, not row tenancy. |
| Organization security and connections | `role_assignments`, `service_identities`, `service_identity_tokens`, `organization_invitations`, `organization_agents`, `organization_agent_revisions`, `oauth_authorization_codes`, `oauth_mcp_tokens`, `mcp_delegations`, `service_connections`, `project_connection_grants`, `project_connection_defaults` | Tenant data store | Every row belongs to one organization. Enforce this on the server. |
| Customer project and workflow content | All 26 `runs.db` tables | Tenant data store | Every row belongs to one organization. Enforce this on the server. |

**Recorded 2026-12-31 — Approved.** The hosted boundary is by data class, not
by the legacy SQLite file:

- Do not keep `app.db` or `runs.db` as hosted files and do not create one
  hosted database per store class. Use the store areas in the table above.
- Place the 9 platform identity and authorization projection tables from
  `app.db` in the platform identity store. Keep them outside tenant RLS and
  outside the tenant application role. An `organization_id` on a credential
  is an authorization reference, not tenant row ownership.
- Place the 12 organization security and connection tables from `app.db`, and
  all 26 `runs.db` tables, in the tenant data store. Enforce a direct non-null
  `organization_id` and tenant RLS on every tenant table.
- Keep code and schema ownership with the current store classes.
  `WorkflowRunStore` (15), `ProjectStore` (4), `ProjectStorage` (1),
  `QaStore` (4) and `BatchStore` (2) keep the 26 `runs.db` tables.
  `ConnectionStore` keeps its 3 tables under the tenant role. `SecurityStore`
  keeps its 18 tables and uses the platform role for the 9 platform tables and
  the tenant role for its 9 organization tables. Splitting `SecurityStore` into
  separate modules is a separate approved step. Hosted storage must not create
  a second business implementation.
- Do not move a table to a new module or store without a separate approved
  boundary decision ([D-SHARED-1 and D-SHARED-2](cronusflow-data-shared-databases.md)).
- Keep the self-hosted `app.db` and `runs.db` SQLite layout unchanged.

The boundary follows tenant ownership, not the current file layout. Keeping
platform identity and authorization projection rows out of the tenant role
prevents credentials from sitting inside tenant RLS scope. Keeping all 26
`runs.db` tables together in the tenant data store avoids per-module hosted
databases and duplicate repositories while still allowing server-enforced RLS.
A physical split by legacy file or store class adds migration and backup work
without improving the pooled isolation boundary.

`organization.db.organizations` remains the canonical organization registry
under [D-OWG-3](organization-workforce-governance.md). `app.db.organizations`
is the security/authorization enforcement projection, kept in sync through
`OrganizationSecurityBridge`. The control plane may hold organization IDs and
links, but not canonical business registry rows. `parent_organization_id` stays
metadata and grants no billing or tenant access
([D-H2 and D-H12](organization-hierarchy.md)).

**Implications:**

- **SecurityStore/ConnectionStore split:** The P0-RAW-6 interim split owner is
  `schbubba`. `SecurityStore` remains one code module across both hosted store
  areas until a separate approved split design and implementation.
  `ConnectionStore` remains the owner of its 3 tenant tables. Under P0-RAW-1,
  hosted `service_connections` rows are organization-owned and the global
  owner-only model is removed from hosted mode. The platform role cannot read
  tenant tables, and the tenant role cannot read platform tables.
- **SQL Server proof:** The raw-store proof in §5 includes the platform
  boundary for role-denial checks and representative tenant tables from both
  `app.db` and `runs.db`. It covers store-owned rows with added direct keys,
  parent-derived keys, the mixed organization-level artifact rule and nullable
  diagnostic scope. Platform identity tables stay outside tenant RLS; the proof
  must not add them to tenant policy.
- **Migration ownership:** Current stores create and validate tables in their
  own constructors; `app.db` and `runs.db` have no version ledger today. Each
  current store class keeps schema ownership. Before hosted cutover, the team
  must approve a forward schema baseline and ledger and export/restore
  behavior.
- **Approval:** Outcome Approved; decided on 2026-12-31; named owner
  `schbubba` (interim security architecture owner); evidence
  [issue #1301](https://github.com/schbubba/CronusFlow/issues/1301) and the
  inventory in §8. Conditions: no further split or table move without separate
  approval; self-hosted layout unchanged; Phase 0 go/no-go remains required.

### D-SaaS-RAW-1a: default pooled enforcement

The default hosted tier uses scoped repositories with database row-level
security. SQL Server is the approved hosted default (`P0-RAW-5`); PostgreSQL
is an option with equivalent controls. Row-level security means database
rules filter rows by the current organization.

Required controls:

1. One server-side tenant context comes from the verified request or job.
   Never trust an organization ID from a header, query string or unchecked
   request body.
2. Each transaction sets the organization from that context before any query.
   SQL Server sets `SESSION_CONTEXT` with `sp_set_session_context` and clears
   or resets it before pooled reuse. PostgreSQL uses the transaction-local
   setting `set_config('app.current_organization_id', ..., true)`.
3. The application role is not the table owner, `db_owner` or `sysadmin` and
   does not hold `ALTER ANY SECURITY POLICY`; it cannot bypass row-level
   security. For the PostgreSQL option it is not table owner or superuser and
   cannot bypass forced RLS.
4. Every tenant table enforces RLS with a direct `organization_id` predicate.
   SQL Server uses a security policy whose schema-bound inline table-valued
   predicate function (`WITH SCHEMABINDING`) applies `FILTER` and `BLOCK`
   predicates. PostgreSQL uses `FORCE ROW LEVEL SECURITY` and `WITH CHECK`.
   Do not rely on join-only policies.
5. Platform, migration and tenant roles are separate. The tenant role cannot
   read platform tables or change schema.
6. Missing or invalid tenant context fails closed. Pooled connections must not
   keep tenant context after a transaction ends.
7. Cross-tenant insert, update and delete fail. A row cannot move to another
   organization.

### D-SaaS-RAW-1b: separate tenant store as the higher isolation tier

A separate store per organization (database-per-organization or dedicated
instance) is the approved higher isolation tier. It uses the same repository
contracts and tenant context. It is not the pooled default.

If a table group fails the pooled SQL Server proof or an enabled PostgreSQL
option proof, the team must choose one of these outcomes:

- fix the blocker before enabling that area in pooled mode;
- put that area on the separate store tier; or
- keep its routes disabled in pooled mode.

### D-SaaS-RAW-1c: self-hosted boundary

Self-hosted keeps the current SQLite files and single-host behavior. SQLite
also remains an option for single-tenant or dedicated hosted deployments; it
is not the pooled multi-tenant default. Repository scope checks still apply on
the server. No hosted feature may require a cloud service for self-hosted
mode.

## 3. Tenant keys

### D-SaaS-RAW-2: `app.db` keys

- Keep platform tables outside tenant row-level security.
- Keep direct organization keys on `role_assignments`, `service_identities`,
  `service_identity_tokens`, `organization_invitations`,
  `oauth_authorization_codes`, `oauth_mcp_tokens` and `mcp_delegations`.
- Add direct `organization_id` to `organization_agents`,
  `organization_agent_revisions`, `project_connection_grants`,
  `project_connection_defaults` and `service_connections`.
- Require organization ownership for hosted `service_connections`. The current
  global owner-only model is not allowed in pooled hosting. Account-shared
  connections are out of scope unless a later approved decision adds an explicit
  share-grant model. Self-hosted keeps current behavior.
- Add constraints that keep child keys consistent. For example, a
  project-scoped role assignment must match the project organization, and a
  project connection grant must match the project organization. Composite
  foreign keys include `organization_id`.
- Make tenant keys non-null for tenant tables in hosted mode. Backfill only from
  the verified parent row. Reject or quarantine rows with no valid organization.

### D-SaaS-RAW-2: `runs.db` keys

`organization_id` columns already exist on `projects`, `runs`,
`project_artifacts` and `project_subresource_idempotency`. In `projects` and
`runs` they are nullable. In `project_artifacts`, the current CHECK requires
exactly one of `project_id` or `organization_id`; organization-level report
artifacts have `project_id` null. In `project_subresource_idempotency` it is
`NOT NULL`.

Add direct, indexed `organization_id` to the other 22 tables:

- Via `run_id`: `run_steps`, `run_events`, `run_leases`, `run_feedback`,
  `approvals`, `run_artifacts`, `approval_rounds`.
- Via `project_id`: `project_milestones`, `project_deliverable_targets`,
  `project_artifact_edges`, `artifact_decisions`, `artifact_ratings`,
  `artifact_revisions`, `artifact_active_versions`, `project_uploads`,
  `qa_reports`, `qa_judgments`, `qa_calibrations`, `qa_reviews`, `batches`.
- Via `batch_id`: `batch_runs`.
- Via `run_id` or `project_id`: `diagnostic_occurrences`.

Rules:

- Backfill from the parent project, run, batch or artifact. Fail closed on
  orphan rows.
- Hosted rows must have a non-null organization key. Populate
  `project_artifacts.organization_id` from the project for project-owned rows
  and update the exclusive `project_id`/`organization_id` CHECK to allow both
  keys in hosted mode.
- Keep organization-level report artifacts (`project_artifacts` with
  `project_id` null) owned by one organization. They must appear in
  organization export and deletion.
- Add organization-ledger tests for every table: read, insert, update, delete,
  cross-tenant denial and missing-context denial.

## 4. Deletion, export and retention

### D-SaaS-RAW-3: current gaps

**Deletion and export:**

- Organization removal sets `organizations.status = 'removed'`. It revokes
  service tokens, invitations and service identities, and purges project dated
  records. It does not remove projects, runs, artifacts, uploads, QA, batches,
  leases, diagnostics, connection rows, role assignments, agents or revisions.
- No organization-scoped export covers these 47 tables.
- `ProjectBackup` has a 13-table gap and its overwrite path leaves stale rows.
  The exact backup membership is below.

**Backup membership:**

| Backup | `app.db` | `runs.db` |
|---|---|---|
| Encrypted full-instance backup | All 21 tables. | All 26 tables. |
| Partial host backup | All 21 tables, then scrubs + vacuums the 3 connection tables (`service_connections`, `project_connection_grants`, `project_connection_defaults`). | All 26 tables, then scrubs + vacuums `diagnostic_occurrences`. |
| Per-project `ProjectBackup` archive | None. | 13 tables: `projects`, `project_milestones`, `project_deliverable_targets`, `runs`, `run_steps`, `run_feedback`, `run_events`, `approvals`, `approval_rounds`, `run_artifacts`, `project_artifacts`, `project_artifact_edges`, `project_uploads`. |

`ProjectBackup` excludes these 13 `runs.db` tables: `run_leases`,
`artifact_decisions`, `artifact_ratings`, `artifact_revisions`,
`artifact_active_versions`, `project_subresource_idempotency`, `qa_reports`,
`qa_judgments`, `qa_calibrations`, `qa_reviews`, `batches`, `batch_runs` and
`diagnostic_occurrences`. Project restore overwrite clears the 13 archive
tables but leaves stale rows in several excluded tables, including artifact
decisions, ratings, revisions and active versions.

**Retention:** Most tables have no retention job. Automatic cleanup exists only
for OAuth/MCP credentials, diagnostic occurrences (30 days and 50,000 rows) and
project subresource idempotency (24 hours).

### D-SaaS-RAW-3: required behavior

1. **Deletion:** Hosted termination uses a `DeletionJob` with one module-owned
   purge hook per area. It removes every tenant-owned row, artifact file,
   object prefix, queue item and lease. It records counts, failures and a
   deletion certificate. `status = 'removed'` is not deletion.
2. **Export:** Hosted organization export uses the `.sfexport` format owned by
   the Platform lifecycle service and filled by module exporters
   ([domain model](saas-domain-model.md)). It covers every tenant-owned table and
   file, including organization-level report artifacts. Each module records
   inclusion or exclusion with a reason.
3. **Project archive consistency:** Resolve the backup gap and stale-row gap
   described in §4 current gaps. Either include each project-scoped table in
   `ProjectBackup`, or document why it is excluded. Overwrite must delete every
   project-scoped row it replaces.
4. **Retention:** Define approved windows for sessions and tokens, OAuth/MCP
   rows, connection metadata, runs and events, artifacts, approvals, QA,
   batches, uploads, diagnostics and idempotency. Run retention jobs with
   counts and failure evidence.
5. **Validation:** Prove export and restore round trips, deletion count
   reconciliation, zero remaining rows for a deleted organization, load failure
   behavior, audit events and file cleanup. Test that one organization's
   deletion leaves another organization's rows and files unchanged.
6. **Self-hosted behavior:** Keep current local removal and backup behavior
   unless a separate approved change alters it.

**Phase 0 outcomes (2027-01-01):** `P0-RAW-2` (#1306) approves hosted
retention and export scope: diagnostics 30 days and 50,000 rows per
organization; run leases 24 hours; idempotency rows 24 hours; sessions, API
tokens and service-identity tokens 30 days after expiry/revocation; used or
expired pairing codes 7 days; OAuth/MCP unchanged (authorization codes and
delegations 1 hour after expiry/revocation; MCP tokens 1 day). Customer export
includes customer business data, files, artifact history, QA, batches and the
customer audit subset; it excludes credentials/secrets, raw diagnostics,
leases and idempotency rows. Deletion (`P0-DEL-1`) must remove all of them,
including excluded operational/secret rows. `P0-RAW-3` (#1304) approves 23
`ProjectBackup` tables: the existing 13 plus `artifact_decisions`,
`artifact_ratings`, `artifact_revisions`, `artifact_active_versions`, the four
`qa_*` tables, `batches` and `batch_runs`. `diagnostic_occurrences`,
`run_leases` and `project_subresource_idempotency` stay excluded from the
archive. Overwrite restore deletes all project-scoped rows in the included
tables and deletes stale `run_leases` and `project_subresource_idempotency`
rows; `diagnostic_occurrences` stays live and is handled by retention. Add
format compatibility tests for old and new archives. Self-hosted caps and
`ProjectBackup` behavior stay unchanged.

`P0-RAW-4` (#1305) approves managed SQL Server point-in-time recovery with a
7-day pilot window plus daily encrypted snapshots kept for 30 days;
PostgreSQL uses equivalent provider backup/PITR when selected; SQLite uses
file snapshots for self-hosted and single-tenant/dedicated deployments. Pilot
targets are RPO 15 minutes and RTO 8 hours (review tighter targets before GA);
the separate tenant tier uses the same baseline with per-tenant restore.
Per-organization logical export is a separate restore option and does not
replace provider backup; restore must reapply `P0-DEL-1` deletion before
customer access. Provider configuration and the managed RDS restore drill
moved to [SaaS roadmap](saas-implementation-roadmap.md) Phase 9 and remain
blocked by #1323 (#1359/#1360 closed as deferred). The
[backup validation report](../reports/backup-recovery-export-deletion-validation-2027-01-01.md)
records 63 passing local backup tests (27 focused), paper walkthroughs and
the hosted gaps recorded at that time; hosted `.sfexport`, `DeletionJob`/purge
hooks and hosted `ProjectBackup` are now in `main` (#1355–#1358) with local
SQL Server evidence in the
[lifecycle evidence report](../reports/raw-store-sqlserver-phase1-lifecycle-evidence-2027-01-01.md).
Self-hosted backup behavior is unchanged.

## 5. Hosted database proof plan

### D-SaaS-RAW-4: goal, time box and outputs

Prove that one representative vertical slice can run in SQL Server with
server-enforced tenant isolation. PostgreSQL is the alternative proof path
when offered as a pooled option; SQLite stays on the self-hosted and
single-tenant or dedicated path. Use one time-boxed proof with a written
report.

- **Proposed time box:** 5 working days for one engineer, plus one review
  session with architecture and security reviewers.
- **Expected outputs:** proof report with pass/fail per test, port list and
  remaining effort estimate, go/no-go recommendation, and a decision-log entry.

The proof covers schema, repository scope, row-level security and a small
export/deletion check. It does not convert all 47 tables and does not merge
production changes. Any proof branch needs a separately approved investigation
issue. This record creates none.

### Proof scope

Use a disposable SQL Server 2022 instance with compatibility level 160 and
database collation `Latin1_General_100_CI_AS_SC`, matching the approved RDS
target in [SaaS architecture](saas-architecture.md) §5.3.1. The PostgreSQL
option delta below is required only if that option is enabled for pooled
hosting.

Build one slice across these table patterns:

- Platform boundary: `users`, `sessions` and the `app.db.organizations`
  authorization projection.
- Tenant security with a direct key: `role_assignments` and
  `service_identity_tokens`.
- Service-identity-derived security: `organization_agents` and
  `organization_agent_revisions`.
- Connection rows with a missing organization key and project-derived
  connection data: `service_connections`, `project_connection_grants` and
  `project_connection_defaults`.
- Direct content keys, including the mixed project/organization owner rule:
  `projects`, `runs`, `project_artifacts` and
  `project_subresource_idempotency`.
- Run-derived children: `run_steps`, `run_events`, `approval_rounds` and
  `run_artifacts`.
- Project-derived children: `artifact_decisions`, `qa_reports`,
  `project_uploads` and `batches`.
- Batch-derived child: `batch_runs`.
- Nullable run/project scope: `diagnostic_occurrences`.

This slice covers every current key pattern and the main SQLite-specific code
that must change.

### Test checklist

1. **Schema:** Create tables with a separate owner or migration role. Run
   validation and forward schema checks. Confirm the application role cannot
   alter schema or bypass row-level security, is not `db_owner` or `sysadmin`,
   and does not hold `ALTER ANY SECURITY POLICY`.
2. **Tenant isolation:** With valid tenant context, read and write only that
   tenant's rows. With no context or invalid context, fail closed. Confirm
   cross-tenant reads, inserts, updates and deletes fail. Confirm SQL Server
   `BLOCK` predicates stop a row moving to another tenant.
3. **Connection reuse:** Exercise pooled connections across several tenants
   and transactions. Confirm no tenant context survives into the next
   transaction and SQL Server `SESSION_CONTEXT` is cleared or reset. Confirm
   concurrent requests and jobs stay isolated.
4. **Role boundary:** Confirm the tenant role cannot read platform tables.
   Confirm platform code does not rely on the tenant role.
5. **SQL Server port list:** Convert and record each issue found:
   - `INSERT OR REPLACE` to SQL Server `MERGE` or update-or-insert.
   - `rowid` cleanup to key-based deletion.
   - `PRAGMA table_info` validation to SQL Server catalog checks.
   - `ATTACH` project backup to an application export path.
   - `COLLATE NOCASE` to an explicit case rule and collation.
   - Identifier length limit of 128 characters.
   - Partial unique indexes to SQL Server filtered indexes, plus check
     constraints, triggers, timestamp text handling and transaction or lock
     behavior.
6. **Keys and integrity:** Backfill the slice from parent rows. Fail on orphan
   rows. Enforce non-null organization keys and composite foreign keys. Check
   that common queries use organization-leading indexes.
7. **Concurrent initialization:** Confirm SQL Server application locks
   (`sp_getapplock`) protect concurrent schema initialization.
8. **Lifecycle proof:** Export one organization from the slice. Delete one
   organization from the slice. Check row counts, audit records and that
   another organization is untouched.

### PostgreSQL option delta

If PostgreSQL is enabled as a pooled option, repeat the proof and record:

- schema checks with `ON CONFLICT`, catalog validation and 63-byte identifier
  limits;
- forced RLS with `WITH CHECK` and a non-owner, non-superuser application
  role;
- transaction-local `set_config(..., true)` / `SET LOCAL` context that does
  not survive connection reuse;
- concurrent schema initialization with PostgreSQL advisory locks; and
- the same export, deletion and isolation evidence as the primary checklist
  above.

### Evidence, approval and exit rules

The proof report lists each test as pass, fail or blocked. It names fixes,
remaining blockers and an effort estimate for the rest of the 47 tables.

- **Go:** All isolation, role, context-reset and schema tests pass. The port
  list is bounded and estimated.
- **Conditional:** The model works, but specific tables need a bounded fix or a
  separate-store exception. Record each item with an owner, an acceptance test
  and a deadline. Keep that area disabled in pooled mode until the item passes
  or is moved to the separate tenant tier.
- **No-go for pooled mode:** Tenant isolation fails, context leaks between
  pooled requests or the port cost is not bounded. Then use the separate
  tenant store for that area or keep its routes disabled in pooled mode.

**Approval:** The Phase 0 owner approves the final go/no-go decision after an
architecture review. A security reviewer approves the isolation, role and
context-reset results. The product and legal owners approve retention windows
and any export exclusion. The approval, including conditional items, is recorded
in the Phase 0 decision log before any pooled route is enabled.

The approved target under [Phase 0 decision log](saas-phase0-decision-log.md)
`P0-RAW-5` is Amazon RDS for SQL Server 2022 Standard Edition (compatibility
level 160) in `us-east-1`; limits and settings are in
[SaaS architecture](saas-architecture.md) §5.3.1. Routine proof tests can
start on SQL Server 2022 in CI with the same compatibility level and
collation; the managed-target proof must confirm the results on the approved
RDS target before pooled enablement. That target needs an approved cloud
account and budget; the exact RDS build and provider limits are blocked until
then, with remaining acceptance in
[SaaS roadmap](saas-implementation-roadmap.md) Phase 9.

Hosted SQL Server proof tests must run in a dedicated CI job or a documented
proof environment. If PostgreSQL is offered as a pooled option, equivalent
live PostgreSQL tests are required too; Phase 0 decision `P0-PG-1` (#1326,
2027-01-01) records the explicit deferral and gate. Skipped optional tests do
not count as evidence; SQLite self-hosted tests stay required.

### Phase 0 proof outcomes (2027-01-01)

- **#1298 raw-store slice proof:** [SQL Server pooled raw-store slice proof](../reports/sql-server-raw-store-pooled-proof-2027-01-01.md)
  ran on a disposable local SQL Server 2022 Standard container (not managed
  RDS): **45 PASS, 0 FAIL, 1 BLOCKED**; manual composite-FK checks rejected
  missing-parent and cross-tenant parents (SQL 547); 8 concurrent
  `sp_getapplock` initializations produced 1 Created / 7 Current, with a
  contended timeout returning HOLDER_HELD/TIMEOUT. RLS `FILTER`/`BLOCK`,
  least-privilege roles, missing/invalid context fail-closed, pooled context
  reset (normal/exception/cancellation/rollback), platform-table denial,
  backfill/orphan/FK/organization-leading-index checks, representative port
  list and table-level export/deletion/other-tenant-unchanged checks passed.
  The **blocked** check is `pk_project_subresource_idempotency` key width:
  a max-length insert reached 906 bytes against the 900-byte clustered-index
  limit and schema creation warned at 1,152 bytes. Recommendation:
  **conditional GO for the local isolation pattern, NO-GO for pooled hosted
  enablement**. Conditional item: owner `schbubba` (interim platform
  engineering lead); acceptance test: bounded key design plus max-length
  insert within 900 bytes and a clean rerun; recheck before Phase 0 go/no-go
  (target 2027-01-15). The repository-side raw-store port, collation audit and
  hosted lifecycle jobs are complete in `main` (#1343–#1358); the managed RDS
  proof moved to [SaaS roadmap](saas-implementation-roadmap.md) Phase 9
  (#1359/#1360 closed as deferred), and #1323 is tracked in the
  [external-dependency backlog](../backlog/README.md). This report does not
  close the `D-SaaS-RAW-4` gate.
- **#1315 Organization collation audit:** [Organization SQL Server collation and case-rule audit](organization-sqlserver-collation-audit.md)
  records explicit `Latin1_General_100_BIN2` collation on Organization module
  character/computed columns and RLS comparisons, with enum/hash/trigger/index
  and trailing-space tests. Local verification: 28 SQL Server Organization
  tests passed (6 new collation tests), 168 Organization SQLite regression
  tests passed and 16 architecture tests passed; self-hosted SQLite schema and
  data are unchanged. This is Organization-module only; the raw-store
  collation gap named by #1298 still needs its own audit.

## 6. Decisions and open items

The [SaaS Phase 0 decision log](saas-phase0-decision-log.md) is the canonical
tracker for recommended answers, owners, due dates and outcomes. Recorded
outcomes are marked below. Remaining items stay open until their owners approve
them.

1. **Recorded 2026-12-31:** The organization-owned `service_connections` model
   is approved for hosted mode. See the
   [Phase 0 decision log](saas-phase0-decision-log.md) `P0-RAW-1`.
2. **Recorded 2027-01-01:** Final retention windows and export scope for
   diagnostic and operational history are approved under `P0-RAW-2` (#1306);
   see §4 Phase 0 outcomes and the [decision log](saas-phase0-decision-log.md).
3. **Recorded 2027-01-01:** Project archive exclusions are approved under
   `P0-RAW-3` (#1304): 23 included tables, three excluded transient/operational
   tables, overwrite cleanup and old/new archive compatibility tests.
4. **Recorded 2027-01-01:** Backup and recovery level approved under
   `P0-RAW-4` (#1305): managed SQL Server PITR 7-day pilot window plus daily
   encrypted snapshots 30 days; PostgreSQL equivalent when selected; SQLite
   file snapshots for self-hosted/dedicated; pilot RPO 15 min / RTO 8 h;
   separate tenant tier same baseline with per-tenant restore; per-org
   logical export separate; self-hosted unchanged. See the
   [decision log](saas-phase0-decision-log.md) `P0-RAW-4` and
   [backup validation report](../reports/backup-recovery-export-deletion-validation-2027-01-01.md).
5. **Recorded 2026-12-31:** The SQL Server target is Amazon RDS for SQL Server
   2022 Standard Edition (compatibility level 160, `us-east-1`), with managed
   limits, pilot sizing and proof conditions in the
   [Phase 0 decision log](saas-phase0-decision-log.md) `P0-RAW-5` and
   [SaaS architecture](saas-architecture.md) §5.3.1. PostgreSQL stays the
   pooled option with its own proof; SQLite stays the self-hosted default and
   single-tenant or dedicated option. The [SQL Server EF module viability
   report](../reports/sql-server-ef-module-viability-2026-12-31.md) (#1299)
   records the 2026-12-31 local Organization module proof: 46 passing checks,
   direct-key RLS and context-reset evidence, and bounded blockers that keep
   pooled enablement on hold.
6. **Recorded 2026-12-31:** The split owner for the hosted security and
   connection storage split is recorded in the
   [Phase 0 decision log](saas-phase0-decision-log.md) `P0-RAW-6`.
7. **Recorded 2027-01-01:** PostgreSQL remains unavailable for pooled use
   under `P0-PG-1` (#1326) until its live proof passes. Hosted module areas
   follow `P0-LAUNCH-1` (#1322) and stay disabled by default until their
   proof, security review and required approvals pass.
8. **Recorded 2027-01-01:** The local #1298 slice proof result is recorded in
   the [proof report](../reports/sql-server-raw-store-pooled-proof-2027-01-01.md):
   45 PASS, 0 FAIL, 1 BLOCKED (key width); conditional GO for the local
   isolation pattern and NO-GO for pooled hosted enablement. The blocker and
   remaining port/collation/hosted-lifecycle/managed-RDS work stay open.
9. **Recorded 2027-01-01:** The Organization collation audit (#1315) is
   recorded in the [collation audit](organization-sqlserver-collation-audit.md);
   self-hosted SQLite stays unchanged. The raw-store collation gap remains
   open.

## 7. Exit criteria for this decision gate

This record is ready to close when:

- the `app.db` split and table ownership are approved;
- every tenant-owned table has an explicit tenant key and enforcement rule;
- deletion and export hooks cover all tenant-owned tables and files;
- the project backup gap and overwrite stale-row gap are resolved in design
  by `P0-RAW-3` and verified by implementation/archive compatibility tests;
- the SQL Server proof passes for the slice with no unresolved isolation
  blocker, and the PostgreSQL option passes its proof if pooled hosting is
  offered; and
- no pooled route for either raw-store area is enabled until its relevant
  proof passes and the Phase 0 owner records approval.

**Status (2027-01-02):** repository-side #1298 key-width/collation work, the
47-table port and hosted lifecycle jobs are complete in `main` (#1343–#1358).
The managed RDS proof moved to [SaaS roadmap](saas-implementation-roadmap.md)
Phase 9 (#1359/#1360 closed as deferred), and the final Phase 0 go/no-go
remains incomplete. #1323 is tracked in the
[external-dependency backlog](../backlog/README.md). Keep pooled hosted routes
disabled.

## 8. Evidence appendix

### Raw-store inventory

The tables below cover every current `app.db` and `runs.db` table, its current
store owner and schema source, its hosted store area under `D-SaaS-RAW-1`, its
current organization key, and its main application access paths. Tenant tables
need a direct non-null `organization_id` and tenant RLS under `D-SaaS-RAW-2`;
the key column shows the current state and the hosted requirement. Backup,
restore, retention and export jobs use these same tables as described in §4
and §5 and are not repeated in every row.

#### `app.db` — 21 tables

| Table | Store owner and schema source | Hosted store area | Current organization key | Main access paths and writers |
|---|---|---|---|---|
| `users` | `SecurityStore` (`SecurityStore.cs`) | Platform identity store | No organization key; `user_id` | `SecurityService`, `AuthEndpoints`, `RbacEndpoints`, user settings, owner reset |
| `user_logins` | `SecurityStore` (`SecurityStore.Rbac.cs`) | Platform identity store | No organization key; `user_id` | `SecurityService`, `AuthEndpoints`, login, password and owner-reset flows |
| `owners` | `SecurityStore` (`SecurityStore.cs`) | Platform identity store | No organization key; `id = 1` | `SecurityService`, local owner bootstrap and owner reset |
| `user_preferences` | `SecurityStore` (`SecurityStore.cs`) | Platform identity store | No organization key; `user_id` | user settings services and routes |
| `sessions` | `SecurityStore` (`SecurityStore.cs`) | Platform identity store | Nullable `organization_id` authorization reference; no tenant RLS | `SecurityService`, `AuthEndpoints` session issue, validation and revocation |
| `api_tokens` | `SecurityStore` (`SecurityStore.cs`) | Platform identity store | Nullable `organization_id` authorization reference; no tenant RLS | `SecurityService`, `AuthEndpoints` token issue, list and revoke; API authentication |
| `pairing_codes` | `SecurityStore` (`SecurityStore.cs`) | Platform identity store | Nullable `organization_id` authorization reference; no tenant RLS | pairing endpoints and `SecurityService` device pairing |
| `user_active_organizations` | `SecurityStore` (`SecurityStore.Rbac.cs`) | Platform identity store | `organization_id NOT NULL` authorization reference; no tenant RLS | `SecurityStore.Rbac.Users.cs`, organization selection in `RbacEndpoints` |
| `organizations` | `SecurityStore` (`SecurityStore.Rbac.cs`) | Platform identity store | `organization_id` primary key projection; no tenant RLS | `SecurityStore.Rbac*.cs`, `RbacEndpoints.Organizations`, `RbacEndpoints.Lifecycle`, `OrganizationSecurityBridge`, owner reset |
| `role_assignments` | `SecurityStore` (`SecurityStore.Rbac.cs`) | Tenant data store | Direct `organization_id NOT NULL` | `RbacService`, `RbacEndpoints`, `SecurityStore.Rbac.Lifecycle` |
| `service_identities` | `SecurityStore` (`SecurityStore.Rbac.cs`) | Tenant data store | Direct `organization_id NOT NULL` | `RbacService`, `RbacEndpoints`, `AgentService`, `WorkforceBridgeService`, `OrganizationSecurityBridge` |
| `service_identity_tokens` | `SecurityStore` (`SecurityStore.Rbac.cs`) | Tenant data store | Direct `organization_id NOT NULL` | `RbacService`, `RbacEndpoints`, service token authentication |
| `organization_invitations` | `SecurityStore` (`SecurityStore.Rbac.cs`) | Tenant data store | Direct `organization_id NOT NULL` | `RbacService`, `RbacEndpoints`, `SecurityStore.Rbac.Lifecycle` |
| `organization_agents` | `SecurityStore` (`SecurityStore.Rbac.cs`) | Tenant data store | No direct key; via `service_identity_id`; add direct `organization_id` | `RbacService`, `AgentService`, `WorkforceBridgeService`, `RbacEndpoints` |
| `organization_agent_revisions` | `SecurityStore` (`SecurityStore.Rbac.cs`) | Tenant data store | No direct key; via `agent_id` and service identity; add direct `organization_id` | `AgentService`, `WorkforceBridgeService`, `RbacService`, agent instruction routes |
| `oauth_authorization_codes` | `SecurityStore` (`SecurityStore.OAuth.cs`) | Tenant data store | Direct `organization_id NOT NULL` | `OAuthService`, `OAuthEndpoints` |
| `oauth_mcp_tokens` | `SecurityStore` (`SecurityStore.OAuth.cs`) | Tenant data store | Direct `organization_id NOT NULL` | `OAuthService`, `OAuthEndpoints`, MCP authentication |
| `mcp_delegations` | `SecurityStore` (`SecurityStore.OAuth.cs`) | Tenant data store | Direct `organization_id NOT NULL` | `OAuthService`, MCP authentication |
| `service_connections` | `ConnectionStore` (`ConnectionStore.cs`) | Tenant data store | No organization key; global `owner_user_id` only; add direct `organization_id NOT NULL` under P0-RAW-1 | `ConnectionService`, `ConnectionDefaults`, connection routes, `WorkflowConnectionResolver` |
| `project_connection_grants` | `ConnectionStore` (`ConnectionStore.cs`) | Tenant data store | No direct key; via `project_id`; add direct `organization_id` | `ConnectionService`, connection routes, `WorkflowConnectionResolver`, project access checks |
| `project_connection_defaults` | `ConnectionStore` (`ConnectionStore.cs`) | Tenant data store | No direct key; via `project_id`; add direct `organization_id` | `ConnectionDefaults`, connection routes, `WorkflowConnectionResolver` |

#### `runs.db` — 26 tables

| Table | Store owner and schema source | Hosted store area | Current organization key | Main access paths and writers |
|---|---|---|---|---|
| `projects` | `ProjectStore` (`ProjectStore.cs`) | Tenant data store | Direct nullable `organization_id`; `project_id` primary key; make non-null hosted | `ProjectStore`, `ProjectApi`, `ProjectDatedRecordApi`, `ProjectBackup`, `ProjectAccess`, reporting, calendar, email, uploads, `OrganizationStorage` |
| `project_milestones` | `ProjectStore` (`ProjectStore.DatedRecords.cs`) | Tenant data store | No direct key; via `project_id` | `ProjectStore`, `ProjectDatedRecordApi`, `ProjectDatedRecordCalendarReader`, `ProjectBackup` |
| `project_deliverable_targets` | `ProjectStore` (`ProjectStore.DatedRecords.cs`) | Tenant data store | No direct key; via `project_id` | `ProjectStore`, `ProjectDatedRecordApi`, `ProjectDatedRecordCalendarReader`, `ProjectBackup` |
| `project_subresource_idempotency` | `ProjectStore` (`ProjectStore.DatedRecords.cs`) | Tenant data store | Direct `organization_id NOT NULL`; `project_id` | `ProjectDatedRecordApi`, `ProjectStore`, idempotent dated-record routes |
| `project_uploads` | `ProjectStorage` schema (`ProjectStorage.cs`) and `ProjectUploadStore` rows (`ProjectUploadStore.cs`) | Tenant data store | No direct key; via `project_id` | `ProjectUploadStore`, `UploadService`, `ArtifactApi`, `ExportService`, `ProjectBackup`, `ProjectStorage` |
| `runs` | `WorkflowRunStore` (`WorkflowRunStore.cs`) | Tenant data store | Direct nullable `organization_id`; `project_id` nullable; make `organization_id` non-null hosted | `WorkflowRunStore`, `WorkflowRunService`, `WorkflowRunApi`, `WorkflowCommand`, `ProjectAccess`, `OperationsRunObserver`, `OperationsRunLinkReconciler`, `ProjectBackup` |
| `run_steps` | `WorkflowRunStore` (`WorkflowRunStore.cs`) | Tenant data store | No direct key; via `run_id` | `WorkflowRunStore`, `WorkflowRunService`, `WorkflowCommand`, `ProjectBackup` |
| `run_events` | `WorkflowRunStore` (`WorkflowRunStore.cs`) | Tenant data store | No direct key; via `run_id` | `WorkflowRunStore`, `WorkflowRunService`, `WorkflowRunApi`, SSE event streams, `ProjectBackup` |
| `run_leases` | `WorkflowRunStore` (`WorkflowRunStore.cs`) | Tenant data store | No direct key; via `run_id` | `WorkflowRunStore`, `WorkflowRunService`, `WorkflowCommand`, `OperationsRunObserver`, `OperationsRunLinkReconciler` |
| `run_feedback` | `WorkflowRunStore` (`WorkflowRunStore.cs`) | Tenant data store | No direct key; via `run_id` | `WorkflowRunStore`, `WorkflowRunService`, `WorkflowRunApi`, `ProjectBackup` |
| `approvals` | `WorkflowRunStore` (`WorkflowRunStore.cs`) | Tenant data store | No direct key; via `run_id` | `WorkflowRunStore`, `WorkflowRunService`, `WorkflowRunApi`, `ProjectBackup` |
| `approval_rounds` | `WorkflowRunStore` (`WorkflowRunStore.ApprovalRounds.cs`) | Tenant data store | No direct key; via `run_id` | `WorkflowRunStore`, `WorkflowRunService`, approval routes, `ProjectBackup` |
| `run_artifacts` | `WorkflowRunStore` (`WorkflowRunStore.cs`) | Tenant data store | No direct key; via `run_id` | `WorkflowRunStore`, artifact ingestion and API, `ProjectBackup` |
| `project_artifacts` | `WorkflowRunStore` (`WorkflowRunStore.cs`) | Tenant data store | Direct `organization_id` or `project_id`; exactly one today. Hosted mode must populate non-null `organization_id` on every row | `WorkflowRunStore`, artifact ingestion and API, revision flow, reporting artifact flow, `ProjectAccess`, `ProjectBackup`, `ExportService` |
| `project_artifact_edges` | `WorkflowRunStore` (`WorkflowRunStore.cs`) | Tenant data store | No direct key; via `project_id` | `WorkflowRunStore`, artifact graph and revision flow, `ProjectBackup` |
| `artifact_decisions` | `WorkflowRunStore` (`WorkflowRunStore.cs`) | Tenant data store | No direct key; via `project_id` | `WorkflowRunStore`, artifact review and decision services, revision flow |
| `artifact_ratings` | `WorkflowRunStore` (`WorkflowRunStore.cs`) | Tenant data store | No direct key; via `project_id` | `WorkflowRunStore`, artifact review and rating services |
| `artifact_revisions` | `WorkflowRunStore` (`WorkflowRunStore.Revisions.cs`) | Tenant data store | No direct key; via `project_id` | `WorkflowRunStore`, revision flow, artifact API |
| `artifact_active_versions` | `WorkflowRunStore` (`WorkflowRunStore.Revisions.cs`) | Tenant data store | No direct key; via `project_id` | `WorkflowRunStore`, revision flow, artifact API |
| `diagnostic_occurrences` | `WorkflowRunStore` (`WorkflowRunStore.Diagnostics.cs`) | Tenant data store | No direct key; via `run_id` or `project_id`; both nullable | `WorkflowRunStore.Diagnostics`, diagnostics API, `DiagnosticsHealth`, host and runtime writers; excluded from `ProjectBackup` |
| `qa_reports` | `QaStore` (`QaStore.cs`) | Tenant data store | No direct key; via `project_id` | `QaStore`, QA API (`QaRecords`, `QaJudgments`, `QaSummary`), `ExportService` |
| `qa_judgments` | `QaStore` (`QaStore.cs`) | Tenant data store | No direct key; via `project_id` | `QaStore`, QA API (`QaRecords`, `QaJudgments`, `QaSummary`), `ExportService` |
| `qa_calibrations` | `QaStore` (`QaStore.cs`) | Tenant data store | No direct key; via `project_id` | `QaStore`, QA API (`QaRecords`, `QaJudgments`, `QaSummary`), `ExportService` |
| `qa_reviews` | `QaStore` (`QaStore.cs`) | Tenant data store | No direct key; via `project_id` | `QaStore`, QA API (`QaRecords`, `QaJudgments`, `QaSummary`), `ExportService` |
| `batches` | `BatchStore` (`BatchStore.cs`) | Tenant data store | No direct key; via `project_id` | `BatchStore`, `BatchService`, `BatchEndpoints` |
| `batch_runs` | `BatchStore` (`BatchStore.cs`) | Tenant data store | No direct key; via `batch_id` and `run_id` | `BatchStore`, `BatchService`, `BatchEndpoints` |

### Caller map

| Area | Main callers and consumers |
|---|---|
| Global identity and account rows | `SecurityService`, `AuthEndpoints`, `RbacEndpoints.Organizations`, user settings, owner reset |
| Organization, role and agent security rows | `RbacService`, `RbacEndpoints` (organizations, members, invitations, service identities, agents), `AgentService`, `WorkforceBridgeService`, `OrganizationSecurityBridge` |
| OAuth and MCP rows | `OAuthService`, `OAuthEndpoints`, MCP authentication paths |
| Connection rows | `ConnectionService`, `ConnectionDefaults`, connection routes, `WorkflowConnectionResolver` |
| Projects and dated records | `ProjectStore`, `ProjectApi`, `ProjectDatedRecordApi`, `ProjectDatedRecordCalendarReader`, `ProjectBackup`, reporting, email, uploads, `OrganizationStorage` |
| Runs, approvals and artifacts | `WorkflowRunStore`, `WorkflowRunService`, `WorkflowRunApi`, `WorkflowCommand`, artifact ingestion and API, revision flow, reporting artifact flow, `OperationsRunObserver`, `OperationsRunLinkReconciler`, `ProjectAccess` |
| QA | `QaStore`, `QaApi` through `QaRecords`, `QaJudgments`, `QaSummary`, `ExportService` |
| Batches | `BatchStore`, `BatchService`, `BatchEndpoints` |
| Uploads | `ProjectUploadStore`, `UploadService`, `ArtifactApi`, `ExportService`, `ProjectStorage` |
| Diagnostics | `WorkflowRunStore.Diagnostics`, diagnostics API, `DiagnosticsHealth`, host and runtime writers |

### Source files reviewed

- `dotnet/src/CronusFlow.App/Security/SecurityStore.cs`
- `dotnet/src/CronusFlow.App/Security/SecurityStore.Rbac.cs`
- `dotnet/src/CronusFlow.App/Security/SecurityStore.Rbac.Users.cs`
- `dotnet/src/CronusFlow.App/Security/SecurityStore.Rbac.Lifecycle.cs`
- `dotnet/src/CronusFlow.App/Security/SecurityStore.Rbac.Agents.Write.cs`
- `dotnet/src/CronusFlow.App/Security/SecurityStore.OAuth.cs`
- `dotnet/src/CronusFlow.App/Security/OAuthService.cs`
- `dotnet/src/CronusFlow.App/Security/RbacEndpoints.Lifecycle.cs`
- `dotnet/src/CronusFlow.App/Web/Connections/ConnectionStore.cs`
- `dotnet/src/CronusFlow.App/Web/Settings/FullInstanceBackupService.cs`
- `dotnet/src/CronusFlow.App/Web/Settings/HostBackupService.cs`
- `dotnet/src/CronusFlow.Conductor/Projects/ProjectStore.cs`
- `dotnet/src/CronusFlow.Conductor/Projects/ProjectStore.DatedRecords.cs`
- `dotnet/src/CronusFlow.Conductor/Projects/ProjectStore.DatedRecords.Lifecycle.cs`
- `dotnet/src/CronusFlow.Conductor/Projects/ProjectStore.DatedRecords.Support.cs`
- `dotnet/src/CronusFlow.Conductor/Projects/ProjectStorage.cs`
- `dotnet/src/CronusFlow.Conductor/Projects/ProjectBackup.cs`
- `dotnet/src/CronusFlow.Conductor/Workflows/Runs/WorkflowRunStore.cs`
- `dotnet/src/CronusFlow.Conductor/Workflows/Runs/WorkflowRunStore.ApprovalRounds.cs`
- `dotnet/src/CronusFlow.Conductor/Workflows/Runs/WorkflowRunStore.Revisions.cs`
- `dotnet/src/CronusFlow.Conductor/Workflows/Runs/WorkflowRunStore.Diagnostics.cs`
- `dotnet/src/CronusFlow.Conductor/Workflows/Runs/WorkflowRunStore.ReportingArtifacts.cs`
- `dotnet/src/CronusFlow.Conductor/Workflows/Runs/QaStore.cs`
- `dotnet/src/CronusFlow.App/Web/Batches/BatchStore.cs`
- `dotnet/src/CronusFlow.App/Web/Batches/BatchService.cs`
- `dotnet/src/CronusFlow.App/Web/Uploads/ProjectUploadStore.cs`
- `dotnet/src/CronusFlow.App/Web/Diagnostics/DiagnosticsHealth.cs`
- `dotnet/src/CronusFlow.App/Web/WebCommand.cs`
- `dotnet/tests/CronusFlow.Tests/PersistenceTestSupport.cs`
