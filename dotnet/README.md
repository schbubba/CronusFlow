# CronusFlow .NET application

`CronusFlow.App` is the console host and composition root for CronusFlow. It
discovers, validates and runs declarative workflow packages, and it serves the
application API for projects, organizations, structure, workforce, governance,
operations, reporting, calendar, email, webhooks and read-only database
connections. Local mode is loopback-only
and acts as the local owner; Network mode adds TLS, owner login, local users and
paired devices. The Python inference service does model calls, media generation
and workflow step handlers.

## Layout

```text
dotnet/
    CronusFlow.sln
    src/
        InferencePlatform.Client/          # transport, SSE, DI
        InferencePlatform.Client.Generated/ # Kiota output; never edited by hand
        InferencePlatform.Contracts/       # provider-neutral contracts
        CronusFlow.Data/                   # shared EF Core foundation, scope guards, schema initializer
        CronusFlow.Data.PostgreSql/        # optional PostgreSQL EF Core provider (not in the default host)
        CronusFlow.Conductor/              # package discovery, validation, run order
        CronusFlow.Core/                   # workflow contracts, artifact graph, diff
        CronusFlow.Operations/             # operations, rules, resources, integrations and EF-free contracts
        CronusFlow.Operations.Data/        # EF Core persistence, model-based schema and repositories for operations.db
        CronusFlow.Reporting/              # report definitions, jobs, snapshots, renderers and EF-free contracts
        CronusFlow.Reporting.Data/         # EF Core persistence, model-based schema and repositories for reporting.db
        CronusFlow.Calendar/               # calendars, events, recurrence, feeds, sync and EF-free contracts
        CronusFlow.Calendar.Data/          # EF Core persistence, model-based schema and repositories for calendar.db
        CronusFlow.Email/                  # email drafts, approvals, sends, inbound metadata and EF-free contracts
        CronusFlow.Email.Data/             # EF Core persistence, model-based schema and repositories for email.db
        CronusFlow.Webhooks/               # subscriptions, deliveries, inbound endpoints, triggers and contracts
        CronusFlow.Webhooks.Data/          # EF Core persistence, model-based schema and repositories for webhooks.db
        CronusFlow.Databases/              # read-only database metadata, SQLite execution and contracts
        CronusFlow.Databases.Data/         # EF Core persistence, model-based schema and repositories for databases.db
        CronusFlow.Databases.Data.PostgreSql/ # optional PostgreSQL schema extensions and validation for databases.db
        CronusFlow.Organization/           # organization registry, units, governance, templates and EF-free contracts
        CronusFlow.Organization.Data/      # EF Core persistence, model-based schema and repositories for organization.db
        CronusFlow.Workforce/              # human workforce, AI agents, jobs, positions, assignments and EF-free contracts
        CronusFlow.Workforce.Data/         # EF Core persistence, model-based schema and repositories for workforce.db
        CronusFlow.Platform/               # hosted control plane contracts, accounts, operators and lifecycle
        CronusFlow.Platform.Data/          # EF Core persistence and repositories for platform.db
        CronusFlow.Identity/               # hosted OIDC, sessions, membership, tenant, authorization, credentials and support
        CronusFlow.RawStore.SqlServer/     # Phase 1 raw-store SQL Server provider/schema foundation (not in default host)
        CronusFlow.Organization.Data.SqlServer/ # optional SQL Server EF provider path (not in default host)
        CronusFlow.App/                    # console host, CLI and application API
    tests/
        InferencePlatform.Client.Tests/          # mock HTTP + SSE, no network
        InferencePlatform.Client.ContractTests/  # checked-in OpenAPI contract
        InferencePlatform.Client.LiveTests/      # opt-in live engine tests
        InferencePlatform.Client.StubServerTests/# stub server behaviour
        CronusFlow.Tests/                        # host, package, module and run tests
```

Dependency direction:

```text
CronusFlow.App -> CronusFlow.Conductor -> CronusFlow.Core
CronusFlow.App -> CronusFlow.Operations  -> CronusFlow.Core
CronusFlow.App -> CronusFlow.Operations.Data -> CronusFlow.Operations, CronusFlow.Data
CronusFlow.App -> CronusFlow.Reporting   -> CronusFlow.Core
CronusFlow.App -> CronusFlow.Reporting.Data -> CronusFlow.Reporting, CronusFlow.Data
CronusFlow.App -> CronusFlow.Calendar    -> CronusFlow.Core
CronusFlow.App -> CronusFlow.Calendar.Data -> CronusFlow.Calendar, CronusFlow.Data
CronusFlow.App -> CronusFlow.Email       -> CronusFlow.Core
CronusFlow.App -> CronusFlow.Email.Data -> CronusFlow.Email, CronusFlow.Data
CronusFlow.App -> CronusFlow.Webhooks    -> CronusFlow.Core
CronusFlow.App -> CronusFlow.Webhooks.Data -> CronusFlow.Webhooks, CronusFlow.Data
CronusFlow.App -> CronusFlow.Databases   -> CronusFlow.Core
CronusFlow.App -> CronusFlow.Databases.Data -> CronusFlow.Databases, CronusFlow.Data
CronusFlow.App -> CronusFlow.Organization
CronusFlow.App -> CronusFlow.Organization.Data -> CronusFlow.Organization, CronusFlow.Data
CronusFlow.App -> CronusFlow.Workforce
CronusFlow.App -> CronusFlow.Workforce.Data -> CronusFlow.Workforce, CronusFlow.Data
CronusFlow.App -> CronusFlow.Platform.Data -> CronusFlow.Platform, CronusFlow.Data
CronusFlow.App -> CronusFlow.Identity -> CronusFlow.Platform
CronusFlow.App -> CronusFlow.Data
CronusFlow.App -> InferencePlatform.Client -> InferencePlatform.Contracts
```

