# Phase 1 raw-store SQL Server lifecycle evidence (2027-01-01)

Branch: `feat/saas-phase1-rawstore-1353-1359`. Scope: issues #1353 through
#1358 (`P1RAW-11`..`P1RAW-16`). #1359 (`P1RAW-17`) is blocked on an approved
AWS account, budget and credentials and is not claimed complete.

This evidence is from local checks on Windows with a SQL Server 2022 container
(`mcr.microsoft.com/mssql/server:2022-latest`, local port 14334) and the
repository .NET test project. Self-hosted SQLite behavior and schema were not
changed. No hosted route is enabled and no pooled mode is enabled.

## Changes verified

- **#1353 catalogue port:** six tenant tables added (`qa_reports`,
  `qa_judgments`, `qa_calibrations`, `qa_reviews`, `batches`, `batch_runs`)
  with direct non-null organization keys, composite foreign keys, indexes and
  `real` storage support. Totals are 9 platform / 38 tenant / 47 all tables,
  36 foreign keys, 17 check constraints and 5 filtered indexes.
- **#1354 scope and gate:** hosted area gate is disabled by default and fails
  closed for unknown areas; verified server-side tenant scope rejects a
  client-supplied organization id; scoped sessions set and clear
  `SESSION_CONTEXT` inside the transaction on every exit; un-gated access
  fails; new hosted writers carry the scoped writer marker; no raw-store
  source file reads `HttpContext`, request headers or request query.
- **#1355 export:** `.sfexport` v1 archive (`cronusflow-sfexport`) integrates
  with `DataExportJobService`, includes 30 tenant tables, excludes 8 tables
  (credentials/secrets, raw diagnostics, leases, idempotency), verifies
  manifest, JSONL row counts, content-addressed file SHA-256/size, isolated
  staging and audit checkpoint, cross-checks exported artifact/upload rows
  against declared source paths and archive bounds, writes under the tenant
  export prefix and rejects a tampered manifest. Two upload paths with identical
  bytes produce one content-addressed file entry with both source paths.
  Missing or mismatched source paths fail closed (tampered source paths are
  rejected). Another tenant's export is isolated.
- **#1356 deletion:** `DeletionJob` runs all 12 module purge hooks in
  dependency order, deletes tenant rows and object keys, verifies zero rows
  and zero objects, writes the certificate under the tenant prefix, rejects
  unsupported deletion job kinds, keeps an object catalog required, supports
  failure/retry and resume from `verifying`, validates an existing certificate
  before reuse after a partial retry (a seeded corrupt certificate fails the
  job; removing it allows retry to succeed; a valid seeded certificate is
  reused byte-for-byte), and a repeat purge reports zero rows processed.
  `ReapplyAfterRestoreAsync` removes restored rows and objects (including the
  certificate) while leaving another tenant unchanged.
- **#1357 retention:** diagnostics older than 30 days are deleted and each
  organization is capped at 50,000 rows; leases and idempotency older than 24
  hours, credentials 30 days after expiry/revocation, pairing codes after 7
  days, OAuth/MCP windows, and platform sessions/API tokens/pairing codes are
  deleted with explicit organization scope. A held transaction applock causes
  `worker_lease_busy`; the applock covers tenant and platform cleanup. The
  `DeletionJob` kind `retention_purge` path enforces scheduled time, writes
  `retention/{deletionId}.json` evidence and completes the job. The worker
  (`RunJobsAsync`) drives submitted `retention_purge` job ids; another tenant
  is unchanged until its own job runs.
- **#1358 hosted project backup:** v2 format includes 23 tables and excludes
  `diagnostic_occurrences`, `run_leases` and
  `project_subresource_idempotency`; legacy v1 restore includes 13 tables.
  Overwrite clears included rows plus stale leases/idempotency, preserves live
  diagnostics (a diagnostic whose live run was not in the backup keeps its row
  with `run_id` cleared) and connection grants/defaults, validates
  project/run/batch membership including `batch_runs.run_id` (a tampered
  cross-project run link is rejected) and archive bounds, and cleanup rejects
  keys outside `projects/{projectId}/`.
- **Validator ledger alignment:** the raw-store validator now recognizes the
  rebranded `dbo.cronusflow_schema` ledger table in table, collation, column,
  index and grant checks. Live schema validation and drift tests pass.

## Local command results

Build:

```text
dotnet build dotnet/tests/CronusFlow.Tests/CronusFlow.Tests.csproj --nologo -v minimal
Build succeeded. 0 Warning(s), 0 Error(s).
```

Live SQL Server lifecycle tests:

```text
dotnet test dotnet/tests/CronusFlow.Tests/CronusFlow.Tests.csproj --no-build
  --filter FullyQualifiedName~RawStoreHostedLifecycleTests
Total tests: 10; Passed: 10; Failed: 0; Skipped: 0.
```

Live existing raw-store SQL Server and catalogue tests:

```text
dotnet test dotnet/tests/CronusFlow.Tests/CronusFlow.Tests.csproj --no-build
  --filter "FullyQualifiedName~RawStoreSqlServerTests|FullyQualifiedName~RawStoreSqlServerCatalogueTests"
Total tests: 19; Passed: 19; Failed: 0; Skipped: 0.
```

The test environment used explicit `CRONUSFLOW_TEST_SQLSERVER_HOST`,
`_PORT`, `_USERNAME`, `_PASSWORD` and `_DATABASE` values for the local
container; the local password is not recorded in this report.

## Limits and blockers

- Local SQL Server 2022 container results are not managed RDS proof. No RDS,
  TLS, Multi-AZ, provider limit, PITR or encrypted snapshot result is claimed.
- #1359 remains blocked: it needs an approved AWS account, budget and
  credentials, a 7-day PITR window, 30-day daily encrypted snapshots, restore
  to an isolated target, schema/reference validation, deletion reapply before
  customer access and measured RPO/RTO.
- GitHub Actions workflows are manually disabled in this repository. The
  remote `Python tests`, `OpenAPI drift`, `C# client` and
  `raw-store-sqlserver` checks were not run by CI for this branch; local
  commands above are the available evidence.
- No hosted raw-store route or pooled hosted mode is enabled.
