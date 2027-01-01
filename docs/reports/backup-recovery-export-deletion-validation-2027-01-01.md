# Backup, recovery, export and deletion validation

Status: Phase 0 validation report recorded 2027-01-01 for issue #1305. It
records the `P0-RAW-4` recommendation and evidence; the decision log records
`P0-RAW-4` as approved on 2027-01-01. It validates the existing self-hosted
tooling and the hosted design. It does not configure infrastructure, change
production code or claim successful managed RDS backup/PITR.

Related records: [Phase 0 decision log](../design/saas-phase0-decision-log.md)
`P0-RAW-4`, `P0-RAW-2`, `P0-RAW-3`, `P0-DEL-1`,
[SaaS raw-store isolation](../design/saas-raw-store-isolation.md) §4–§6,
[SaaS domain model](../design/saas-domain-model.md) §5.5–§5.6,
[full-instance backup report](full-instance-backup.md) and
[vault recovery report](vault-recovery.md).

## 1. `P0-RAW-4` recommendation and approved baseline

**Recommendation (approved in the Phase 0 decision log on 2027-01-01):**

- Use managed SQL Server point-in-time recovery (PITR, restore to a chosen
  moment) with a **7-day window at pilot**, plus **daily encrypted snapshots
  kept for 30 days**.
- Use equivalent provider backup/PITR for PostgreSQL when that option is
  selected. PostgreSQL remains deferred under `P0-PG-1` until its own live
  proof passes.
- Keep SQLite file snapshots for self-hosted and single-tenant/dedicated
  deployments. SQLite is not the pooled multi-tenant default, and self-hosted
  backup stays unchanged.
- Pilot recovery targets: **recovery point objective (RPO) 15 minutes** and
  **recovery time objective (RTO) 8 hours**. Review tighter targets before
  paid GA.
- Use the same baseline for the separate tenant tier, with per-tenant restore.
- Keep per-organization logical export as a separate restore option. It does
  not replace provider backup/PITR.
- Keep deletion cooling-off and evidence under `P0-DEL-1`: provider backups or
  PITR copies may retain deleted data until expiry; restoring a backup must
  reapply the deletion list or an idempotent purge before customer access.

Named accountable owner: Operations/infrastructure owner (interim:
`schbubba`); product owner approves service targets. Final provider backup
configuration, retention limits and restore-drill results remain blocked by
the external AWS account/budget dependency in #1323.

## 2. Existing tooling reviewed

### 2.1 Full-instance backup and restore (self-hosted SQLite)

`FullInstanceBackupService` writes an encrypted `.sfbackup` archive containing
consistent SQLite snapshots of the host stores (`runs.db`, `app.db`,
`operations.db`, `reporting.db`, `calendar.db`, `databases.db`, `email.db`,
`audit.db`, `inference.db`, `rate-limits.db` when present) plus host settings,
projects, organizations and documents, workflows, certificates, vault marker
files, logs and the audit chain. It writes a manifest with every file size and
SHA-256 and excludes partial backups, diagnostics, staging and backup status
files.

- Encryption is AES-256-GCM with a PBKDF2-HMAC-SHA256 key derived from a
  passphrase (minimum 12 characters). The passphrase comes from an environment
  variable or an owner-only file, never a command-line value.
- Restore decrypts and validates in a sibling staging directory before moving
  the payload into an empty destination. It validates the archive format and
  manifest, rejects path traversal and duplicate paths, verifies hashes and
  audit-chain integrity, checks SQLite integrity/foreign keys, and checks
  project, calendar, workforce, webhook and organization references against
  the restored `organizations` table. It refuses a non-empty or live data
  directory and leaves the destination untouched on failure.
- The scheduler is disabled by default, uses a 24-hour default interval and
  keeps 7 archives by default. `backup status` and the read-only Settings
  endpoint expose sanitized status; restore is CLI-only.
- `HostBackupService` is a separate partial backup. It is not a full-instance
  backup and does not replace this recovery artifact.
- `ProjectBackup` writes a project-only archive (format
  `storyforge-project`, version 1). Its current table list has 13 tables:
  `projects`, `project_milestones`, `project_deliverable_targets`, `runs`,
  `run_steps`, `run_feedback`, `run_events`, `approvals`, `approval_rounds`,
  `run_artifacts`, `project_artifacts`, `project_artifact_edges` and
  `project_uploads`. Overwrite restore clears those tables and
  `project_subresource_idempotency`, but the current self-hosted code does not
  yet clear `run_leases` or the hosted-only archive tables approved under
  `P0-RAW-3`. `diagnostic_occurrences` stays live and untouched by design.