`CronusFlow.Core` does not reference `CronusFlow.Conductor`, `CronusFlow.App` or
any domain module. The domain modules own their contracts and rules; module
`.Data` projects own EF Core contexts, mappings, repositories and model-based
schema configuration; the host is the composition root and wires the stores and
schema initializer. Domain modules do not reference EF Core or `CronusFlow.Data`.
A test enforces this direction, query-filter/raw-SQL bypass allowlists and
representative type ownership. Shared persistence options, fail-closed
organization/project scope guards and the schema initializer live in
`CronusFlow.Data`; SQLite module databases initialize through
`CronusFlowSchemaCoordinator` on host startup and reset. `databases.db`, `webhooks.db`, `operations.db`, `calendar.db`,
`email.db`, `reporting.db`, `organization.db` and `workforce.db` use
module-owned EF Core persistence with model-based initialization and schema
validation, fresh installs and full backup/restore validation. There are no EF
Core migration files, `__EFMigrationsHistory` or `schema_migrations` tables.
An empty database is created from the current model; repeat initialization
validates and preserves data, and incompatible or newer/older pre-production
schemas fail closed without mutation.
See [CronusFlow.Data and EF Core adoption](../docs/design/cronusflow-data-ef-core.md).

## Commands

```text
CronusFlow.App workflow types
CronusFlow.App workflow list [--workflows <dir>]
CronusFlow.App workflow validate [--workflows <dir>]
CronusFlow.App workflow run --id <id> --version <v> --inputs <json>
    --project <projectId> [--workflows <dir>] [--provider <id>] [--model <id>]
    [--out <dir>] [--data <dir>]
CronusFlow.App workflow runs [--data <dir>] [--limit <n>]
CronusFlow.App workflow approve <runId> <stepId> --decision <approved|rejected|changes_requested>
    [--note <text>] [--actor <name>] [--data <dir>]
CronusFlow.App workflow cancel <runId> [--data <dir>]
CronusFlow.App workflow artifacts <runId> [--data <dir>]
CronusFlow.App workflow batch --inputs <json> --project <projectId>
    [--workflows <dir>] [--provider <id>] [--model <id>]
    [--out <dir>] [--data <dir>]
CronusFlow.App project backup <projectId> --to <archive> [--data <dir>]
CronusFlow.App project restore <archive> [--data <dir>] [--force]
CronusFlow.App diagnostics [--data <dir>] [--workflows <dir>] [--json]
CronusFlow.App diagnostics --errors [filters] [--json]
CronusFlow.App audit verify [--data <dir>] [--json]
CronusFlow.App verify organization [--data <dir>] [--json]
CronusFlow.App workforce bridge [--data <dir>] [--organization <id>]
    [--user <id>]... [--agent <id>]... [--apply | --revert <runId>]
    [--actor <id>] [--json]
CronusFlow.App platform <bootstrap|status|account|job|lifecycle|ownership|audit> [options] --data <hosted-dir> [--json]
CronusFlow.App audit backup --to <file> [--data <dir>] [--json]
CronusFlow.App audit restore <file> [--data <dir>] [--force] [--json]
CronusFlow.App audit purge --before <timestamp> [--data <dir>] [--json]
CronusFlow.App backup create --data <dir> [--output <dir>] [--passphrase-file <path>] [--json]
CronusFlow.App backup list --data <dir> [--json]
CronusFlow.App backup status --data <dir> [--json]
CronusFlow.App backup restore <archive> --data <dir> [--passphrase-file <path>] [--json]
CronusFlow.App reporting cleanup-snapshots --data <dir> [--json]
CronusFlow.App update check [--artifact <file>] [--json]
CronusFlow.App web [--workflows <dir>] [--data <dir>] [--ui <dir>]
    [--mode local|network] [--host <addr>] [--port <n>]
    [--cert <pfx>] [--cert-password-file <path>] [--create-cert]
    [--reset-owner] [--google-calendar] [--google-calendar-two-way]
    [--google-calendar-client-id <id>]
    [--google-calendar-redirect-uri <uri>]
```

