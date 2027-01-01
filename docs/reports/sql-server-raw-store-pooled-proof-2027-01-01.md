# SQL Server pooled raw-store slice proof

- **Issue:** [#1298](https://github.com/schbubba/StoryForge/issues/1298)
- **Date:** 2027-01-01
- **Type:** Time-boxed Phase 0 proof; disposable proof schema and harness only
- **Branch:** `feat/phase0-batch-1298-1315`
- **Scope:** Representative raw `app.db`/`runs.db` tenant slice from
  [raw-store isolation](../design/saas-raw-store-isolation.md) §5. This is
  **not** the managed Amazon RDS proof (#1323), not the full 47-table raw-store
  port, and not hosted backup/export/deletion implementation (#1305/Phase 1/6).

## 1. Summary

The disposable local SQL Server 2022 Standard proof passed the RLS, role,
context-reset, pooled-connection, concurrent-session, backfill, filtered-index
and table-level lifecycle checks for the representative raw-store slice. It
found one **blocked key-width issue** and additional port gaps that keep pooled
hosted enablement disabled.

- Harness result: **45 PASS, 0 FAIL, 1 BLOCKED (46 checks)**.
- Additional manual composite-FK checks: missing-parent and cross-tenant
  parent inserts were rejected with SQL error 547.
- Concurrent schema initialization: 8 concurrent sessions produced **1 Created
  and 7 Current**; the held-lock timeout check returned **HOLDER_HELD** and
  **TIMEOUT**.
- Blocked check: maximum-length insert into
  `project_subresource_idempotency` failed with error 1946 because the
  `pk_project_subresource_idempotency` index entry reached **906 bytes**
  against the 900-byte clustered-index limit. Schema creation also warned that
  the index has a maximum length of **1,152 bytes**.
- Remaining gaps: the proof schema is a disposable proxy, not the production EF
  model or the complete 47-table port; raw-store case/collation rules are not
  fully ported; hosted `.sfexport`/`DeletionJob` and backup/PITR remain
  separate work; #1323 is still blocked.

**Recommendation: local pattern proof is conditional GO for the isolation
mechanism, but NO-GO for pooled hosted enablement or any hosted route.** Keep
the raw-store area disabled until the key-width blocker, collation audit, full
slice port, lifecycle implementation and managed RDS proof pass.

## 2. Target and method

| Item | Observed value |
|---|---|
| Server | Disposable local Docker container `sf-raw-1298` |
| Image | `mcr.microsoft.com/mssql/server:2022-latest` |
| Version | Microsoft SQL Server 2022 (RTM-CU28-GDR) `16.0.4335.5`, Standard Edition (64-bit), Linux Ubuntu 22.04.5 LTS |
| Database | Fresh `StoryForgeProof1298` plus `StoryForgeProof1298Init` |
| Collation / compatibility | `Latin1_General_100_CI_AS_SC` / `160` |
| Transport | Local container connection with `Encrypt=true; TrustServerCertificate=true`; local TLS validation is not proven |
| Roles | `storyforge_tenant_app` (application login), `storyforge_platform` (platform login), separate owner/SA schema setup |
| Catalog | 29 proof tables (22 representative tenant tables, 2 proof-only tenant tables, 5 platform/proof tables); 23 foreign keys, 20 CHECK constraints, 1 trigger, 72 security predicates (24 FILTER + 24 BLOCK INSERT + 24 BLOCK UPDATE) |
| Host sizing | Not the approved RDS pilot `db.m6i.xlarge`; no Multi-AZ, TLS validation, provider storage/I/O limits or PITR |

Method:

1. The container was started from `mcr.microsoft.com/mssql/server:2022-latest`
   and clean databases were created with collation
   `Latin1_General_100_CI_AS_SC` and compatibility level `160`.
2. The disposable schema was applied as the owner/SA role. It contains the
   table patterns listed in
   [raw-store isolation](../design/saas-raw-store-isolation.md) §5, a
   schema-bound inline TVF `dbo.fn_storyforge_tenant_predicate` with
   `WITH SCHEMABINDING`, and `dbo.TenantIsolationPolicy` with `FILTER` and
   `BLOCK` predicates over `SESSION_CONTEXT(N'organization_id')`.
3. Separate application and platform logins were mapped to roles with explicit
   grants and denies. The application role cannot create/alter tables, read
   `platform` schema tables or change security policy/schema permissions.
4. A disposable .NET 8 harness using `Microsoft.Data.SqlClient` 7.1.2 was run
   from a short system-temp build path (the nested worktree path was too long
   for the Windows SQL client SNI DLL loader). It seeded two tenants
   (`org_a`, `org_b`), exercised the checks below and dropped temporary proof
   rows.
5. Eight parallel `sqlcmd` sessions ran `sp_getapplock`-protected schema
   initialization on the fresh `StoryForgeProof1298Init` database; a second
   session attempted a 300 ms lock wait while a session lock holder waited 3
   seconds.
6. After the proof, temporary databases/logins and the container were removed
   and the proof harness/scripts were deleted from the worktree. No production
   code, schema, migration or dependency was committed.

## 3. Results

### 3.1 Harness results

| Result | Checks |
|---|---|
| **PASS (schema/catalog)** | `schema_tables_created_by_owner` (29 tables); `tenant_tables_have_direct_non_null_organization_key` (all 24); `rls_predicate_function_schema_bound` (`is_schema_bound=1`); `rls_covers_all_tenant_tables` (24 targets, 72 predicates); `organization_leading_index_on_tenant_tables` (all 24); `identifier_length_within_128` (max observed 42) |
| **PASS (roles)** | `app_role_not_db_owner_or_sysadmin` (0/0); `app_role_lacks_alter_security_policy_and_schema`; `app_role_cannot_create_table` (262); `app_role_cannot_alter_table` (1088); `tenant_role_cannot_read_platform_tables` (229); `platform_role_reads_platform_and_is_denied_tenant_tables` (2 platform users read; tenant table denied 229) |
| **PASS (isolation)** | `missing_context_fails_closed_all_tenant_tables` (sum=0); `invalid_context_fails_closed_all_tenant_tables` (sum=0); `valid_context_reads_own_rows`; `cross_tenant_reads_return_zero_for_all_tables`; `second_tenant_reads_own_rows`; `second_tenant_cross_reads_return_zero`; `cross_tenant_insert_blocked` (33504); `cross_tenant_update_blocked` (33504); `blocked_row_move_left_row_unchanged`; `cross_tenant_delete_hides_other_tenant_row` (0 deleted); `null_org_insert_rejected` (515); `own_tenant_insert_and_delete_allowed` |
| **PASS (port/constraints)** | `ci_as_sc_unique_connection_label_rejects_case_variant` (2601); `bin2_hash_check_rejects_uppercase` (547); `filtered_unique_active_role_assignment_rejects_duplicate` (2601); `filtered_index_allows_revoked_duplicate`; `timestamp_text_check_rejects_invalid_value` (547); `after_update_trigger_runs`; `collation_ci_as_bin2_and_trailing_space_behavior` (`CI_AS_SC` folded case, `BIN2` did not, accent comparison false, `LEN` ignored trailing space); `platform_user_logins_ci_as_unique_rejects_case_variant` (2627) |
| **PASS (backfill/FKs)** | `backfill_from_parent_and_orphan_detection` (2 filled, 1 orphan remained); manual `project_uploads` missing-parent insert rejected (547); manual cross-tenant parent insert rejected (547) |
| **PASS (pooling)** | `pooled_connection_clear_and_reuse` (same SPID, null context, 0 rows); `pooled_connection_without_explicit_clear_resets` (null context, 0 rows); `pool_exception_path_context_reset`; `pool_cancellation_path_context_reset`; `pool_transaction_rollback_context_requires_explicit_clear`; `concurrent_connections_and_jobs_isolated` (8 sessions × 4 iterations plus own insert/delete) |
| **PASS (lifecycle proof)** | `export_org_a_sees_no_org_b_rows`; `export_org_a_has_rows_in_every_slice_table` (24 tables, 26 rows); `deletion_count_reconciliation_matches_export` (26 deleted); `deleted_org_a_has_zero_rows`; `other_tenant_unchanged_after_delete` (org_b total unchanged at 23); `deletion_certificate_and_audit_records` |
| **BLOCKED** | `max_length_project_subresource_idempotency_key`: SQL error 1946, index entry 906 bytes exceeds the 900-byte clustered-index limit. The schema creation warning reports a maximum of 1,152 bytes for `pk_project_subresource_idempotency`. |

### 3.2 Concurrent schema initialization and lock timeout

| Check | Result | Evidence |
|---|---|---|
| 8 concurrent `sp_getapplock`-protected initialization calls | **PASS** | 1 `Created`, 7 `Current`; `init_proof_table` exists after run |
| Contended lock timeout | **PASS** | Lock holder returned `HOLDER_HELD`; contender returned `TIMEOUT` instead of creating the table |
| Owner-only schema mutation / fail-closed lock behavior | **PASS** | New database created by owner path; lock timeout does not proceed |

### 3.3 Lifecycle proof scope

The lifecycle check exports row counts for `org_a` through the application role
with tenant context, verifies no `org_b` rows are visible, deletes `org_a` rows
in dependency order in one transaction, reconciles counts, confirms `org_a`
has zero rows, confirms `org_b` is unchanged, writes a proof deletion
certificate row and verifies audit counts. This is a **table-level slice
proof**, not the hosted `.sfexport` format, `DeletionJob`, module purge
contracts, object-storage file cleanup or backup-deletion reconciliation
required by `P0-DEL-1` and #1305.

## 4. Port list and remaining blockers

### 4.1 SQLite-specific constructs found in the raw-store code

| Construct | Current raw-store locations (examples) | SQL Server port requirement |
|---|---|---|
| `INSERT OR REPLACE` | `ProjectBackup.cs:422`; `ProjectStore.DatedRecords.Support.cs:232,267` | Replace with explicit update/insert or `MERGE` with concurrency handling; test duplicate/retry behavior. |
| `rowid` ordering/cleanup | `ProjectStore.cs:707`; `ProjectStore.DatedRecords.Lifecycle.cs:17-20`; `WorkflowRunStore.cs:704,741,835,1857,1886,2361,2369,2488,2566` | Stable key-based ordering/deletion; add deterministic ordering columns where needed. |
| `PRAGMA table_info` | `ProjectBackup.cs:459`; `ProjectStore.cs:306`; `ProjectStore.DatedRecords.cs:47`; `ArtifactSchema.cs:141`; `QaStore.cs:90`; `AuditStore.cs:167,768`; `WorkflowRunStore.cs:416,782`; `ConnectionStore.cs:735`; `SecurityStore.OAuth.cs:34`; `SecurityStore.OrganizationProjections.cs:36`; `SecurityStore.Rbac.cs:230`; `SecurityStore.Schema.cs:73`; `FullInstanceBackupService.Restore.Organizations.cs:733` | Catalog validation through SQL Server system views and schema validator; no runtime SQLite PRAGMA. |
| `ATTACH DATABASE` | `ProjectBackup.cs:308,345` | Application-level per-project export/import path or provider snapshot path; do not attach SQLite files in hosted mode. |
| `COLLATE NOCASE` | `SecurityStore.Rbac.cs:90` (`user_logins.login_name`); `SecurityStore.Rbac.Users.cs:94` (lookup) | Explicit SQL Server collation or normalized login rule; verify ASCII/Unicode accent behavior. The proof checked case-variant rejection with `CI_AS_SC`, but not accent/Unicode parity. |
| Partial unique/filtered indexes | Active role assignment, connection label, runs request key, connection grants, artifact ownership and other raw-store indexes | SQL Server filtered unique indexes with tested NULL/status predicates; proof covers representative filtered/expression indexes only. |
| CHECK constraints | Enum/status/hash/report/workflow scope/timestamp checks in raw stores | Port with `LEN`/trailing-space, `BIN2` hash and explicit value rules; test every ported constraint. |
| Triggers | Raw-store audit/immutability/lifecycle triggers where present | Port to SQL Server triggers and test trigger recursion/transaction behavior; proof tested one AFTER UPDATE proof trigger. |
| Timestamps | Text timestamps with SQLite format/ordering | Normalize format or use typed SQL Server values; proof rejects one invalid timestamp but full ordering/parsing behavior is untested. |
| Schema locks | SQLite schema/startup locks and busy handling | `sp_getapplock` with bounded timeout and fail-closed behavior; proof mechanism passed, production wiring remains. |
| Identifier limits | SQLite-derived object names | Validate generated names against SQL Server's 128-character limit; proof schema max observed was 42. |

### 4.2 Key-width blocker

`pk_project_subresource_idempotency` includes multiple `NVARCHAR(128)` columns
and exceeds the clustered key limit when values are long. Schema creation warns
about a 1,152-byte maximum and a max-length insert failed with error 1946 at
906 bytes. This needs a bounded key design (shorter key columns, hash-based
composite key or a different primary key with a unique constraint) and a
rerun before pooled use.

### 4.3 Collation and case-rule gap

The proof database uses `Latin1_General_100_CI_AS_SC` as its default. Only
hash columns such as `token_hash`, `instructions_sha256`,
`request_fingerprint` and `content_hash` (where applicable) use explicit
`Latin1_General_100_BIN2`, and `platform.user_logins.login_name` uses
`CI_AS_SC`. Most raw-store identifiers and text values would therefore compare
case-insensitively on SQL Server while SQLite's default is `BINARY`. The
harness confirms `CI_AS_SC` folds `active`/`ACTIVE` and that `BIN2` rejects the
hash case variant, but a raw-store collation/case audit and explicit rules are
still required before pooled enablement. This is analogous to the
Organization SQL Server collation audit (#1315), not covered by this proof.

### 4.4 Other remaining blockers

- The proof uses a hand-built disposable schema, not the production EF model,
  schema validator or the complete 47-table raw-store port.
- The 24 tenant tables in the proof include 22 representative raw-store
  tables plus 2 proof-only tables (`audit_events`, `proof_trigger_log`); the
  remaining raw-store tables and all module stores are not proven.
- Hosted `.sfexport`, `DeletionJob`, module purge contracts, object-storage
  cleanup and backup/PITR validation remain Phase 1/3/6 and #1305 work.
- Managed Amazon RDS (#1323) remains blocked externally on an approved AWS
  account and budget. This local container does not prove RDS build pinning,
  TLS validation, Multi-AZ, storage/I/O limits, backup/PITR or provider
  feature limits.
- PostgreSQL remains unavailable as a pooled option under `P0-PG-1`; no
  PostgreSQL option delta was run and no skipped test counts as proof.

## 5. Effort estimate for remaining raw-store work

The SQL Server EF module viability report (§7) estimates **10–20 person-days**
for one experienced engineer to complete the raw `app.db`/`runs.db` proof
slice and 47-table port (schema, keys, RLS tests; lifecycle work separate),
with **Low-to-Medium confidence**. This proof validates the RLS, role, context
reset, `sp_getapplock` and table-level lifecycle mechanisms but does not reduce
that estimate enough to replace it. Add bounded key-width remediation,
raw-store collation audit/tests, full schema validator and individual table
tests before pooled enablement.

## 6. Go/no-go recommendation

- **Conditional GO for the local raw-slice isolation pattern:** RLS uses
  schema-bound `FILTER`/`BLOCK` predicates over `SESSION_CONTEXT`; least-
  privilege roles work; missing/invalid context fails closed; pooled reuse,
  exception, cancellation and rollback paths require explicit reset; cross-
  tenant reads/writes fail; organization-leading indexes and composite FKs
  work; concurrent initialization serializes; table-level deletion reconciles
  and leaves the other tenant unchanged.
- **NO-GO for pooled hosted enablement now:** the key-width blocker, raw-store
  collation gap, incomplete 47-table port, unimplemented hosted lifecycle
  jobs and blocked managed RDS proof (#1323) remain. Keep pooled routes and
  the raw-store area disabled until all required proofs, security review and
  approvals pass.
- **Owner:** `schbubba` (interim platform engineering lead), with security
  architecture review before any pooled route is enabled. Record the Phase 0
  go/no-go decision in the
  [Phase 0 decision log](../design/saas-phase0-decision-log.md) only when the
  blockers clear.

## 7. References

- [Raw-store isolation decision](../design/saas-raw-store-isolation.md) §4–§7
- [SaaS security model](../design/saas-security-model.md) §3.3, §6–§7
- [SaaS architecture](../design/saas-architecture.md) §5.3.1
- [Phase 0 decision log](../design/saas-phase0-decision-log.md) `P0-RAW-1`,
  `P0-RAW-2`, `P0-RAW-3`, `P0-RAW-5`, `P0-RAW-6`
- [SQL Server EF module viability report](sql-server-ef-module-viability-2026-12-31.md)
- [SQL Server RLS stress proof](sql-server-rls-stress-proof-2027-01-01.md)
- [Managed RDS SQL Server proof status](managed-rds-sql-server-proof-status-2027-01-01.md)
- [Backup, recovery, export and deletion validation](backup-recovery-export-deletion-validation-2027-01-01.md)