### 2.2 Existing full-instance verification evidence

Checked-in reports record local full-instance tests and real-package acceptance
on 2026-12-23, including clean-directory restore, restored-host startup,
tampered-archive refusal and live-directory refusal. Those historical results
are evidence for the self-hosted SQLite tooling only; they are not hosted RDS,
per-organization export or deletion evidence.

## 3. Checks run for this validation

Run on 2027-01-01 in the Phase 0 batch worktree with .NET 8 on Windows:

```text
dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj -c Release \
  --filter "FullyQualifiedName~FullInstanceBackup|FullyQualifiedName~ProjectBackup"
```

Result: **27 passed, 0 failed, 0 skipped** (15 seconds).

```text
dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj -c Release \
  --no-build --filter "FullyQualifiedName~Backup"
```

Result: **63 passed, 0 failed, 0 skipped** (23 seconds).

The broader backup filter includes full-instance round trips and tamper/path
checks, organization-reference and hierarchy restore checks, calendar,
reporting, email and structure restore tests, partial-host backup tests,
project-backup diagnostics and dated-record tests, and backup API/diagnostics
tests. No production code, schema, migration, dependency, infrastructure or
backup policy was changed. No live RDS or provider restore drill ran because
#1323 remains blocked.

## 4. Paper walkthroughs and gaps

### 4.1 Self-hosted full-instance restore drill (paper walkthrough; tests run)

1. Quiesce or gracefully stop the host and runtime.
2. Create a `.sfbackup` with `backup create` and a separately stored passphrase
   file.
3. Verify archive status/size and copy the archive and passphrase protection to
   separate storage.
4. Restore with `backup restore` into an empty directory; the staging checks
   reject tampering, bad passphrase, bad references or a non-empty destination.
5. Run `audit verify` on the restored directory, start the host with the
   restored data directory and check `/api/health/ready` and project listing.
6. For a different machine or OS account, use the Python vault protected
   export/import flow instead of copying an OS-wrapped key.

**Result:** existing self-hosted path is covered by the 63 passing backup tests
and earlier acceptance evidence. It is **not** a continuous PITR mechanism;
the default schedule gives up to 24 hours of data loss, and restore requires
manual CLI work. A physical clean-machine drill remains an external dependency
in the repository backlog. Self-hosted backup behavior is unchanged by this
decision.

### 4.2 Hosted pooled SQL Server/PITR drill (design walkthrough; blocked)

1. Approve the AWS account, budget and pilot target from `P0-RAW-5`.
2. Enable RDS automated backups with a 7-day PITR window on the Multi-AZ SQL
   Server instance; confirm provider limits and retention options in
   `us-east-1` when the target is pinned.
3. Configure daily encrypted snapshots retained for 30 days in the approved
   provider boundary. Keep snapshot/PITR copies encrypted with the approved
   KMS key and inaccessible to the tenant application role.
4. On a maintenance event or recovery test, restore to a chosen time into an
   isolated database/instance, validate schema and tenant references, then
   verify application health and tenant data with the application role.
5. For the separate tenant tier, run the same baseline with per-tenant restore
   placement and verification.

**Result: BLOCKED / NOT RUN.** No AWS account, budget, RDS instance or managed
backup is available; #1323 remains blocked externally
([status report](managed-rds-sql-server-proof-status-2027-01-01.md)). RPO
15 minutes and RTO 8 hours are planning targets only until a managed restore
drill measures them. The local Docker SQL Server proofs do not prove RDS PITR,
Multi-AZ failover, storage/I/O limits or snapshot retention.

### 4.3 PostgreSQL option and SQLite dedicated path

- **PostgreSQL pooled option:** design requires equivalent provider
  backup/PITR when selected. It is not configured or proven; `P0-PG-1` keeps
  it unavailable for pooled use.
- **SQLite dedicated/self-hosted:** file snapshots/full-instance encrypted
  archives remain the SQLite path. A dedicated SQLite tenant needs per-tenant
  snapshot/restore placement and verification; the dedicated track remains
  deferred under `P0-PILOT-1`, so no dedicated restore drill or provider cost
  is claimed here.