`web` reads non-secret Google Calendar settings from the
`CronusFlow:GoogleCalendar` configuration section and accepts the calendar flags
above as overrides. The feature is off by default; `--google-calendar-two-way`
requires enablement, and an enabled feature validates its client id, redirect
URI and HTTPS endpoints before serving. The OAuth client secret is read only
from `CRONUSFLOW_GOOGLE_CALENDAR_CLIENT_SECRET`, never from configuration files.

Email providers and inbound polling are off by default. Configure local hosts
with `CronusFlow:Email:LocalHosts`, trusted sender-authentication relays with
`CronusFlow:Email:TrustedRelayAuthServIds`, and Gmail/Microsoft Graph with
`CronusFlow:Email:Google` or `CronusFlow:Email:Microsoft`. Client secrets come
from the documented environment variables, not configuration files. See the
[email workflow guide](../docs/email-workflow.md).

The `platform` command operates only on a separate hosted data directory. The
hosted startup guard refuses a directory that contains self-hosted `app.db`,
`runs.db` or a shared `org_local` data area, and creates only `platform.db`. See
the [SaaS control-plane runbook](../docs/saas-control-plane-runbook.md) and
[Phase 1 control-plane evidence](../docs/reports/saas-phase1-control-plane-evidence-2027-01-01.md).

`workflow types` prints the supported step types and capabilities with their
versions. `workflow list` prints each valid package identity, version and
directory. `workflow validate` also prints every diagnostic and exits 3 when any
package is invalid or no package is found.

`workflow run` reads a JSON object of named inputs, creates a run in
`<data>/runs.db`, executes the steps in dependency order and writes each step
output plus `run.json` when `--out` is set. Every new run needs `--project`: an
active project id from the Projects page of the web UI. An unknown or archived
project id is refused and creates no run. A run also stores the SHA-256 content
hash of the package directory it started from, so a later package edit does not
change what an old run reports it used. A run that reaches an approval step
pauses and exits 0; approve it with `workflow approve`. The run stores its
`--out` folder, so `workflow approve` and `workflow cancel` rewrite `run.json`
there with the final status, even without the flag.

`workflow batch` also needs `--project`, and files every run under that project.
It reads `{ "runs": [{ "id", "version", "inputs" }] }` and queues one run per
entry. Entries may name different packages. It runs them one at a time and stops
at each approval. A failed run does not stop the batch; it writes
`<out>/batch.json` with each run id, workflow, status and error, and exits 4 when
one failed.

The web host resumes queued or interrupted runs when it starts and then once a
minute. Each run holds a lease in `runs.db` while it executes, so a second host
cannot run the same run. The owner renews the 5-minute lease once a minute and
before each step. A host that loses the lease stops before the next step.

`workflow approve --decision changes_requested --note "<reason>"` asks for
changes when the step has a `reviseStep` configuration. The run marks the named
step and its dependents `superseded`, runs them again, and pauses at the same
approval for a new decision.

`diagnostics` prints versions, paths, package state, recent runs and the
inference health check. It exits 0 when the service is down, so it runs before
the host starts. `diagnostics --errors` queries stored error and warning
occurrences. For a packaged install, see
[Install and upgrade](../docs/install-and-upgrade.md).

`audit` operates on the separate security audit database (`<data>/audit.db`).
`verify` checks the hash chain and retention anchor, `backup` copies and verifies
a standalone audit backup, `restore` verifies a backup before replacing the live
database, and `purge --before <UTC time>` deletes the oldest prefix through the
controlled retention path. `backup` creates and restores the passphrase-encrypted
full-instance archive (`.sfbackup`), lists archives and reports scheduled backup
status. The passphrase comes only from `CRONUSFLOW_BACKUP_PASSPHRASE` or an
owner-only file. `reporting cleanup-snapshots` expires generated-report input
snapshot bytes past retention without removing history or documents. `workforce
bridge` previews, applies or reverts the bridge from security users and agents
into `workforce.db`; `--apply` creates missing records, `--revert <runId>`
reverses a recorded bridge run, and the bridge never changes security state.
`update check` verifies signed release metadata and never installs an update.

## Project storage, backup and restore

One run stores a copy of its package, named by the package content hash:

```text
<data>/
    runs.db
    projects/<projectId>/
        artifacts/<hash>.json
        artifacts/manifest.json
        packages/<packageHash>/             # the package a run started from
```

A second run with the same package hash reuses one snapshot. The stored run
keeps the snapshot path, so a later edit to the live package does not change an
old run. Content links resolve only below `<data>` and never return an absolute
host path.

Project backup writes one zip with the project rows in `runs.db`, the project
directory and `format.json` (`storyforge-project`, version 1). Restore creates
the current schema on a clean data directory and refuses an existing project id
unless `--force` is set. A project backup is not encrypted, holds one project,
does not resume runs, and excludes host credentials, `app.db`, `audit.db`,
operations/reporting/calendar/email/webhook/database/organization/workforce
stores and runtime state.

The host uses separate SQLite stores under `<data>`:

