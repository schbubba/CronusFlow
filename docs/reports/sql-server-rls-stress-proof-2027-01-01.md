# SQL Server RLS stress, pool and concurrent initialization proof

- **Issue:** [#1325](https://github.com/schbubba/StoryForge/issues/1325)
- **Date:** 2027-01-01
- **Type:** Time-boxed Phase 0 proof report; no production code, schema,
  migration or dependency changes
- **Scope:** Organization module SQL Server schema slice: 32 tenant tables and
  `storyforge_schema`, with tenant and owner roles. The raw `app.db`/`runs.db`
  slice (#1298) is not included.

## 1. Summary

The Organization module SQL Server slice passed the local RLS stress, pool
ceiling, lock wait, CPU/worker, context reset and concurrent initialization
proof on a disposable local SQL Server 2022 Standard container.

- All 22 existing `OrganizationSqlServer*` tests passed, including
  table-by-table insert/update/delete isolation for all 32 tenant tables,
  role-access checks, schema validation and the schema-lock timeout failure
  check.
- All 32 tenant tables were seeded for both tenants (1–2 rows per table per
  tenant) using the existing test table-case helpers. A disposable stress
  harness ran 40 API, 20 worker and 8 reporting tenant sessions at the approved
  pool ceilings, with 2 owner connections available. API and reporting tasks
  queried every populated tenant table concurrently; workers updated tenant
  rows. Cross-tenant reads returned 0 rows.
- The stress run had **0 deadlocks**, no reported connection or command
  timeout, a maximum sampled `LCK_M_%` wait of **47 ms**, and a maximum of
  **20** concurrent lock waiters. Maximum sampled runnable tasks were **30**
  (threshold 32), maximum active workers **101** of 704 (threshold 352), and
  the maximum observed container CPU sample during the harness run was
  **417.58%** (about 26% of the 16 logical CPUs; threshold 1,120%; whole-run
  sampling, not isolated to the stress window).
- Missing or invalid `SESSION_CONTEXT` returned 0 rows, cross-tenant insert
  failed with SQL error 33504, pooled reuse returned a null context, and
  cancellation followed by context reset left a null context with 0 rows.
  Exception-path context reset is not rerun here; the accepted check in #1299
  is cited in §3.1.
- Eight concurrent schema initializations on a fresh database produced
  **1 Created and 7 Current** results in **2,679 ms**, and the schema validated.

**Recommendation: local proof pass for the Organization slice only; NO-GO for
pooled enablement or any hosted route.** This container is not Amazon RDS. The
managed RDS proof (#1323) is still blocked, the raw `app.db`/`runs.db` slice
(#1298) and the other seven module stores are not covered, and no hosted route
may be enabled until the required proofs, security review and approvals pass.

## 2. Target and method

| Item | Observed value |
|---|---|
| Server | Disposable local Docker container, `mcr.microsoft.com/mssql/server:2022-latest` |
| Version | Microsoft SQL Server 2022 Standard Edition (64-bit) `16.0.4335.5` (RTM-CU28-GDR, KB5133578, 2026-12-02), Linux Ubuntu 22.04.5 |
| Database target | Fresh databases created with collation `Latin1_General_100_CI_AS_SC` and compatibility level `160` |
| Transport | Local connection with `Encrypt=true; TrustServerCertificate=true`; local TLS certificate validation is not proven |
| Host resources | 16 logical CPUs, `max_workers_count` 704; **not** the approved RDS pilot `db.m6i.xlarge` (4 vCPU, 512 workers) |
| Application role | Dedicated login in `storyforge_tenant_app` |
| Owner role | Dedicated login in `storyforge_organization_owner` |

The existing SQL Server test project was run with the local container values:

```text
dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj \
  --filter "FullyQualifiedName~OrganizationSqlServer"
```

Result: **Passed: 22, Failed: 0, Skipped: 0, Total: 22**.

The disposable harness was built and run from a system temporary folder. It
was not committed, and no production files, schema, migrations or dependencies
changed. It performed these steps:

1. Created a fresh database with the target collation and compatibility level,
   provisioned the Organization roles, initialized the schema as the owner
   login, granted role permissions, and validated the schema.
2. Confirmed 32 tenant tables have a direct non-null `organization_id` and
   RLS coverage.
3. Seeded two tenants (`org_stress_alpha` and `org_stress_beta`) in all 32
   tenant tables with the existing test table-case helpers, then checked
   missing context, own-tenant reads, cross-tenant reads and a cross-tenant
   insert as the tenant login.
4. Held 40 API, 20 worker, 8 reporting and 2 owner connections at the approved
   pool ceilings and counted sessions by application name.
5. Ran 8 iterations of concurrent work on each tenant pool: API tasks checked
   own-tenant counts and cross-tenant zero counts over all 32 populated tables,
   worker tasks updated tenant rows and checked cross-tenant reads, and
   reporting tasks verified counts over all 32 populated tables. A monitor
   sampled lock waiters, runnable tasks and active workers every 100 ms; the
   container CPU was sampled with `docker stats --no-stream` across the whole
   harness run (9 samples, about one every 1–2 s, including setup, seeding,
   stress and initialization).
6. Tested pooled connection reuse without explicit context clearing, then
   tested a cancelled command followed by context reset and pool reuse.
7. Ran 8 concurrent `InitializeAsync` calls on a second fresh database and
   validated the result.
8. Dropped the temporary databases and logins and removed the container.

## 3. Results

### 3.1 Isolation and context checks

| Check | Result | Evidence |
|---|---|---|
| Tenant tables with direct non-null `organization_id` | **PASS** | 32 tables |
| Seeded rows in every tenant table for both tenants | **PASS** | 32 tables, 1–2 rows per table per tenant |
| Schema initialization and validation | **PASS** | `Created`, validation `True` |
| Missing `SESSION_CONTEXT` returns no tenant rows | **PASS** | 0 rows as tenant login |
| Own tenant read | **PASS** | 1 row for the tenant context |
| Other tenant read with wrong tenant context | **PASS** | 0 rows |
| Cross-tenant insert (pre-stress check) | **PASS** | SQL error 33504 blocked the insert |
| Normal pooled context after close and reuse | **PASS** | `SESSION_CONTEXT` null on the reused connection |
| Cancelled command and context reset | **PASS** | `SESSION_CONTEXT` null; 0 rows without context |
| Exception-path context reset | **PASS (cited)** | #1299 [viability report](sql-server-ef-module-viability-2026-12-31.md) §4.3 records `pool_exception_path_reset`; not rerun in this proof |

### 3.2 Pool ceilings and stress load

Sessions held at the approved pilot pool ceilings:

| Pool | Approved ceiling | Observed sessions |
|---|---:|---:|
| API/control plane | 40 | 40 |
| Worker | 20 | 20 |
| Reporting/export | 8 | 8 |
| Migration/owner | 2 | 2 |

Stress run (40 API, 20 worker and 8 reporting tasks × 8 iterations; every
tenant table seeded for both tenants; concurrent reads and tenant updates):

| Metric | Observed | Bounded proof threshold | Result |
|---|---:|---:|---|
| Stress elapsed | 2,687 ms | No command or connection timeouts | **PASS** |
| Deadlocks | 0 | 0 | **PASS** |
| `LCK_M_%` wait samples | 54 | Bounded waits, no starvation | **PASS** |
| Maximum sampled lock waiters | 20 | <= 68 (total tenant pool ceiling) | **PASS** |
| Maximum sampled lock wait | 47 ms | < 1,000 ms | **PASS** |
| Maximum sampled runnable tasks | 30 | <= 32 (2 × 16 logical CPUs) | **PASS** |
| Maximum sampled active workers | 101 | <= 352 (50% of 704 max workers) | **PASS** |
| Maximum observed container CPU during harness run | 417.58% (9 whole-run samples) | <= 1,120% (70% of 16 logical CPUs; Docker reports 100% per core) | **PASS** |
| Worker limit | 704 | No worker exhaustion | **PASS** |
| Cross-tenant counts during load | 0 leaked rows | 0 leaked rows | **PASS** |

The thresholds above are local proof bounds for this run. The approved RDS
pilot has 4 vCPU and 512 worker threads; the managed proof must repeat these
measurements on the pinned RDS target and compare against its own thresholds.

### 3.3 Concurrent schema initialization

| Check | Result | Evidence |
|---|---|---|
| 8 concurrent initializations on a fresh database | **PASS** | 1 `Created`, 7 `Current` |
| Concurrent initialization elapsed | **PASS** | 2,679 ms |
| Schema validation after concurrent initialization | **PASS** | Valid |
| Lock timeout and fail-closed behavior | **PASS** | Existing `Concurrent_initialization_is_serialized_and_follows_the_lock_timeout` test passed (10-second lock timeout, `schema_lock_busy`, no tables created) |

## 4. Gaps and limits

- This is a local Docker container, **not** Amazon RDS. It does not prove RDS
  build pinning, TLS certificate validation, Multi-AZ, storage/I/O limits,
  backup/PITR or provider feature support. Those remain #1323.
- The proof covers the Organization module slice only. It does not cover the
  raw `app.db`/`runs.db` slice (#1298), the other seven module stores, export,
  deletion or restore lifecycle tests (#1305/#1306), or the PostgreSQL option
  (#1326).
- All 32 tenant tables were seeded and checked under concurrent reads, but
  concurrent write stress was on `organizations`; table-by-table
  insert/update/delete isolation for all 32 tables came from the 22-test suite.
- Exception-path context reset was not rerun in this proof; it relies on the
  accepted `pool_exception_path_reset` check in #1299. Cross-tenant insert
  rejection was a pre-stress check, not part of the concurrent load. CPU
  sampling covered the whole harness run rather than only the stress window.
- The host had 16 logical CPUs and 704 worker threads, not the pilot
  `db.m6i.xlarge` sizing. The load was short (about 2.7 seconds) and did not
  test noisy-neighbor isolation, long soak behavior, or lock escalation at the
  5,000-lock threshold.
- `OrganizationSqlServerOptions` currently sets `Pooling = false`; the harness
  used separate pooled connections to exercise the approved pool ceilings.
  Host wiring to pooled connections and its command/cancellation reset paths
  remain Phase 3 implementation work.
- Temporary harness code and credentials were not committed. Local databases,
  logins and the container were removed after the run.

## 5. Recommendation

Use this report as local Organization-slice evidence for #1325 and the Phase 0
go/no-go review. Keep the pooled hosted route **disabled** until:

1. #1323 repeats the proof on the pinned managed RDS target with TLS required
   and the approved pilot sizing and pool ceilings;
2. #1298 completes the raw-store pooled slice proof;
3. each remaining module area passes its own port, RLS/role proof, security
   review and required approvals under `P0-LAUNCH-1` (#1322); and
4. the Phase 0 owner records go/no-go in the
   [Phase 0 decision log](../design/saas-phase0-decision-log.md).

No production code, schema, migration or dependency change is included.

## 6. References

- [SQL Server EF module viability report](sql-server-ef-module-viability-2026-12-31.md) (#1299)
- [Managed RDS SQL Server proof status](managed-rds-sql-server-proof-status-2027-01-01.md) (#1323)
- [SaaS architecture](../design/saas-architecture.md) §5.3.1 and §5.4
- [SaaS security model](../design/saas-security-model.md) §3.3 and T13
- [SaaS raw-store isolation decision](../design/saas-raw-store-isolation.md) §5–§7
- [SaaS implementation roadmap](../design/saas-implementation-roadmap.md) §2 and §14.2