## 5. Export and deletion design validation

Validated against `P0-RAW-2`, `P0-RAW-3`, `P0-DEL-1` and
[SaaS domain model](../design/saas-domain-model.md) §5.5–§5.6:

| Requirement | Design validation | Implementation/evidence status |
|---|---|---|
| Customer export includes business data, files, artifact history, QA, batches and customer audit subset | `.sfexport` format version 1 is defined with a manifest, per-module exports, content-addressed files, hashes and audit checkpoint; module owners record inclusion/exclusion. | **Not implemented for hosted mode.** Phase 1/6 Platform export job and module exporters are required; no `.sfexport` round-trip exists yet. |
| Export excludes credentials/secrets, raw diagnostics, leases and idempotency rows | Design excludes secrets (listed for re-entry), raw diagnostics, leases and idempotency; customer export uses the approved `P0-RAW-2` scope. | Design consistent; hosted exporter tests are not present. |
| Deletion removes all customer data, files, objects, secrets and excluded operational rows | `P0-DEL-1` requires module-owned purge contracts, verification of references/prefixes/rows/audit and a deletion certificate after the 30-day cooling-off/export window. | **Not implemented for hosted mode.** Phase 1/6 `DeletionJob`, purge contracts, certificate storage and verification are required. |
| Deleted data in backups is not restored to customer access | `P0-DEL-1` requires reapply of the deletion list or idempotent purge before access after backup restore; backup expiry is recorded in the certificate. | Design consistent; requires Phase 1 backup/deletion reconciliation and a managed restore drill. |
| Project archive membership and overwrite cleanup | `P0-RAW-3` approves 23 included tables, three excluded transient/operational tables, deletion of included rows plus stale `run_leases` and `project_subresource_idempotency`, keeping diagnostics live, and old/new archive compatibility tests. | **Self-hosted code still has the old 13-table behavior**; hosted implementation and compatibility tests remain Phase 3 follow-up. Self-hosted stays unchanged unless separately approved. |
| One-tenant export/deletion validation and another tenant unchanged | `P0-RAW-2`/`P0-DEL-1` require count reconciliation, zero remaining rows/files for the deleted tenant, audit events and another tenant untouched. | Validation depends on the raw-store slice proof (#1298) and hosted lifecycle implementation; this report records the dependency and does not claim pass. |

**Blockers named:** hosted schema/control-plane export and deletion jobs are
Phase 1/3/6 work; managed RDS backup/PITR is blocked by #1323; the raw-store
slice proof (#1298) is separate evidence; hosted `.sfexport` and deletion
round-trip tests do not exist yet. None of these is claimed as complete.

## 6. Acceptance mapping for #1305

- `P0-RAW-4` outcome: recorded above with named owner and evidence; the
  decision-log approval row records Approved on 2027-01-01.
- SQL Server PITR, snapshot retention, PostgreSQL option and SQLite boundary:
  recorded as recommendation above; provider configuration remains blocked.
- Pilot RPO/RTO and separate tenant tier behavior: recorded as planning
  targets; not yet measured on RDS.
- Paper walkthrough/restore drill evidence: recorded above; 63 backup tests
  passed; no live RDS drill ran (blocked).
- One-tenant export/deletion validation: design validated; implementation and
  test blockers named.
- No production code, schema, migration, infrastructure or backup policy
  change: satisfied (report only).

## 7. References

- [Full-instance backup, restore and scheduled retention](full-instance-backup.md)
- [Vault transfer, key rotation and recovery](vault-recovery.md)
- [Managed RDS SQL Server proof status](managed-rds-sql-server-proof-status-2027-01-01.md)
- [SQL Server RLS stress proof](sql-server-rls-stress-proof-2027-01-01.md)
- [SaaS Phase 0 decision log](../design/saas-phase0-decision-log.md)
- [SaaS raw-store isolation decision](../design/saas-raw-store-isolation.md)
- `dotnet/src/StoryForge.App/Web/Settings/FullInstanceBackupService*.cs`
- `dotnet/src/StoryForge.App/Web/Settings/HostBackupService.cs`
- `dotnet/src/StoryForge.Conductor/Projects/ProjectBackup.cs`
- `dotnet/src/StoryForge.Data/StoryForgeDatabaseMaintenance.cs`