- `app.db`: users, organizations and their optional hierarchy links, roles,
  invitations, service identities, organization agents, sessions, pairing
  codes, API tokens, preferences, connections and project grants.
- `runs.db`: projects, dated source records, runs, steps, events, artifacts,
  artifact versions and lineage, approvals and batches.
- `operations.db`: operations, records, work items, decisions, rules, resources,
  reservations and integrations.
- `reporting.db`: report definitions, templates, jobs, trigger provenance,
  snapshots and audit outbox.
- `calendar.db`: calendars, events, occurrence exceptions, reminders, feeds,
  connections, bindings, mappings and sync outbox.
- `email.db`: email connections, drafts, versions, approvals, send outbox,
  exceptions and inbound metadata.
- `webhooks.db`: subscriptions, deliveries, inbound endpoints, receipts and
  trigger jobs.
- `databases.db`: read-only database connection metadata and saved queries.
- `organization.db`: organization registry, units, governance records and
  templates.
- `workforce.db`: human members, AI agents, jobs, positions, assignments and
  reporting lines.
- `audit.db`: append-only hash-chained security audit log.
- `rate-limits.db`: persistent login and pairing rate-limit counters.

Partial Settings host backups include `runs.db`, `app.db`, `operations.db`,
host settings, project files, organization workflow packages and builder drafts.
They exclude `reporting.db`, `calendar.db`, `email.db`, `webhooks.db`,
`databases.db`, `organization.db`, `workforce.db`, `audit.db`, `rate-limits.db`,
`auth.log` and the runtime audit token files. Encrypted full-instance backups
include the host stores and `audit.db`, with passphrase recovery; see
[Full-instance backup and restore](../docs/install-and-upgrade.md#full-instance-backup-and-restore).
Project backups never include operations, email, webhook, database,
organization or workforce data. Use the `audit` commands for a separate verified
audit backup. The Python runtime
vault holds provider and connection secrets; partial host backups exclude
`inference.db`, the vault and connection credentials.

## Domain modules and stores

- **Operations:** `CronusFlow.Operations` owns the EF-free contracts and rules
  for `operations.db` (operations, records, commitments, work items, decisions,
  business events, rules, report-generation rules, resources, reservations and
  integration outbox). `CronusFlow.Operations.Data` owns `OperationsDbContext`,
  explicit mappings for the 49 entity tables plus `storyforge_schema` (50 tables total),
  the current EF Core model schema definition, area repositories and the compatibility facade.
  The raw SQLite writer is retired.
- **Reporting:** `CronusFlow.Reporting` owns EF-free contracts for `reporting.db`
  (report definitions and immutable templates, allowlisted
  project/operations/database data providers, preview, durable generation jobs,
  trigger history, snapshots, lineage, audit outbox, XLSX/DOCX/PDF renderers and
  isolated PDF rendering). `CronusFlow.Reporting.Data` owns `ReportingDbContext`,
  the current EF Core model schema definition, repositories, transaction runner and compatibility facade; the raw SQLite writer is retired.
- **Calendar:** `CronusFlow.Calendar` owns EF-free contracts and rules for
  `calendar.db` (calendars, events, recurrence exceptions, participants,
  reminders, feeds, connections, sync bindings, mappings, conflicts and
  outbox). `CronusFlow.Calendar.Data` owns `CalendarDbContext`, the current EF Core model
  schema definition, repositories, transaction runner and compatibility facade; the
  raw SQLite writer is retired. Operational overlays are read-only projections
  from operations, project milestones/targets, approval deadlines and report
  schedules; Google sync is optional and disabled by default.
- **Email:** `CronusFlow.Email` owns EF-free contracts and rules for `email.db`
  (connections, drafts, immutable versions, mandatory human approvals, send
  outbox, exceptions and inbound bindings/cursors/receipts/triggers).
  `CronusFlow.Email.Data` owns `EmailDbContext`, the current EF Core model schema definition,
  repositories, transaction runner and compatibility facade; the raw SQLite
  writer is retired. Credentials stay in the managed runtime vault.
- **Webhooks:** `CronusFlow.Webhooks` owns the EF-free contracts and rules for
  `webhooks.db`; `CronusFlow.Webhooks.Data` owns its EF Core context, mappings,
  current model schema definition history, repositories and compatibility facade. The store
  covers outbound subscriptions, signed deliveries, retries, exceptions,
  inbound endpoints, receipt dedupe and workflow trigger jobs. Secrets stay in
  the vault.
- **Read-only databases:** `CronusFlow.Databases` owns `databases.db` for
  organization-scoped connection and saved-query metadata. The SQLite adapter
  runs bounded read-only queries for human test previews, the host-mediated
  `database.query` workflow step and pinned reporting providers. Optional
  PostgreSQL (Npgsql 10.0.4 + PgSqlParser 2.1.0) and SQL Server
  (Microsoft.Data.SqlClient 7.1.2 + ScriptDom 180.154.0) adapters provide the
  same contract over operator-approved pinned destinations with mandatory TLS
  certificate validation, read-only sessions/roles and parser-backed SQL
  policy; views are rejected at execution by catalog checks. Network adapters
  fail closed until an approved target and vault password are configured. There
  is no generic SQL route or `/databases` UI. The SQL Server Windows native
  SNI runtime 7.1.2 is Microsoft proprietary software covered by a narrow
  owner-approved exception in `docs/supply-chain/licence-exceptions.json`;
  embedded libpg_query notices are in `docs/third-party-notices.md`.
- **Organization:** `CronusFlow.Organization` owns EF-free contracts and rules
  for `organization.db`: the organization registry record, editable profile,
  statuses, kinds and validation limits; internal organization units with
  effective-dated history and separate-organization relationships; governance
  responsibilities, approval authorities, organizational roles and assignments;
  and organization templates, versions, adoption and update proposals.
  `CronusFlow.Organization.Data` owns `OrganizationDbContext`, the forward-only
  current model schema definition, `OrganizationRepository`, schema validation and host
  registration. The `organizations` table stores display/legal profile, kind,
  status, timezone, default locale, timestamps and a concurrency row version;
  organization scope filters apply and trusted host scopes cover restore,
  recovery and purge.
  `organization_sync_outbox` carries profile, status and rollback events between
  the security store and the registry. Security writes queue notifications and
  dispatch outbox work asynchronously on the host loop; processed rows prune
  after seven days in bounded batches. Host startup backfills missing rows,
  preserves a newer registry profile when a pending profile item cannot be
  dispatched, and logs drift; `CronusFlow.App verify organization` reports
  drift and pending sync items with attempts and last-error details with a
  non-zero exit code. Full-instance backups include `organization.db`; owner
  reset purges all rows and outbox entries. An optional SQL Server EF Core
  provider path lives in `CronusFlow.Organization.Data.SqlServer` (not
  referenced by the default host) and is documented in
  [Organization SQL Server EF provider path](../docs/design/organization-sqlserver-provider.md).
- **Workforce:** `CronusFlow.Workforce` owns EF-free contracts and rules for
  `workforce.db`: human members, engagements and contact points; AI agent
  definitions, workforce agents, capabilities, service bindings, lifecycle
  events and assignments; job definitions, versions and duties; positions,
  responsibilities, reporting relationships, assignments and member reporting
  lines; and bridge runs and records. `CronusFlow.Workforce.Data` owns
  `WorkforceDbContext`, the current model schema definition, repositories, transaction
  scope, schema validation and host registration. Workforce records reference
  organization units and security identities by logical ID; application
  permissions remain in `app.db` and `RbacCatalog`, and organizational roles,
  positions or agent records never grant CronusFlow permissions. Full-instance
  backups include `workforce.db`, partial host backups exclude it, and owner
  reset purges workforce rows.
- **Platform control plane:** `CronusFlow.Platform` owns contracts and rules
  for accounts, members, roles, organization links, ownership transfers,
  provisioning jobs, lifecycle transitions, support/export/deletion contracts
  and platform audit. `CronusFlow.Platform.Data` owns `platform.db`,
  repositories and the separate hosted data-directory guard. Hosted traffic,
  billing and pooled routes remain disabled. See the
  [SaaS control-plane runbook](../docs/saas-control-plane-runbook.md).
- **Hosted identity:** `CronusFlow.Identity` owns hosted OIDC customer and
  operator trust paths, hosted sessions, MFA policy, membership and invitations,
  tenant resolution, hosted authorization, credentials, support sessions, audit
  and rate limits. The Network-mode host composes `/api/auth/hosted/*` routes
  only when `CronusFlow:HostedIdentity:Enabled` is true; hosted cookies and
  `hosted-sessions.db` are separate from self-hosted auth and data. Pending OIDC
  transactions, invitations, hosted credentials and support sessions remain
  process-local stores and need shared adapters before multi-host deployment.
  See the [Phase 2 acceptance evidence](../docs/reports/saas-phase2-acceptance-evidence-2027-01-02.md).
- **Raw-store SQL Server foundation:** `CronusFlow.RawStore.SqlServer` holds the
  Phase 1 typed schema catalogue/provider foundation and lifecycle contracts; it
  is not referenced by the default SQLite host. Managed RDS proof and pooled
  enablement remain deferred to roadmap Phase 9.
- **Security audit:** `audit.db` is an isolated hash-chained store with a scoped
  `/v1` API, backup/restore/purge CLI and mandatory fail-closed mutation audit.

See the root [README](../README.md) and [documentation index](../docs/README.md)
for route-level behavior and operator procedures.

## Running a package

```bash
dotnet run --project dotnet/src/CronusFlow.App -- workflow run \
  --id statement-of-work --version 1.0.0 \
  --workflows workflows \
  --inputs workflows/statement-of-work/examples/intake.json \
  --project <projectId> --out out --data data
```

`inputs.json` is an object with one value per required package input.
`--provider` and `--model` select the inference target; without them the service
chooses. Five packages ship under `workflows/`; the archived short-drama packages
under `archive/workflows/` are excluded from default distributions and require
`--workflows archive/workflows`.

The package owns its prompts. Each step sets `system`, `template` and `format`
in `config`. The runtime fills `{{name}}` placeholders from the step
configuration and then from the step inputs, and writes the result under the
output name the step declares.

## Network mode

`--mode network --create-cert` makes a local CA and a certificate for the bind
address under `data/certs`. The first start in local mode prints a one-time
`setup token:` line. When its output is redirected to a log, the host writes the
token to `data/setup-token` instead, with owner-only permissions, and removes it
after setup. `POST /api/auth/setup` creates the owner over loopback.
The owner then signs in and pairs devices from **Settings**. The QR code carries
the certificate fingerprint. The trust boundary and the setup steps are in
[Network security mode](../docs/security-network-mode.md).

Local mode is loopback-only and acts as the local owner without a visitor login;
it still applies organization and project roles. Network mode adds TLS, owner
login, local users, sessions, CSRF checks, general `/api` rate limits, persistent
login and pairing limits, paired devices, API tokens, OAuth 2.1/PKCE and the
Streamable HTTP `/mcp` endpoint. Every request resolves one human, service
identity or agent and enforces role permissions plus credential scopes.
Organization-owned service identities and agents have restricted scopes;
approvals remain human-only.

Hosted authentication is disabled by default and does not replace self-hosted
Network-mode authentication. When `CronusFlow:HostedIdentity:Enabled` is true
in Network mode, the host composes `/api/auth/hosted/*` routes with separate
hosted cookies and session database; self-hosted setup, login, pairing and
local RBAC stay unchanged. Hosted traffic, billing and pooled routes remain
disabled.

`--reset-owner` removes login credentials, additional users, organizations,
roles, service identities, agents, connections, sessions, devices, tokens,
pairings and domain-store data for removed organizations, while keeping project
records, runs, artifacts, the local owner record and preferences. It also
removes database and email connection vault entries; provider credentials,
webhook and calendar secrets, user connection secrets and the separate audit
service are not changed. Removing an organization purges its
organization-scoped project dated records, operations, calendar, email, webhook
and database connection rows, plus email, webhook and database connection vault
entries. Calendar OAuth vault entries are not removed; the organization registry
keeps the removed organization record. `--reset-owner` also purges all
`organization.db` and `workforce.db` rows, including registry, structure,
governance, template and workforce records.

## Application API

`CronusFlow.App web --workflows <dir> [--ui <dir>]` serves the application API.
The checked-in [OpenAPI contract](../openapi.app.json) is authoritative and has
485 path keys (482 under `/api/`, 651 methods). In Network mode every `/api`
route needs a session or token except the public health, info, OpenAPI, auth
setup/login and `/pair` routes, plus hosted config/login/callback routes when
hosted identity is enabled; see
[Network security mode](../docs/security-network-mode.md).

| Route group | Main purpose |
| --- | --- |
| `/api/workflows`, `/api/workflow-contracts`, `/api/workflow-builder` | Visible package catalog, validation, step catalog, starter templates and organization workflow-builder drafts/versions/publish. |
| `/api/projects`, `/api/runs`, `/api/artifacts`, `/api/batches`, `/api/revisions`, `/api/exports` | Organization-scoped projects, deliverables/targets, date-only checkpoints, uploads, durable runs/events/approvals, artifacts/review/QA, batches, revisions and exports. |
| `/api/organizations`, `/api/templates`, `/api/invitations`, `/api/auth`, `/api/agents`, `/api/connections`, `/api/user`, `/api/settings` | Organizations and their parent/child hierarchy, structure units and relationships, workforce members/agents/jobs/positions/assignments, governance authorities, organization templates, members, roles, invitations, auth/sessions/pairing, agents, connections, preferences, installation settings and backups. |
| `/api/operations` | Business operations, records, commitments, work items, decisions, rules/failures, report rules, resources, reservations, integrations, exports and summaries. |
| `/api/organizations/{organizationId}/reporting`, `/api/projects/{projectId}/reporting` | Report definitions/templates, preview, generations, trigger history, downloads and project report views. |
| `/api/calendar`, `/calendar/feeds/{token}.ics` | Calendars/events, attendee/view routes, sharing, sync, overlays, authenticated `.ics` export and tokenized subscription feeds. |
| `/api/email` | Connections, drafts, approvals, sends, exceptions and inbound bindings/receipts/quarantine/triggers. |
| `/api/webhooks` | Outbound subscriptions, delivery history/retry, inbound endpoints, receipts and inbound trigger history. |
| `/api/organizations/{organizationId}/databases` | Read-only database connections, saved queries/versions, verify/schema/test preview and publication/archive. |
| `/api/audit`, `/api/diagnostics`, `/api/health`, `/api/info` | Security audit queries/export/integrity/purge, diagnostics/error occurrences, readiness and host info. |
| `/api/auth/hosted/*` (conditional) | When hosted identity is enabled in Network mode: config, customer/operator login/callback/logout, invitations, tenant resolution, credentials, support consent and support sessions. Disabled by default; handlers enforce their own hosted session, CSRF and authorization checks. |
| `/openapi.app.json`, `/pair`, `/mcp`, `/oauth/*`, `.well-known/oauth-*` | Contract document, device pairing page, MCP endpoint and OAuth discovery/authorization/token routes. |

The API merges installation packages with the active organization's packages
and does not return absolute package directories. Run start checks declared
service operations against project connection grants or installation defaults;
a missing grant, unavailable connection or missing secret refuses the run before
queueing. User connection credentials are write-only: the host forwards values
in memory to the runtime vault and never stores, logs or returns them.

Security-relevant actions write to the separate hash-chained `audit.db` and its
scoped API. Ordinary `admin` does not imply audit access in Network mode; the
owner session and local mode have all scopes.

## Configuration

`appsettings.json` holds host configuration. Environment variables override it.
The inference section is `CronusFlow:Inference`:

| Key | Default | Rule |
| --- | --- | --- |
| `BaseAddress` | `http://127.0.0.1:8080` | Absolute `http` or `https` address of the Python runtime. Plain `http` is accepted only for a loopback host. |
| `BearerToken` | unset | Sent as `Authorization: Bearer` for steps, upload staging, readiness and diagnostics. Rejected at startup if it contains whitespace or control characters. |
| `AdminBearerToken` | unset | Optional separate token for proxied runtime admin routes (settings, connections, verification). Unset falls back to `BearerToken`. |
| `RequestTimeout` | `00:10:00` | Positive or infinite. Non-streaming call bound and the `web` step timeout. |
| `StreamIdleTimeout` | `00:05:00` | Positive or infinite. Longest wait for the next stream event. |
| `MaxResponseBodyBytes` | `67108864` | Positive response body cap in bytes. |

Local loopback:

```bash
CRONUSFLOW__INFERENCE__BASEADDRESS=http://127.0.0.1:8099
```

Remote runtime over HTTPS:

```bash
CRONUSFLOW__INFERENCE__BASEADDRESS=https://runtime.example:8443
CRONUSFLOW__INFERENCE__BEARERTOKEN=<inference key>
CRONUSFLOW__INFERENCE__ADMINBEARERTOKEN=<runtime admin key>
```

The host does not create or store runtime keys. Use a runtime key with `read`
and `inference` scopes for `BearerToken` and an `admin`-scoped key for
`AdminBearerToken` where separate keys are configured. Other host sections
include `CronusFlow:RateLimiting`, `CronusFlow:Audit`, `CronusFlow:GoogleCalendar`,
`CronusFlow:Email` and `CronusFlow:HostedIdentity`.

`CronusFlow:HostedIdentity` is disabled by default. When `Enabled` is true, the
host must run in Network mode and validate both OIDC provider configurations
before startup. The section has `DataDirectory` (default `hosted-data`),
`SessionDatabasePath` (default `hosted-sessions.db`), `Customer` and `Operator`
OIDC provider objects (`Authority`, `Issuer`, `ClientId`, `Audience`,
`RedirectUri`, `AllowedCallbackOrigins`, `Scopes`) and `Protection` rate/lockout
settings. The customer and operator trust paths must use separate authorities,
issuers and audiences. See the [Phase 2 acceptance evidence](../docs/reports/saas-phase2-acceptance-evidence-2027-01-02.md).

See the [operator guide](../docs/operator-guide.md) and
[deployment guide](../docs/deployment-guide.md) for configuration and secrets.

`AppSetup.BindInferenceOptions` validates the inference settings at startup, so a
bad address or token stops the host with exit code 3 instead of failing on the
first step. The endpoint and tokens are not stored in `data/host-settings.json`
and cannot be changed from the Settings page. The host reads configuration from
its own directory, not the working directory, so a package directory cannot
redirect the inference endpoint.

Keep runtime keys out of committed files, logs and diagnostics. For deployment
topologies, remote runtime setup, TLS trust and threat model, see
[Deployment topologies](../docs/design/deployment-topologies.md).

## Tests

```bash
dotnet test dotnet/CronusFlow.sln
```

The offline suite covers package discovery and validation, the run engine and
store, approvals, recovery, the workflow CLI, the application API, organization
RBAC, structure, governance and templates, workforce, operations, reporting,
calendar, email, webhooks, read-only databases, diagnostics, audit, backup and
the inference client. It uses no network and no model.
The mock harness serves without authentication and has no API-key store.

EF Core persistence tests use the real-file helpers in
`PersistenceTestSupport.cs` (`SqliteTestDatabase`, `PersistenceTestSupport`,
`DatabasesModuleHandle` and `TempDirectory`); `:memory:` is not used for
provider tests. Each module `.Data` adds contract tests covering aggregate
writes, read models/paging, scoping denial, transaction commit/rollback,
concurrency conflicts, cancellation and EF/contract leakage. Mark CPU-heavy
EF/SQL test classes with `[Collection("EfCorePersistenceSequential")]` so they
stay out of parallel collections and timing-sensitive calendar tests remain
stable. The optional PostgreSQL seam is `[PostgresFact]`; it skips cleanly
unless `CRONUSFLOW_TEST_POSTGRES` and `CRONUSFLOW_TEST_POSTGRES_DATABASE` are
set, and default CI makes no PostgreSQL claim.

### Optional PostgreSQL EF Core provider

SQLite remains the default and only host-wired provider. The optional provider
lives in `CronusFlow.Data.PostgreSql` and
`CronusFlow.Databases.Data.PostgreSql`, which reference the Npgsql EF Core 8
provider package; neither project is referenced by `CronusFlow.App` or default
`CronusFlow.Data`. A host that selects PostgreSQL supplies
`CronusFlowPostgreSqlOptions` from host-owned configuration and calls
`CronusFlowDbContextOptions.Apply` with `CronusFlowPostgreSqlProvider`. Module
contracts never expose provider types or connection strings.

The reference module provides PostgreSQL schema extensions in
`CronusFlow.Databases.Data.PostgreSql` for CHECK constraints, partial
case-insensitive indexes, triggers/functions and `storyforge_schema`.
`CronusFlowPostgreSqlSchemaRunner` uses an advisory lock for concurrent starts
on one database, initializes an empty database from the current model, validates
an existing schema version and objects without mutation, and does not use
SQLite file backups, file startup locks or restore integrity checks. Timestamps stay explicit UTC ISO text for parity with SQLite.
The default SQLite host and full-instance backup/restore behavior do not change.

PostgreSQL roles should be split: the runtime role gets only the DML/read
privileges the host needs, while a separate migration role owns DDL. Use TLS
(`CRONUSFLOW_TEST_POSTGRES_TLS=require` for the opt-in tests) with a server
certificate trusted by the host OS for non-local servers. Provide
`CRONUSFLOW_TEST_POSTGRES_HOST`, `_PORT` (default 5432), `_DATABASE`,
`_USERNAME`, `_PASSWORD`, and optionally `_TLS`. Opt-in tests create and drop an
isolated schema per test; default CI skips them when the variables are absent.

Verification status (2026-12-30): no local PostgreSQL server was supplied in
this environment, so the opt-in PostgreSQL provider tests were skipped and are
not claimed as passed. The shared test graph also resolves Npgsql 10.0.4 from
the read-only adapter alongside `Npgsql.EntityFrameworkCore.PostgreSQL` 8.0.11;
live opt-in tests must verify that combination before any production claim.
This is provider evidence only: no hosted, multi-host, RLS, backup/restore or
SaaS readiness is claimed, and SQL Server has no provider package or project.

PostgreSQL and SQL Server adapter checks are opt-in local integration tests and
skip unless their environment variables are set. They use operator-supplied
servers with a TLS certificate trusted by the host and a read-only login with
`SELECT` on the configured relation; the checks reject a wrong password and a
wrong TLS server name, verify, discover bounded schema, execute one bounded
query and one bound-parameter query, and verify that a raw write attempt
(`DELETE ... WHERE 1 = 0`) is rejected by the read-only session/role. Use the
`CRONUSFLOW_TEST_POSTGRES_` prefix with `_HOST`, `_DATABASE`, `_USERNAME`,
`_PASSWORD` and optional `_PORT` (default 5432), `_TLS_SERVER_NAME`,
`_ALLOWED_SCHEMA` (default `public`), `_ALLOWED_RELATION` (default
`<schema>.items`); use `CRONUSFLOW_TEST_SQLSERVER_` with default port 1433 and
schema `dbo`. Run them with:

```bash
dotnet test dotnet/tests/CronusFlow.Tests/CronusFlow.Tests.csproj \
  --configuration Release --filter "FullyQualifiedName~DatabasesNetworkIntegration"
```

These checks passed locally on 2026-12-28 against PostgreSQL 16.16 and SQL Server
2022 containers using a trusted localhost certificate. Skipped checks are not
adapter verification. Live external PostgreSQL/SQL Server acceptance is external
evidence and is not claimed by this suite.

CI runs the offline suites with `coverlet.collector` and checks production
coverage under `dotnet/src` against the repository
[coverage baseline](../docs/quality/coverage.md). The coverage command writes
raw Cobertura and TRX files under `coverage/raw/dotnet`; `coverage/` is ignored
by git.

## Package format

The package format, step-type contracts, prompt templates and validation rules
are documented in
[`docs/design/declarative-workflows.md`](../docs/design/declarative-workflows.md).
The platform supports 20 built-in step types (21 versioned definitions,
because `text.review` has 1.0.0 and 1.1.0), including `report.generate@1.0.0`
and `database.query@1.0.0`; run `workflow types` for the authoritative catalog.
