# Compatibility, deprecation and release notes

Status: current engineering policy, effective 2026-12-23. This document defines
how CronusFlow versions its contracts, announces deprecations and records
changes. It is not a legal warranty or a contractual service-level agreement.
The repository owner can revise it; every revision follows this document and
the [changelog](../CHANGELOG.md).

The written product history is in the [changelog](../CHANGELOG.md). Design
proposals and target designs are separate; see the [documentation
index](README.md).

## CronusFlow rename compatibility

The product and distribution names changed from StoryForge to CronusFlow under
issue #1387. Existing installations, data and integrations stay compatible.
The full upgrade and rollback steps are in the
[CronusFlow migration, release and rollback guide](cronusflow-migration.md).

### Configuration and environment aliases

New configuration uses `CRONUSFLOW_*` environment variables and `CronusFlow:*`
configuration sections. The legacy `STORYFORGE_*` environment variables and
`StoryForge:*` configuration keys remain accepted during the deprecation
window. The new name wins when both names are set. Existing generated
configuration files and old keys stay valid for rollback. Test-only
`STORYFORGE_TEST_*` variables are renamed with the test and CI configuration,
not treated as compatibility aliases.

Examples: `STORYFORGE__INFERENCE__BASEADDRESS` (legacy) and
`CRONUSFLOW__INFERENCE__BASEADDRESS` (new) resolve the same setting;
`STORYFORGE_MCP_*`/`CRONUSFLOW_MCP_*` and
`STORYFORGE_VAULT_PASSPHRASE`/`CRONUSFLOW_VAULT_PASSPHRASE` follow the same
new-wins rule. The Python integration override catalog now defaults to
`%APPDATA%/CronusFlow/integrations` on Windows and
`~/.config/cronusflow/integrations` elsewhere, and still reads the legacy
`%APPDATA%/StoryForge/integrations` and `~/.config/storyforge/integrations`
paths as fallback. Existing files are not moved or deleted automatically.

The `/api/info` `product` wire value stays `StoryForge` during the transition.
Updated clients accept both `StoryForge` and `CronusFlow` values and show
CronusFlow in the UI. A future value change requires a coordinated API
compatibility decision or a versioned route.

### Retained identifiers

These identifiers are compatibility contracts, persisted data, wire values or
historical names. Do not rename them in a broad replacement or clear them
during upgrade:

- Schema and contract IDs: `storyforge.data-model/v1`, `storyforge.workflow/v1`,
  `storyforge.workflow/v2`, `storyforge.workflow-runtime/v1`,
  `storyforge.diagnostic/v1`, `storyforge.audit/v1`,
  `storyforge.report-definition/v1`, `storyforge.report-template/v1`,
  `storyforge.report-branding/v1`, `storyforge.report-input-snapshot/v1`,
  `storyforge.report-document-model/v1`, `storyforge.vocabulary-report/1`,
  `storyforge.live-provider-acceptance/1`, `storyforge.provenance-assets/v1`
  and `storyforge.legacy-brand-identifiers/v1`.
- Wire headers: `X-StoryForge-*` and `x-storyforge-*` headers, including
  event, signature, timestamp, delivery, operation, sent-marker, delegation
  and bridge-secret headers, plus `X-STORYFORGE-TRUNCATED`.
- URLs and URI schemes: `https://storyforge.local/problems/*`,
  `https://storyforge.local/schemas/audit-event-v1.schema.json` and MCP
  resource URIs under `storyforge://`.
- Database objects: `storyforge_schema` and its raw-store variants, joins and
  role-boundary functions, application-managed roles, and
  `__storyforge_platform__`.
- Formats and identities: backup formats `storyforge-host-backup`,
  `storyforge-full-instance-backup`, `storyforge-project` and
  `storyforge-project-artifacts`; vault/keychain formats
  `storyforge-secret-vault`, `storyforge-vault-key` and
  `storyforge-vault-transfer`; audit producer and trusted-scope identities
  `storyforge-host`, `storyforge-platform-host` and `storyforge-audit`;
  capability audience `storyforge-runtime`; fake media model IDs
  `storyforge-fake-image-v1`, `storyforge-fake-music-v1`,
  `storyforge-fake-sfx-v1`, `storyforge-fake-speech-v1` and
  `storyforge-fake-video-v1`.
