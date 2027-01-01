# SQL Server EF module viability proof

- **Issue:** [#1299](https://github.com/schbubba/StoryForge/issues/1299)
- **Date:** 2026-12-31
- **Type:** Time-boxed Phase 0 proof report; no production code, schema,
  migration or dependency changes
- **Scope:** One representative EF module store,
  `StoryForge.Organization.Data` (`OrganizationDbContext`)

## 1. Summary

SQL Server 2022 Standard Edition can run the Organization module schema,
constraints, indexes, triggers and row-level security (RLS) after a
provider-specific schema port. The SQL Server RLS mechanism worked with a
least-privilege application role and `SESSION_CONTEXT`: missing context failed
closed, cross-tenant inserts and updates were blocked, pooled connections
reused without retaining tenant context, and two concurrent connections stayed
isolated.

The proof also found blockers that prevent pooled enablement today:

- The raw EF Core SQL Server create script fails with error 195 because the
  model uses SQLite `length()` in CHECK constraints.
- Only 15 of 32 Organization module tables have a direct `organization_id`
  column. Those 15 tables have RLS; the other 17 tables do not and remain
  reachable by the tenant application role.
- Several composite keys and indexes use `nvarchar(450)` columns. SQL Server
  warns that the key length is up to 1800 bytes (limit 900 for clustered keys
  and 1700 for nonclustered keys); one added unique index is 3664 bytes.
- The exact managed Amazon RDS build and provider storage/I/O limits remain
  blocked on an approved cloud account and budget. The local Docker proof is
  not RDS evidence.
- The proof did not cover the raw `app.db`/`runs.db` slice, export/deletion,
  concurrent schema initialization (`sp_getapplock`), lock waits or the live
  PostgreSQL option proof.

**Recommendation: Conditional GO for SQL Server as the target and for the next
bounded port steps; NO-GO for pooled enablement of the Organization module or
any hosted route now.** Fix the bounded items in §5 and repeat the proof on the
pinned RDS target before pooled enablement. This report does not approve a
Phase 0 go/no-go decision or any production change.

## 2. Target

### 2.1 Local proof target used

| Item | Observed value |
|---|---|
| Server | Disposable local Docker container, `mcr.microsoft.com/mssql/server:2022-latest` |
| Version | SQL Server 2022 Standard Edition (64-bit), `16.0.4335.5` |
| Database | `StoryForgeProof1299` on `127.0.0.1:14333` |
| Compatibility level | `160` |
| Database collation | `Latin1_General_100_CI_AS_SC` |
| Transport | Local container connection with `Encrypt=true; TrustServerCertificate=true`; certificate validation bypassed for the disposable proof. TLS validation is not proven. |
| EF provider used to build the model | `Microsoft.EntityFrameworkCore.SqlServer` 8.0.34 |

The local container matches the approved target major version, edition,
compatibility level and collation, but it is not the managed RDS service and
does not prove RDS networking, TLS, storage, backup or provider limits.

### 2.2 Approved managed target and blocked limits

The approved target in [SaaS architecture](../design/saas-architecture.md)
§5.3.1 and Phase 0 decision log `P0-RAW-5` is Amazon RDS for Microsoft SQL
Server 2022 Standard Edition, major version 16.0, compatibility level 160,
Multi-AZ, in `us-east-1`, pilot `db.m6i.xlarge` (4 vCPU, 16 GiB memory),
100 GiB encrypted storage with a 1 TiB cap, 7-day PITR, private VPC with TLS
required, and a 70-connection pilot pool ceiling. That ceiling is split as
API/control plane 40, worker 20, reporting/export 8 and migration/owner 2.
SQL Server 2022 defaults include 512 max worker threads on 4 vCPU and lock
escalation at about 5,000 locks per statement under default settings.

**Blocked:** the exact RDS 16.0 engine build, provider storage/I/O maxima,
feature confirmation for RLS/`SESSION_CONTEXT`/`sp_getapplock` and the managed
proof itself need an approved AWS cloud account and budget. Pin and record
those items before the managed-target proof.

## 3. Method

- The proof used the current `OrganizationDbContext` EF model (32 module
  tables plus `storyforge_schema`, 33 tables total).
- The raw `context.Database.GenerateCreateScript()` output was captured and
  applied once to a fresh database. It failed at the first SQLite-specific
  CHECK expression.
- The model DDL and the 49 SQLite schema extension statements were ported to a
  disposable schema script (§4.4), then applied with `SET QUOTED_IDENTIFIER ON`.
- A temporary .NET 8 console harness in the system temp folder used
  `Microsoft.Data.SqlClient` and the EF model metadata to run schema, CHECK,
  filtered-index, trigger, RLS, pooling and concurrency checks. The harness was
  not committed and no production files, migrations or dependencies changed.
  The temp harness and generated scripts are disposable evidence for this
  local run; they must be rebuilt and re-run for the managed RDS proof.
- The proof branch is `docs/1299-sql-server-viability-proof` and references
  issue #1299. Local disposable credentials and proof scripts are not part of
  this branch.

## 4. Results

### 4.1 Model creation and validation

| Test | Result | Evidence |
|---|---|---|
| Raw EF model create script applied to SQL Server | **FAIL** | `GenerateCreateScript()` produced 33 `CREATE TABLE` statements, 74,139 characters, 119 `nvarchar(max)` columns, 6 filtered indexes, 164 `length(` calls, 27 `trim(` calls and 1 `GLOB` expression. Applying it failed with SQL Server error 195: `'length' is not a recognized built-in function name.` |
| Ported model schema created | **PASS** | 33 tables created from the ported model DDL and SQLite extensions. |
| Catalog validation against EF model | **PASS** | 33 model tables matched 33 actual tables; no model columns were missing. Three added persisted computed columns are extra catalog columns: `organization_templates.owner_key_scope`, `organizational_role_assignments.holder_key` and `organizational_role_assignments.scope_unit_key`. |
| Database collation and compatibility | **PASS** | `Latin1_General_100_CI_AS_SC` and compatibility level `160` confirmed. |
| Collation behavior | **PASS** | `CI_AS_SC` compared `A` = `a` and `é` != `e`; `Latin1_General_100_BIN2` compared `A` != `a`. |
| Identifier limits | **PASS** | Longest table, column and index names were 36, 35 and 89 characters. No non-system object name exceeded 128 characters. |

The raw model-script failure means the current EF model cannot initialize SQL
Server without a provider-specific port and validator. The proof schema is a
viability artifact, not a production migration.

### 4.2 Created catalog

| Object | Count |
|---|---:|
| Tables (32 Organization module tables + `storyforge_schema`) | 33 |
| Foreign keys | 73 |
| CHECK constraints | 247 |
| Indexes | 311 |
| Filtered indexes | 7 (6 from the model + 1 added for active role assignments) |
| Triggers | 47 |
| Security policies | 1 |
| Security predicates | 45 (15 `FILTER` + 30 `BLOCK`) |
| Persisted computed columns | 3 |

### 4.3 Executed test results

All 46 executed checks passed. They are representative checks; not every one of
the 247 CHECK constraints, 311 indexes or 47 triggers was exercised
individually.

| Area | Passed | Tests |
|---|---:|---|
| Schema and collation | 6 | `schema_model_tables_match`, `schema_model_columns_present`, `db_collation_target`, `compatibility_level_160`, `collation_ci_as_sc`, `collation_bin2_case_sensitive` |
| Reference seed | 1 | `seed_rows` |
| CHECK, filtered index and trigger behavior | 20 | `check_rejects_invalid_status`, `check_rejects_display_name_over_200`, `filtered_index_allows_first_active_relationship`, `filtered_index_rejects_duplicate_active`, `filtered_index_allows_ended_duplicate`, `publish_valid_template_version`, `publish_rejects_uppercase_hash`, `hash_glob_check_failed_closed`, `trigger_blocks_published_version_update`, `trigger_blocks_published_version_delete`, `trigger_blocks_adoption_template_mismatch`, `draft_child_insert_allowed`, `publish_child_version`, `trigger_blocks_published_child_insert`, `trigger_blocks_published_child_delete`, `trigger_blocks_published_child_update`, `trigger_blocks_history_delete`, `trigger_blocks_history_name_update`, `trigger_allows_history_close`, `trigger_blocks_closed_history_update` (all PASS) |
| RLS and application role | 14 | `app_role_least_privilege`, `rls_fails_closed_without_context`, `rls_sees_only_own_tenant`, `rls_cross_tenant_insert_blocked`, `rls_move_seed_insert`, `rls_cross_tenant_update_blocked` (block predicate), `rls_cross_tenant_update_left_row_unchanged`, `rls_move_cleanup_delete`, `inserted_org_b2_absent`, `rls_child_table_sees_only_own_tenant`, `rls_own_tenant_insert_allowed`, `rls_own_tenant_row_visible`, `rls_own_tenant_delete_allowed`, `rls_context_clear_fails_closed` |
| Pooled connection reset | 3 | `pool_first_connection_has_context`, `pool_reuses_connection_and_reset_context`, `pool_exception_path_reset` |
| Concurrent connections | 2 | `concurrent_connections_isolated`, `concurrent_units_inserted` |
| **Total** | **46** | **0 failed** |

Observed RLS and pooling details:

- The application login was not `sysadmin` or `db_owner`, was a member of the
  custom application role, owned zero tables and had no
  `ALTER ANY SECURITY POLICY` permission. The role has DML on schema `dbo`;
  `ALTER` on schema `dbo` and `ALTER ANY SECURITY POLICY` are denied by
  configured `DENY` grants (the harness did not attempt an actual `ALTER`).
- Cross-tenant insert and update attempts failed with SQL Server block-predicate
  errors. A failed row move left the original row unchanged.
- A connection with no context returned zero rows; setting a valid context
  allowed own-tenant insert, read and delete; clearing context failed closed
  again.
- Explicit context clear before pool return and a clear on an exception path
  both reused the same server session ID with empty `SESSION_CONTEXT` and zero
  visible rows. Without explicit clear, the observed pooled reuse also had an
  empty context; the explicit reset contract is still required.
- Two concurrent connections, each set to a different organization, ran eight
  read iterations and one own-tenant insert each; each saw only its own tenant
  and both inserts succeeded.

### 4.4 Port list

The following SQLite-specific constructs needed a SQL Server port:

1. **String functions in CHECK constraints:** 164 `length(x)` calls became
   `LEN(x)`. 27 `trim(x)` calls became `LTRIM(RTRIM(x))`. Note that SQLite
   `length()` counts trailing spaces while SQL Server `LEN()` does not; review
   constraints that use bare `length()`.
2. **Case-sensitive hash check:** `content_hash NOT GLOB '*[^0-9a-f]*'` became
   `content_hash COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%'`.
   Lowercase 64-character hashes passed; uppercase hashes failed closed.
3. **Reserved word:** bracket the `key` column as `[key]` in CHECK expressions
   and DDL.
4. **Filtered indexes:** `SET QUOTED_IDENTIFIER ON` is required for the filtered
   indexes. Six model filters plus one added active role-assignment unique index
   created as SQL Server filtered indexes.
5. **Expression indexes:** SQLite expression indexes need SQL Server persisted
   computed columns. Added:
   - `organization_templates.owner_key_scope = COALESCE(owner_organization_id, N'')`
     and unique index `(owner_key_scope, [key])`;
   - `organizational_role_assignments.holder_key = COALESCE(human_member_id, agent_id)`
     and `scope_unit_key = COALESCE(scope_unit_id, N'')`, with filtered unique
     index `org_role_assignments_active_unique` on
     `(organization_id, org_role_id, holder_kind, holder_key, scope_kind, scope_unit_key)`
     where `status = 'active'`.
   - Bounded `[key]` to `nvarchar(128)` and holder/scope kinds to
     `nvarchar(16)` so they can participate in keys, and recreated the matching
     CHECK constraints.
6. **Triggers:** all 47 SQLite extension triggers were translated to SQL Server
   triggers:
   - 42 draft-immutability triggers (14 template child tables × insert, update
     and delete) use `AFTER` triggers with `THROW 50004`;
   - 2 unit-history triggers use `INSTEAD OF DELETE` (`THROW 50001`) and
     `INSTEAD OF UPDATE` close-only behavior (`THROW 50002`);
   - 1 template-adoption trigger uses `AFTER INSERT` (`THROW 50003`);
   - 2 published template-version triggers use `AFTER DELETE` and `AFTER UPDATE`
     (`THROW 50004`).
7. **Key length warnings:** SQL Server emitted key-length warnings during
   creation. Nonclustered unique/alternate keys reached 1800 bytes, clustered
   primary keys reached 1800 bytes, and the added role-assignment unique index
   reached 3664 bytes. Inserts or updates with large values will fail. The
   production port needs bounded key columns (for example, compatible lengths
   at or below the key limits) or a different key design.
8. **Column shapes:** the raw model still has 119 `nvarchar(max)` columns.
   Explicit lengths are needed for keys, timestamps and indexed columns, and
   for parity between SQLite and SQL Server validation.

### 4.5 RLS policy and covered tables

The schema-bound inline table-valued function
`dbo.fn_storyforge_tenant_predicate(@organization_id nvarchar(450))` returns a
row only when the supplied organization matches
`CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(450))`. The security
policy `dbo.TenantIsolationPolicy` adds `FILTER`, `BLOCK AFTER INSERT` and
`BLOCK AFTER UPDATE` predicates to the 15 tables that have a direct
`organization_id` column:

`approval_authorities`, `organization_sync_outbox`,
`organization_template_adoptions`, `organization_unit_closure`,
`organization_unit_history`, `organization_units`,
`organizational_role_assignments`, `organizational_role_authorities`,
`organizational_role_responsibilities`, `organizational_roles`,
`organizations`, `responsibility_assignments`,
`responsibility_definitions`, `template_instantiations` and
`template_update_proposals`.

The policy does not cover the other 17 Organization module tables:
`organization_relationships`, `organization_templates`,
`organization_template_versions`, `template_job_definition_duties`,
`template_job_definitions`, `template_policy_associations`,
`template_position_definitions`, `template_position_responsibilities`,
`template_responsibility_definitions`, `template_role_authorities`,
`template_role_definitions`, `template_role_responsibilities`,
`template_schedule_expectations`, `template_unit_definitions`,
`template_unit_responsibilities`, `template_workflow_associations` and
`template_workforce_requirements`. The tenant role currently has DML access to
these tables without a tenant RLS predicate. `storyforge_schema` is also
outside the policy and writable by the tenant role.

## 5. Blockers, gaps and conditional items

| Item | Status | Required fix / acceptance test |
|---|---|---|
| Raw EF model create script | **Blocked** | Add a SQL Server provider model/DDL path and schema validator. Acceptance: fresh database created by that path; catalog validation matches the model; scheduled CI check. |
| 17 Organization tables without direct `organization_id` | **Blocked for pooled use** | Add direct non-null tenant keys and RLS predicates, or move platform/shared template rows to a platform store, or keep that area disabled in pooled mode. Acceptance: every Organization tenant table has a direct-key policy and read/insert/update/delete isolation tests pass, or the area is explicitly excluded. |
| Key length warnings | **Bounded fix** | Bound key columns or change key design so no key exceeds SQL Server limits. Acceptance: zero key-length warnings and insert/update tests at maximum allowed lengths pass. |
| Collation and case rules | **Open audit** | Map every `COLLATE NOCASE` and case-sensitive token/hash comparison to explicit `BIN2` or `CI_AS_SC` rules. Check enumerated CHECK values and identifier comparisons. Acceptance: case tests for every identifier, token and enumerated value. |
| Tenant role on `storyforge_schema` and non-RLS tables | **Bounded fix** | Restrict schema metadata writes and non-RLS table access to a separate owner/role. Acceptance: tenant role cannot modify schema metadata or read/write platform/shared rows. |
| RLS stress, lock waits and concurrent initialization | **Not proven** | Add tests for all 15 covered tables, pool ceilings, lock waits/deadlocks and concurrent initialization protected by `sp_getapplock`. Acceptance: bounded wait/deadlock results and idempotent concurrent initialization evidence. |
| Export/deletion lifecycle | **Not in #1299 scope** | Repeat the raw-store proof's export/delete checks on the tenant slice, including count reconciliation and another tenant unchanged. |
| Managed RDS proof | **Blocked externally** | After AWS account/budget approval, pin the RDS build and provider limits, confirm RLS/`SESSION_CONTEXT`/`sp_getapplock`, and repeat this proof on RDS with TLS required. Acceptance: recorded build and limits and passing RDS test results. |
| PostgreSQL option parity | **Blocked for pooled option** | Existing `StoryForgePostgreSqlSchemaRunner.cs` initializes modules through the shared initializer with a session advisory lock, but live PostgreSQL provider tests are optional and skip by default (`PostgresFactAttribute` in `PersistenceTestSupport.cs:176`, requiring `STORYFORGE_TEST_POSTGRES_*`). No forced RLS, transaction-local tenant context, non-owner role or pooled option proof is recorded. Repeat the equivalent proof on live PostgreSQL before offering it as a pooled option. |
| SQLite boundary | **Confirmed unchanged** | `StoryForgeDataProvider` currently has only `Sqlite` and `PostgreSql`; `OrganizationModuleDatabase` uses SQLite and `organization.db`, and `StoryForgeDataOptions` accepts only a SQLite data directory. SQLite stays the self-hosted default and the single-tenant or dedicated option; it is not the pooled multi-tenant default. Self-hosted layout is unchanged. |
| Other EF module stores | **Not started** | The other seven module data projects (`Calendar`, `Databases`, `Email`, `Operations`, `Reporting`, `Webhooks`, `Workforce`) use the same SQLite schema-extension patterns. They need equivalent ports, validators, RLS keys and tests before hosted persistence uses them. |
| Raw `app.db`/`runs.db` proof slice | **Not in #1299 scope** | Complete the D-SaaS-RAW-4 slice: platform boundary exclusion, direct/derived keys, backfill/orphan checks, and tenant RLS tests for the 47 raw-store tables. |

## 6. Live test plan on the approved target

1. Provision the approved RDS target only after cloud account and budget
   approval. Pin and record the SQL Server 2022 Standard 16.0 build in
   `us-east-1`, instance class, storage/autoscaling and I/O limits, Multi-AZ
   configuration, and confirm RLS, `SESSION_CONTEXT` and `sp_getapplock` are
   supported.
2. Create separate owner/migration and application logins. Confirm the
   application role is not table owner, `db_owner` or `sysadmin` and has no
   `ALTER ANY SECURITY POLICY`.
3. Apply the provider-specific schema path under the owner role. Run catalog
   validation against the EF model, including identifier limits and zero
   key-length warnings.
4. Repeat all executed checks from §4.3 on RDS with TLS required, plus all 47
   triggers, all CHECK constraints, all filtered indexes and all covered RLS
   tables. Include missing/invalid context, cross-tenant insert/update/delete,
   tenant context set/clear on normal, exception and cancellation paths,
   concurrent tenants and concurrency through the approved pool ceilings.
5. Run concurrent schema initialization with `sp_getapplock` and measure lock
   waits and deadlocks under multi-tenant load. Record results against the
   pilot thresholds.
6. Complete the raw `app.db`/`runs.db` slice from D-SaaS-RAW-4, including
   platform-table denial, derived-key backfill and orphan rejection.
7. Run export/delete and backup/PITR validation when `P0-RAW-2`, `P0-RAW-3`
   and `P0-RAW-4` are approved. Confirm deletion count reconciliation and that
   another organization is untouched.
8. Run these checks in a dedicated live SQL Server CI job or documented proof
   environment. Skipped optional tests do not count as evidence. If the
   PostgreSQL option is offered as pooled, run its separate live proof with
   forced RLS, transaction-local settings, non-owner role and pooler
   transaction boundaries.

## 7. Remaining effort estimate

Estimates are for one experienced engineer and have **Low-to-Medium
confidence**. They are planning ranges, not commitments, and exclude the
existing Phase 3 control-plane, tenant-context and storage work already in the
roadmap.

| Remaining work | Estimate |
|---|---:|
| Organization module bounded fixes (raw provider path/validator, 17-table tenant keys/RLS or exclusions, key widths, schema-table role, tests) | 3–5 person-days |
| Remaining seven EF module stores (rough SQLite schema-pattern grep counts: ~595 across the seven versus ~304 in Organization) | 10–20 person-days |
| Raw `app.db`/`runs.db` proof slice and 47-table port (schema/keys/RLS tests; lifecycle work separate) | 10–20 person-days |
| Managed RDS proof, dedicated CI job and recorded results | 2–4 person-days |
| **Total SQL Server schema/RLS port and proof** | **~25–50 person-days (about 1.5–3 person-months)** |

## 8. Go/no-go recommendation

- **Conditional GO:** keep SQL Server 2022 Standard as the approved hosted
  target and proceed with the bounded schema, key-width and RLS fixes above.
  The direct-key RLS mechanism, least-privilege role, context reset and
  concurrent connection isolation passed on the disposable SQL Server target.
- **NO-GO for pooled enablement now:** do not enable a pooled Organization
  module route or any hosted route. The raw EF create path fails, 17 of 32
  Organization tables lack direct-key RLS, key-length warnings remain, the
  managed RDS proof and provider limits are blocked, and the full raw-store
  lifecycle tests are not complete.
- **Owner and exit rule:** the platform engineering lead (interim:
  `schbubba`) owns the next bounded fixes. Re-review this recommendation after
  the §5 conditional items and the pinned RDS proof pass; record the Phase 0
  go/no-go in the [Phase 0 decision log](../design/saas-phase0-decision-log.md)
  before any pooled route is enabled.

## 9. References

- [Raw-store isolation decision](../design/saas-raw-store-isolation.md) §5
- [SaaS security model](../design/saas-security-model.md) §3.3
- [SaaS architecture](../design/saas-architecture.md) §5.3.1 and `D-SaaS-2`
- [SaaS implementation roadmap](../design/saas-implementation-roadmap.md) §2
  criterion 2
- [Phase 0 decision log](../design/saas-phase0-decision-log.md) `P0-RAW-5`
- `dotnet/src/StoryForge.Organization.Data/OrganizationDbContext.cs` and
  `OrganizationDbContext.Schema.cs`
- `dotnet/src/StoryForge.Data.PostgreSql/StoryForgePostgreSqlSchemaRunner.cs`
- `dotnet/tests/StoryForge.Tests/PersistenceTestSupport.cs` (`PostgresFact`)

## 10. Follow-up status (2027-01-01)

- The bounded port blockers in §5 are addressed by the Organization SQL Server
  provider path (#1313), key-width fix (#1314), 17-table RLS fix (#1316) and
  tenant-role restriction (#1317). The collation/case audit (#1315) remains
  open at the time of this update.
- The local RLS stress proof (#1325,
  [report](sql-server-rls-stress-proof-2027-01-01.md)) passed the 22 existing
  `OrganizationSqlServer*` tests and the disposable stress harness on a local
  SQL Server 2022 Standard container. It is local Organization-slice evidence
  only and does not replace the managed target proof.
- The managed Amazon RDS proof (#1323) remains blocked on an approved cloud
  account and budget; the exact build, provider limits and feature support
  are not pinned yet. See the
  [managed RDS proof status](managed-rds-sql-server-proof-status-2027-01-01.md).
- PostgreSQL remains unavailable as a pooled option under `P0-PG-1` (#1326)
  until its live proof passes. The raw `app.db`/`runs.db` slice (#1298) and
  export/deletion/backup checks (#1305/#1306) remain open.
