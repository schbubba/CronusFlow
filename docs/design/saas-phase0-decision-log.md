# SaaS Phase 0 decision log

> **Status:** Decision log, updated 2026-12-31.
> `P0-RAW-1`, `P0-RAW-5`, `P0-RAW-6` and the `D-SaaS-RAW-1` hosted raw-store
> boundary are approved. Other answers remain proposed unless the approval
> record says otherwise. This log is the canonical tracker for the six
> decisions from the [raw-store isolation decision](saas-raw-store-isolation.md)
> §6 and the roadmap criterion 3 boundary record. Approval work began on
> 2026-12-31; due dates follow the Phase 0 plan.

Related records: [raw-store isolation decision](saas-raw-store-isolation.md),
[SaaS implementation roadmap](saas-implementation-roadmap.md),
[SaaS security model](saas-security-model.md) and
[SaaS domain model](saas-domain-model.md).

## 1. How to use this log

- Each entry has one proposed or approved answer, one accountable owner,
  separate approvers or delivery partners, and one due date.
- **Scope:** answers apply to hosted mode only unless an entry says otherwise.
  Self-hosted retention, backup and project archive behavior stay unchanged
  unless a separate approved change alters them.
- The accountable owner records the outcome as **Approved**, **Rejected** or
  **Deferred**, with the date, a named person and an evidence link.
- Record the named person in the `Named owner` field when the decision is made.
- For `P0-RAW-6`, record `schbubba` as the interim split owner if no separate
  security lead is named.
- Late decisions follow the gate rule in §3.

## 2. Decision log

### P0-RAW-1 — `service_connections` ownership

- **Accountable owner:** Security architecture owner
- **Approvers / delivery partners:** Platform engineering lead (delivery)
- **Due date:** 2027-01-08
- **Status:** Approved on 2026-12-31
- **Approved answer:** Make every hosted connection owned by one organization.
  Add `organization_id NOT NULL`. Remove the global owner-only model from
  hosted mode. Keep account-shared connections out of scope unless a later
  approved decision adds an explicit share-grant model. Self-hosted keeps
  current behavior.

### P0-RAW-2 — Retention and export scope for diagnostics and operational history

- **Accountable owner:** Product owner
- **Approvers / delivery partners:** Privacy/legal owner (approval), data
  platform lead (technical delivery)
- **Due date:** 2027-01-15
- **Status:** Proposed
- **Recommended answer:** In hosted mode, delete diagnostics after 30 days and
  cap them at 50,000 rows per organization. Self-hosted keeps the current
  per-store cap. Delete expired run leases after 24 hours and idempotency rows
  after 24 hours. Delete expired or revoked sessions, API tokens and
  service-identity tokens after 30 days. Delete used or expired pairing codes
  after 7 days. Keep OAuth/MCP cleanup as is: authorization codes and
  delegations 1 hour after expiry or revocation; MCP tokens 1 day after expiry
  or revocation. Export customer business data, files, artifact history, QA,
  batches and the customer audit subset. Exclude credentials and secrets, raw
  diagnostics, leases and idempotency rows from customer export. Deletion must
  remove all of them.

### P0-RAW-3 — Project archive exclusions

- **Accountable owner:** Conductor/project domain owner
- **Approvers / delivery partners:** Backup and restore owner (delivery)
- **Due date:** 2027-01-13
- **Status:** Proposed
- **Recommended answer:** In hosted mode, include `artifact_decisions`,
  `artifact_ratings`, `artifact_revisions`, `artifact_active_versions`, the
  four `qa_*` tables, `batches` and `batch_runs` in `ProjectBackup`. Keep
  `diagnostic_occurrences`, `run_leases` and
  `project_subresource_idempotency` excluded as transient or operational data.
  On overwrite restore, delete every project-scoped row in the included tables
  and delete stale `run_leases` and `project_subresource_idempotency` rows.
  Leave `diagnostic_occurrences` live and untouched, as the current design
  intends; diagnostic retention handles those rows. Add format compatibility
  tests for old and new archives. Self-hosted project backup stays unchanged
  unless a separate approved change adopts the same fix.