- Database and file details: `storyforge_organization_owner`, SQL key
  constraint `PK_storyforge_schema`, the `.storyforge-schema.lock` file, the
  `storyforge` provider seed value in `data_regions`, the
  `storyforge.report-definition/v1-draft` schema family example, and calendar
  event UIDs ending in `@storyforge`.
- Persisted keys and install identifiers: `storyforge_native`,
  `storyforge.pinnedOrigin`, `storyforge.pinnedFingerprint`,
  `storyforge.calendar.overlaySources`,
  `storyforge.organization-onboarding.*`, `storivaraos`/`StorivaraOS` install
  roots, `STORIVARA_HOST`, native app ID `dev.storivara.os`, Android package
  `dev.storivara.capacitornative`, and the existing `storivara` allowlist in
  [legacy-brand-identifiers.json](design/legacy-brand-identifiers.json).
- `storyforge_reader` in the admin guide is only an example name for an
  operator-created read-only database role; the docs example now uses
  `cronusflow_reader`, but the application does not change or drop existing
external roles.

## Scope

This policy covers the contracts that integrators, operators and workflow
authors depend on:

- the host application API served under `/api` and the generated UI types;
- the Python inference HTTP wire contract served under `/v1` and the generated
  C# client;
- the workflow step contract between the C# host and the Python runtime;
- declarative workflow packages, data models and runtime requirements;
- declarative integration definitions;
- MCP tool behavior over stdio and the Network-mode `/mcp` endpoint;
- host, operations, runtime and audit storage, schema versions and backup formats;
- runtime configuration documents and the audit event contract.

Internal C# classes, Python modules, test fixtures and UI component structure
are not public contracts unless they appear in this table or in a published
contract document.

## Current contract versions

The versions below match the code on 2026-12-23. The compatibility tests check
this table against the source constants.

