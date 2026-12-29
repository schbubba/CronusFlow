# Changelog

Notable changes to StoryForge are recorded here. The format follows the
grouping in [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Contract
versions, deprecation rules and the release-notes process are in
[docs/compatibility.md](docs/compatibility.md).

Earlier work is recorded in the design records, milestone summaries and
research archive listed in [docs/README.md](docs/README.md).

## Unreleased

### Added

- Organization structure permissions and fail-closed scoping (#1221): added `organization.structure.read` and human-only `organization.structure.manage` to `RbacCatalog` and registered organization-scoped unit and relationship route policies; all five built-in roles read structure, only Owner and Administrator manage, and service/agent principals are denied human-only routes. Organization module repository calls now require an active organization-scoped `DataScope` that matches the requested organization, using the shared fail-closed `DataScopeGuard.ValidateOrganizationScope` guard; missing, trusted, soft-removed or mismatched scopes throw `DataScopeException`, and EF query filters and write guards reject cross-organization rows. No schema, OpenAPI or handler changes yet; no new package was added.
- Organization registry migration and reconciliation (#1220): forward-only `organization.db` migration `20261229000002_OrganizationSyncOutbox` adds `organization_sync_outbox` with pending/processed state, bounded error text and pending/organization indexes. Host startup copies every `app.db.organizations` row into `organization.db.organizations` with the same `organization_id`, `display_name`, `description`, `status` and timestamps; backfill is idempotent, preserves local legal/kind/timezone/locale fields and removes orphan registry rows and their outbox entries. Security profile, status, lifecycle rollback and delete rollback changes propagate through the outbox; profile edits in `organization.db` write only `app.db` `name` and `description` while ownership, status, lifecycle and permissions stay security-owned; timestamp ordering makes the newer profile edit win so a stale pending edit cannot revert a newer rename, and status changes always follow the security store. A failed or unavailable module logs a warning and never fails the security write; outbox failures are recorded with attempts and error text without blocking later events. New `StoryForge.App verify organization [--data <dir>] [--json]` reports missing/extra rows, field mismatch and pending outbox items and exits non-zero on drift; startup logs drift without blocking. `--reset-owner` and purge remove outbox rows too. Fresh install, migration-1 upgrade, restored old archive and rollback paths are covered by tests. Roll back by restoring the pre-upgrade backup with the older build; `app.db` behavior is unchanged. No new package was added.
- Organization module scaffold (#1219): new `StoryForge.Organization` EF-free contracts (organization record, profile update, statuses, kinds, repository and administration interfaces and validation rules) and `StoryForge.Organization.Data` EF Core persistence with `OrganizationDbContext`, `OrganizationRepository`, schema validation, `OrganizationDataRegistration` and forward-only migration `20261229000001_OrganizationFoundation` for the new host-owned `organization.db` (`organizations` table with status/kind checks, row-version concurrency and the `organizations_status` index). Host startup migrates `organization.db` and registers the repository; `--reset-owner` purges all registry rows; full-instance backup includes `organization.db`, restore validates it and old archives without it restore an empty current schema. Roll back by restoring the pre-upgrade backup with the older build; migrations are forward-only. No new package was added.
- Organization hierarchy host slice (#1210): `organizations.parent_organization_id` nullable parent pointer and `organizations_parent` index are added by the additive `app.db` startup check, with existing organizations as roots. Organization DTOs add `parentOrganizationId` and a safe `parent` summary (`organizationId`, `name`, `status`), `/api/auth/me` organization entries add `parentOrganizationId`, and new routes are `PUT/DELETE /api/organizations/{organizationId}/parent` and `GET /api/organizations/{organizationId}/children`. Reading hierarchy metadata uses `organization.read` (all five roles); set/move needs human-only `organization.update` on both active organizations, with self/cycle/depth-over-8/`org_local`/disabled/removed checks; clear needs human-only `organization.update` on the child. Removal returns 409 while a direct non-removed child exists before any status change or purge; the existing purge scope is unchanged. Successful changes write mandatory `organization.parent.changed` with `childOrganizationId`, `previousParentOrganizationId`, `newParentOrganizationId` and `outcome`, and roll back if the audit write fails. Full-instance backup format version 1 is unchanged; restore independently validates hierarchy links (including archives with zero module organization references) and accepts older archives without the column. Take an encrypted full-instance backup before upgrading; no manual migration step is needed. Host routes, OpenAPI app contract, generated UI types and docs are updated.
- Organization hierarchy UI and accessibility coverage (#1211): the Organizations page adds a Hierarchy section that shows the direct parent summary and direct child rows with only name, status and organization ID. Members with `organization.update` can set, change or clear a parent from visible organizations; unavailable choices are disabled with a reason, disabled organizations can still clear a parent, and `org_local` cannot have one. Direct child rows link to management only when the child is in the caller's visible organization list. The organization list and header selector group visible organizations by `parentOrganizationId` without adding hidden organizations or changing active-organization switching. Clear messages cover missing permission, not-found, cycle/depth conflict, disabled/removed organizations, blocked removal and audit failure, and the selected parent stays on error. A successful change closes the parent editor even when the list reload fails, so Save cannot be submitted twice. The Hierarchy section uses headings, lists and labels with keyboard edit, save, cancel and clear, and component, page and selector tests cover rendering, permission hiding, grouping, errors and keyboard use. The host OpenAPI contract is unchanged.
- Calendar EF Core persistence migration (#1195): `calendar.db` now uses module-owned contracts in `StoryForge.Calendar` and EF Core mappings, repositories, transaction runner, schema validation and migrations `20261228000021_CalendarCore` through `20261228000023_CalendarSyncState` in `StoryForge.Calendar.Data`; the raw SQLite `CalendarStore` writer is retired. Existing v1–v3 databases adopt or upgrade through the coordinator with a pre-migration backup, fresh installs create the 11-table schema with all constraints/indexes/triggers, and newer/unknown history or schema mismatches fail closed. Host startup, owner reset and full-instance backup/restore validate `calendar.db` integrity, schema and EF history; old archives without `calendar.db` restore an empty current schema. Host callers use `ICalendarStore`; retention, sync/outbox leases, organization purge and existing routes/OpenAPI stay compatible. To roll back, stop the host, restore the pre-upgrade backup with the older version, then point `current` at it; the migration is forward-only. No new third-party package was added; `StoryForge.Calendar` no longer references SQLite packages.
- Email EF Core persistence migration (#1196): `email.db` now uses EF-free contracts in `StoryForge.Email` and EF Core mappings, repositories, transaction runner, schema validation and migrations `20261228000031_EmailFoundation` through `20261228000033_EmailInboundIngestion` in `StoryForge.Email.Data`; the raw SQLite `EmailStore` writer is retired. Existing v1–v3 databases adopt or upgrade through the coordinator with a pre-migration backup, fresh installs create the 12-table schema with all constraints/indexes/triggers, and newer/unknown history or schema mismatches fail closed. Host startup, owner reset and full-instance backup/restore validate `email.db` integrity, schema and EF history, preserve restore-disabled connections and old-archive empty-schema restore; organization purge and retention keep their behavior. Host callers use `IEmailStore`; routes, DTOs, errors and OpenAPI stay compatible. To roll back, stop the host, restore the pre-upgrade backup with the older version, then point `current` at it; the migration is forward-only. No new third-party package was added; `StoryForge.Email` no longer references SQLite packages.
- Reporting EF Core persistence migration (#1197): `reporting.db` now uses EF-free contracts in `StoryForge.Reporting` and EF Core mappings, repositories, transaction runner, schema validation and migrations `20261228000034_ReportingFoundation` through `20261228000038_ReportingTriggersAndCleanup` in `StoryForge.Reporting.Data`; the raw SQLite `ReportingStore` writer is retired. Existing v1–v5 databases adopt or upgrade through the coordinator with a pre-migration backup, fresh installs create the 14-table schema with all constraints/indexes/triggers, and newer/unknown history or schema mismatches fail closed. Host startup, CLI cleanup, owner reset and full-instance backup/restore validate `reporting.db` integrity, schema and EF history; immutable published versions, job leases, snapshots, trigger audits, retention and organization purge keep their behavior. Host callers use `IReportingStore`; routes, DTOs, errors and OpenAPI stay compatible. To roll back, stop the host, restore the pre-upgrade backup with the older version, then point `current` at it; the migration is forward-only. No new third-party package was added; `StoryForge.Reporting` no longer references SQLite packages.
- Operations EF Core persistence cutover (#1201–#1204): `operations.db` now uses module-owned EF-free contracts in `StoryForge.Operations` and EF Core entities, mappings, repositories and the compatibility facade in `StoryForge.Operations.Data`, with migrations `20261228000006_OperationsFoundation` through `20261228000020_OperationsReportOutbox` matching the v1–v15 schema (49 entity tables plus `schema_migrations`, 50 tables total). Existing v1–v15 databases validate and adopt or upgrade through the shared migration coordinator with a pre-migration backup; fresh installs create the current schema; newer/unknown history or schema mismatches fail closed. Host startup, owner reset and full-instance backup/restore validate `operations.db` integrity, schema and EF history, and old archives without `operations.db` restore an empty current schema. Existing Operations routes, DTOs, errors, OpenAPI and rule/outbox/retention/purge behavior stay compatible; callers use `IOperationsStore` and the raw SQLite writer and legacy migration writer are retired. To roll back across this schema change, stop the host, restore the pre-upgrade backup with the older version, then point `current` at the older version; the migration is forward-only. No new third-party package was added; the domain `StoryForge.Operations` project no longer references SQLite packages.
- Webhooks EF Core persistence migration (#1194): `webhooks.db` now uses module-owned contracts in `StoryForge.Webhooks` and EF Core entities, mappings, repositories, transaction runner, schema validation and migrations `20261228000002_WebhooksInitialCreate` through `20261228000004_WebhooksInboundReceiptsTriggers` in `StoryForge.Webhooks.Data`; the raw SQLite `WebhookStore` writer is retired. Existing v1, v2 and v3 databases adopt or upgrade through the EF migrations without data loss, fresh installs create the nine-table schema and all v1–v3 indexes/constraints, and newer/unknown history or schema mismatches fail closed. Host startup, owner reset and full-instance backup/restore validate `webhooks.db` integrity, schema and EF history. To roll back across this schema change, stop the host, restore the pre-upgrade backup with the older version, then point `current` at the older version; the migration is forward-only. No new third-party package was added; the domain `StoryForge.Webhooks` project no longer references SQLite packages.
- Entity Framework Core persistence foundation (#1188–#1192): shared `StoryForge.Data` provider-neutral options, fail-closed organization/project scope guards, diagnostics, migration coordinator with pre-migration backup/compatibility checks and persistence test harness; `databases.db` now uses module-owned EF Core entities, repositories, transactions and migration `20261228000001_InitialCreate` in `StoryForge.Databases.Data`, with the old raw SQLite writers retired. Host startup and reset run migrations through the coordinator, and full-instance backup/restore validate `databases.db` migration history and integrity. SQLite EF Core 8.0.34 and `SQLitePCLRaw.bundle_e_sqlite3` 2.1.14 are locked and covered by the licence/SBOM checks. To roll back across this schema change, stop the host, restore the pre-upgrade backup with the older version, then point `current` at the older version; the migration is forward-only. See [StoryForge.Data and EF Core design](docs/design/storyforge-data-ef-core.md) and [install and upgrade](docs/install-and-upgrade.md).
- Optional Gmail API (#1157) and delegated Microsoft Graph/Outlook (#1158) email providers, plus inbound email ingestion and workflow triggers (#1159): disabled-by-default OAuth providers with PKCE and existing single-use state, exact approved-scope checks, vault-only tokens, approval-gated send through the existing outbox, bounded read polling, and incoming-message allowlist, sender-authentication quarantine, dedupe/replay conflict handling, self-sent suppression, review/release/reject, safe mapping and host-boundary triggers; additive `email.db` migration 3 for inbound bindings, cursors, receipts and triggers, OAuth/inbound API routes and `/email` Inbound tab, UI and OpenAPI updates, deterministic fake-provider tests and [email workflow documentation](docs/email-workflow.md).
- Read-only SQLite database execution and bounded query runner (#1161), host-mediated `database.query` workflow step (#1164) and saved-query reporting data providers (#1165): read-only SQLite adapter with mandatory authorizer, allowlist and typed parameter/row/byte/timeout/cancellation limits, bounded verify/schema/test preview with safe audit; workflow step with literal saved-query binding, scope and sensitivity checks and bounded run output; reporting catalogs, published bindings, preview and generation using pinned query version/descriptor hash through the single query runner. OpenAPI and generated UI types updated, workflow documentation and tests added.
- Optional read-only PostgreSQL (#1162) and SQL Server (#1163) database adapters: Npgsql 10.0.4 with PgSqlParser 2.1.0 and Microsoft.Data.SqlClient 7.1.2 with Microsoft.SqlServer.TransactSql.ScriptDom 180.154.0; operator-approved pinned destinations with mandatory TLS hostname/certificate validation and re-resolution per operation, read-only sessions/roles, canonical `:name` to bound native parameters, parser-backed single-SELECT/function/relation policy, catalog checks rejecting views fail-closed, bounded schema discovery and query execution, capped pooling (5 connections per source, 4 concurrent network queries per organization, 16 active executions host-wide) with deferred retirement on secret changes and cancellation/disposal on config/disable/delete/org removal, and safe error mapping. Deterministic adapter/host tests added; opt-in local integration tests passed on 2026-12-28 against PostgreSQL 16.16 and SQL Server 2022 test containers with a trusted localhost certificate, and skip unless operator-supplied servers are configured. Live external database acceptance is not claimed. Supply-chain policy records the PostgreSQL licence, the narrow owner-approved exception for proprietary `Microsoft.Data.SqlClient.SNI.runtime` 7.1.2, and embedded libpg_query notices in `docs/third-party-notices.md`; operator/admin docs cover least-privilege roles, TLS, view rejection and SQL Server customer licensing.
- Report triggers, dated calendar overlays and email workflow (#1146–#1153, #1155, #1156): additive migrations add reporting trigger provenance, cleanup state and retention in `reporting.db` (migration 5), report rule outbox state in `operations.db` (migration 15), email drafts, approvals and send outbox in `email.db` (migration 2), and project milestone, deliverable target and approval-round tables in project and run storage. Back up `<data>` before upgrade; full-instance backup and restore cover the new tables and validate `email.db`. Adds host and UI support for report triggers, dated records, approval deadlines, opt-in calendar overlays and human-approved local SMTP/IMAP email drafts, plus [email workflow documentation](docs/email-workflow.md) and tests.
- Project milestone and deliverable target dates (#1150): additive `runs.db` tables and owner routes for date-only milestones and one target date per declared workflow output (including before the first run), IANA zone validation and stored-zone semantics, durable `project_subresource_idempotency` replay/conflict/retention and ETag/`If-Match` concurrency, mandatory project audit with rollback-safe outcomes, named bounded calendar owner read interfaces, project page milestones and deliverable target controls, explicit schema restore/overwrite cleanup, organization/reset purge hooks, and full-instance restore ownership checks; OpenAPI and generated UI types updated.
- Platform webhook inbound triggers (#1144): additive `webhooks.db` v3 migration for inbound receipts and durable triggers; public `POST /api/webhooks/inbound/{endpointId}` receiver with constant-time HMAC verification, timestamp/replay window, body-size cap, per-endpoint rate limit, generic safe errors, receipt dedupe/conflict handling and closed typed input mapping validated against published workflow inputs/models; trigger worker with lease claim, bounded retries/backoff, service-identity runs through the host run boundary, mandatory audit fail-closed behavior and safe endpoint/project/package rechecks; receipt/trigger history API, failed-only trigger retry, OpenAPI/UI schema updates, backup restore validation and retention cleanup; inbound runbook in [docs/webhooks.md](docs/webhooks.md).
- Platform webhook outbound delivery (#1143): additive `webhooks.db` v2 migration for events, deliveries, exceptions and Operations cursors; run-lifecycle capture with safe spool/replay; allowlisted Operations business-event relay; lease-based signed dispatcher with vault-resolved secrets each attempt, shared SSRF-pinned transport, bounded retries/backoff, unknown-outcome exceptions and mandatory-background audit; delivery history, failed-only retry and exception-resolution API; `STORYFORGE_WEBHOOK_RETENTION_DAYS` cleanup; operator runbook in [docs/webhooks.md](docs/webhooks.md).
- Encrypted full-instance backup and restore (`backup create|list|status|restore`, AES-256-GCM with PBKDF2-SHA256), consistent snapshots of all host/runtime/audit/vault stores, manifest hashes, audit-chain verification, scheduled backups with retention and sanitized status/diagnostics, plus passphrase-protected runtime vault export/import and master-key rotation with previous-key recovery (#976).
- Real two-version upgrade and rollback acceptance coverage on Linux and Windows (`scripts/upgrade-rollback.sh`/`.ps1`) with seeded data, legacy workflow preservation, failed-upgrade recovery and runtime contract-mismatch readiness checks (#977).
- Deterministic failure-injection/recovery tests, a repeatable reliability benchmark (`scripts/reliability_benchmark.py`) and a recorded single-host load/recovery report (#978).
- Opt-in release signing hooks (`STORYFORGE_RELEASE_SIGNING_KEY_FILE` detached ECDSA P-256 archive signatures, Windows Authenticode via environment PFX/password), verification tooling, unsigned-build markers, and an explicit signed-metadata update check (`StoryForge.App update check`) with tamper/offline handling and no telemetry or auto-install (#979).
- Automated WCAG 2.2 AA accessibility scans and keyboard/focus checks in Browser E2E (`ui/e2e/accessibility.spec.ts`), plus fixed step-reorder names and lineage link target sizes (#974).
- General host `/api` rate limiter with separate expensive/streaming budgets,
  principal or accepted-socket keying, RFC 9457 429 Problem Details, stable
  `rate_limited` code, `Retry-After`, safe optional `rate_limit.exceeded` audit
  and configurable `StoryForge:RateLimiting` defaults (#968).
- Restart-persistent, process-shared login and pairing limiter state in
  `data/rate-limits.db` with hashed keys and owner-reset clearing (#968).
- Completed audit event coverage for previously deferred host endpoint
  families, agent actor attribution, Python/runtime service lifecycle events,
  and documented mandatory/optional/deferred guarantees (#969).
- Optional authenticated HTTPS audit listener for remote runtimes
  (`StoryForge:Audit:RemoteUrl` / `STORYFORGE__AUDIT__REMOTEURL`) with host TLS,
  Host allowlist, Origin rejection and runtime producer token (#970).
- Separate runtime inference/step and admin keys via
  `StoryForge:Inference:BearerToken` and
  `StoryForge:Inference:AdminBearerToken` (admin falls back to the bearer token),
  Python CA-file verification, advisory delegated operator subject in runtime
  audit events, and a repeatable remote-runtime acceptance test (#970).
- Self-hosted deployment guide with systemd and Windows supervision examples
  (including an ACL and environment-file launcher for the Windows task),
  HTTPS nginx reverse-proxy example, `scripts/preflight.py` checks,
  `scripts/deployment_acceptance.py`, certificate rotation/re-pairing procedure,
  startup warning for Network mode binding `0.0.0.0`/`::`, and redirect refusal
  on runtime clients (#987).
- Root `SECURITY.md` vulnerability disclosure policy with GitHub private
  vulnerability reporting enabled, and
  [security overview and hardening checklist](docs/security-overview.md) covering
  trust boundaries, assets, residual risks and independent testing status
  (#972).
- Compatibility, deprecation and release-notes policy in
  [docs/compatibility.md](docs/compatibility.md), with contract versions and
  compatibility tests (#984).
- Role-based guides for end users, organization administrators and installation
  operators: [docs/getting-started.md](docs/getting-started.md),
  [docs/admin-guide.md](docs/admin-guide.md) and
  [docs/operator-guide.md](docs/operator-guide.md) (#985).
- Maintainer handover package and support model in
  [docs/handover.md](docs/handover.md) and
  [docs/support.md](docs/support.md) (#986).
- Complete documentation index in [docs/README.md](docs/README.md), separating
  current guides, design records, historical summaries, reports and the
  research archive (#985).
- Documentation link checker in `scripts/check_docs_links.py`, run by the Ruff
  CI job and the Python tests, plus `tests/unit/test_docs_and_compatibility.py`
  for contract-document and docs-index consistency (#984, #985).

### Changed

- Cleaned the root README: removed internal delivery wording, limited documentation links to other README files, and documented email workflow, webhooks, report triggers, approval due metadata, database connection foundation and dated calendar overlays.
- Partial Settings host backups are clearly separated from encrypted full-instance backups; operator, install and handover docs document recovery, vault portability, signing, update checks and single-host limits (#974, #976, #977, #978, #979).
- Rate limiting, audit coverage, remote-runtime TLS/audit and split-key
  behavior, deployment portability and security documentation now match the
  current code and configuration names (#968, #969, #970, #972, #987).
- Network mode logs a warning for all-interface binds; runtime admin clients,
  diagnostics clients and the workflow step client refuse automatic redirects
  (#987, #970).
- The README package count now states five default workflow packages and the
  README documentation index links the new guides and policies (#985).
- Architecture, inference-service, package-format and installation docs link
  to the compatibility policy (#984).
- CONTRIBUTING describes the changelog and compatibility checklist for pull
  requests (#984).

### Fixed

- Host backups retry SQLite `BUSY` and `LOCKED` database copies with bounded backoff and clean partial destination files, so a backup no longer returns HTTP 500 while host background workers write `operations.db`. Added a deterministic lock-contention regression test for the operations database backup race.

## Notes for authors

- Add entries under `## Unreleased` in the same pull request as the change.
- Use `Added`, `Changed`, `Deprecated`, `Removed`, `Fixed` or `Security`.
- For a breaking change or migration, name the contract, the old and new
  versions, and the action a user must take.
- At release time, move `Unreleased` entries under a version and date heading.

Release entry template:

```markdown
## [version] - YYYY-MM-DD

### Added
- ...

### Changed
- ...

### Deprecated
- Contract or behavior, replacement, and planned removal release.

### Removed
- ...

### Fixed
- ...

### Security
- ...
```
