# Phase 1 raw-store SQL Server port plan

Status: **planning record, 2027-01-01; updated 2027-01-02.** The owner approved
and created the proposed issues `P1RAW-01` to `P1RAW-18` on 2027-01-01; see
the [Phase 1 and Phase 2 SaaS issue map](saas-phase1-phase2-issue-map.md).
On 2027-01-02 the remaining AWS/Azure-gated managed proof acceptance from
`P1RAW-17` (#1359) and `P1RAW-18` (#1360) moved to the
[SaaS roadmap](saas-implementation-roadmap.md) Phase 9; both issues are closed
as deferred, not complete. All other `P1RAW` issues are complete in `main`.
This document still creates no application code, schema, migration,
dependency or infrastructure. No pooled hosted route is enabled by this plan.

Related records:
[SaaS raw-store isolation decision](saas-raw-store-isolation.md),
[SaaS Phase 0 decision log](saas-phase0-decision-log.md),
[SaaS implementation roadmap](saas-implementation-roadmap.md),
[SaaS domain model](saas-domain-model.md),
[SaaS security model](saas-security-model.md),
[SaaS architecture](saas-architecture.md) §5.3.1,
[SQL Server pooled raw-store slice proof](../reports/sql-server-raw-store-pooled-proof-2027-01-01.md),
[SQL Server EF module viability report](../reports/sql-server-ef-module-viability-2026-12-31.md),
[Organization SQL Server provider path](organization-sqlserver-provider.md),
[Organization SQL Server key widths](organization-sqlserver-key-widths.md) and
[Organization SQL Server collation audit](organization-sqlserver-collation-audit.md).

## 1. Purpose and scope

This plan turns the Phase 0 raw-store outcomes into a bounded Phase 1 work
breakdown for the optional SQL Server hosted path. It covers the raw
`app.db` (21 tables) and `runs.db` (26 tables) stores, **47 tables in total**:

| Store area | Tables | Owner | Isolation rule |
|---|---:|---|---|
| Platform identity store | 9 | `SecurityStore` (`SecurityStore*.cs`) | Platform role only; no tenant RLS; tenant role has no access |
| Tenant data store — organization security and connections | 12 | `SecurityStore` (9) and `ConnectionStore` (3) | Direct non-null `organization_id`, tenant RLS |
| Tenant data store — customer project and workflow content | 26 | `WorkflowRunStore` (15), `ProjectStore` (4), `ProjectStorage` schema and `ProjectUploadStore` rows for `project_uploads` (1), `QaStore` (4), `BatchStore` (2) | Direct non-null `organization_id`, tenant RLS |

The work has four workstreams:

1. Fix the blocked `project_subresource_idempotency` key width and audit all
   raw-store key widths.
2. Audit raw-store collation and case rules and apply explicit SQL Server
   rules.
3. Port the complete 47-table raw-store schema, store SQL, keys, RLS and
   validator, while keeping self-hosted SQLite unchanged.
4. Implement the hosted lifecycle work approved in Phase 0: `.sfexport`
   export, `DeletionJob` and module purge hooks, retention jobs, hosted
   `ProjectBackup` alignment and the blocked backup/PITR restore drill.

**Phase mapping:** the
[SaaS roadmap](saas-implementation-roadmap.md) places the control plane and
tenant domain in Phase 1 and the multi-tenant data plane in Phase 3. This plan
covers the raw-store work needed across that boundary: audits, key-width
design, provider foundation and lifecycle contracts start in Phase 1; the
complete 47-table data-plane port and hosted lifecycle hooks land in Phase 3.
This plan does not change the roadmap or claim that Phase 1 alone enables the
raw-store area.

**Out of scope:** changes to self-hosted SQLite behavior or layout; the
PostgreSQL pooled option (deferred under `P0-PG-1`); the other seven EF module
stores; customer onboarding, billing or UI; infrastructure provisioning; and
the managed Amazon RDS proof (#1323), whose remaining acceptance is now in
roadmap Phase 9 and remains blocked externally. This
plan does not create the Phase 1 `CronusFlow.Platform` control plane, durable
queue or object-storage service; lifecycle issues depend on those contracts.

## 2. Phase 0 baseline and gates

The table below records the Phase 0 baseline at 2027-01-01. Later
implementation status is in §5 and the evidence reports; baseline
"not implemented" notes are historical.

| Phase 0 evidence | Result | What it means for this plan |
|---|---|---|
| #1298 local raw-store slice proof | **45 PASS, 0 FAIL, 1 BLOCKED** on SQL Server 2022 Standard 16.0.4335.5 (local container, not RDS) | Isolation pattern is conditionally proven; pooled hosted enablement is **NO-GO** |
| #1298 blocked check | `pk_project_subresource_idempotency` reached **906 bytes** against the **900-byte** clustered-index limit; schema warning at **1,152 bytes** | Bounded key design and clean rerun are required before Phase 0 go/no-go (target 2027-01-15) |
| #1298 collation gap | Database default `Latin1_General_100_CI_AS_SC`; raw-store identifiers compare case-insensitively on SQL Server while SQLite's default is `BINARY` | Raw-store collation audit is required, analogous to #1315 |
| #1298 port gaps | Proof schema was a hand-built 29-table proxy (24 tenant tables including 2 proof-only tables), not the production store SQL or all 47 tables | Full 47-table provider path, schema validator and table tests are required |
| #1315 Organization collation audit | Complete for the Organization module only; 28 SQL Server tests passed, 6 new collation tests; SQLite unchanged | Provides the audit and test pattern for raw stores; does not cover raw stores |
| #1305 backup, recovery, export and deletion validation | `P0-RAW-4` approved; local backup tests passed (27 focused, 63 broader); hosted `.sfexport`, `DeletionJob` and purge hooks were not implemented at baseline (now in `main` #1355–#1358) | Local lifecycle implementation is in `main`; managed RDS PITR/restore drill moved to roadmap Phase 9 |
| #1323 managed RDS proof | **Blocked externally**: no approved AWS account, budget or credentials | RDS build, TLS, Multi-AZ, provider limits and RDS restore are not proven; keep pooled area disabled |
| #1299/#1313/#1314/#1316/#1317 Organization SQL Server path | Provider-only SQL Server path, zero key-length warnings, 17-table RLS fix, least-privilege roles, schema validator and dedicated CI job exist for Organization | Reuse the provider/validator/role/CI pattern; do not copy Organization-specific EF assumptions into the raw SQLite stores |

**Approved decisions that constrain the work:**

- `D-SaaS-RAW-1` and `P0-RAW-1`: split by data class, not by legacy file.
  Keep the 9 platform identity tables outside tenant RLS. Keep all 12
  organization security/connection tables and all 26 `runs.db` tables in the
  tenant store with RLS. Hosted `service_connections` is organization-owned;
  the global owner-only model is removed in hosted mode.
- `P0-RAW-2`: hosted retention windows and export scope are fixed
  (diagnostics 30 days and 50,000 rows per organization; leases and
  idempotency 24 hours; sessions, API tokens and service-identity tokens 30
  days after expiry or revocation; pairing codes 7 days; OAuth/MCP windows
  unchanged). Customer export excludes secrets, raw diagnostics, leases and
  idempotency rows; deletion removes those rows too.
- `P0-RAW-3`: hosted `ProjectBackup` includes 23 tables; excludes
  `diagnostic_occurrences`, `run_leases` and
  `project_subresource_idempotency`; overwrite restore clears included rows
  plus stale leases and idempotency rows; diagnostics stay live. Self-hosted
  `ProjectBackup` stays unchanged.
- `P0-RAW-4`: managed SQL Server PITR with a 7-day pilot window plus daily
  encrypted snapshots kept for 30 days; pilot targets RPO 15 minutes and RTO
  8 hours until measured; restore must reapply deletion before customer
  access. Provider configuration and the restore drill depend on #1323.
- `P0-LAUNCH-1`: every hosted area is disabled by default and fails closed
  until its proof, security review and approvals pass. The raw `runs.db`
  slice is wave 2 and enables only after the raw-store pooled proof,
  export/deletion validation and RLS stress proof pass.
- `P0-RAW-5` / architecture §5.3.1: approved target is Amazon RDS for SQL
  Server 2022 Standard Edition 16.0, compatibility level 160, Multi-AZ,
  `us-east-1`, private subnets, TLS required, database collation
  `Latin1_General_100_CI_AS_SC`; one RDS instance with separate platform
  identity and tenant data databases, separate owner/migration and
  application logins per service role, and no application login with access
  to both stores or cross-database queries.

**Gate status (2027-01-02):**

1. Key-width fix and clean #1298 slice check: complete in `main` (#1343); see
   [raw-store SQL Server evidence](../reports/raw-store-sqlserver-evidence-2027-01-01.md).
2. Raw-store collation audit with tests: complete in `main` (#1344).
3. Full 47-table provider path, schema validator, RLS, role boundary,
   context reset, backfill/orphan handling and live CI job: complete in `main`
   (#1345–#1354).
4. Hosted lifecycle jobs and tests (export, deletion, retention and archive
   alignment): complete in `main` with local SQL Server evidence
   (#1355–#1358); managed backup/PITR restore reapply moved to roadmap
   Phase 9.
5. Managed RDS proof (#1323) with pinned build/limits and restore drill:
   moved to roadmap Phase 9.
6. Security architecture review and go/no-go record: part of the roadmap
   Phase 9 enablement gate; only then can a wave be enabled.

## 3. Target design constraints

- **Keep store ownership and one business implementation.** `SecurityStore`,
  `ConnectionStore`, `ProjectStore`, `ProjectStorage`, `ProjectUploadStore`,
  `WorkflowRunStore`, `QaStore` and `BatchStore` keep their tables and
  responsibilities. Hosted SQL Server must not create a second business
  implementation. Self-hosted SQLite remains the default and unchanged.
- **The raw stores have no EF model or provider abstraction today.** They use
  direct `Microsoft.Data.Sqlite` commands in `CronusFlow.App` and
  `CronusFlow.Conductor`, with no SQL Server implementation and no schema
  validator. The first port decision is the provider boundary: a
  provider-neutral database layer inside the existing stores, or provider
  SQLite/SQL Server store paths behind the existing interfaces. Resolve this
  in `P1RAW-03` before bulk table conversion. A broad boundary refactor can
  add **6–12 PM** per the roadmap risk note.
- **Server-side isolation.** Tenant tables need a direct non-null
  `organization_id`, organization-leading indexes, schema-bound `FILTER` and
  `BLOCK` RLS predicates over `SESSION_CONTEXT(N'organization_id')`, and a
  non-owner application role. Platform tables stay outside tenant RLS and
  are denied to the tenant role. Schema changes run under a separate
  owner/migration role with `sp_getapplock` and a bounded fail-closed
  timeout.
- **Context reset.** Set tenant context at transaction start from verified
  request or job scope. Clear or reset before pooled reuse and on exception,
  cancellation and rollback paths. Never trust an organization ID from a
  header, query string or unchecked body.
- **Collation.** Use the database default `Latin1_General_100_CI_AS_SC` and
  explicit `Latin1_General_100_BIN2` for identifiers, hashes, tokens and
  other case-sensitive comparisons. Map every raw-store `COLLATE NOCASE` and
  enum/check/index/trigger comparison to an explicit rule. Document
  trailing-space and accent behavior where SQL Server differs from SQLite.
- **Keys and identifiers.** Cluster key limit is 900 bytes; nonclustered
  index limit is 1,700 bytes; SQL Server identifiers are limited to 128
  characters. Schema validation must reject over-limit keys and generated
  names, and schema creation must emit zero key-length warnings.
- **Forward schema baseline and ledger.** `app.db` and `runs.db` have no
  version ledger today. Before hosted cutover, the provider path needs an
  approved forward schema baseline, ledger, validator and fail-closed
  initialization. Runtime catalog checks must use SQL Server system views,
  not SQLite `PRAGMA`.
- **Backfill and orphan handling.** Backfill tenant keys only from verified
  parent rows. Reject or quarantine orphan rows; do not invent an
  organization. A SQLite-to-hosted customer data migration is not approved
  by this plan.

## 4. Workstream detail

### 4.1 Key-width fix and audit

The #1298 blocker is a key-design issue. `project_subresource_idempotency`
stores a five-part natural key (`organization_id`, `project_id`,
`actor_user_id`, `route_key`, `idempotency_key`). Validation currently allows
long identifiers and idempotency keys (up to 200 characters in
`ProjectDatedRecordValidation`). Mapping all five columns as `nvarchar(128)`
or wider exceeds the clustered limit when values are long.

Recommended direction for `P1RAW-01`, to confirm before implementation:

- Use a bounded clustered primary key, for example a surrogate
  `idempotency_row_id` (`bigint` identity), and enforce the five-part natural
  key with a unique index over `(organization_id, key_version, key_hash)`.
  Compute `key_hash` as SHA-256 over a versioned, length-prefixed UTF-8
  encoding of the fields in fixed order (`organization_id`, `project_id`,
  `actor_user_id`, `route_key`, `idempotency_key`), and store it as
  `binary(32)`. Retain the full natural-key columns and compare them whenever
  a hash matches: an identical full key is an idempotency replay, while a
  hash match with a different full key is a collision and must fail closed
  with an explicit collision error, not be treated as a replay. Tests must
  prove replay detection, distinct-key acceptance and the collision failure
  path (for example with an injected test hash).
- Alternative: shorten the key columns only if the API and domain validation
  limits are formally changed in a separately approved contract change. Do
  not silently truncate keys.
- Audit every primary key, unique index and filtered index in all 47 tables
  for clustered/nonclustered width before conversion. Document widths in a
  table like the Organization key-width record.
- Acceptance test: insert and update at maximum allowed lengths pass within
  900 bytes for clustered keys and 1,700 bytes for nonclustered keys; proof
  schema creation reports zero key-length warnings; duplicate detection and
  idempotency replay still reject duplicate natural keys; the collision path
  fails closed; the #1298 slice rerun has zero blocked checks; self-hosted
  SQLite is unchanged. Production provider DDL and validator enforcement
  land in `P1RAW-03` and the table slices.

### 4.2 Raw-store collation and case-rule audit

Repeat the #1315 method for the raw stores:

- Inventory every character column in the 47 tables and every comparison in
  store SQL, indexes, filtered-index predicates, CHECK constraints, triggers
  and RLS predicates.
- Apply explicit rules: `BIN2` for identifiers, keys, hashes, tokens and
  fingerprints; `BIN2` for enumerated check values and status predicates;
  define the `user_logins.login_name` rule, where SQLite uses
  `COLLATE NOCASE` and the proof used `CI_AS_SC`; define the
  `organizations`/join key rules and any display text that intentionally
  uses `CI_AS_SC`.
- Document behavior for ASCII and Unicode case, accents, trailing spaces,
  `LEN` vs `LENGTH`, `LIKE`/search and ordering.
- Convert the two raw-store `COLLATE NOCASE` locations
  (`SecurityStore.Rbac.cs` schema and `SecurityStore.Rbac.Users.cs` lookup) to
  the same explicit rule; do not leave one path case-insensitive and the
  other case-sensitive.
- Acceptance tests: catalog test that every column and computed/RLS
  comparison has the intended explicit collation; tests for case, accent,
  trailing spaces, enum/check values, hash columns, filtered indexes,
  triggers and RLS context case; SQLite regression unchanged; live SQL Server
  CI job fails if tests skip.

### 4.3 47-table port

The port covers all 47 tables, not only the 24 tenant tables proven in #1298.
The main SQLite-specific constructs already found in raw stores are:

- `INSERT OR REPLACE` in `ProjectBackup.cs` and
  `ProjectStore.DatedRecords.Support.cs`.
- `rowid` ordering and cleanup, and `last_insert_rowid()`, in `ProjectStore`,
  `ProjectStore.DatedRecords.Lifecycle.cs` and `WorkflowRunStore.cs`.
- `PRAGMA table_info` schema checks in the raw stores and backup paths.
- `ATTACH DATABASE` in `ProjectBackup.cs`; hosted mode must use an
  application export/import path, not attached SQLite files.
- `COLLATE NOCASE` for `user_logins.login_name`.
- Text timestamps, partial/filtered unique indexes, CHECK constraints,
  transaction/locking behavior and SQL Server identifier limits.
- `LIMIT`/SQLite-specific SQL and parameter syntax where the store SQL is
  reused; port with concurrency-safe upsert/update-or-insert behavior and
  deterministic ordering keys where `rowid` was used for ordering.

Port order and table groups:

| Group | Tables | Count | Notes |
|---|---|---:|---|
| Platform identity | `users`, `user_logins`, `owners`, `user_preferences`, `sessions`, `api_tokens`, `pairing_codes`, `user_active_organizations`, `organizations` | 9 | Platform role; no tenant RLS; tenant role denied; login-name rule |
| Organization security | `role_assignments`, `service_identities`, `service_identity_tokens`, `organization_invitations`, `organization_agents`, `organization_agent_revisions`, `oauth_authorization_codes`, `oauth_mcp_tokens`, `mcp_delegations` | 9 | Add direct keys to `organization_agents` and `organization_agent_revisions` where missing; direct-key RLS; filtered unique active role assignment |
| Connections | `service_connections`, `project_connection_grants`, `project_connection_defaults` | 3 | `organization_id NOT NULL` on `service_connections`; project-derived grants/defaults; `P0-RAW-1` |
| Projects and dated records | `projects`, `project_milestones`, `project_deliverable_targets`, `project_subresource_idempotency`, `project_uploads` | 5 | Make `projects.organization_id` non-null hosted; direct keys for children; apply key-width design |
| Runs, approvals and run artifacts | `runs`, `run_steps`, `run_events`, `run_leases`, `run_feedback`, `approvals`, `approval_rounds`, `run_artifacts` | 8 | Make `runs.organization_id` non-null hosted; direct keys for run children; replace `rowid` ordering |
| Artifacts, reviews, revisions and diagnostics | `project_artifacts`, `project_artifact_edges`, `artifact_decisions`, `artifact_ratings`, `artifact_revisions`, `artifact_active_versions`, `diagnostic_occurrences` | 7 | Populate `project_artifacts.organization_id` on every hosted row; update exclusive `project_id`/`organization_id` CHECK; organization-level report artifacts; decide scope for diagnostics with no run/project |
| QA and batches | `qa_reports`, `qa_judgments`, `qa_calibrations`, `qa_reviews`, `batches`, `batch_runs` | 6 | Direct keys via project/batch; composite FKs; RLS |

Each table slice must deliver schema DDL, model/validator coverage, composite
foreign keys including `organization_id`, organization-leading indexes, RLS
policy coverage, table-specific CHECK/filtered-index/trigger tests and
per-operation tests as the application role (own read/write, cross-tenant
read/write/delete denial, missing/invalid context denial, row-move block).
Schema validation must fail when a tenant table lacks a policy, a key exceeds
limits, a collation is missing or a platform table is exposed to the tenant
role.

### 4.4 Hosted lifecycle jobs

Hosted lifecycle covers the `P0-RAW-2`, `P0-RAW-3`, `P0-RAW-4` and
`P0-DEL-1` outcomes for the raw stores:

- **Export (`.sfexport` format version 1):** Platform-owned `DataExportJob`
  with raw-store module exporters. Include customer business data, files,
  artifact history, QA, batches and the customer audit subset. Exclude
  credentials/secrets, raw diagnostics, leases and idempotency rows. Record
  inclusion/exclusion with a reason. The manifest records schema versions,
  sizes, SHA-256 hashes and audit checkpoint; files use tenant-prefixed
  content-addressed object keys. Do not use SQLite `ATTACH` in hosted mode.
- **Deletion (`DeletionJob`):** module-owned purge hooks remove every
  tenant-owned row in dependency order, artifact files, object prefixes,
  queue items and leases. Remove excluded operational and secret rows too.
  Record counts, failures and a deletion certificate. Prove retry
  idempotency, zero rows for the deleted organization, another organization
  unchanged, and no residual secrets/diagnostics/leases/idempotency. Restore
  must reapply the deletion list or an idempotent purge before customer
  access.
- **Retention:** run the approved `P0-RAW-2` windows with counts and failure
  evidence: diagnostics 30 days and 50,000 rows per organization; run leases
  24 hours; idempotency rows 24 hours; sessions, API tokens and
  service-identity tokens 30 days after expiry/revocation; used or expired
  pairing codes 7 days; OAuth/MCP codes and delegations 1 hour and MCP tokens
  1 day. Use the shared leased worker with explicit tenant context. Keep the
  self-hosted per-store cap unchanged.
- **Hosted `ProjectBackup`:** align with `P0-RAW-3`: include the existing 13
  tables plus `artifact_decisions`, `artifact_ratings`, `artifact_revisions`,
  `artifact_active_versions`, `qa_reports`, `qa_judgments`, `qa_calibrations`,
  `qa_reviews`, `batches` and `batch_runs` (23 tables); exclude
  `diagnostic_occurrences`, `run_leases` and
  `project_subresource_idempotency`. Overwrite restore deletes all
  project-scoped rows in included tables plus stale leases and idempotency
  rows; diagnostics stay live. Add old/new archive compatibility tests and
  overwrite-restore tests. Self-hosted `ProjectBackup` stays unchanged.
- **Backup/PITR and restore:** configure and prove managed SQL Server PITR
  (7-day pilot window) plus daily encrypted snapshots kept 30 days; restore
  to an isolated target, validate schema and tenant references, reapply
  deletion before customer access, and measure RPO/RTO. This work is blocked
  until an approved AWS account and budget exist; the blocker is tracked in the
  [external-dependency backlog](../backlog/README.md).

## 5. Issue breakdown

The owner approved the split and created `P1RAW-01` to `P1RAW-18` in the GitHub
tracker on 2027-01-01; actual issue numbers are in the
[Phase 1 and Phase 2 SaaS issue map](saas-phase1-phase2-issue-map.md). Each issue
must follow the repository workflow: branch from up-to-date `main`, pull
request, independent review, required checks and squash merge. Self-hosted
SQLite tests remain required in every issue.

### 5.1 Key-width and collation work

| Planned ID (issue) | Title | Scope | Depends on | Size |
|---|---|---|---|---:|
| [`P1RAW-01`](https://github.com/schbubba/CronusFlow/issues/1343) | Raw-store SQL Server: fix `project_subresource_idempotency` key width and audit all raw keys | Key-width catalogue for 47 tables; bounded key design and canonical hash encoding; update disposable proof schema/harness; max-length, duplicate/replay and collision tests; clean rerun of #1298 slice; record provider schema/validator requirement for the production path; update Phase 0 conditional evidence | None (Phase 0 #1298 conditional item; owner `schbubba`, target 2027-01-15). Production provider DDL/validator enforcement lands in `P1RAW-03` and table slices | M (1–2 pd, rough) |
| [`P1RAW-02`](https://github.com/schbubba/CronusFlow/issues/1344) | Raw-store SQL Server: audit and apply collation and case rules | Per-column/code audit; `BIN2` vs `CI_AS_SC` mapping including `user_logins.login_name`; trailing-space/accent/order rules; catalog and behavior tests; apply in provider path and RLS/index/check/trigger definitions; update collation audit document | Audit starts now; implementation after `P1RAW-03` | M (1–3 pd, rough) |

Acceptance for `P1RAW-01`: zero key-length warnings in the proof schema;
max length insert/update within 900/1,700 bytes; duplicate natural key still
rejected; collision path fails closed; no silent truncation; SQLite
unchanged; #1298 rerun has 0 blocked. Production provider DDL and validator
enforcement land in `P1RAW-03` and the table slices.

Acceptance for `P1RAW-02`: catalog test covers all raw character columns and
RLS comparisons; case, accent, trailing-space, enum/hash/filtered-index and
trigger tests pass; forced SQL Server CI job fails on skip; SQLite regression
passes.

### 5.2 Port foundation and table slices

| Planned ID (issue) | Title | Scope | Depends on | Size |
|---|---|---|---|---:|
| [`P1RAW-03`](https://github.com/schbubba/CronusFlow/issues/1345) | Raw-store SQL Server: build provider foundation, schema validator, roles and live CI job | Record provider-boundary decision; add SQL Server provider path; separate platform identity and tenant data databases with separate owner/migration and application logins per service role and denied cross-database access; RLS predicate/policy; forward baseline/ledger; `sp_getapplock` initialization; `SESSION_CONTEXT` set/clear contract; catalog validator; dedicated SQL Server 2022 CI job that fails on skipped tests | `P1RAW-01` key-width policy; coordinate with Phase 2 tenant-context contract | L (3–6 pd, rough) |
| [`P1RAW-04`](https://github.com/schbubba/CronusFlow/issues/1346) | Raw-store SQL Server: replace SQLite-specific store SQL constructs | Upsert replacement with concurrency tests; deterministic ordering instead of `rowid`; remove `last_insert_rowid()`; catalog checks instead of `PRAGMA`; stop using `ATTACH` on hosted paths (the `.sfexport` export path itself is `P1RAW-13`); explicit login lookup; identifier-length checks; timestamp format/order handling | [`P1RAW-03`](https://github.com/schbubba/CronusFlow/issues/1345) | M (2–4 pd, rough) |
| [`P1RAW-05`](https://github.com/schbubba/CronusFlow/issues/1347) | Raw-store SQL Server: port platform identity tables (9 tables) | 9 tables in platform identity store; no tenant RLS; platform role DML; tenant role denied; login-name uniqueness rule; session/token/authorization-reference tests; schema validator coverage | `P1RAW-03`, `P1RAW-04`, `P1RAW-02` as rules apply | M |
| [`P1RAW-06`](https://github.com/schbubba/CronusFlow/issues/1348) | Raw-store SQL Server: port organization security tables (9 tenant tables) | Direct keys where missing; backfill/orphan checks; RLS on all 9; filtered unique active role assignment; OAuth/MCP/agent/invitation security tests | `P1RAW-03`, `P1RAW-04`, `P1RAW-02` | M |
| [`P1RAW-07`](https://github.com/schbubba/CronusFlow/issues/1349) | Raw-store SQL Server: port connection tables (3 tenant tables) | `P0-RAW-1` organization-owned `service_connections`; direct keys for grants/defaults; project-org consistency; RLS; no global owner-only path in hosted mode; connection metadata/secret-reference checks | `P1RAW-03`, `P1RAW-04`, `P1RAW-02` | S–M |
| [`P1RAW-08`](https://github.com/schbubba/CronusFlow/issues/1350) | Raw-store SQL Server: port project and dated-record tables (5 tenant tables) | `projects.organization_id` non-null hosted; direct keys for milestones/targets/uploads; key-width design on idempotency; upload/storage metadata; indexes/FKs; RLS | `P1RAW-01`, `P1RAW-03`, `P1RAW-04`, `P1RAW-02` | M |
| [`P1RAW-09`](https://github.com/schbubba/CronusFlow/issues/1351) | Raw-store SQL Server: port run, approval and run-artifact tables (8 tenant tables) | `runs.organization_id` non-null hosted; direct keys for run children; composite FKs; deterministic ordering; leases/approvals/run artifacts; RLS | `P1RAW-03`, `P1RAW-04`, `P1RAW-02` | L |
| [`P1RAW-10`](https://github.com/schbubba/CronusFlow/issues/1352) | Raw-store SQL Server: port artifact review, revision and diagnostic tables (7 tenant tables) | Direct keys for project/run artifacts; populate `project_artifacts.organization_id` on every hosted row; update exclusive CHECK; organization-level report artifacts; active versions/revisions; diagnostics scope decision and RLS | `P1RAW-03`, `P1RAW-04`, `P1RAW-02`; owner decision on unscoped diagnostics | L |
| [`P1RAW-11`](https://github.com/schbubba/CronusFlow/issues/1353) | Raw-store SQL Server: port QA and batch tables (6 tenant tables) | Direct keys via project/batch; composite FKs; batch runs; RLS; per-table read/write/cross-tenant/missing-context tests | `P1RAW-03`, `P1RAW-04`, `P1RAW-02` | M |
| [`P1RAW-12`](https://github.com/schbubba/CronusFlow/issues/1354) | Raw-store SQL Server: enforce explicit tenant scope and gate hosted routes | Scoped repository/requirement for every hosted store path and background writer; no client-supplied tenant scope; context reset on normal/exception/cancel/rollback paths; fail-closed feature gate per area; architecture test that new hosted writers require explicit scope | `P1RAW-03`; slices `P1RAW-05`–`P1RAW-11` for area enablement | M |

Acceptance for `P1RAW-03`: fresh schema creation and validation under the
owner role; schema validator rejects over-limit keys, missing RLS policy,
missing collation or wrong role grants; tenant role cannot read platform
tables, alter schema or bypass RLS; platform role cannot read tenant tables;
separate store databases/logins cannot cross-query; 8 concurrent
`sp_getapplock` initializations yield 1 `Created` / 7 `Current`; a contended
lock timeout fails closed and creates no tables; pool context reset tests
pass; live SQL Server CI job fails on skipped or zero tests.

Table count check: 9 + 9 + 3 + 5 + 8 + 7 + 6 = **47**. Every slice must prove
schema creation/validation, RLS and role boundaries, keys/FKs/indexes,
backfill/orphan behavior and SQLite regression before its hosted area can
move toward enablement. For every slice (`P1RAW-05`–`P1RAW-11`), role tests
must prove both directions: the tenant role cannot read platform tables, and
the platform role cannot read tenant tables; neither application role can
alter schema or bypass RLS.

Planning ranges in this plan are rough and unvalidated; re-estimate after the
`P1RAW-03` provider-boundary decision and table-slice breakdown. The Phase 0
viability report anchors the full raw `app.db`/`runs.db` proof slice and
47-table port at **10–20 person-days** (schema, keys, RLS tests; Low–Medium
confidence); key-width remediation, collation audit/tests, full schema
validator and individual table tests are additional, and lifecycle work is
separate. A broad provider refactor could add **6–12 PM** per the roadmap
risk note.

### 5.3 Hosted lifecycle work

| Planned ID (issue) | Title | Scope | Depends on | Size |
|---|---|---|---|---:|
| [`P1RAW-13`](https://github.com/schbubba/CronusFlow/issues/1355) | Hosted lifecycle: implement raw-store organization export (`.sfexport` v1) | Raw-store module exporters for all tenant tables and files; inclusion/exclusion with reasons; manifest/schema versions/hashes/audit checkpoint; tenant-prefixed content-addressed storage; verification/import into isolated staging; no secrets, diagnostics, leases or idempotency in customer export; no SQLite `ATTACH` in hosted mode | `P1RAW-05`–`P1RAW-12`; Phase 1 Platform `DataExportJob` and object-storage contracts | L (3–5 pd) |
| [`P1RAW-14`](https://github.com/schbubba/CronusFlow/issues/1356) | Hosted lifecycle: implement raw-store `DeletionJob` and module purge hooks | Module-owned purge order across all tenant tables; delete files/object prefixes/queue items/leases/secrets/operational rows; counts, failures and deletion certificate; idempotent retry; zero deleted-org rows; other org unchanged; restore reapply before access | `P1RAW-05`–`P1RAW-12`; Platform `DeletionJob` contract and object storage | L (3–5 pd) |
| [`P1RAW-15`](https://github.com/schbubba/CronusFlow/issues/1357) | Hosted lifecycle: implement raw-store retention jobs (`P0-RAW-2`) | Diagnostics 30 days and 50,000 rows per org; leases and idempotency 24 hours; sessions/tokens 30 days after expiry/revocation; pairing codes 7 days; OAuth/MCP unchanged; counts and failure evidence; shared leased worker with tenant context; self-hosted cap unchanged | `P1RAW-05`–`P1RAW-12`; Phase 1 durable queue/worker | M (1–2 pd) |
| [`P1RAW-16`](https://github.com/schbubba/CronusFlow/issues/1358) | Hosted lifecycle: align hosted `ProjectBackup` and overwrite cleanup (`P0-RAW-3`) | 23 included tables; exclude diagnostics, leases and idempotency; overwrite deletes included rows plus stale leases/idempotency; diagnostics untouched; old/new archive compatibility tests; self-hosted unchanged | `P1RAW-08`–`P1RAW-12`; hosted provider path | M (1–3 pd, rough) |
| [`P1RAW-17`](https://github.com/schbubba/CronusFlow/issues/1359) | Hosted lifecycle: prove managed SQL Server backup/PITR restore and deletion reapply | Closed 2027-01-02 as deferred; configure 7-day PITR plus 30-day encrypted snapshots when account exists; restore isolated target; validate schema/tenant references; reapply deletion before access; measure RPO/RTO against 15 min/8 h targets; record evidence and deviations; acceptance moved to roadmap Phase 9 | `P1RAW-14` complete; `#1323` and roadmap Phase 9 (blocked external AWS/Azure account and budget) | M (1–2 pd plus external blocker) |
| [`P1RAW-18`](https://github.com/schbubba/CronusFlow/issues/1360) | Phase 1 raw-store port tracker and pooled enablement gate | Closed 2027-01-02 as deferred; track `P1RAW-01`–`P1RAW-17`; rerun #1298 full raw-store proof and #1323 managed RDS proof on the complete 47-table path; security review; update the decision log and the Phase 0 go/no-go record (#1307 is closed and tracked in the external-dependency register); enable wave 2 only after all gates and approvals pass; managed proof/gate acceptance moved to roadmap Phase 9 | All above; #1323 and roadmap Phase 9 | Tracking/gate |

Lifecycle estimates above are new planning ranges with **Low confidence**;
Phase 0 did not estimate lifecycle implementation. Re-estimate after the
Phase 1 Platform job and storage contracts exist.

## 6. Suggested work batches

1. **Now — Phase 0 conditional items:** `P1RAW-01` key-width fix and
   `P1RAW-02` collation audit. Rerun the #1298 local slice proof and record the
   evidence in the Phase 0 report and external-dependency register (#1307 is
   closed). Keep pooled hosted routes disabled. This does not close Phase 0
   while #1323 is blocked.
2. **Foundation:** `P1RAW-03` provider boundary, roles, validator and live CI
   job, plus `P1RAW-04` SQLite-construct conversion. Stop and re-plan if the
   provider-boundary decision requires a broad store refactor.
3. **App and project slice:** `P1RAW-05` through `P1RAW-08` (26 tables:
   platform identity, organization security, connections, projects/dated).
4. **Runs slice:** `P1RAW-09` through `P1RAW-12` (21 tables plus explicit
   scope and route gate). All 47 tables are now covered.
5. **Lifecycle:** `P1RAW-13` through `P1RAW-16` (export, deletion, retention,
   hosted `ProjectBackup` alignment).
6. **Deferred managed proof and gate (roadmap Phase 9):** #1359 and #1360 are
   closed as deferred. When an approved AWS/Azure account exists, unblock
   #1323, run the Phase 9 restore drill, run the complete raw-store proof on
   local SQL Server and the managed target, get security architecture review,
   update the decision log and enable wave 2 only if all gates pass. Keep
   pooled hosted routes disabled until then.

Each batch follows the normal repository workflow and needs its own
independent review and required checks. No batch enables a pooled hosted
route by itself.

## 7. Risks, open questions and decisions needed

| Item | Risk or decision | Owner / action |
|---|---|---|
| Provider boundary | Raw stores have direct SQLite SQL throughout; a broad refactor could add 6–12 PM and change phase estimate | Decide in `P1RAW-03`; keep one business implementation; do not port tables before this decision |
| Key design and limits | Natural key exceeds 900 bytes; hashing or surrogate key changes schema/query behavior; shortening columns changes validation | Choose bounded design in `P1RAW-01`; preserve replay/duplicate semantics and existing API limits unless separately approved |
| Unscoped diagnostics | `diagnostic_occurrences` has nullable `run_id` and `project_id`; some rows may have no tenant parent | Product/security owner decision before `P1RAW-10`: assign organization, reject, or route to a non-tenant diagnostic path |
| Collation and case | SQL Server default folds case; SQLite is `BINARY`; `login_name` uses `NOCASE`; trailing spaces differ | `P1RAW-02` audit; explicit `BIN2`/`CI_AS_SC` rules; case/accent/trailing-space tests |
| Semantic parity | `INSERT OR REPLACE` triggers/replaces rows differently from SQL Server upsert; `rowid` ordering has ties; text timestamps order lexically | `P1RAW-04`; deterministic ordering and concurrency tests; preserve behavior or document chosen differences |
| Backfill and migration | Backfill from parent rows needs verified parents; orphan quarantine; no SQLite-to-hosted customer migration approved | Each table slice rejects/quarantines orphans; separately approve any data migration |
| Lifecycle dependencies | Export, deletion, retention and restore depend on Phase 1 Platform jobs, queue and object-storage contracts not yet built | #1366 owns the object-storage contract; sequence hosted lifecycle work after Platform contracts; keep self-hosted backup/export unchanged |
| Managed RDS proof | #1323 blocked by missing AWS account/budget; local container does not prove RDS build, TLS, Multi-AZ, limits or PITR; acceptance moved to roadmap Phase 9 | Named owner `schbubba`; keep area disabled; do not claim RDS evidence until the proof runs |
| Launch wave mapping | `P0-LAUNCH-1` names raw `runs.db` as wave 2; the 12 `app.db` tenant security/connection tables support earlier account/Organization areas | Product/platform owner confirms the mapping at the enablement gate; no area launches on another area's proof |
| PostgreSQL option | `P0-PG-1` defers pooled PostgreSQL until its live proof passes | Out of scope; do not add PostgreSQL changes to these issues |

## 8. Exit criteria for the port plan

The repository-side criteria below are complete in `main`; the managed cloud
criterion moved on 2027-01-02 to [roadmap Phase 9](saas-implementation-roadmap.md)
and remains unmet:

- [x] `project_subresource_idempotency` and every other raw-store key fit the
      SQL Server limits; schema creation has zero key-length warnings and the
      #1298 slice rerun has zero blocked checks. Completed in `main` (#1343).
      Evidence: [raw-store SQL Server evidence](../reports/raw-store-sqlserver-evidence-2027-01-01.md)
      and [key-width catalogue](raw-store-sqlserver-key-widths.md).
- [x] Raw-store collation audit is written and enforced by catalog and
      behavior tests; self-hosted SQLite is unchanged. Completed in `main`
      (#1344). Evidence: [collation audit](raw-store-sqlserver-collation-audit.md)
      and [raw-store SQL Server evidence](../reports/raw-store-sqlserver-evidence-2027-01-01.md).
- [x] All 47 tables exist in the provider SQL Server path with the approved
      9-platform/38-tenant split, direct tenant keys, RLS, role boundary,
      context reset, backfill/orphan handling, schema validator and live CI
      tests. Completed in `main` (#1345–#1354). Evidence:
      [raw-store SQL Server evidence](../reports/raw-store-sqlserver-evidence-2027-01-01.md)
      and [lifecycle evidence](../reports/raw-store-sqlserver-phase1-lifecycle-evidence-2027-01-01.md).
- [x] Hosted export, deletion, retention and hosted `ProjectBackup` tests
      pass, including two-tenant isolation, deletion count reconciliation and
      archive compatibility. Completed in `main` (#1355–#1358). Evidence:
      [lifecycle evidence](../reports/raw-store-sqlserver-phase1-lifecycle-evidence-2027-01-01.md).
- [ ] Managed RDS/cloud proof #1323, backup/PITR restore drill, security
      architecture review and the pooled-enablement decision moved on
      2027-01-02 to [roadmap Phase 9](saas-implementation-roadmap.md) because
      they need an approved AWS/Azure account and budget; #1359 and #1360 are
      closed as deferred, not complete. This criterion is not met and pooled
      routes remain disabled until Phase 9 passes.