| Contract | Current version | Boundary and change rule | Source of truth |
|---|---|---|---|
| Host application API | `/api` v1; OpenAPI `info.version` `1.0.0` | Additive routes and response fields keep v1; clients must ignore unknown response fields. A breaking change adds `/api/v2`. | [`openapi.app.json`](../openapi.app.json), [`docs/design/architecture.md`](design/architecture.md#61-principles), generated UI types in `ui/src/api/generated/` |
| Inference wire contract | `1.0.0`; routes under `/v1` | Additive response fields keep the version; unknown request fields are rejected. A breaking schema change (removed or renamed field, narrower type, new required field, or a new value in a closed response enum) bumps `CONTRACT_VERSION` and adds a new route namespace. Deploy the server before a client that sends a new request field. | [`src/inference/contracts/version.py`](../src/inference/contracts/version.py), [`openapi.json`](../openapi.json), `InferenceContract.Version` in `dotnet/src/InferencePlatform.Contracts/InferenceServiceException.cs`, [`docs/inference-service.md`](inference-service.md#wire-contract-for-the-net-client) |
| Workflow step contract | `1.1.0` (host accepts a compatible `1.x` runtime) | Additive fields and new step types keep the contract; a breaking change bumps the minor contract version and updates both sides together. `/v1/health` publishes `details.workflow_step_contract_version`. A missing or mismatched version degrades readiness (`/api/health/ready` and `diagnostics`) and fails a run before it sends a step. Upgrade the host and runtime together. | [`src/inference/workflow/contracts.py`](../src/inference/workflow/contracts.py), `RuntimeHealthProbe.ExpectedStepContractVersion` in `dotnet/src/CronusFlow.App/Workflows/RuntimeHealthProbe.cs` |
| Workflow manifest schema | `storyforge.workflow/v1` and `storyforge.workflow/v2` | Schema v2 adds named workflow inputs and typed workflow outputs. New blank and starter builder drafts default to v2; builder copy and import preserve the source package schema. Schema v1 packages stay valid for listing, validation and runs that use step inputs as before. Any other schema string is rejected with a `package.invalid` diagnostic. A future breaking format adds a new schema version and keeps this loader able to read the previous supported versions. | `WorkflowPackageConstants.cs` in `dotnet/src/CronusFlow.Core/Workflows/`, `WorkflowPackageValidator.cs` in `dotnet/src/CronusFlow.Conductor/Workflows/`, [`docs/design/declarative-workflows.md`](design/declarative-workflows.md) |
| Package runtime requirement | `storyforge.workflow-runtime/v1` | The manifest `runtime.contract` must equal this value. A new compatibility boundary adds a new runtime contract value and loader support. | `WorkflowPackageConstants.RuntimeContract` |
| Data model schema | `storyforge.data-model/v1` | Model files with another schema are rejected. A breaking model format adds a new schema version and a migration path. | `WorkflowPackageConstants.DataModelSchema` |
| Integration definitions | `schemaVersion` `2` | The loader accepts integer schema 2 and rejects other values; a newer value reports that a newer build is needed. Breaking changes add a schema version and keep the previous loader path where possible. | [`src/inference/integrations/definition.py`](../src/inference/integrations/definition.py), [`docs/design/declarative-integrations.md`](design/declarative-integrations.md) |
| Audit event contract | `storyforge.audit/v1`, schema version `1` | Append-only event records; additive optional metadata keeps the contract. A breaking wire change adds a new contract or schema version. | `AuditContract.cs` in `dotnet/src/CronusFlow.App/Audit/`, [`docs/design/security-audit.md`](design/security-audit.md) |
| Runtime configuration document | `config_version` `7` | Older documents are migrated on read with safe defaults and a `configuration.migration-warning` occurrence where applicable. A breaking stored shape bumps `config_version` and adds a read migration; provider secrets stay out of the SQLite document. | [`src/inference/configuration/runtime.py`](../src/inference/configuration/runtime.py), [`docs/inference-service.md`](inference-service.md#configuration) |
| Runtime database (`inference.db`) | SQLite `user_version` `3` | Fresh initialization creates the current schema and records `PRAGMA user_version`. Startup validates an existing database and fails closed when the version or required tables, columns or indexes are older, newer, partial or otherwise incompatible; it never alters an existing schema. Back up before an upgrade. | [`src/inference/storage/database.py`](../src/inference/storage/database.py) |
| Operations database (`operations.db`) | Schema version `1` in `storyforge_schema` | The EF implementation lives in `CronusFlow.Operations.Data` (`OperationsDbContext`) with EF-free contracts in `CronusFlow.Operations`. Fresh initialization creates the complete schema from the current EF Core model and provider extensions, including tables, keys, checks, indexes, triggers and `storyforge_schema`. Repeated initialization validates and preserves data; an existing pre-production database with an older/newer version or incompatible shape fails closed without mutation. Host startup/reset and full-instance backup/restore validate integrity, version metadata and schema objects; old archives without `operations.db` restore an empty current schema. Organization removal and owner reset purge all operations rows; idempotency records older than 24 hours are pruned; Operations, records and definitions have no automatic age-based deletion. To roll back across an incompatible schema change, stop the host, restore the pre-change backup with the older build, then point `current` at that build. | `OperationsDbContext.cs` and `OperationsStore.cs` in `dotnet/src/CronusFlow.Operations.Data/`, contracts in `dotnet/src/CronusFlow.Operations/` |
| Platform calendar database (`calendar.db`) | Schema version `1` in `storyforge_schema` | The EF implementation lives in `CronusFlow.Calendar.Data` (`CalendarDbContext`) with EF-free contracts in `CronusFlow.Calendar`. Fresh initialization creates the complete schema from the current model and provider extensions; repeated initialization validates and preserves data, while older/newer versions or incompatible schema shapes fail closed without mutation. Host startup/reset and full-instance backup/restore validate `calendar.db` integrity, version metadata and schema objects; old archives without `calendar.db` restore an empty current schema. Cancelled events, revoked feeds, resolved conflicts, sync mapping tombstones and terminal outbox history purge after the named 30-day retention windows in `CalendarRetention`; one-sided mapping tombstones stay while their binding exists. Organization removal and owner reset purge calendar rows. | `CalendarDbContext.cs` and `CalendarStore.cs` in `dotnet/src/CronusFlow.Calendar.Data/`, contracts in `dotnet/src/CronusFlow.Calendar/` |
| Platform email database (`email.db`) | Schema version `1` in `storyforge_schema` | The EF implementation lives in `CronusFlow.Email.Data` (`EmailDbContext`) with EF-free contracts in `CronusFlow.Email`. Fresh initialization creates the complete schema from the current model and provider extensions; repeated initialization validates and preserves data, while older/newer versions or incompatible schema shapes fail closed without mutation. Host startup/reset and full-instance backup/restore validate `email.db` integrity, version metadata and schema objects; restore disables restored connections and clears verification, and old archives without `email.db` restore an empty current schema. Organization removal and owner reset purge email rows and vault secrets. | `EmailDbContext.cs` and `EmailStore.cs` in `dotnet/src/CronusFlow.Email.Data/`, contracts in `dotnet/src/CronusFlow.Email/` |
| Platform reporting database (`reporting.db`) | Schema version `1` in `storyforge_schema` | The EF implementation lives in `CronusFlow.Reporting.Data` (`ReportingDbContext`) with EF-free contracts in `CronusFlow.Reporting`. Fresh initialization creates the complete schema from the current model and provider extensions; repeated initialization validates and preserves data, while older/newer versions or incompatible schema shapes fail closed without mutation. Host startup, CLI cleanup, reset and full-instance backup/restore validate integrity, version metadata and schema objects; old archives without `reporting.db` restore an empty current schema. Immutable published definitions/templates, job leases, snapshots, triggers, retention and organization purge keep their existing behavior. | `ReportingDbContext.cs` and `ReportingStore.cs` in `dotnet/src/CronusFlow.Reporting.Data/`, contracts in `dotnet/src/CronusFlow.Reporting/` |
| Platform webhooks database (`webhooks.db`) | Schema version `1` in `storyforge_schema` | The EF implementation lives in `CronusFlow.Webhooks.Data` (`WebhooksDbContext`) with EF-free contracts in `CronusFlow.Webhooks`. Fresh initialization creates the complete schema from the current model and provider extensions; repeated initialization validates and preserves data, while older/newer versions or incompatible schema shapes fail closed without mutation. Organization removal and owner reset purge all webhook rows; idempotency records are pruned after 24 hours. Event, delivery, exception, receipt and terminal trigger history follows `CRONUSFLOW_WEBHOOK_RETENTION_DAYS` (default 30, range 1-365, invalid values use 30); pending work, open exceptions, open receipts and endpoints still referenced by history are retained. | `WebhooksDbContext.cs` and `WebhookStore.cs` in `dotnet/src/CronusFlow.Webhooks.Data/`, contracts in `dotnet/src/CronusFlow.Webhooks/` |
| Host databases (`runs.db`, `app.db`, security and audit stores) | Current schema initialized idempotently | Raw SQLite stores create their current tables and indexes when absent and validate required columns and constraints when present. They never run `ALTER TABLE` or rebuild tables at runtime; an older or partial pre-production schema fails closed. Back up `<data>` before an upgrade and do not run two host versions on the same data directory. | [`docs/design/architecture.md`](design/architecture.md), [`docs/install-and-upgrade.md`](install-and-upgrade.md#data-and-ports) |
| Organization registry database (`organization.db`) | Schema version `1` in `storyforge_schema` | The EF implementation lives in `CronusFlow.Organization.Data` (`OrganizationDbContext`) with EF-free contracts in `CronusFlow.Organization`. Fresh initialization creates the current `organizations`, `organization_sync_outbox`, structure, governance, template and relationship schema with checks, foreign keys, indexes and triggers from the current model; repeated initialization validates and preserves data, while older/newer versions or incompatible schema shapes fail closed. Relationships are separate from the `parent_organization_id` hierarchy and grant no access. Host startup copies every security-store organization row with the same `organization_id` and keeps the registry in sync through the outbox for profile, status and rollback events; ownership, status, lifecycle and permissions remain security-owned. Concurrent profile edits resolve by newer `updated_at` so a stale pending edit cannot revert a newer rename; status changes always follow the security store. | `OrganizationDbContext.cs` and `OrganizationModuleDatabase.cs` in `dotnet/src/CronusFlow.Organization.Data/`, contracts in `dotnet/src/CronusFlow.Organization/` |
| EF Core module databases (`databases.db`, `webhooks.db`, `operations.db`, `calendar.db`, `email.db`, `reporting.db`, `organization.db`, `workforce.db`) | Schema version `1` in `storyforge_schema` | Each module owns its model and context in its `.Data` project. `CronusFlow.Data` maps `storyforge_schema` and provides model-based initialization: an empty database is created transactionally from the EF Core model plus provider schema extensions, and an existing database is validated by version, provider, tables, columns, keys, checks, foreign keys, indexes and triggers without mutation. There are no EF Core migration files, `__EFMigrationsHistory` or `schema_migrations` tables. Incompatible or newer/older pre-production schemas fail closed. Full-instance backup/restore validates version metadata, schema objects and integrity; old archives missing a module database restore an empty current schema. To roll back across an incompatible change, restore the pre-change backup with the older build. | [`docs/design/cronusflow-data-ef-core.md`](design/cronusflow-data-ef-core.md), [`dotnet/README.md`](../dotnet/README.md#layout) |
| Host backup format | `storyforge-host-backup` version `1` | `manifest.json` records the format and version. Host restore is manual: check the manifest and use a matching host version; there is no restore validator command. | `HostBackupService.cs` in `dotnet/src/CronusFlow.App/Web/Settings/` |
| Project backup format | `storyforge-project` version `1` | Project restore refuses an unknown format version. A new backup layout increments the format version and keeps restore support for version 1 where practical. | `ProjectBackup.cs` in `dotnet/src/CronusFlow.Conductor/Projects/`, [`dotnet/README.md`](../dotnet/README.md#project-storage-backup-and-restore) |
| MCP gateway | Optional stdio gateway and Network-mode Streamable HTTP `/mcp` | Existing tool names, arguments and result shapes stay compatible within a contract line; new tools and optional fields are additive. Removing or renaming a tool, or adding a required argument, follows the deprecation process below and documents the replacement. Host RBAC, scopes and audit stay authoritative. | [`docs/design/mcp-server.md`](design/mcp-server.md), [`docs/install-and-upgrade.md`](install-and-upgrade.md#optional-mcp-gateway) |

## API v1 freeze decision point

The host `/api` surface is **not frozen** at the date of this policy. It
follows [`docs/design/architecture.md`](design/architecture.md#61-principles):
v1 is not frozen until the first external client.

For this policy, the **first external client** is a client outside the
repository host and UI that calls `/api` against a release, such as an
integration script, a generated client used by another application or a
partner application.

- Until that client exists, a breaking change to `/api` may land in a release,
  but the same change must update `openapi.app.json`, regenerate the UI types,
  update the affected documentation and record the migration action in the
  changelog.
- When the owner accepts the first external client, the owner records the
  freeze date, the client and the supported version in this document and in the
  architecture document.
- From that freeze date, `/api` is frozen at v1. Breaking changes add
  `/api/v2` and keep `/api` v1 available for the deprecation window. Additive
  fields and routes can still land in v1.

## Adding, deprecating and removing contracts

- **Additive changes** do not bump a version: a new optional request field, a
  new response field that clients ignore when unknown, a new route, a new step
  type or capability identifier, or a new additive database column or table.
  Document them in the changelog and, where applicable, in the OpenAPI
  documents.
- **Breaking changes** do bump the affected contract version or add the next
  versioned surface. Examples are removing or renaming a field or route, making
  a request field required, narrowing a type, changing a response enum value in
  a way an existing client cannot parse, or changing an existing package
  manifest rule.
- **Deprecation notice.** A deprecation is recorded in
  [CHANGELOG.md](../CHANGELOG.md) under `Deprecated`, with the replacement and
  the planned removal release. The affected documentation marks the old
  behavior and the replacement. Where the contract has metadata for it (for
  example an OpenAPI operation with `deprecated: true`), set it in the same
  change.
- **Minimum notice.** A non-security deprecation stays usable for at least 90
  days and one subsequent release that contains the replacement, whichever is
  longer. A security fix can shorten the window when keeping the old behavior
  is unsafe; the changelog and documentation record the reason.
- **Support window.** The current release and the immediately previous minor
  release line receive compatibility and security fixes. Older versions must
  upgrade to a supported version first. Contract versions listed above stay
  supported by the current build; a deprecated contract version follows the
  notice rule before removal. There is no promise of indefinite support.

## Package schema migration path

The loader and validator accept `storyforge.workflow/v1` and
`storyforge.workflow/v2`.

- **v1 packages** keep their current manifest shape and step inputs. They load,
  validate and run as before; `workflows/example-story` is the shipped v1
  reference.
- **v2 packages** can declare named run inputs and typed workflow outputs. New
  blank and starter builder drafts default to `storyforge.workflow/v2` and
  publish v2 packages; builder copy and import preserve the source package
  schema, so a copied or imported v1 package needs its schema field changed
  before it can publish as v2. `workflows/statement-of-work`,
  `workflows/freelancer-onboarding-kit`, `workflows/evaluate-retry-example`
  and `workflows/workflow-idea-research` use v2.
- **Migration path.** To upgrade a v1 package to v2, copy or import it in the
  workflow builder, change the draft schema field from `storyforge.workflow/v1`
  to `storyforge.workflow/v2`, add inputs and outputs where needed, validate
  the draft, check the diagnostics and publish a new version. Copy and import
  preserve the source package schema; new blank and starter drafts default to
  schema v2. Package ids and versions are preserved unless the author changes
  them. Existing runs keep their package snapshots and do not change.
- **Unsupported schemas.** The loader and validator report a clear
  `package.invalid` diagnostic for any other schema string (for example
  `storyforge.workflow/v9`); a newer package that needs a newer schema version
  must be opened with a build that supports it. Existing validator tests cover
  this path.
- **Archived packages.** `short-drama-episode` and `short-drama-production` are
  archived under `archive/workflows/` and are not in the default distribution.
  Their identities, versions and schema are preserved. See the
  [story-production scope decision](design/story-production-scope.md).

## Storage, schema initialization and rollback

- There is no automatic database upgrade path. Module EF Core databases use
  model-based schema initialization: an empty database is created from the
  current model and provider extensions, an initialized current database is
  validated and preserved, and an incompatible or different-version
  pre-production schema fails closed without mutation. Raw SQLite stores create
  their current schema on an empty database and validate existing tables and
  columns before any schema change; older shapes fail closed instead of adding
  columns or rebuilding tables. Back up the data directory before an upgrade,
  as described in [Install, upgrade and roll back](install-and-upgrade.md).
- The installer keeps user data under `<root>/data`; switching `current` to a
  new version does not rewrite the data directory. A fresh empty database can
  be initialized by a newer build, and a newer or incompatible schema can fail
  closed on an older build; restore the pre-upgrade backup to roll back.
- Organization hierarchy support (#1210) stores nullable
  `organizations.parent_organization_id` and the `organizations_parent` index
  in the current `app.db` schema; existing organizations stay roots. Older
  pre-production `app.db` files without the column fail closed; there is no
  automatic `ALTER TABLE` at startup. Full-instance backup format version 1 is
  unchanged; restore validates saved parent links independently of module
  organization references and accepts older archives without the column as flat
  roots. Rolling back to an older build ignores the column and loses hierarchy
  behavior; restore a pre-upgrade backup if the hierarchy state must also be
  rolled back.
- When a release changes a schema, its changelog entry names the affected
  database and the backup or restore step. To roll back across a schema change,
  stop the host, restore the pre-upgrade backup with the older version, and
  then point `current` at the older version.
- Host backups include `runs.db`, `app.db`, `operations.db`,
  `host-settings.json`, projects, organization packages and builder drafts.
  They exclude `inference.db`, the runtime vault and its key, `audit.db` and
  runtime audit token files. Back up the runtime state, vault and audit trail
  separately as described in [Install, upgrade and roll back](install-and-upgrade.md)
  and [Platform security audit service](design/security-audit.md). Encrypted full-instance backups also cover `reporting.db`, `calendar.db`, `email.db`,
  `webhooks.db`, `databases.db`, `organization.db`, `rate-limits.db`, certificates, logs and the vault; restore
  validates calendar, email, reporting and webhook organization references against the restored
  `app.db`, and validates organization hierarchy parent links even when no module
  rows reference an organization. Organization removal and `--reset-owner` purge calendar, email, reporting and webhook data; `--reset-owner` also clears the organization registry.
- Project restore refuses an unknown `storyforge-project` format version. Host
  backups write `manifest.json` with format `storyforge-host-backup` version
  `1`; host restore is manual: check the manifest and use a matching host
  version. Neither path silently drops or converts data from a newer version.

## Release notes and changelog process

[CHANGELOG.md](../CHANGELOG.md) is the single release-notes record for the
repository. It uses these sections:

- `Added` for new features, routes, tools or documents;
- `Changed` for behavior or contract changes;
- `Deprecated` for contracts or behaviors scheduled for removal, with
  replacement and planned removal;
- `Removed` for removed behavior;
- `Fixed` for defect fixes;
- `Security` for security fixes and advisories, without exploit details before
  a fix is available.

Process:

1. Every pull request that changes user-visible behavior, a contract version,
   package validation, configuration shape, a database migration, a backup
   format or a deprecation adds an entry under `## Unreleased` in the same pull
   request. Changes with no user-visible effect do not need an entry.
2. A breaking change or migration names the affected contract, the old and new
   versions, and the action a user or integrator must take.
3. At release time, move `Unreleased` entries under a version and date heading
   in the changelog. Leave a new empty `Unreleased` section in place.
4. The release checklist in the [operator guide](operator-guide.md#upgrade-and-rollback)
   and the [maintainer handover package](handover.md#release-ownership-checklist)
   links the changelog step. Do not publish release evidence without the
   matching changelog entry.

The changelog starts with this policy; earlier work stays recorded in Git
history and released changelog entries. Current documentation is listed in
[docs/README.md](README.md).

## Compatibility checklist and tests

Before a pull request lands, check the affected rows for this list:

- [ ] Code constants, `openapi.json` / `openapi.app.json`, generated C# client
  and generated UI types agree. The `OpenAPI drift`, `C# client` and `UI` CI
  jobs fail on drift.
- [ ] Contract values in this document and the affected docs match the code.
  `tests/unit/test_docs_and_compatibility.py` checks the current values.
- [ ] Existing version-mismatch and unsupported-schema tests still pass:
  `tests/unit/test_contracts.py`, `tests/unit/test_integrations.py`,
  `dotnet/tests/CronusFlow.Tests/WorkflowPackageLoaderTests.cs` and
  `dotnet/tests/CronusFlow.Tests/SystemHealthProbeTests.cs`.
- [ ] A new or changed package schema rule has a validator test for the
  accepted and rejected paths.
- [ ] A database migration has a backup note in the changelog and an upgrade
  path in the operator guide when operator action is needed.
- [ ] A deprecation or breaking change has a `Deprecated` or `Changed` changelog
  entry and updated documentation.
- [ ] Relative documentation links pass `python scripts/check_docs_links.py`
  (run by the Ruff CI job and the Python tests).

## Review

Review this policy when a release changes a contract version, when an external
client triggers the v1 freeze, or when a migration changes the rollback path.
Record the review date and decision in [CHANGELOG.md](../CHANGELOG.md).