### P0-RAW-4 — Backup and recovery level

- **Accountable owner:** Operations/infrastructure owner
- **Approvers / delivery partners:** Product owner (approves service targets)
- **Due date:** 2027-01-15
- **Status:** Proposed
- **Recommended answer:** Use managed SQL Server point-in-time recovery
  (restore to a chosen moment) with a 7-day window at pilot, plus daily
  encrypted snapshots kept for 30 days. PostgreSQL uses equivalent provider
  backup/PITR when selected as the option; SQLite uses file snapshots and is
  not the pooled default. Keep per-organization logical export as a separate
  restore option; it does not replace provider backup. Pilot target: recovery
  point 15 minutes and recovery time 8 hours. Review tighter targets before
  paid GA. The separate tenant tier uses the same baseline with per-tenant
  restore. Self-hosted backup stays unchanged.

### P0-RAW-5 — Target SQL Server default, options and managed limits

- **Accountable owner:** Platform engineering lead (interim: `schbubba`)
- **Approvers / delivery partners:** Operations owner (managed service limits)
- **Due date:** 2027-01-08
- **Status:** Approved on 2026-12-31
- **Approved answer:** Use Amazon RDS for Microsoft SQL Server 2022 Standard
  Edition (major version 16.0, compatibility level 160) as the managed hosted
  SQL Server default for the proof and initial single-region pilot in AWS
  `us-east-1`. The approved pilot stack and limits are in
  [SaaS architecture](saas-architecture.md) §5.3.1: Multi-AZ RDS
  `db.m6i.xlarge`, 100 GiB encrypted storage with a 1 TiB cap, separate
  platform identity and tenant data databases, S3 with SSE-KMS, Secrets
  Manager with KMS, ACM/ALB with WAF and Shield, and ECS Fargate. Keep
  PostgreSQL as the pooled option with forced RLS, transaction-local settings
  and its own live proof; keep SQLite as the self-hosted default and
  single-tenant or dedicated option. Use RDS PITR with a 7-day pilot window;
  final backup retention remains `P0-RAW-4`. This removes `P0-RAW-5` as a
  decision blocker for proof issues #1298 and #1299. Managed RDS validation
  needs an approved cloud account and budget; the exact RDS build and
  provider storage/I/O maxima are blocked until that account is available and
  must be pinned in the proof report.
