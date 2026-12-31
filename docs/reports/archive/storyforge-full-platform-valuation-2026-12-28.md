# StoryForge full-platform valuation assessment — December 2026 (revision 6)

> **Archived:** moved to `docs/reports/archive/` on 2026-12-31. This is a historical record, not current instructions or current figures; see the [docs index](../../../README.md) for current reports. For current figures, see [revision 7](../storyforge-full-platform-valuation-2026-12-31.md); any "current" wording in this file refers to its own snapshot date.

**Assessment date:** 28 December 2026 (revision 6; first baseline 21 December 2026)

**Assessment type:** Full-platform valuation update covering platform webhooks, the email workflow and Gmail/Microsoft providers, read-only SQLite database connectivity, dated source records, scheduled/triggered report generation, refreshed repository metrics and the 17-check CI workflow.

**Repository baseline:** `main` at commit `a4cc29b1` (28 December 2026). Source and test metrics come from that tree before this report was added. Test counts come from the successful CI push run `52273399160` on the same commit.

**Currency:** US dollars (USD), unless stated otherwise.

**Revision note:** Revision 6 updates the December 2026 valuation for six new modules and capability sets: generic platform webhooks (#1142–#1145), scheduled and workflow-triggered report generation (#1146–#1149), dated source records and calendar overlays (#1150–#1153), email connections/drafts/approval/send and local SMTP/IMAP (#1154–#1156), Gmail and Microsoft Graph providers plus inbound email ingestion (#1157–#1159), and read-only database connections, SQLite execution, the `database.query` workflow step and database reporting providers (#1160, #1161, #1164, #1165). PostgreSQL (#1162) and SQL Server (#1163) remain unimplemented pending an approved client/parser dependency and licence/SBOM decision.

External market, transaction, competitor pricing and local-first adoption research was last refreshed on 26 December 2026 for revision 5. No new external market research was performed for this two-day update; the external evidence is carried forward unchanged from [revision 5](storyforge-full-platform-valuation-2026-12-26.md); see §13.1 below for the pointer to its full source list. Replacement cost and asset value rise because repository engineering scope grew materially. Commercial scenarios remain speculative: there are still no customers, revenue, retention or independent commercial validation.

Earlier snapshots remain [revision 1](storyforge-baseline-valuation-2026-12-revision-1.md), [revision 2](storyforge-baseline-valuation-2026-12-revision-2.md), [revision 3](storyforge-baseline-valuation-2026-12.md), [revision 4](storyforge-full-platform-valuation-2026-12-25.md), [revision 5](storyforge-full-platform-valuation-2026-12-26.md) and the [valuation improvement roadmap](storyforge-valuation-improvement-roadmap-2026-12.md).

**Scope and status:** This is a research and documentation report. It does not change application code, database schemas, configuration or behavior, and it does not create issues or milestones. It is not a formal appraisal, fairness opinion or investment recommendation. All projections are uncertain.

> **Scope decisions retained from 23 December 2026:** The owner retained StoryForge and cleaned user-visible legacy naming; compatibility paths remain. `short-drama-episode` and `short-drama-production` are archived under `archive/workflows/` and excluded from default distributions. Core 1.0 remains the workflow builder, organizations, general workflows, operations, document reporting and the platform calendar, now extended by platform webhooks, email workflow and read-only database connectivity. The ten external-dependent backlog issues were closed as backlog relocation on 25 December 2026; closure is **not** a completion claim for live providers, production signing, physical devices, clean-environment acceptance, penetration testing or legal review.

**Evidence labels used in this report:**

- **Verified:** The capability exists in the repository and passes automated tests or CI gates observed on the matching tree.
- **Partially verified:** The code and tests exist, but at least one important production path is not exercised by automated tests or observed in CI.
- **Prototype or incomplete:** A narrow implementation exists, but it is not complete for production use.
- **Designed only:** A design document exists, but the capability is not built.
- **Planned:** Future or backlog work with no implementation.

## 1. Executive summary

StoryForge remains a substantial, process-heavy, local-first software platform and is still not a commercial business. The cost to reproduce the software is real and has increased substantially with the webhook, email, database, report-trigger and dated-overlay work merged on 27–28 December. Demonstrated market value is still effectively zero because there are no customers, revenue or validated pricing.

### 1.1 Four headline numbers

| Measure | Estimate | Basis and confidence |
| --- | --- | --- |
| **Replacement cost** (independent professional team, loaded labor) | Optimistic **$1.6M–$2.2M** (central **$1.9M**); Realistic **$2.9M–$3.8M** (central **$3.3M**); Conservative **$5.3M–$7.5M** (central **$6.6M**) | Bottom-up subsystem estimate, 114 to 246 productive person-months. Excludes hardware, provider usage, legal work, certification audits, signing credentials and sales. **Medium confidence.** |
| **Traditional development timeline** | **19 months** (about 6.7 FTE), **25 months** (about 7.4 FTE), or **34 months** (about 8.6 FTE), with ranges of about 17–21, 22–28 and 30–38 months | Staffed effort with onboarding, coordination and stabilization. **Medium confidence.** |
| **Software asset value** (pre-revenue IP and technology) | **$0.6M–$1.9M**; central estimate about **$1.1M–$1.2M** | Risk-adjusted cost and market evidence. About 18%–57% of realistic replacement cost. Strategic and team-inclusive upside is conditional on a buyer fit. **Low-to-medium confidence.** |
| **Potential commercial enterprise value** | Today as a revenue business: **effectively $0** (no customers or revenue). Scenario A technology sale: **$0.6M–$1.9M** (central $1.1M–$1.2M). Scenario B early product: **$0.65M–$2.1M** (central about $1.2M). Scenario C established platform: **$18M–$55M**, central **$25M–$40M** | Scenario B assumes $0.16M–$0.45M ARR. Scenario C assumes $5M–$10M ARR with strong retention. Scenario C is a speculative projection, not a forecast. **Low confidence for projections.** |

### 1.2 Key findings

- **The platform is broad and now spans ten host SQLite stores.** Handwritten production code is about 322,000 lines across C# (225,511 lines in 697 files), Python (34,383 lines in 128 files) and TypeScript/TSX (62,488 lines in 345 files, excluding the generated API schema), plus about 196,800 lines of test code, 16,825 lines of generated C# client (206 files), 40,533 lines of generated UI schema, 3,291 CSS lines, 43 YAML files for five default workflow packages (plus 41 archived package YAML files), 21 integration definitions, 101 Markdown files under `docs/` before this report (47,247 lines) and 34 design documents (25,517 lines).
- **Platform webhooks are implemented and locally verified.** `StoryForge.Webhooks` owns `webhooks.db` with an organization-scoped outbound subscription catalogue, public-HTTPS destination validation and DNS pinning, HMAC-signed deliveries with bounded retries and status-code-only history, vault-only secrets, host-owned inbound endpoints with timestamp/replay checks and receipt dedupe, and typed workflow-start triggers. The Webhooks UI covers subscriptions, secrets, deliveries, retries, inbound history and trigger history. **Live delivery to a real public HTTPS receiver is not recorded.**
- **The email workflow and three provider paths are implemented and locally verified.** `StoryForge.Email` owns `email.db` for connections, immutable draft versions, mandatory different-human approval, audited send outbox, unknown-outcome exceptions, local SMTP/IMAP, optional Gmail and Microsoft Graph OAuth with vault-only tokens, and inbound polling/bindings/quarantine/triggers. Sender authentication fails closed unless the topmost `Received` and first `Authentication-Results` authserv-id match operator-trusted relays and align with the From domain; Gmail send-only OAuth requires a valid mailbox address for MIME From. **Live Gmail, Microsoft Graph, SMTP/IMAP and trusted-relay DNS acceptance are not recorded.**
- **Read-only database connectivity is implemented for SQLite.** `StoryForge.Databases` owns `databases.db` for organization-scoped metadata, saved queries and immutable versions. The SQLite adapter verifies and discovers bounded allowlisted schema, runs human-only test previews and enforces read-only execution plus relation/function allowlists through a mandatory authorizer. The `database.query@1.0.0` workflow step and pinned saved-query reporting providers use the same host execution service. There is no generic SQL route or `/databases` UI. **PostgreSQL (#1162) and SQL Server (#1163) remain unimplemented pending an approved dependency and licence/SBOM decision.**
- **Report triggers and dated calendar overlays landed.** Reporting now supports on-demand, Operations time-schedule, Operations business-event and workflow `report.generate` generation with durable trigger provenance, idempotency, recorded human authority, attempts and retention; external delivery is still absent. Projects, approval gates and report schedules own dated source records, and the calendar reads them as opt-in read-only overlays with deep links. The platform calendar remains locally verified; live Google OAuth/sync and real feed-subscriber import remain unverified.
- **The application API grew to 364 OpenAPI path keys.** `openapi.app.json` has 361 `/api/` path keys and 489 methods, including 25 calendar-related, 37 reporting, 27 email, 16 webhook and 12 database-related paths. The Python runtime contract has 38 paths and 44 methods. The built-in workflow catalogue has 20 step types, including `report.generate` and `database.query`.
- **Automated verification remains strong with 17 CI checks.** All 17 checks passed on `a4cc29b1` in CI run `52273399160`: 1,562 Python tests passed on Ubuntu (8 skipped), 1,559 on Windows (11 skipped), 1,415 .NET tests, 579 UI tests in 88 files and 25 browser E2E tests. Counting the shared Python suite once gives **3,556 primary tests plus 25 browser E2E tests**, up from 3,294 plus 22 in revision 5. The checked-in nightly maintainability baseline still contains 24 suppressions.
- **External acceptance is still incomplete.** No live provider/media acceptance run, independent penetration test, production code-signing certificate/trusted metadata, physical mobile device verification, full clean-environment walkthrough, second-reviewer handover review or owner/legal licence confirmation exists. New external gaps include live email OAuth/SMTP/IMAP and inbound acceptance, trusted-relay DNS evidence, live public-HTTPS webhook delivery and live Google Calendar sync/subscriber import.
- **The history is not a human-effort baseline.** The repository records 600 commits from 5 to 28 December 2026. Earlier commits carry AI-assistant attribution. The compressed history shows rapid assisted development, not a traditional team timeline.
- **External research still confirms large adjacent markets and a wide transaction range.** The evidence carried forward from revision 5 shows workflow automation market estimates of roughly $14.96B–$34.05B in 2026, M&A evidence spanning roughly 0.9x–19x revenue/ARR across specific deals, small software deal medians near 2.6x revenue, public SaaS at a 4.1x EV/TTM revenue median in 3Q26, and competitor pricing around $9–$20 per user/month for work management and $12–$50 per month for hosted automation entry tiers. It shows active demand and pricing anchors, not a proven market for StoryForge.
- **Replacement cost is still not asset value.** A buyer can build a narrower alternative, license a competitor or wait. Without customers, recurring revenue, cleared brand/legal rights and independent security evidence, the asset range stays far below replacement cost.
- **The strongest commercial wedge is now broader.** Private, auditable, local-first workflow, operations, document, calendar, email, webhook and controlled database work is a coherent niche. The added modules increase surface area and integration expectations; they do not remove the need for live acceptance, support, security review and customers.

### 1.3 Confidence at a glance

| Topic | Confidence | Why |
| --- | --- | --- |
| Repository metrics, test counts, CI gates | **High** | Counted from tracked files and observed in CI run `52273399160` on `a4cc29b1`. |
| Existing capability status | **High to medium** | Checked against code, documentation, reports and tests; live provider, email, calendar OAuth/sync, webhook receiver, physical-device and production-signing paths are not exercised. |
| Replacement cost and timeline | **Medium** | Bottom-up estimate with explicit ranges; productivity and scope assumptions can move results by 25%–40%. |
| Software asset value | **Low to medium** | No revenue and few direct comparable sales; value depends on buyer fit. |
| Commercial scenarios B and C | **Low** | Speculative customer, pricing and retention assumptions. |
| External market and transaction research | **Medium** | Reputable secondary research and reported deal terms from 26 December 2026; definitions vary and private-company multiples are incomplete. |

## 2. Current platform capability inventory

### 2.1 Repository baseline metrics

Metrics are for source tree `a4cc29b1` (28 December 2026), before this report and the README refresh were added. Line counts include blank lines and comments. Test counts come from CI run `52273399160`.

| Metric | Value | Notes |
| --- | --- | --- |
| Repository history | 600 commits, 5–28 December 2026 | Rapid, AI-assisted build history. |
| Handwritten C# production code | 225,511 lines in 697 `.cs` files | App 119,822/366; Operations 35,586/95; Conductor 18,840/50; Reporting 14,091/54; Calendar 8,984/34; Core 6,802/53; Email 6,803/12; Webhooks 6,311/11; Databases 5,268/7; Client 1,924/7; Contracts 1,080/8. Excludes 16,825 generated client lines in 206 files. |
| C# test code | 124,822 lines in 195 `.cs` files | Five test projects; CI runs four offline suites with 1,415 passing tests (1,333 StoryForge, 69 client, 6 stub, 7 contract). |
| Python production code | 34,383 lines in 128 `.py` files | FastAPI inference, providers, media, MCP, storage, security and secret helpers. |
| Python test and helper code | 37,660 lines in `tests/` (103 `.py` files); 14,424 lines in `scripts/` | 11,026 Python, 1,532 shell and 1,851 PowerShell script lines plus other script files. |
| UI production code | 62,488 lines in 345 TS/TSX files | Excludes test files and generated schema; includes calendar, reporting, email, webhooks and operations screens. Plus 3,291 CSS lines and 40,533 lines in the generated API schema. |
| UI test code | 34,295 lines in 88 test files; 4,273 lines in 15 browser E2E spec/support files (11 spec files) | Vitest and Testing Library; 579 UI tests in 88 files; 25 Playwright browser E2E tests. |
| Platform webhooks subsystem | `StoryForge.Webhooks` 6,311 C# lines in 11 files; host `Web/Webhooks` 6,147 lines in 17 files; 16 webhook-related app API paths | Separate `webhooks.db`; outbound signed deliveries, inbound HMAC receiver, trigger jobs and Webhooks UI. |
| Email workflow subsystem | `StoryForge.Email` 6,803 C# lines in 12 files; host `Web/Email` 12,466 lines in 23 files; 27 email app API paths | Separate `email.db` migration 3; local SMTP/IMAP, Gmail, Microsoft Graph, inbound ingestion, quarantine and triggers; Email page. |
| Read-only database subsystem | `StoryForge.Databases` 5,268 C# lines in 7 files; host `Web/Databases` 5,356 lines in 13 files; 12 database-related app API paths | Separate `databases.db`; SQLite adapter and authorizer, saved queries, workflow step and reporting provider; no `/databases` UI. |
| Platform calendar subsystem | `StoryForge.Calendar` 8,984 C# lines in 34 files; host `Web/Calendar` 14,767 lines in 44 files; 25 calendar-related app API paths | `calendar.db` migrations 1–3, feeds, optional Google sync, dated overlays and Calendar UI. |
| Document reporting subsystem | `StoryForge.Reporting` 14,091 C# lines in 54 files; host `Web/Reporting` 9,026 lines in 28 files; 37 reporting-related app API paths | `reporting.db` migrations 1–5, including trigger provenance and cleanup; XLSX/DOCX/PDF renderers, isolated PDF worker and Reporting UI. |
| Workflow packages and YAML | 5 default packages; 43 YAML files; 2,044 lines. Plus 2 archived story packages: 41 YAML files; 1,886 lines. | Default packages are `evaluate-retry-example`, `example-story`, `freelancer-onboarding-kit`, `statement-of-work` and `workflow-idea-research`. |
| Integration definitions | 21 YAML definitions, 990 lines | 11 inference providers and 10 media providers, including deterministic fakes. |
| Application API | 364 path keys in `openapi.app.json` (361 `/api/` paths, 489 methods) | Checked-in contract; drift gate in CI. Includes 25 calendar, 37 reporting, 27 email, 16 webhook and 12 database-related paths. |
| Runtime API | 38 path keys, 44 methods in `openapi.json` | Python inference/media wire contract with drift gate, including calendar and integration admin secret routes. |
| MCP tools | 23 tools | 11 workflow/project/run/artifact tools, 9 operations read tools and 3 confirmed operations writes; plus resources and one prompt. |
| Design documents | 34 files under `docs/design/`, 25,517 lines | Includes implemented designs, reporting, calendar, webhook, report-trigger, dated-source, email and read-only database designs and unbuilt target designs. |
| Documentation | 101 Markdown files under `docs/` before this report, 47,247 lines; 27 report files, 11,230 lines before this report | Total Markdown before this report: 131 files, 51,890 lines. READMEs were refreshed alongside this report. |
| Automated tests passed in CI | **3,556** primary tests plus **25** browser E2E | Python Ubuntu 1,562 passed/8 skipped; Windows 1,559 passed/11 skipped (same suite not double-counted); .NET 1,415; UI 579 in 88 files. CI run `52273399160` on `a4cc29b1`. |
| CI checks | **17** | Python tests (Ubuntu/Windows), Ruff, dependency audit, OpenAPI drift, C# client, UI, Browser E2E, package build, package smoke (2 OS), full backup acceptance (2 OS), upgrade/rollback (Linux), release signing smoke (2 OS), SBOM and licence inventory. |

### 2.2 Current architecture and boundaries

The current code is a three-layer, local-first application. It is not a cloud multi-tenant service. One host owns one data directory. Runs execute one at a time from a durable SQLite store. The Python runtime has no project state. Domain modules own separate SQLite stores; the host composes them, serves the API and owns cross-store actions through explicit host services.

```text
Clients
  Desktop browser, Capacitor shell, CLI, API clients, webhook receivers and senders,
  calendar feed subscribers, MCP clients
        |  HTTP/HTTPS + SSE; MCP over stdio or /mcp; public tokenized .ics feed
        v
StoryForge.App (.NET 8 host, composition root)
  Web API (/api) + static UI + auth/TLS + SSE
  StoryForge.Core       workflow, project, artifact contracts
  StoryForge.Conductor  package discovery, validation, run lifecycle
  StoryForge.Operations operations kernel, rules, resources, integrations
  StoryForge.Reporting  report definitions/templates, data providers,
                        snapshots, durable jobs, triggers, XLSX/DOCX/PDF renderers
  StoryForge.Calendar   calendars, events, recurrence, iCalendar, feeds, sync models
  StoryForge.Email      connections, drafts, approvals, sends, inbound metadata
  StoryForge.Webhooks   subscriptions, signed deliveries, inbound endpoints, triggers
  StoryForge.Databases  read-only connection/query metadata, SQLite adapter, gates
  InferencePlatform.Client -> Python runtime (HTTP/HTTPS)
  Security audit service (in-process; loopback or authenticated remote listener)
  Diagnostics, settings, backups, CLI (workflow, project, audit, reporting, web)
        |
        +--> data/runs.db        projects, runs, steps, artifacts, approvals, batches, QA
        +--> data/app.db         users, orgs, roles, agents, tokens, connections, grants
        +--> data/audit.db       append-only hash-chained security audit log
        +--> data/operations.db  operations, work items, rules, resources, integrations
        +--> data/reporting.db   report definitions, templates, jobs, triggers, snapshots
        +--> data/calendar.db    calendars, events, feeds, sync bindings and outbox
        +--> data/email.db       email connections, drafts, approvals, sends, inbound
        +--> data/webhooks.db    subscriptions, deliveries, endpoints, receipts, triggers
        +--> data/databases.db   read-only connection metadata and saved queries
        +--> data/rate-limits.db persistent login and pairing counters
        +--> data/projects/<projectId>/  artifact bytes and package snapshots
        +--> data/organizations/<orgId>/documents/  organization documents
        +--> data/workflows, data/workflow-builder  org packages and drafts
        |
        v  HTTP/HTTPS + bearer token
Python inference service (FastAPI)
  Workflow step runtime, provider adapters, media adapters
  Provider config and verification (inference.db), encrypted vault (data/secrets)
  Calendar, email and integration admin secret set/resolve routes
  MCP stdio gateway and loopback adapter bridge
        |
        v  HTTPS (optional external providers and calendar; disabled by default)
  External model, image, speech and music providers; optional Google Calendar,
  Gmail, Microsoft Graph, trusted mail relays and public webhook destinations
```

Key boundaries observed in the code and docs:

- **Host owns state and authority.** Organizations, RBAC, scopes, audit, projects, runs, artifacts, operations, reporting, calendar, email, webhooks, database metadata and documents are owned by the host. Domain modules own their stores and rules. The Python runtime resolves secrets only through explicit host/runtime routes and owns no project, calendar, email, webhook or database domain state.
- **Domain modules stay separated.** The host references Conductor, Operations, Reporting, Calendar, Email, Webhooks and Databases; each domain module references Core where applicable, and Core does not reference the host or domain modules. Operations, Conductor, Reporting, Calendar, Email, Webhooks and Databases do not reference one another directly.
- **Secret values are separated from metadata.** Email, webhook, read-only database, calendar and Operations connections store opaque vault references or write-only vault routes. Provider, connection and domain credentials stay in the managed runtime vault.
- **External integrations fail closed.** Gmail, Microsoft Graph, local SMTP/IMAP and inbound email polling are disabled by default. Calendar Google sync is disabled by default and two-way sync requires enablement. Email sender authentication fails closed without trusted relay IDs and From-domain-aligned evidence. Webhook destinations must be public HTTPS URLs and redirects are refused. Database execution requires an approved saved query and mandatory SQLite authorizer; PostgreSQL and SQL Server paths are unavailable.
- **External boundaries remain the main uncertainty.** Live Gmail/Microsoft OAuth, live SMTP/IMAP, DNS authentication and trusted relay evidence, live public-HTTPS webhook delivery, live Google OAuth/sync and real feed subscriber import, live media providers, production signing/trusted update metadata, clean-machine installs, physical devices and legal/licence clearance are not validated end to end.

### 2.3 Capability inventory by maturity

#### Implemented and verified locally

- Declarative workflow packages, schema validation, five default packages, archived story packages, builder drafts/templates/publish/versions, organization scoping and import/export.
- Durable run engine with steps, attempts, events, leases, restart recovery, approvals/change rounds, retry and cancel, batches, artifacts/lineage, review/QA gates and exports.
- Python inference/media runtime with provider-neutral contracts, 21 integration definitions, deterministic fakes, vault, provider verification hardening and live acceptance harness (live execution not verified).
- Organizations, projects, members/invitations/ownership transfer, RBAC, service identities, organization agents, connection metadata/grants/defaults and preferences.
- Local-owner mode, Network login/sessions/CSRF, TLS generation/import/CA, pairing/certificate pinning, API tokens, service identity scopes and MCP OAuth.
- Hash-chained audit store, optional remote audit listener, structured logs, health/readiness, diagnostics bundles and error fingerprints.
- MCP stdio and Streamable HTTP gateway with 23 tools, resources and prompt.
- Packaging, installers, upgrade/rollback scripts, encrypted full-instance backup/restore, retention/schedule, signing hooks, update-check CLI, SBOM/licence and coverage evidence.
- Business operations M12 Phases 1–7: operations, records, commitments, teams/queues, work items, decisions, rules/triggers, resources, reservations, integrations, saved views/reports/exports, UI and MCP tools.
- Document and Reporting Services: definitions/templates, allowlisted providers, preview, durable jobs, snapshots, XLSX/DOCX/PDF renderers with isolated PDF worker, lineage, audit outbox, permissions, UI and packaged PDF self-test; now includes scheduled/rule/workflow trigger provenance, durable trigger handling and Reporting trigger history.
- Platform calendar core and local workflows: native calendars/events, recurrence expansion, occurrence exceptions, participants/reminders, idempotency, ETag/`If-Match`, private-event busy projection, authenticated `.ics` export, tokenized subscription feeds with revocation/rate limits/ETag, Calendar page views, event form and share/sync UI, plus opt-in read-only dated overlays from projects, approval deadlines and report schedules.
- Platform webhooks: outbound subscription catalogue, public HTTPS/DNS-pinned delivery, HMAC signatures, bounded retries and history, vault-only secrets, inbound receiver with replay/timestamp checks, receipt dedupe, typed workflow triggers and management UI.
- Email workflow: organization connections, immutable draft versions, mandatory different-human approval, 24-hour approval expiry, audited send outbox, retries, sent markers, unknown-outcome exceptions, local SMTP/IMAP adapter with mandatory TLS and host allowlist, Gmail and Microsoft Graph OAuth providers with vault-only tokens, disabled-by-default inbound polling with allowlists, trusted sender-authentication quarantine, dedupe, review/release and workflow triggers, Email page and API.
- Read-only databases: organization-scoped connection/saved-query metadata, immutable versions, destination policy, vault references, bounded SQLite verify/schema/test preview and execution with mandatory authorizer and parameter/row/byte/timeout limits, `database.query` host step and saved-query reporting providers; deterministic tests cover real SQLite execution locally.
- Optional Google Calendar connection and sync implementation: OAuth PKCE S256, state binding, `calendar.app.created` scope, vault reference storage, bindings, outbound outbox, mappings/conflicts, inbound two-way sync gated off by default, fake-provider tests and UI sharing/sync panel.

#### Implemented but incompletely verified

- Gmail and Microsoft Graph email providers: real OAuth consent/callback, live send/receive, token refresh/revoke against real accounts and provider quota behaviour were not run; deterministic fake-provider tests only.
- Local SMTP/IMAP email adapter: deterministic local TLS fake servers cover verification, send, fetch and STARTTLS, but real mail-server deliverability and inbox interoperability are not recorded.
- Live email inbound acceptance: real mailbox polling, trusted receiving relay headers, SPF/DKIM/DMARC evidence and external DNS authentication were not exercised; sender-auth policy is fail-closed by design.
- Webhooks: real public-HTTPS receiver delivery, external DNS/TLS behavior, signatures with real receivers and live inbound sender interoperability were not run; local fake receivers and deterministic tests only.
- Google Calendar OAuth and sync: real Google OAuth consent/callback, secondary-calendar creation, live outbound sync, live two-way sync and conflict resolution, and live vault restart were not run; deterministic fake provider only. Two-way sync remains gated off.
- Public calendar feed subscriber import: HTTP responses from the local host were checked, but no Outlook/Apple/Google subscriber client was used.
- Reporting: POC acceptance evidence is from Windows; cross-platform pixel parity is not claimed; Linux PDF/package smoke runs in CI; external report delivery is absent.
- Live provider/media output quality and media engines; physical Android/iOS behavior; production signing/trusted publisher/update UX; independent penetration test; full clean-environment walkthrough; complete manual accessibility/200% zoom.
- Optional remote audit delegation metadata is advisory; dependency advisories change upstream over time.

#### Prototype or incomplete functionality

- Read-only database engines: PostgreSQL (#1162) and SQL Server (#1163) are not implemented; only SQLite is available. There is no `/databases` UI or generic SQL route.
- Live email and webhook external acceptance remains incomplete; the Email page requires the Gmail mailbox address on send-only OAuth reconnect, and inbound polling is disabled by default.
- Google account labels remain empty; external events with recurrence or attendees are skipped on inbound sync; unknown-outcome reconciliation covers only documented write paths.
- Reporting has no external delivery; snapshot cleanup runs automatically in the host reporting loop, with an additional operator CLI path; format coverage is first slice.
- Live media/video/effect engines remain open work; archived story packages are compatibility only.
- Support ownership, release cadence and enterprise operating processes are drafts or manual.

#### Documented but unimplemented designs

- Broader enterprise/cloud target architecture in design records is not implemented: multi-tenant cloud operation, SSO/SAML/OIDC/SCIM for the application, HA/failover, marketplace, billing and compliance certification programs.
- PostgreSQL and SQL Server read-only adapters are designed but not built; the read-only database design requires fail-closed behavior until approved dependencies exist.
- Full story episode production, real effect/video engines and story-domain routes remain explicitly out of core 1.0.

#### Planned future functionality

- Enterprise/cloud expansion: SSO/SAML/OIDC/SCIM, cloud multi-tenancy, HA/failover, compliance certifications, broad connectors, marketplace, billing, support organization and incident-response program.
- Product expansion: external report delivery and scheduler extensions, more report formats and connectors, live calendar provider verification, richer calendar interoperability, live email/webhook acceptance, PostgreSQL/SQL Server adapters after dependency approval, broader operations connectors and enterprise administration.

### 2.4 Current strengths and weaknesses

**Strengths:**

- Unusually broad implemented scope for a small repository: workflow engine, durable run/audit trail, organizations/RBAC, operations kernel, reporting, calendar, email, webhooks, read-only SQLite queries, MCP, packaging and backup/upgrade.
- Strong local-first security posture: encrypted vault, managed secret references, fail-closed sender authentication, public-HTTPS webhook destinations, mandatory SQLite authorizer, hash-chained audit, TLS/pairing, scoped tokens, fail-closed calendar/email/integration secrets and explicit private-event projection.
- Verification depth: 17 CI checks, 3,556 primary tests and 25 browser E2E tests, deterministic fakes, package smoke, backup/restore, upgrade/rollback and signing smoke, coverage/SBOM gates and browser accessibility checks.
- Clear domain boundaries and maintainable modular growth: ten host SQLite stores with explicit module ownership and isolated domain libraries; baseline suppressions remain bounded.
- Concrete output and control layer: report documents (XLSX/DOCX/PDF), calendar `.ics`/subscription feeds, approved email sending, signed outbound webhooks, inbound workflow triggers and bounded read-only database queries give the platform tangible business workflow reach.

**Weaknesses and limits:**

- No customers, revenue, pricing validation, retention or independent commercial proof.
- External acceptance gaps remain material: live provider/media, live Gmail/Microsoft Graph and SMTP/IMAP, trusted relay/DNS auth, live Google OAuth/sync, feed subscriber import, real public webhook delivery, production signing, physical mobile, penetration testing, clean-machine walkthrough, handover and legal/licence confirmation.
- Two optional database engines remain gated/unimplemented (#1162/#1163), and external SQLite/database host acceptance is limited to repository tests.
- Single-host, single-owner architecture: no cloud multi-tenancy, SSO, HA or support organization; key-person and bus-factor risk is high.
- Broad surface area creates maintenance load: ten SQLite stores, multiple language stacks, browser/document packaging dependencies and several newly added modules that still need live acceptance.
- Documentation volume is large; READMEs were refreshed in this change, but historical reports and design status headers still require ongoing reconciliation.

## 3. Human engineering replacement-cost estimate

### 3.1 Method and labor assumptions

This estimate uses the same bottom-up work breakdown and conventions as revisions 1–5. Each subsystem is sized from implemented scope, code volume, test volume, integration boundaries and security requirements. The three scenarios apply different productivity, quality and rate assumptions. The result is cross-checked against code size and complexity; it is not derived only from lines of code.

**Definitions:**

- **Productive person-month (PM):** 160 hours of useful engineering, QA, review or documentation work. It excludes leave, internal administration and idle time.
- **Staffed person-month:** one calendar month of a paid team member. The difference between staffed and productive months covers onboarding, internal coordination, leave and normal administrative work.
- **Fully loaded labor cost:** salary or total compensation, employer benefits, payroll taxes, tools, facilities/overhead and management. It is not an external agency hourly bill rate, which also includes vendor profit.
- **Geography:** baseline assumes a US-based remote team at mainstream professional rates. Nearshore or offshore delivery is discussed as a sensitivity, not used as the base case.

**Labor benchmark evidence (unchanged from the December 2026 baseline; detailed sources S1–S10 in revision 3 §13, carried through revision 5):**

| Benchmark | Data point | Use in this report |
| --- | --- | --- |
| BLS OEWS, May 2025 | Software developers median **$135,980**, mean **$148,100**; QA analysts/testers median **$104,300**; information security analysts median **$129,180**; technical writers median **$90,390**; computer and information systems managers median **$175,140**. | Mainstream US wage anchors. Broad occupation groups; BLS does not publish seniority-specific pay. |
| BLS ECEC, December 2025 | Private-industry total compensation **$46.15/hour**; wages **$32.36** (70.1%); benefits **$13.79** (29.9%). | Converts wages to employer cost; facilities and tools are added separately in loaded rates. |
| Levels.fyi 2025 report | US software engineer median total compensation **$192.5K**; entry **$155K**, mid **$226K**, senior **$312.6K**. Big-tech skew. | Upper-market cross-check; not the median baseline. |
| Robert Half 2026 guide (via LeadDev) | National average starting base salary midpoints: software engineer **$142,000**; DevOps **$145,750**; QA manager **$117,500**; software/applications manager **$156,500**. | Mainstream employer base-salary cross-check. |
| Accelerance 2026 and 2025 outsourcing surveys; Keyhole vendor benchmark | Senior bill rates: Latin America **$60–$75/hour**; Asia **$31–$41/hour**; North America vendor benchmark senior **$125–$250+/hour**. | Shows wide external vendor range; not equivalent to internal loaded cost. |

**Scenario loaded rates:**

| Scenario | Loaded cost per staffed PM | Approximate annual loaded cost per FTE | Rationale |
| --- | --- | --- | --- |
| Optimistic | **$15,000** | **$180,000** | Experienced mainstream US team, small and stable, near BLS median wage plus burden and overhead. |
| Realistic | **$18,000** | **$216,000** | Senior-leaning US team with part-time QA, security, docs and release roles; above BLS median but below big-tech total compensation. |
| Conservative | **$22,500** | **$270,000** | Senior and specialist-heavy team and contractors, higher overhead, more review cycles and rework. |

### 3.2 Replacement-cost scenarios

Revision 6 adds four realistic direct increments: Platform Webhooks (4.0 PM), Email Workflow and Providers (7.0 PM), Read-only Database Connectivity (4.0 PM) and the incremental Dated Sources / Report Triggers / Overlays work (1.5 PM). Existing subsystem estimates and loaded rates are unchanged. Realistic direct engineering rises from 118.5 to **135.0 PM** (+16.5 PM, +13.9%); shared overhead rises from 27.75 to **31.0 PM**.

| Item | Optimistic | Realistic | Conservative |
| --- | --- | --- | --- |
| Conditions | Experienced small team, favorable conditions, limited rework, reuse of mature open-source components. | Competent professional team, normal delivery conditions, normal integration and review cycles. | Senior/specialist team, additional architecture refinement, integration problems, debugging, security rework and longer stabilization. |
| Duration (central) | **19 months** (range 17–21) | **25 months** (range 22–28) | **34 months** (range 30–38) |
| Average staffed team | **6.7 FTE** | **7.4 FTE** | **8.6 FTE** |
| Staffed person-months | **126.9 PM** | **184.4 PM** | **292.8 PM** |
| Productive effort | **114.25 PM** | **166.0 PM** | **245.95 PM** |
| Utilization (productive share of staffed time) | **90%** | **90%** | **84%** |
| Engineering hours (productive) | **18,280** | **26,560** | **39,352** |
| Loaded cost per staffed PM | $15,000 | $18,000 | $22,500 |
| Effective cost per productive PM | about $16,667 | **$20,000** | about $26,790 |
| **Fully loaded labor cost** | **$1,904,000** | **$3,320,000** | **$6,588,000** |
| **Rounded valuation range** | **$1.6M–$2.2M** (central **$1.9M**) | **$2.9M–$3.8M** (central **$3.3M**) | **$5.3M–$7.5M** (central **$6.6M**) |

Optimistic direct engineering is scaled to **94.5 PM** (70% of realistic direct engineering); conservative direct engineering is scaled to **198.45 PM** (147% of realistic direct engineering), reflecting the scenario conditions. Optimistic shared overhead is **19.75 PM**; conservative shared overhead is **47.5 PM** (existing 43.5 plus 4.0 new shared overhead). Productive effort rises from 146.25 to 166.0 PM (+13.5%) and the realistic central cost rises from $2.925M to $3.32M (+$395,000, +13.5%).

**Team composition assumptions:**

- **Optimistic (about 6.7 FTE average over 19 months):** 1 lead/architect, 1 .NET backend engineer, 1 Python/runtime engineer, 1 frontend/mobile engineer, 1 operations/reporting/domain backend engineer, and shared capacity across QA, release, security review, documentation, new-module support and coordination. The team is senior and stable.
- **Realistic (about 7.4 FTE average over 25 months):** direct engineering averages about 5.4 FTE (lead/architect, about two .NET/domain engineers, one Python engineer and one frontend/mobile engineer with overlap across roles). The remaining staffed capacity covers QA, part-time security/architecture review, documentation, release engineering, onboarding and coordination.
- **Conservative (about 8.6 FTE average over 34 months):** direct engineering averages about 5.8 FTE; the remaining staffed capacity covers QA, security/architecture, documentation/release, integration, onboarding, leave and rework. Contract specialists may fill security, mobile, media, reporting/PDF, email deliverability, webhook, calendar interoperability and database integration gaps.

### 3.3 Cost categories by scenario

Figures are rounded to the nearest $1,000; totals may differ by up to $1,000 because of rounding.

| Category | Optimistic PM | Optimistic cost | Realistic PM | Realistic cost | Conservative PM | Conservative cost |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Direct engineering (17 rows; 13 original plus 4 increments) | 94.5 | $1,575,000 | 135.0 | $2,700,000 | 198.45 | $5,317,000 |
| Shared assurance and delivery overhead | 19.75 | $329,000 | 31.0 | $620,000 | 47.5 | $1,272,000 |
| **Total productive effort and cost** | **114.25** | **$1,904,000** | **166.0** | **$3,320,000** | **245.95** | **$6,588,000** |

**Realistic shared overhead detail:**

| Shared activity | What it covers | PM | Cost |
| --- | --- | ---: | ---: |
| Independent QA and test automation | Test strategy beyond developer tests, cross-layer/cross-platform regression, mock harness maintenance, package smoke including PDF self-test, calendar/email/webhook/database contract tests, accessibility/browser checks, defect triage. | 9.75 | $195,000 |
| Security and architecture review | Threat model, auth/RBAC review including reporting/calendar/email/webhook/database permissions, sender-auth/OAuth/webhook/SQLite-authorizer review, secrets/log review, dependency/PDF browser supply-chain review, architecture boundary checks, remediation review, pre-release security testing. | 5.75 | $115,000 |
| Documentation and design assets | Architecture/design records, install/upgrade/operator guides, reporting/calendar/email/webhook/database reports and user guidance, role guides, API reference, compatibility/support/handover material, UI reports, contributor process, release notes and README consistency. | 6.1 | $122,000 |
| Release engineering and CI gate development | Seventeen CI checks, lock files, dependency audits, OpenAPI/client drift checks, coverage/SBOM evidence, build/package validation, bundled Chromium/browser licence evidence, backup/upgrade/signing smoke, workflow scripts, Windows runner support and the Linux-only upgrade/rollback gate. | 3.3 | $66,000 |
| Integration, stabilization and coordination | Cross-team integration, milestone stabilization, performance/failure testing, live-acceptance readiness, late defect fixes, handover. | 6.1 | $122,000 |
| **Overhead subtotal** | | **31.0** | **$620,000** |

**Exclusions:** these costs exclude GPU or workstation hardware, model and provider usage, cloud hosting, external penetration testing, SOC 2 or ISO audit fees, legal and trademark work, code-signing certificates, physical-device purchase/lab costs, clean-machine hardware, mail domain/DNS services, webhook public hosting and sales and marketing, customer support and working capital. At a senior North American bill rate of $125–$250/hour (S10), direct agency labor is roughly 1.0–2.0 times the realistic internal effective rate of about $125/hour, before differences in agency productivity and coordination.

### 3.4 Sensitivity

| Change in assumption | Approximate effect on realistic cost |
| --- | --- |
| Heavy use of AI coding assistants with strong human review | Could reduce productive effort by 15%–30%; increases review and provenance diligence. |
| Nearshore or offshore delivery at $45–$75/hour bill rates | Could reduce cash cost by about 35%–55%; adds coordination, security and key-person risk. |
| Full enterprise requirements (SSO/SAML, SCIM, SOC 2 Type II, multi-tenant cloud) | Adds a separate 20–40 PM program and ongoing compliance cost; not part of this replacement baseline. |
| Scope reduction to a generic workflow engine without archived story packages or media runtime | Could remove roughly 10–18 productive PM from the direct scope. |
| Scope reduction removing document reporting | Could remove roughly 8–12 productive PM direct plus about 1–1.5 PM shared overhead. |
| Scope reduction removing the platform calendar module | Could remove roughly 6–10 productive PM direct plus about 0.5–1 PM shared overhead; live Google OAuth/sync and feed verification would also leave the scope. |
| Scope reduction removing platform webhooks | Could remove roughly 3–5 productive PM direct plus about 0.5 PM shared overhead. |
| Scope reduction removing email workflow/providers | Could remove roughly 5–9 productive PM direct plus about 0.75 PM shared overhead; live deliverability and DNS acceptance would leave the scope. |
| Scope reduction removing read-only database connectivity | Could remove roughly 3–5 productive PM direct plus about 0.5 PM shared overhead; PostgreSQL/SQL Server are already outside the implemented baseline. |
| Live Google/Email/Webhook acceptance and fixes | Adds roughly 1.5–3.0 PM of engineering support plus external accounts, domains, relays and provider verification costs; not included in the replacement baseline. |
| Longer stabilization or higher defect rework | Moves the result toward the conservative case; late defects cost substantially more to fix than unit-stage defects. |

## 4. Subsystem-level engineering breakdown

This breakdown is for the **realistic** scenario. Costs use the effective rate of **$20,000 per productive PM** ($3.32M divided by 166.0 productive PM). Subsystem estimates include the developer tests written with each subsystem. Shared infrastructure is counted once. Independent QA, security/architecture review, documentation, release engineering and coordination are listed separately in §3.3 so they are not counted twice in the direct rows.

### 4.1 Direct engineering subsystems

| Subsystem | Existing functionality | Complexity | PM | Cost | Major technical challenges | Dependencies | Confidence |
| --- | --- | --- | ---: | ---: | --- | --- | --- |
| 1. Platform foundations, contracts and shared C# core | Solution structure, shared Core contracts, typed API/client generation, settings, dependency direction, build and test plumbing. | Medium-high | 4.0 | $80,000 | Stable contracts across C#, Python and TypeScript; keeping Core independent; generated-client drift. | None; foundation for all other C# work. | High-medium |
| 2. Declarative workflow packages, validation, builder and versioning | Package schema v2, typed models, inputs/outputs, loader/validator, five default packages plus two archived story packages, builder drafts, templates, import/export, publish and versions, organization scoping. | High | 7.0 | $140,000 | Safe package parsing without executable code; dependency and cycle detection; preserving package identity and snapshots; matching UI edits to YAML. | 1; host API/storage for builder; RBAC for builder writes. | High |
| 3. Durable runs, approvals, batches, artifacts, review, QA and exports | Run store and state machine, step attempts, events, leases, restart recovery, approvals/change rounds, retries, batches, artifact versions/lineage, review, QA gate, export lineage, project backup and dated project records. | High | 9.0 | $180,000 | Crash-safe run state; leases across processes; approval and change-request semantics; immutable content-addressed artifacts; backup consistency. | 1, 2; Python runtime contract; auth/RBAC; project model. | High-medium |
| 4. Python inference and media runtime | FastAPI service, provider-neutral contracts, 11 inference and 10 media definitions, provider adapters, deterministic fakes, capability/locality discovery, vault, response-validated verification with expiry/startup gating, live acceptance harness, streaming, usage/cost, timeline render and admin secret helpers. | High | 8.0 | $160,000 | Provider differences and failure modes; encrypted vault and key rotation; streaming and timeouts; real media engine integration; deterministic test fakes; provider verification state; secret route isolation. | 1 for contracts; host connection grants and settings; external providers. | Medium |
| 5. Organizations, projects, RBAC, ownership, connections and preferences | Organizations, users, members, invitations, ownership transfer, built-in roles and permissions, project ownership/members/transfer, connection metadata/grants/defaults, preferences, active-organization isolation, reporting/calendar/email/webhook/database permissions. | High | 6.0 | $120,000 | Consistent permission model across org and project scope; avoid privilege escalation; 404 isolation; connection grants, domain visibility and credential references. | 1; storage in `app.db`; audit hooks. | High |
| 6. Authentication, Network mode, TLS, pairing, tokens, service identities and agents | Local owner mode, Network login/sessions/CSRF, TLS generation/import/CA, API tokens, device pairing and certificate pinning, service identity scopes, agent profiles/immutable revisions/attribution/UI. | High | 6.5 | $130,000 | Token and session security; CSRF and Host/Origin checks; native TLS pin bridge; agent scope restrictions; keeping approvals human-only. | 1, 5; UI settings; audit; host and Capacitor shell. | Medium-high |
| 7. Security audit, diagnostics, health and observability | Isolated `audit.db` hash chain, loopback `/v1` API and optional authenticated remote audit listener, scoped tokens, query/export/verify/purge, backup/restore; expanded event coverage including email/webhook/database events; structured logs, readiness, diagnostics bundles, error fingerprints. | Medium-high | 4.0 | $80,000 | Tamper-evident log and retention; secret redaction; producer coverage across host and Python; cross-store write window; host-process listener and advisory remote delegation. | 1, 5, 6; many host routes. | Medium |
| 8. Web UI and Capacitor connect shell | React 19/Vite SPA with catalog, builder, projects, artifacts, runs, approvals, batches, organizations, operations, settings, reporting, calendar, email, webhooks, auth pages; generated types; mobile connect shell and native pin plugin. | High | 10.5 | $210,000 | Large stateful screens; consistent error/loading/denied states; API type drift; accessible responsive UI; native plugin and certificate pinning; reporting/calendar/email/webhook states. | Host API and OpenAPI contract; auth; all domain routes. | Medium-high |
| 9. MCP gateway | Stdio gateway and Network-mode Streamable HTTP `/mcp`; OAuth 2.1/PKCE, consent, audience-bound tokens, delegation, 23 tools (including 12 operations tools), resources, prompt. | High | 3.0 | $60,000 | OAuth flows and audience binding; no permission bypass; per-request delegation; bounded content; safe HTTP bridge. | Host API and RBAC; auth; Python runtime; audit. | Medium |
| 10. Packaging, installers, upgrade, rollback and package smoke | Self-contained .NET folder package, UI bundle, Python runtime integration, pinned Chromium browser/licence/checksum evidence, versioned installs, upgrade without replacing data, rollback, package smoke including PDF self-test, real-package upgrade/rollback acceptance, ECDSA/Authenticode signing hooks and verified update-check CLI. | Medium | 2.5 | $50,000 | Cross-platform packaging; bundled runtime and browser payload; preserving data and legacy workflows; isolated smoke environment; production signing certificate/trusted publisher and update status UX. | Host, UI, Python runtime, workflows; CI runners. | Medium |
| 11. Business operations layer (M12 Phases 1-7) | `operations.db` migrations 1–15; operations, records, commitments, teams/queues, work items, decisions, links/timeline; run outbox/observation/evidence; business events, rules/triggers, automation identity and retries; Operations report-generation rule action; calendars/time zone/risk; resources/reservations; integration connections, inbound verification, action outbox/exceptions; saved views, reports, bounded exports/audit; operations UI, permissions and generic MCP operations tools. | High | 39.5 | $790,000 | Cross-store workflow linkage; closed rule/action catalogue; reservation conflict atomicity; signed inbound adapters and unknown-outcome exceptions; safe export redaction and audit; migration/backup/reset proof across 15 migrations; report-rule durability. | 1, 3, 5, 7, 8, 9; workflow engine; audit; RBAC; UI. | Medium-high |
| 12. Document and Reporting Services | `reporting.db` migrations 1–5; organization/project report definitions and templates with immutable published versions and archive/select; allowlisted project/Operations/database data providers; preview and durable generation worker with idempotent requests, leases, cancellation, refresh/regenerate, hidden pending artifacts, bounded snapshots and source references; XLSX/DOCX/PDF renderers with deterministic normalization and renderer/version descriptors; isolated PDF Chromium worker with network blocking, JS disable, timeout/output/memory caps; trigger provenance/idempotency and Reporting UI/API history; transactional audit outbox; reporting permissions and 37 reporting-related API paths; backup/restore and automatic host-loop snapshot cleanup plus operator CLI cleanup; bundled browser licence/evidence manifest. | High | 10.0 | $200,000 | Canonical document model across three formats; deterministic OOXML/PDF output; safe HTML/asset validation; cross-store artifact/document lifecycle and hidden pending state; worker lease/idempotency/cancellation/audit durability; trigger provenance; sensitive-field exclusion; PDF child-process isolation, packaging and memory/time limits; accessible complex UI. | 1, 3, 5, 7, 8, 11; project/operations/database data providers; artifact writer; audit; RBAC; packaging/CI. | Medium-high |
| 13. Platform Calendar module | `StoryForge.Calendar` pure domain library (8,984 lines); `calendar.db` migrations 1–3 for calendars, events, occurrence exceptions, participants, reminders, feeds, connections, bindings, mappings, conflicts and outbox; organization-scoped single-writer transactions, retention/purge; human-only calendar and event API with `calendar.read`/`calendar.write`/`calendar.manage`, DAILY/WEEKLY recurrence, exceptions, idempotency, ETag/`If-Match`, private-event busy projection; authenticated `.ics` export; tokenized subscription feeds with hash-only secret storage, revocation, rate limits and ETag; unified read-only operational overlays including project milestones, deliverable targets, approval deadlines and report schedules; Calendar page with day/week/month/agenda views and share/sync panel; optional Google Calendar OAuth PKCE, managed-vault references, outbound/two-way sync gated off by default, conflicts and circuit breaker; 25 calendar-related app API paths. | High | 8.5 | $170,000 | Correct recurrence/exception expansion and time-zone handling; cross-store overlay consistency; public feed token secrecy, revocation and generic 404 behavior; OAuth state/PKCE and scope minimization; durable outbox/idempotency and unknown-outcome reconciliation; conflict mapping and loop suppression; two-way sync feature gate; secret vault fail-closed behavior; accessible calendar UI and warning states. | 1, 3, 5, 6, 7, 8; host API/storage; audit; RBAC; managed runtime vault; external Google Calendar (unverified live). | Medium |
| 14. Platform Webhooks | `StoryForge.Webhooks` 6,311 lines in 11 files; host `Web/Webhooks` 6,147 lines in 17 files; `webhooks.db`; closed outbound event catalogue/subscriptions, public HTTPS destination policy, fresh DNS and public-address pinning, TLS validation, HMAC signatures, vault-only secrets, lease-based signed delivery with retries/backoff, status-code-only history, failed-only retry, unknown-outcome exceptions; inbound endpoints with HMAC/timestamp/replay checks, body/rate limits, receipt dedupe, closed input mapping and workflow-start trigger jobs; Webhooks UI; 16 webhook-related API paths. | High | 4.0 | $80,000 | SSRF-safe destination resolution and TLS validation; signature canonicalization and rotation; lease/idempotency and retry classification; unknown-outcome handling without automatic replay; inbound replay/dedupe fairness; cross-store run start through host boundary; accessible history/rotation UI. | 1, 3, 5, 7, 8, 9; host API/storage; audit; RBAC; managed vault; public HTTPS receivers (unverified live). | Medium |
| 15. Email Workflow and Providers | `StoryForge.Email` 6,803 lines in 12 files; host `Web/Email` 12,466 lines in 23 files; `email.db` migration 3; organization connections, immutable draft versions/content hashes, different-human approval, 24-hour approval expiry, audited send outbox, retries, sent markers, provider/RFC ids, unknown-outcome exceptions; local SMTP/IMAP adapter with host allowlist, mandatory TLS/STARTTLS, AUTH LOGIN, size/recipient limits, bounded IMAP fetch and sent-marker loop suppression; disabled-by-default Gmail and Microsoft Graph OAuth PKCE providers with exact scopes and vault-only tokens; disabled inbound polling with bindings, sender allowlists, trustworthy relay/DNS-aligned auth quarantine, dedupe, review/release and workflow triggers; Email UI/API with 27 email-related paths. | High | 7.0 | $140,000 | Human approval and send-outbox correctness; unknown-outcome boundary around handoff; SMTP/IMAP protocol and TLS robustness; OAuth state/PKCE and exact-scope validation; provider-specific MIME/From identity; sender-auth trust boundary and forged-header rejection; inbound dedupe/quarantine and safe mapping; secret isolation; accessible multi-tab UI. | 1, 3, 5, 7, 8, 9; host API/storage; audit; RBAC; managed runtime vault; external mail providers/relays (unverified live). | Medium |
| 16. Read-only Database Connectivity | `StoryForge.Databases` 5,268 lines in 7 files; host `Web/Databases` 5,356 lines in 13 files; `databases.db`; organization-scoped connection metadata, saved-query metadata/immutable versions, destination policy and write-only vault references; SQLite adapter with bounded verify/schema discovery, human-only test preview, read-only execution, mandatory authorizer, relation/function allowlists and parameter/row/byte/timeout limits; host-mediated `database.query` workflow step; pinned saved-query reporting data providers; 12 database-related API paths; no generic SQL route or `/databases` UI. | High | 4.0 | $80,000 | SQLite authorizer correctness and read-only file handling; allowlist/bounded schema discovery; parameter typing and row/byte/timeout limits; keeping SQL/credentials out of packages and prompts; workflow/reporting integration through one service; destination policy and vault isolation; PostgreSQL/SQL Server fail-closed disclosure. | 1, 3, 5, 7, 8, 9, 11, 12; host API/storage; audit; RBAC; managed vault; external SQLite files (local only). | Medium |
| 17. Dated Sources, Report Triggers and Overlays (increment) | Incremental project milestone/deliverable target dates, approval due/overdue metadata, report schedule occurrences, opt-in calendar read-only overlays/deep links, Reporting trigger provenance/idempotency/retention, Operations time/event report rules and `report.generate` workflow step; excludes baseline Reporting/Operations/Calendar rows. | High | 1.5 | $30,000 | Cross-store record ownership without a second schedule store; due-date display only (no auto-expiry); idempotent trigger submission and outbox replay; pinned report/template/format and recorded human authority; overlay projection and deep-link consistency; retention/cleanup boundaries. | 3, 11, 12, 13; host API/storage; audit; RBAC. | Medium-high |
| **Direct subtotal** | | | **135.0** | **$2,700,000** | | | |

### 4.2 Subsystem observations

- **Largest effort remains the business operations layer (39.5 PM), the web UI (10.5 PM), Document and Reporting Services (10.0 PM), the run engine (9.0 PM), Platform Calendar (8.5 PM), the Python runtime (8.0 PM), Email Workflow and Providers (7.0 PM) and workflow package/builder layer (7.0 PM).** These carry most user-visible behavior and integration surface.
- **New modules add 16.5 realistic PM (+13.9%).** The four new/incremental rows cover roughly 12.5k lines of dedicated C# domain/host code and substantial tests/UI, plus the Gmail/Microsoft providers and inbound path inside the existing email host area. Line count is not the only driver: the security boundaries (SSRF/TLS/HMAC, OAuth/sender-auth, SQLite authorizer) create disproportionate review and test effort.
- **The platform is still more durable and auditable than commercial.** A buyer pays for distribution and customer proof more than raw feature breadth; the new modules strengthen the product surface but add live-acceptance and maintenance obligations.
- **The read-only database module is intentionally narrow.** SQLite is verified; PostgreSQL and SQL Server are deferred rather than half-built. That lowers dependency and licence risk now, but limits enterprise database reach until approved.

## 5. Development timeline reconstruction

### 5.1 Realistic 25-month timeline

The realistic timeline is a reconstruction of what an independent team would need to build the current scope, not the compressed repository history. It includes onboarding, review, rework, integrations and stabilization. Effort estimates in staffed PM include the 90% productive utilization and shared overhead.

| Phase | Scope | Approx. staffed PM | Duration in parallel |
| --- | --- | ---: | --- |
| 1. Foundations and architecture | Solution scaffolding, contracts, package model, security and data boundaries, CI baseline. | 10 | Months 1–2 |
| 2. Workflow engine and Python runtime | Package validation/builder, durable runs/approvals/artifacts, inference/media runtime, vault, provider verification. | 32 | Months 2–8 |
| 3. Web client, auth and organizations | React SPA, Local/Network modes, TLS/pairing/tokens, organizations/RBAC/agents, settings and backups. | 28 | Months 4–12 |
| 4. Business operations layer | Operations, records, commitments, teams/queues, work items, decisions, rules/triggers, resources/reservations, integrations, reports and exports. | 42 | Months 6–17 |
| 5. Document reporting | Definitions/templates, providers, durable jobs, snapshots, triggers, XLSX/DOCX/PDF renderers and isolated PDF worker. | 18 | Months 10–18 |
| 6. Platform calendar | Domain library, recurrence/exceptions, feeds, Google OAuth/sync gates, calendar UI and dated overlays. | 14 | Months 13–20 |
| 7. Platform webhooks | Outbound signed delivery, retries/history, inbound receiver, trigger mapping and management UI. | 7 | Months 16–21 |
| 8. Email workflow and providers | Drafts/approval/outbox, local SMTP/IMAP, Gmail/Microsoft OAuth, inbound ingestion/quarantine/triggers and UI. | 10 | Months 18–23 |
| 9. Read-only databases | Connection/saved-query metadata, SQLite adapter/authorizer, workflow step, reporting provider and API gates. | 7 | Months 20–24 |
| 10. QA, security, docs, release and stabilization | Independent test expansion, accessibility, packaging, upgrades, backup/restore, signing smoke, performance/failure tests, legal/launch hardening and handover. | 16 | Months 3–25 |
| **Total** | | **184** | **25 months, about 7.4 FTE average** |

### 5.2 Parallelization limits and commonly underestimated work

- **Shared contracts and review gates.** The workflow package contract, OpenAPI contracts, RBAC catalog and audit schema cross C#, Python, TypeScript and domain stores. Changes require coordinated review and drift tests.
- **Security boundaries are labor-intensive.** Vault wiring, sender-auth trust, OAuth PKCE, SSRF-safe webhook delivery, SQLite authorizer semantics, audit redaction and fail-closed defaults each need adversarial tests and review.
- **Persistence and lifecycle work.** Ten SQLite stores require migration, retention, backup/restore, organization purge, reset-owner, idempotency and concurrency behavior; this is repeatedly more work than the visible UI suggests.
- **Cross-platform packaging and verification.** Self-contained .NET packaging, Python runtime integration, Chromium/PDF payload, Windows/Linux smoke, signing, upgrade/rollback and backup drills consume real release capacity.
- **Live acceptance is external work.** Email, calendar, webhook, provider/media, clean-machine, mobile and signing acceptance need real accounts, domains, devices and reviewers; these are not cured by more unit tests.

## 6. Engineering quality and process assessment

### 6.1 CI gates and automated verification

On commit `a4cc29b1`, CI run `52273399160` passed all **17 checks**: Python tests (Ubuntu/Windows), Ruff, Dependency audit, OpenAPI drift, C# client, UI, Browser E2E, Package build, Package smoke (Ubuntu/Windows), Full backup acceptance (Ubuntu/Windows), Upgrade rollback (Ubuntu), Release signing smoke (Ubuntu/Windows), and SBOM and licence inventory.

| Suite | Result on `a4cc29b1` | Notes |
| --- | --- | --- |
| Python tests (Ubuntu) | 1,562 passed, 8 skipped | Includes provider, media, MCP, storage and domain secret tests. |
| Python tests (Windows) | 1,559 passed, 11 skipped | Same suite on Windows; not double-counted in the primary total. |
| .NET tests | 1,415 passed | StoryForge.Tests 1,333; InferencePlatform.Client.Tests 69; StubServer 6; ContractTests 7. |
| UI tests | 579 passed in 88 files | Vitest/Testing Library. |
| Browser E2E | 25 passed | Playwright against a real .NET host and mock runtime; includes accessibility checks. |
| **Primary total** | **3,556** | Python Ubuntu + .NET + UI, counting the multi-OS Python suite once. |
| **Browser E2E total** | **25** | Separate browser suite. |

The URL, dependency and documentation gates are real: OpenAPI types are regenerated and compared, docs links are checked, dependency audit covers Python audit tooling and npm dev dependencies, SBOM/licence inventory is uploaded, and package smoke includes the PDF self-test and MCP gateway scenario. Code review is required by repository `AGENTS.md` and the branch/PR workflow even though GitHub does not require an approving review gate.

### 6.2 Limits of current verification

- Live external acceptance is not covered: text/image/speech/music providers, Gmail/Microsoft OAuth and send/receive, local SMTP/IMAP against real servers, trusted relay/DNS authentication, public-HTTPS webhook delivery, Google Calendar OAuth/sync, real feed subscriber import, production signing/trusted publisher/update metadata, physical Android/iOS devices, fresh clean-machine walkthrough, independent penetration test and legal clearance.
- Browser E2E is deterministic and local; manual screen-reader and 200% zoom checks remain tracked in the accessibility report.
- SQLite database execution is locally tested, but PostgreSQL (#1162) and SQL Server (#1163) are not implemented and no generic SQL UI exists.
- Tests use deterministic fakes for cloud providers, webhook receivers and mail servers; passing tests show contract behavior, not real-world deliverability or provider policy compliance.
- Previous revision 5 observed one intermittent main-push .NET test failure that passed on rerun; the current `a4cc29b1` run passed all checks on its recorded attempt.

### 6.3 Maintainability and technical debt signals

- The production tree is large: 225,511 C# lines, 34,383 Python lines and 62,488 UI TS/TSX lines. Domain modules are mostly isolated and cohesive, but `StoryForge.App` and the UI carry many cross-cutting surfaces.
- Ten SQLite stores increase migration, backup, purge, retention and backup compatibility testing. The full-instance backup path covers all ten, including `audit.db`; `--reset-owner` preserves the separate audit log and runtime vault, and every new store adds a lifecycle contract.
- The checked-in nightly maintainability baseline still records **24 suppressions** (large host/UI/Python files accepted during rollout). This report did not change the baseline or run a new nightly review; new modules should be watched for threshold crossings.
- `openapi.app.json` and the generated UI schema grew substantially; the latest batch added 10 email routes, reporting fields and database response additions, with generated-schema churn large relative to hand-written edits. Drift checks make this manageable but review noise remains.
- Some design record status headers still describe child work as unimplemented even though the child issues merged; docs/backlog and READMEs were refreshed on 28 December, but design status reconciliation should continue.
- Historical valuation reports and milestone summaries are records, not current instructions; the docs index labels them accordingly.

### 6.4 Cost to establish an equivalent engineering process

The shared overhead estimate in §3.3 includes **31.0 realistic PM ($620,000)** for QA automation, security/architecture review, documentation/design assets, release/CI engineering and integration/stabilization. That is roughly **18.7%** of the 166.0 total productive PM and is part of the replacement-cost baseline. It excludes independent penetration testing, formal certification audits, legal review, production signing credentials, live provider accounts and sales/support staff.

## 7. Software asset valuation

### 7.1 Replacement cost is not asset value

The three standard valuation approaches apply differently to a pre-revenue, single-owner software asset:

- **Cost approach:** replacement cost gives an upper reference for what it would take to recreate the platform. It is not the price a buyer must pay because a buyer can build a narrower substitute, license a competitor or wait.
- **Market approach:** very early-stage software businesses and code assets trade at wide multiples with heavy buyer-specific diligence. Broker listings often show low absolute prices, and there is no reliable public benchmark for a 300,000-line multi-stack private platform.
- **Income approach:** discounted cash flow or relief-from-royalty requires credible future economic benefit. With no customers, pricing or validated willingness to pay, any revenue forecast is speculation.

### 7.2 Valuation bridge and range

```text
Realistic replacement cost (loaded labor)                 $3.320M
  less aggregate discount for buyer alternatives,
  missing market proof, obsolescence, verification gaps
  and key-person risk (about 43%–82%; central ~64%–67%)
                                                        ----------
Asset-only orderly sale range                              $0.6M–$1.9M
Conditional team-inclusive or strategic-buyer upside       up to ~$2.6M+
```

The bridge is illustrative; the aggregate discount range is not a strict arithmetic formula and varies with buyer fit. The defensible base range is **$0.6M–$1.9M**, with a central estimate of about **$1.1M–$1.2M** (about 33%–36% of realistic replacement cost; full range about 18%–57%, an aggregate discount of about 43%–82%). The upper end requires a buyer that values the workflow/agent/audit/operations/reporting/calendar/webhook/email/database stack and can reuse most of it. A strategic buyer that also retains the founding engineer or team could justify **up to about $2.6M or more** if the roadmap fits its product; that is a conditional negotiation outcome, not a market-supported base value.

**Why not value it near replacement cost?**

1. A buyer can reproduce a narrower product for less than the full baseline by dropping archived story packages, media adapters, reporting formats, calendar Google sync, PostgreSQL/SQL Server (not built), local SMTP/IMAP customization, webhook breadth and unused enterprise controls.
2. The asset has no customer contracts, recurring revenue, cleared trademark or support record; formal clearance and owner/legal confirmations remain in the external-dependency backlog.
3. Parts of the system remain unverified in production: live provider/media acceptance, live Gmail/Microsoft email, real SMTP/IMAP deliverability, trusted-relay/DNS authentication, live public webhook delivery, live Google Calendar OAuth/sync, real feed-subscriber import, browser visual review of calendar/email/webhook UI, physical mobile devices, production code signing/update metadata, independent penetration testing and full clean-environment/handover walkthrough.
4. Key-person and maintenance concentration increase transfer risk; ten stores, many dependencies and browser/document packaging raise ongoing maintenance cost.
5. AI-assisted development lowers the cost of generating code. Code volume alone is a weaker moat; process, domain fit, distribution and customers matter more.

### 7.3 Asset value drivers and detractors

**Drivers:** broad implemented business workflow platform; unusually deep local-first security and audit controls; strong test/CI/package discipline; modular domain boundaries; tangible document/calendar/email/webhook/database output and control layer; detailed design and operator documentation; no paid-service dependency in the default install; reusable building blocks for a buyer in workflow, operations, professional services, reporting or private AI orchestration.

**Detractors:** no customers or revenue; no independent security test or compliance certificates; incomplete external acceptance; two unbuilt database adapters; single-host/single-owner architecture; no SSO/SAML/SCIM, HA, marketplace or billing; broad surface area and many stores increase maintenance; documentation and design status reconciliation still needed; legal/brand/provenance confirmations outstanding; pre-revenue early-stage software transactions are illiquid.

### 7.4 Diligence risks that can reduce value

- **External verification debt.** Buyers will discount claims that rely only on fakes/local tests, especially email, webhooks, calendar OAuth/sync and live model/media quality.
- **Licence and provenance.** The repository is proprietary with provisional legal wording and pending owner/legal confirmations; native pinning source origin, AI-assisted provenance and third-party notices need review.
- **Security exposure.** A self-hosted platform with broad integrations must prove secret isolation and hardening through independent review; any incident or exposed instance materially hurts value.
- **Operational burden.** Single-owner maintenance and ten stores create key-person risk; buyers may require handover, support ownership and RTO/RPO evidence.
- **Scope creep.** New modules increase replacement cost but also increase maintenance and live-acceptance obligations. Value rises only when buyers value the integrated scope.

## 8. Commercial platform valuation

### 8.1 Market context

External market research was retrieved on 26 December 2026 for revision 5 and is carried forward unchanged. Workflow automation market estimates vary by definition from about **$14.96B in 2026** (business workflow automation) to **$34.05B** (broad workflow automation). M&A evidence spans roughly **0.9x to 19x revenue/ARR** across specific deals, while broader software M&A medians were about **2.6x revenue** for small deals and public SaaS traded at a **4.1x EV/TTM revenue median in 3Q26**. Competitor pricing spans about **$9–$20 per user/month** for work management and roughly **$12–$50 per month** for hosted automation entry tiers. Local-first privacy demand is real but fragmented; self-hosting can shift security operations to the buyer. Details and source links are in [revision 5 §8 and §13](storyforge-full-platform-valuation-2026-12-26.md).

### 8.2 Competitive landscape

| Alternative | Strength | StoryForge position |
| --- | --- | --- |
| Horizontal workflow/automation (n8n, Windmill, Make, Zapier) | Broad connectors, hosted convenience, large ecosystems, lower entry pricing. | StoryForge is narrower on connectors and hosted SaaS, but stronger on declarative packages, approval gates, audit, lineage and private deployment. |
| Work-management suites (Asana, Monday, ClickUp, Microsoft Planner, Google) | Collaboration, notifications, mobile UX, bundled email/calendar and broad adoption. | StoryForge adds operations records, rules, reservations, report docs and calendar overlays, but lacks polished collaboration/email/calendar parity and SSO/compliance. |
| AI/orchestration frameworks and local runners (LangChain/LangGraph, Dify, Flowise, Open WebUI) | Developer mindshare, fast prototyping, model flexibility, community. | StoryForge emphasizes deterministic packages, provider neutrality, vault, approvals, audit and operations; less developer ecosystem and live provider evidence. |
| Reporting/BI tools (Power BI, Looker Studio, Metabase, Excel) | Mature analytics, connectors, sharing. | StoryForge produces governed XLSX/DOCX/PDF documents from allowlisted project/operations/database providers and records audit; not a general BI platform. |
| Email/calendar/compliance suites (Microsoft 365, Google Workspace, dedicated email tools) | Native mail/calendar collaboration, deliverability and enterprise controls. | StoryForge adds approval-gated business email, inbound triggers, calendar feeds and audit around its workflows; no hosted mailbox or full collaboration parity. |
| Custom internal tools/scripts | Exact fit, low licence cost, full control. | StoryForge adds durability, validation, RBAC, audit, retries, UI and packaging; custom builds still compete for simple cases. |

### 8.3 Positioning and differentiation

StoryForge's defensible position is **private, auditable, local-first workflow and business operations with durable outputs**. The newest modules strengthen that position: approved email sends and inbound triggers, signed outbound webhooks and inbound triggers, controlled read-only SQLite queries in workflows/reports, report triggers and dated calendar overlays let a team connect internal and external events without moving core data or credentials to a cloud service.

The added surface does not make StoryForge a cloud collaboration suite. Email live deliverability, public webhook interoperability, Google Calendar sync, PostgreSQL/SQL Server adapters and enterprise identity/compliance remain gaps. The wedge is strongest for privacy-sensitive, regulated-adjacent or IP-sensitive teams, consultancies and internal operations groups with repeatable document, approval, scheduling and integration work; it is weaker for buyers needing broad SaaS connectors, mature cloud collaboration, SSO, certifications, 24/7 support or high-scale multi-tenant deployment.

### 8.4 Customer segments

| Segment | Fit | Main requirement or barrier |
| --- | --- | --- |
| Privacy-sensitive professional teams (legal, consulting, finance/healthcare-adjacent operations) | Good conceptual fit for local/private deployment, approvals, audit, email/webhook boundaries, calendar feeds and report generation. | Needs trust evidence, security review, support and industry-specific acceptance; StoryForge is not certified for regulated regimes. |
| Agencies and consultancies producing repeatable client documents | Good fit for typed packages, review/QA, branding, report triggers and XLSX/DOCX/PDF deliverables. | Needs reference customers, templates, onboarding and simple packaging/pricing. |
| Internal operations, scheduling and content teams | Fit for workflows plus operations tracking, reservations, private calendar overlays, approved email and reporting. | Competes with spreadsheets, bundled suites, BI and automation tools; switching cost is high; live email/calendar/webhook interoperability is limited. |
| AI engineering teams needing auditable orchestration | Fit for deterministic packages, provider neutrality, vault, approval gates, MCP and controlled database access. | Competes with frameworks and platform tooling; needs live provider proof and developer ecosystem. |
| Regulated enterprises | Low near-term fit without SSO, compliance certifications, support organization and incident-response evidence. | Requires a separate enterprise/compliance program and external audit budget. |

### 8.5 Pricing and deployment models

No pricing has been validated. Plausible commercial packaging is a self-hosted annual licence plus support, possibly with per-organization or per-seat components; there is no billing, metering or licence-enforcement code. The platform is local-first and single-host, so a self-hosted team licence fits the architecture better than usage-based cloud billing. Any pricing assumption in the scenarios is illustrative and not a forecast.

### 8.6 Deployment models and enterprise requirements

| Requirement | Current position | Commercial effect |
| --- | --- | --- |
| Self-hosted private deployment on a trusted LAN | Supported and documented: Local/Network modes, TLS, pairing, deployment guide, preflight, backup/restore, upgrade/rollback. | Strong fit for private deployments; full clean-machine walkthrough still pending; Windows rollback is local-only in CI. |
| Cloud SaaS multi-tenancy | Not built: one host owns one data directory and local organizations; no cloud sync, horizontal scale or tenant isolation. | Blocks SaaS business model without a separate engineering program. |
| Enterprise identity (SSO/SAML/OIDC/SCIM) | Not built for the application; MCP OAuth and local users/roles exist. | Blocks many enterprise buyers and raises security-review friction. |
| High availability, failover and scale | Single host and one run at a time; no HA/failover; reliability tests cover single-host load and recovery. | Enterprises expect HA, recovery targets/SLA and scale testing. |
| Backup and disaster recovery | Encrypted full-instance backup/restore with schedule/retention, Settings status/diagnostics and CI clean-instance drills on two OS, including reporting, calendar, email, webhook and database data; partial host and project backups remain narrower. | Needs documented RPO/RTO, off-host/offline storage, clean-machine restore validation and support ownership. |
| Compliance certifications | None verified: no SOC 2, ISO 27001, HIPAA or similar report; security overview explicitly disclaims compliance. | Blocks many regulated buyers; requires sustained audit effort and cost. |
| Rate limiting and abuse controls | General `/api` limiter plus persistent login/pairing limits, MCP/inbound/webhook/feed bounds and upload/report bounds; general buckets are in-memory per host process. | Hosted or internet-facing deployment would still need distributed quotas, WAF/DDoS protection and hardening. |
| Support, SLA and release cadence | Signing hooks, CI signing smoke, manual verified update-check CLI and CI upgrade/rollback exist; production certificate/trusted publisher/timestamp, Settings/diagnostics update card, auto-update and paid support/SLA are absent. | Required for paid team/enterprise contracts; support ownership is still a draft. |
| Billing, metering and licensing | Absent. | Needed for commercial packaging and usage-based pricing. |
| Document reporting and delivery | Definitions/templates, XLSX/DOCX/PDF, durable jobs, lineage, audit, triggers and UI exist; external delivery is absent. | Useful governed reporting asset; limited against suites with scheduled distribution and broad connectors. |
| Email and webhooks | Approval-gated email with local SMTP/IMAP, Gmail and Microsoft Graph providers, inbound polling/triggers; signed outbound webhooks and inbound trigger endpoints with UI. Live external acceptance is not recorded. | Strong private integration story when live acceptance is completed; competes with mature ESP/iPaaS suites on connectors and deliverability tooling. |
| Read-only databases | SQLite verify/schema/preview/execution, `database.query` step and reporting providers; PostgreSQL/SQL Server unavailable; no SQL UI. | Useful controlled data-access feature; limited enterprise data reach until approved adapters and live host acceptances exist. |
| Calendar interoperability | Native calendar/events/recurrence, authenticated `.ics` export and public subscription feeds verified locally; optional Google Calendar OAuth/outbound/two-way sync disabled by default and verified only with a fake provider. | Useful private scheduling and ICS bridge; live Google OAuth/sync, real subscriber import, attendee scheduling and full Microsoft 365/Google parity are not available or unverified. |

### 8.7 Adoption barriers, advantages and commercial conclusion

**Barriers to adoption:** missing connectors and marketplace; installed-base advantage of large vendors and bundled suites; local-first deployment is less convenient for buyers expecting a browser SaaS link; production signing/trusted publisher and update UX gaps; manual/local-mode accessibility and error-state limits remain; handover/ownership and legal confirmations pending; lack of SSO, compliance certifications and support organization; small team and vendor-risk concerns; unproven live provider/media output quality, physical mobile behavior, live email/webhook/Google Calendar interoperability and live database host acceptance; reporting lacks external delivery and broad format coverage; switching cost from incumbents.

The local-first research carried forward from revision 5 still supports a privacy/private-deployment wedge but does not prove buyers will pay a premium or accept the support burden. Privacy demand is fragmented; self-hosted AI exposure evidence shows misconfigured instances are an observed attack surface; representative adoption rates are not established. Security exposure strengthens the case for audited fail-closed defaults while raising buyer diligence on hardening.

## 9. Commercial scenarios

The three scenarios are deliberately different kinds of value. Scenario A is a technology asset sale today. Scenario B assumes a small, early commercial product. Scenario C assumes a mature platform with recurring revenue. Only the first is close to the current state; B and C are projections.

### 9.1 Scenario summary

| Item | A: Technology asset | B: Early commercial product | C: Established commercial platform |
| --- | --- | --- | --- |
| Valuation range | **$0.6M–$1.9M** (central **$1.1M–$1.2M**) | **$0.65M–$2.1M** (central about **$1.2M**) | **$18M–$55M** (central **$25M–$40M**) |
| Evidence level | Cost/market evidence, buyer-dependent | Mostly speculative operating assumptions with market multiples | Highly speculative; depends on scale, retention and capital |
| Revenue assumption | $0 | **$0.16M–$0.45M ARR** | **$5M–$10M ARR** |
| Customer assumption | None | 20–30 paying customers, ACV $8K–$15K | 100–250+ customers or mixed enterprise base |
| Required maturity | Current repository plus clean diligence, legal/brand clearance and production signing | Production-hardened, production-signed, supported, licensed product with references and live email/calendar/provider/webhook/database acceptance | Repeatable sales, enterprise readiness, compliance, support and ecosystem |
| Main risks | No market proof, alternative build, key person, IP diligence, live-verification gaps | Churn, support load, long sales cycles, competition, capital shortage | Incumbents, open-source alternatives, AI disruption, security incident, multiple compression |

### 9.2 Scenario A: Technology asset

**What is sold:** source code, architecture, tests, documentation, workflow packages, integration catalog, operations, reporting, calendar, email, webhooks, read-only database modules and design assets. The buyer may or may not hire the owner or team. No customer contracts, revenue or brand goodwill are included.

| Item | Assessment |
| --- | --- |
| Estimated valuation range | **$0.6M–$1.9M**; central **$1.1M–$1.2M** for an asset-only orderly sale. Strategic team-inclusive case could reach **up to about $2.6M+** if a specific buyer values the roadmap and retains key expertise. |
| Basis | Risk-adjusted cost approach and small pre-revenue market evidence. No revenue multiple applies. See §7. |
| Likely buyer profiles | (1) Workflow/AI orchestration vendor adding deterministic local execution, audit and human-approval features; (2) media/AI content tooling vendor adding review, QA and lineage; (3) professional-services or operations software vendor adding governance, reporting and private deployment; (4) enterprise IT/private-cloud vendor needing auditable workflow, document, scheduling and integration boundaries; (5) acqui-hire that values the engineering process and team. |
| Required product maturity | Current codebase after owner/legal licence and provenance confirmations, passing tests, dependency audit/SBOM, production-signed release or clear signing plan, demo scripts, architecture overview, known-limitations list and shortlist of integration gaps; live email/webhook/calendar/provider checks either completed or clearly disclosed. |
| Customer adoption assumptions | None. |
| Revenue assumptions | None. |
| Operating cost considerations | Low maintenance if the owner retains it; buyer absorbs integration and support costs. Maintenance is not free: dependencies, provider APIs, mail/calendar/webhook APIs, SQLite/authorization and security patches continue. |
| Major risks | Buyer can build a narrower alternative; no revenue proof; key-person dependence; code provenance/licence diligence; hidden verification gaps (live provider/media, email, webhooks, Google OAuth/sync, feed subscriber, calendar/email UI visual review, physical mobile, manual accessibility states, independent penetration test, production signing/update UX); PostgreSQL/SQL Server limitation; brand clearance/legal confirmations; technology obsolescence. |
| Milestones to reach the scenario | (1) Complete legal/provenance/owner confirmations and formal brand-clearance review; (2) reproducible build and production-signed demo package (or verified signing credentials); (3) live acceptance evidence for the modern modules or written disclosure; (4) capability and gap memo; (5) target buyer shortlist and outreach; (6) technical due diligence and negotiated asset purchase or team-inclusive deal. |

### 9.3 Scenario B: Early commercial product

**Assumptions (explicit and speculative):** StoryForge launches a supported, signed self-hosted team/enterprise edition 18–24 months after this baseline. It sells to a focused niche such as private AI content operations, audit-heavy workflow teams or document-heavy professional services. Pricing is an annual licence plus support, not usage-based cloud billing.

| Item | Assumption |
| --- | --- |
| Valuation range | **$0.65M–$2.1M**, central about **$1.2M** |
| Customer assumptions | 20–30 paying customers after 12–18 months of selling; small team and mid-market mix; 3–5 referenceable customers. |
| Pricing and revenue | ACV **$8,000–$15,000**; at 20–30 customers, ARR is **$0.16M–$0.45M**; gross margin about 75%–80% before allocating all engineering. |
| Operating costs | 3–5 FTE for engineering, support and sales/GTM at about **$180K–$220K fully loaded per FTE**: roughly **$0.54M–$1.10M per year** for payroll and overhead, plus tools, travel and marketing. Likely cash-negative while building. |
| Valuation method | Small private SaaS evidence: EV/revenue for deals under $5M has a median near **2.6x** (small sample; quartiles 1.7x–5.8x), corroborated by Berkery Noyes 2023–25 software M&A evidence where deals of **$10M–$160M** had a median **2.6x revenue** while deals above $160M had **5.4x**. FE International describes 2026 private SaaS broadly at 2x–7x ARR and sub-$5M businesses usually priced on SDE/profit, with **2.5x–4x SDE** under $1M ARR. Acquire.com reports a median profit multiple near **3.9x** and typical guidance of 1x–3x revenue for small businesses. SEG's 3Q26 public SaaS median was **4.1x EV/TTM revenue**, an upper cross-check that does not directly apply to a sub-$0.5M ARR private company. Source list and specific deals are in revision 5 §9.5 and §13.1. |
| Valuation arithmetic | $0.16M–$0.45M revenue × 1.7x–4.1x ≈ **$0.27M–$1.85M**. If the business reaches positive owner earnings of $100K–$200K, a 2.5x–4x SDE range gives **$0.25M–$0.80M**; a higher-growth strategic case with stronger retention and live acceptance could support the upper end of the **$0.65M–$2.1M** range. |
| Required maturity | Live-verified email/webhook/calendar/provider/media paths, production signing, support ownership, handover, legal clearance, reference customers, repeatable installation and upgrade experience. |
| Major risks | No validated pricing; long sales cycles; support load; competition from n8n/Windmill/Microsoft/Google; security incident; key-person risk; extension of the pre-revenue period. |

### 9.4 Scenario C: Established commercial platform

**Assumptions:** $5M–$10M ARR after roughly 4–6 years, 100–250+ customers or a mixed enterprise base, strong net retention and a mature sales/support/compliance organization. This is a speculative projection, not a forecast.

**Valuation range:** **$18M–$55M**, central **$25M–$40M**, corresponding to roughly 3x–5.5x ARR at the midpoint of the assumed scale, with wide dispersion based on growth, retention, concentration and market conditions. The new email/webhook/database/calendar modules could support a larger enterprise price point, but without live acceptance, SSO/compliance and customer proof this remains speculative. Scenario C is unchanged from revision 5.

### 9.5 Transaction and public-market cross-check (research carried forward)

Revision 5 research shows both low-multiple and high-multiple software deals. Broad software M&A medians around **2.6x revenue** for small deals, small private SaaS guidance around **2x–7x ARR**, and public SaaS at **4.1x EV/TTM revenue** in 3Q26 provide cross-checks. Specific private transactions vary widely; no reliable benchmark exists for a pre-revenue, multi-stack platform of this size. The external source list and deal details are preserved in [revision 5 §9.5 and §13.1](storyforge-full-platform-valuation-2026-12-26.md) and are not re-researched for this two-day update.

## 10. Remaining development, 1.0 readiness and external dependencies

### 10.1 Readiness against intended 1.0 areas

| Area | Local status | Remaining gap before production claim |
| --- | --- | --- |
| Workflow packages, builder and durable runs | Implemented and tested. | Live model quality; broader package acceptance. |
| Organizations, RBAC, agents and Network mode | Implemented and tested. | SSO/SAML/SCIM, enterprise identity integration, independent security review. |
| Operations | Implemented and tested, including report rules. | Live connectors, enterprise scale, support operations. |
| Reporting | Implemented: preview, jobs, XLSX/DOCX/PDF, triggers, lineage, UI. | External delivery, scheduler extensions, cross-platform pixel parity, live examples. |
| Platform calendar | Implemented locally, feeds and optional Google path. | Live Google OAuth/sync, real subscriber import, attendee/recurring inbound parity. |
| Platform webhooks | Implemented locally with outbound/inbound tests. | Live public-HTTPS delivery, real receiver/sender interoperability, production ops evidence. |
| Email workflow and providers | Implemented locally with fake providers/local TLS servers. | Live Gmail/Microsoft OAuth, real SMTP/IMAP deliverability, trusted relay/DNS authentication, mailbox acceptance. |
| Read-only databases | SQLite implemented and tested locally; workflow/reporting integration. | PostgreSQL #1162 and SQL Server #1163 need approved dependencies; no `/databases` UI; live external database host acceptance not recorded. |
| Packaging, backup, signing, upgrade | Hooks and smoke tests implemented. | Production code-signing certificate/trusted publisher/update metadata, full clean-machine acceptance. |

### 10.2 External-dependent backlog: closed issues are relocation, not completion

The external-dependency register at [docs/backlog/README.md](../../backlog/README.md) now includes live email provider/inbox acceptance alongside the previous items: independent penetration test (#971), live provider/media acceptance (#975), production signed releases (#979), physical Android/iOS verification (#980), role-based guide final acceptance (#985), handover/support package (#986), owner/legal licence confirmations (#997), live Google Calendar/feed acceptance (C7–C10). PostgreSQL (#1162) and SQL Server (#1163) remain open internal issues because they need an approved driver/parser dependency and licence/SBOM decision; they are not complete.

### 10.3 Conditional and future scope

Conditional upside includes live acceptance and remediation for email, webhooks, calendar, providers and clean machines; approved PostgreSQL/SQL Server adapters; external report delivery; SSO/SAML/OIDC/SCIM; enterprise compliance and support; and a cloud/multi-tenant program. Each requires separate decisions, engineering and budgets. None is included in the current replacement-cost baseline except where implementation already exists.

## 11. Methodology, assumptions, risks and confidence levels

### 11.1 How each estimate was calculated

Replacement cost is a bottom-up subsystem estimate cross-checked against repository line/file counts, test volume, integration boundaries and security requirements. Lines of code are a sizing input, not a direct price formula. Scenario rates apply loaded US labor assumptions and utilization. Asset value applies buyer-alternative, market-proof and verification discounts plus strategic-fit upside. Commercial scenarios B and C are explicit speculative cases anchored to small SaaS and public-market multiples; Scenario A is the only value close to the current pre-revenue state.

### 11.2 Financial terms and conventions

All amounts are USD; approximate values are rounded. Person-month and FTE definitions are in §3.1. "Asset-only orderly sale" assumes a negotiated sale with reasonable diligence and no customer contracts. "Strategic team-inclusive upside" assumes a buyer values the roadmap and retains key expertise; it is conditional, not a base value. "Potential commercial enterprise value" combines a revenue business today and scenario outcomes; no forecast is asserted.

### 11.3 Evidence reliability

Repository metrics, test counts and CI gates are high-confidence because they come from the tracked tree and observed CI run `52273399160`. Capability status is verified against code, docs and tests, with live external paths explicitly marked unverified. Labor, replacement-cost and asset-value estimates carry medium and low-to-medium confidence. External market research was not refreshed for this two-day update; it is carried forward from revision 5 with source links.

### 11.4 Confidence levels and factors that could change estimates

Confidence falls when assumptions move to buyer fit, pricing, retention and external acceptance. Factors that could raise value include live acceptance evidence, reference customers, production signing, SSO/compliance, approved PostgreSQL/SQL Server adapters and an independent security review. Factors that could lower value include security findings, maintenance burden, key-person loss, failed external acceptance, legal/provenance issues and stronger low-cost competitors.

## 12. Baseline comparability and reassessment

### 12.1 Baseline record

This report is revision 6, assessed on 28 December 2026 against `main` at `a4cc29b1`. Test counts come from CI run `52273399160` on the same commit. The report was written before the README refresh was merged; README changes do not change application/test counts. Earlier valuation baselines remain linked in §13.2.

### 12.2 Delta since revision 5

| Dimension | Revision 5 (26 Dec, `9a457e6`) | Revision 6 (28 Dec, `a4cc29b1`) | Change |
| --- | --- | --- | --- |
| Commits | 583 | 600 | +17 |
| Handwritten C# production | 169,700 lines / 590 files | 225,511 lines / 697 files | +55,811 lines / +107 files, including new domain modules and host routes |
| Python production | 33,540 lines / 128 files | 34,383 lines / 128 files | +843 lines |
| UI TS/TSX production | 55,615 lines / 330 files | 62,488 lines / 345 files | +6,873 lines / +15 files |
| UI generated schema | 30,905 lines | 40,533 lines | +9,628 lines |
| Application API paths / methods | 301 paths / 392 methods | 364 paths / 489 methods | +63 paths / +97 methods |
| Runtime API paths / methods | 32 paths / 35 methods | 38 paths / 44 methods | +6 paths / +9 methods |
| Built-in step types | 18 distinct step-type IDs | 20 distinct step-type IDs (21 versioned definitions, because `text.review` has 1.0.0 and 1.1.0), including `report.generate` and `database.query` | Expanded workflow surface |
| Primary tests (unique) | 3,294 | 3,556 | +262 |
| Browser E2E tests | 22 | 25 | +3 |
| CI checks | 17 | 17 | Same gate count; current run all green |
| Realistic replacement cost | $2.925M central | $3.32M central | +$395k (+13.5%) |
| Software asset value | $0.5M–$1.7M (central $1.0M–$1.1M) | $0.6M–$1.9M (central $1.1M–$1.2M) | Higher scope, still pre-revenue |
| Commits/delivery scope | Calendar, reporting, secret hardening, maintainability splits | Webhooks, email providers/inbound, SQLite databases, report triggers, dated overlays, README refresh | New live-acceptance and database dependency gaps |
| External acceptance | 1.0 gaps plus calendar live gaps | Same plus email, webhook and SQLite-host/live gaps; PostgreSQL/SQL Server explicitly open | More unverified external surface |

### 12.3 Reassessment triggers and delta template

Reassess when: live email/calendar/webhook/provider acceptance is recorded; PostgreSQL/SQL Server dependency decisions are approved or rejected; an independent penetration test or legal/licence confirmation completes; production signing and clean-machine acceptance are recorded; a customer, contract or revenue exists; or a major architecture, dependency or security change lands. Use the same four headline measures, baseline metrics, test counts, CI check count, external-backlog status and valuation bridge so revisions remain comparable.

## 13. Sources and repository evidence

### 13.1 External sources and research

External market, transaction, competitor pricing, labor and local-first adoption research was retrieved on 21–26 December 2026. The full source list (S1–S74), including BLS labor benchmarks, SaaS M&A benchmarks, competitor pricing, workflow-market estimates and privacy/self-hosting research, is recorded in [revision 5 §13.1](storyforge-full-platform-valuation-2026-12-26.md). No new external market sources were retrieved for this 28 December update; revision 6 carries those sources forward and does not claim newer market evidence.

### 13.2 Repository evidence

- Code and metrics: `dotnet/src/` and `dotnet/tests/`, `src/inference/`, `tests/`, `scripts/`, `ui/src/`, `ui/e2e/`, `integrations/`, `workflows/` and `archive/workflows/` at `a4cc29b1`; see §2.1 for line/file measurements.
- Contracts and CI: [`openapi.app.json`](../../../openapi.app.json), [`openapi.json`](../../../openapi.json), [`.github/workflows/ci.yml`](../../../.github/workflows/ci.yml), [`tests/unit/test_ci_gates.py`](../../../tests/unit/test_ci_gates.py), `.github/nightly-review-baseline.json` and CI run `52273399160`.
- Documentation and guides: [documentation index](../../README.md), [`README.md`](../../../README.md), [`dotnet/README.md`](../../../dotnet/README.md), [`ui/README.md`](../../../ui/README.md), [`workflows/README.md`](../../../workflows/README.md), [external-dependency backlog](../../backlog/README.md), [email workflow guide](../../email-workflow.md), [webhook operations](../../webhooks.md), [workflow authoring guide](../../workflow-authoring.md), [operator guide](../../operator-guide.md), [administrator guide](../../admin-guide.md), [getting started](../../getting-started.md), [security overview](../../security-overview.md), [compatibility policy](../../compatibility.md), [provenance register](../../provenance.md), [handover](../../handover.md) and [support](../../support.md).
- Design records added or active for the new scope: [platform webhooks](../../design/platform-webhooks.md), [report generation triggers](../../design/report-generation-triggers.md), [dated source records](../../design/dated-source-records.md), [email integration foundation](../../design/email-integration.md), [read-only database connectivity](../../design/read-only-databases.md), [platform calendar](../../design/platform-calendar.md), [document reporting services](../../design/document-reporting-services.md) and [business operations layer](../../design/business-operations-layer.md).
- Prior reports and evidence: [revision 5](storyforge-full-platform-valuation-2026-12-26.md) (full external source list and platform-calendar valuation), [revision 4](storyforge-full-platform-valuation-2026-12-25.md), [revision 3](storyforge-baseline-valuation-2026-12.md), [revision 2](storyforge-baseline-valuation-2026-12-revision-2.md), [revision 1](storyforge-baseline-valuation-2026-12-revision-1.md), [valuation improvement roadmap](storyforge-valuation-improvement-roadmap-2026-12.md), [evaluation remediation](evaluation-remediation-2026-12.md), [platform calendar interoperability verification](../platform-calendar-interoperability-verification.md), [reporting POC evidence](reporting-poc-evidence.md), [reporting audit durability](reporting-audit-durability.md), [PDF renderer verification](pdf-renderer-verification.md), [full-instance backup](../full-instance-backup.md), [vault recovery](../vault-recovery.md), [signing acceptance](../signing-acceptance.md), [reliability and load](reliability-load-2026-12.md), [upgrade and rollback acceptance](../upgrade-rollback-acceptance.md), [accessibility verification](../accessibility-verification.md), [live provider acceptance](../live-provider-acceptance.md), [quality coverage baseline](../../quality/coverage.md) and [provider acceptance requirements](../../provider-acceptance-requirements.md).

This report is an engineering research estimate, not an appraisal, fairness opinion, legal opinion, investment recommendation or sale-price promise.