- **Conditions:** Pilot and proof only; no production infrastructure or
  customer data. Single-region pilot; final production region and
  data-residency commitments remain with the identity, billing and
  data-residency decision (#1300). Pricing and unit economics remain with
  #1303. Backup retention beyond the 7-day PITR pilot window remains
  `P0-RAW-4` (#1305). A change to provider, region, edition, tier, collation
  or pilot caps needs a decision-log update and a rerun of the relevant proof.
- **Proof evidence (2026-12-31):** [SQL Server EF module viability
  report](../reports/sql-server-ef-module-viability-2026-12-31.md) (#1299).
  Local proof passed 46 checks on a disposable SQL Server 2022 Standard
  container; it records conditional-go findings, blockers and the managed
  RDS proof still blocked. This is proof evidence only, not a change to the
  `P0-RAW-5` approval or the Phase 0 go/no-go outcome.

### P0-RAW-6 — Owner for the hosted security and connection storage split

- **Accountable owner:** Engineering delivery owner
- **Approvers / delivery partners:** Product owner (approves assignment),
  security architecture owner (split owner), platform engineering lead
  (delivery owner)
- **Due date:** 2027-01-06
- **Status:** Approved on 2026-12-31
- **Approved answer:** Record `schbubba` as the interim security architecture
  owner and split owner for the hosted `SecurityStore` and `ConnectionStore`
  split. The platform engineering lead is the delivery owner. Replace the
  interim owner when a separate security lead is named. The split design and
  implementation still need separate approval before hosted cutover.

### D-SaaS-RAW-1 — Hosted `app.db` and `runs.db` boundary

- **Accountable owner:** Security architecture owner (interim: `schbubba`)
- **Approvers / delivery partners:** Platform engineering lead (delivery)
- **Due date:** Phase 0 roadmap criterion 3
- **Status:** Approved on 2026-12-31
- **Approved answer:** Split hosted raw storage by data class, not by the
  legacy SQLite files. Place the 9 platform identity and authorization
  projection tables from `app.db` in the platform identity store outside
  tenant RLS. Place the 12 organization security and connection tables from
  `app.db` and all 26 `runs.db` tables in the tenant data store under a direct
  non-null `organization_id` and tenant RLS. Keep current store classes and
  code ownership. Do not split them further or move a table without a separate
  approved boundary decision. Self-hosted `app.db` and `runs.db` stay
  unchanged. See the [raw-store isolation decision](saas-raw-store-isolation.md)
  §2 and §8.

## 3. Suggested order and gate rule

1. **2027-01-06:** Assign the split owner (`P0-RAW-6`).
2. **2027-01-08:** Decide the database default, options and connection
   ownership (`P0-RAW-1`, `P0-RAW-5`). These two decisions must be fixed
   before the hosted database proof starts.
3. **2027-01-13:** Decide project archive scope (`P0-RAW-3`).
4. **2027-01-15:** Decide retention and export scope and backup targets
   (`P0-RAW-2`, `P0-RAW-4`).

**Gate rule:** If a decision is not recorded by its due date, keep that area
disabled in pooled hosted mode and carry the decision into the Phase 0 go/no-go
review. The hosted database proof and pooled route enablement should not wait
on open items in their own area.

## 4. Approval record

Each decision needs one outcome row. Use these fields:

| Field | Required content |
|---|---|
| Outcome | `Approved`, `Rejected` or `Deferred` |
| Decided on | Date |
| Named owner | Person accountable for the outcome |
| Evidence | Link to the decision note, proof report or review record |
| Conditions | Any bounded fix, exception or follow-up date |

| ID | Outcome | Decided on | Named owner | Evidence | Conditions |
|---|---|---|---|---|---|
| `P0-RAW-1` | Approved | 2026-12-31 | `schbubba` (interim security architecture owner) | [Issue #1301](https://github.com/schbubba/StoryForge/issues/1301) | Hosted mode only; self-hosted keeps current behavior. Account-shared connections require a later approved share-grant rule. Implementation must use `organization_id NOT NULL` and remove the global owner-only model from hosted mode. |
| `P0-RAW-2` | Not recorded | — | — | — | — |
| `P0-RAW-3` | Not recorded | — | — | — | — |
| `P0-RAW-4` | Not recorded | — | — | — | — |
| `P0-RAW-5` | Approved | 2026-12-31 | `schbubba` (interim platform engineering lead) | [Issue #1297](https://github.com/schbubba/StoryForge/issues/1297); [SaaS architecture](saas-architecture.md) §5.3.1 | Pilot and proof only, single region `us-east-1`; no production infrastructure or customer data. Exact RDS build and provider storage/I/O maxima are blocked until the cloud account is available; pin and record them before proof. PostgreSQL needs its own live proof before pooled use; SQLite self-hosted/dedicated stays unchanged. Final region/residency is #1300; cost model is #1303; backup retention is #1305. |
| `P0-RAW-6` | Approved | 2026-12-31 | `schbubba` (interim split owner) | [Issue #1301](https://github.com/schbubba/StoryForge/issues/1301) | Platform engineering lead is delivery owner; replace when a separate security lead is named. Split design and implementation need separate approval before hosted cutover. |
| `D-SaaS-RAW-1` | Approved | 2026-12-31 | `schbubba` (interim security architecture owner) | [Issue #1301](https://github.com/schbubba/StoryForge/issues/1301); [raw-store isolation decision](saas-raw-store-isolation.md) | Hosted mode only; self-hosted SQLite files stay unchanged. No further store split or table move without separate approval. Existing schema baseline/ledger and export/restore prerequisites remain. |
