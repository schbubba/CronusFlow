# StoryForge full-platform valuation assessment — December 2026 (revision 7)

**Assessment date:** 31 December 2026 (revision 7; first baseline 21 December 2026)

**Assessment type:** Full-platform valuation update with fresh analysis of current capabilities, maintainability, validation evidence and newly retrieved market and labor research. Revision 7 covers the organization registry, hierarchy, structure, governance and templates; workforce and AI workforce; EF Core persistence and module data projects; optional read-only PostgreSQL and SQL Server adapters; the UI component-domain and SCSS architecture migration; the refreshed README set; current repository metrics; and latest CI and local validation results.

**Repository baseline:** `main` at commit `1ebb4d1a` (30 December 2026). Source, test and documentation metrics come from that tree before this report was added. Test counts come from the successful 17-check CI run `52863778733` on PR head `0684f358` (merged as `1ebb4d1a`; application and test trees match). The main-push run `52868729406` on `1ebb4d1a` failed the C# client job on attempts 1 and 2 while the other 16 checks passed on attempt 2; see §6.1.

**Currency:** US dollars (USD), unless stated otherwise.

**Revision note:** Revision 7 replaces the two-day metric-only update pattern of revision 6 with a full reassessment. It corrects revision 6's statement that PostgreSQL and SQL Server read-only adapters were unimplemented: both adapters are now implemented as optional external read-only paths with approved dependencies and licence review, while SQLite remains the default and host metadata stores remain SQLite. It adds the implemented organization hierarchy, organization/workforce/governance/templates, EF Core persistence layer, UI architecture migration and README refresh, and refreshes external market, transaction, pricing, labor and local-first demand research on 31 December 2026. There are still no customers, revenue, retention or independent commercial validation.

Earlier snapshots remain [revision 6](archive/storyforge-full-platform-valuation-2026-12-28.md), [revision 5](archive/storyforge-full-platform-valuation-2026-12-26.md), [revision 4](archive/storyforge-full-platform-valuation-2026-12-25.md), [revision 3](archive/storyforge-baseline-valuation-2026-12.md), [revision 2](archive/storyforge-baseline-valuation-2026-12-revision-2.md), [revision 1](archive/storyforge-baseline-valuation-2026-12-revision-1.md) and the [valuation improvement roadmap](archive/storyforge-valuation-improvement-roadmap-2026-12.md).

**Scope and status:** This is a research and documentation report. It does not change application code, database schemas, configuration or behavior, and it does not create issues or milestones. It is not a formal appraisal, fairness opinion, investment recommendation or sale-price promise. All projections are uncertain.

> **Scope decisions retained from 23 December 2026:** The owner retained StoryForge and cleaned user-visible legacy naming; compatibility paths remain. `short-drama-episode` and `short-drama-production` are archived under `archive/workflows/` and excluded from default distributions. Core 1.0 remains the workflow builder, organizations, general workflows, operations, document reporting and the platform calendar, now extended by platform webhooks, email workflow, read-only database connectivity, organization hierarchy/structure/governance/templates, and workforce/AI workforce. The ten external-dependent backlog issues were closed as backlog relocation on 25 December 2026; closure is **not** a completion claim for live providers, production signing, physical devices, clean-environment acceptance, penetration testing or legal review.

**Evidence labels used in this report:**

- **Verified:** The capability exists in the repository and passes automated tests or CI gates observed on the matching tree.
- **Partially verified:** The code and tests exist, but at least one important production path is not exercised by automated tests or observed in CI.
- **Prototype or incomplete:** A narrow implementation exists, but it is not complete for production use.
- **Designed only:** A design document exists, but the capability is not built.
- **Planned:** Future or backlog work with no implementation.

## 1. Executive summary

StoryForge remains a substantial, process-heavy, local-first software platform and is still not a commercial business. Replacement cost rose again with the organization, workforce, governance, template, persistence-layer and adapter work merged before 30 December. Demonstrated market value is still effectively zero because there are no customers, revenue or validated pricing. The strongest asset value is in the breadth and discipline of the implemented platform, not in any proven earning power.

### 1.1 Four headline numbers

| Measure | Estimate | Basis and confidence |
| --- | --- | --- |
| **Replacement cost** (independent professional team, loaded labor) | Optimistic **$1.9M–$2.6M** (central **$2.2M**); Realistic **$3.4M–$4.4M** (central **$3.9M**); Conservative **$6.2M–$8.8M** (central **$7.7M**) | Bottom-up subsystem estimate, 133.55 to 287.23 productive person-months. Excludes hardware, provider usage, legal work, certification audits, signing credentials and sales. **Medium confidence.** |
| **Traditional development timeline** | **21 months** (about 7.1 FTE), **27 months** (about 8.0 FTE), or **36 months** (about 9.5 FTE), with ranges of about 19–23, 24–30 and 32–40 months | Staffed effort with onboarding, coordination, review and stabilization. **Medium confidence.** |
| **Software asset value** (pre-revenue IP and technology) | **$0.7M–$2.2M**; central estimate about **$1.3M–$1.4M** | Risk-adjusted cost and market evidence. About 18%–57% of realistic replacement cost. Strategic and team-inclusive upside is conditional on buyer fit. **Low-to-medium confidence.** |
| **Potential commercial enterprise value** | Today as a revenue business: **effectively $0** (no customers or revenue). Scenario A technology sale: **$0.7M–$2.2M** (central $1.3M–$1.4M). Scenario B early product: **$0.65M–$2.1M** (central about $1.2M). Scenario C established platform: **$18M–$55M**, central **$25M–$40M** | Scenario B assumes $0.16M–$0.45M ARR. Scenario C assumes $5M–$10M ARR with strong retention. B and C are speculative projections, not forecasts. **Low confidence for projections.** |

### 1.2 Key findings

- **The platform is broad and now spans twelve host SQLite stores.** Handwritten production code is about 388,200 lines across C# (279,585 lines in 892 files, excluding 16,825 lines of generated client in 206 files), Python (34,415 lines in 128 files) and TypeScript/TSX (74,203 lines in 376 files, excluding the generated API schema), plus 3,037 SCSS lines in 25 files, about 227,500 lines of unit/component test code (C# 150,219; Python 37,667; UI 39,661), 4,733 lines of browser E2E code (21 files), 54,002 lines of generated UI API schema, 43 YAML files for five default workflow packages (plus 41 archived package YAML files), 21 integration definitions, 33 active design documents (27,331 lines; 40 including archived), 116 Markdown files under `docs/` before this report (53,904 lines) and 146 tracked Markdown files (58,898 lines).
- **Organization hierarchy, structure, governance and templates are implemented and locally verified.** `StoryForge.Organization` owns the canonical registry in `organization.db` (migrations 1–6) with a sync outbox and verify command; metadata-only hierarchy rules (active parent, maximum depth 8, removal blocked while children exist); structure units with effective-dated history and relationships; governance roles, responsibilities, authorities and assignments; and organization templates with immutable versions, adoptions and update proposals. Host security endpoints and UI pages are present. Automatic conversion of legacy records, template provisioning/marketplace behavior and full HR are not built; governance and template records never grant StoryForge application permissions.
- **Workforce and AI workforce are implemented and locally verified.** `StoryForge.Workforce` owns `workforce.db` (migrations 1–3) for human members, engagements, contacts, optional login links and end actions; jobs/versions, positions, vacancies, assignments and a reporting chart; and AI agent definitions, workforce agents, capabilities, service bindings, lifecycle and assignments. The `workforce bridge` previews, applies and reverts projections and **never changes security state**; workforce records do not grant application permissions. HR, payroll, benefits and timekeeping are not implemented. UI/API surfaces exist.
- **EF Core persistence is now adopted across module stores.** `StoryForge.Data` provides shared persistence infrastructure; `Operations.Data`, `Reporting.Data`, `Calendar.Data`, `Email.Data`, `Webhooks.Data`, `Databases.Data`, `Organization.Data` and `Workforce.Data` own EF migrations, with optional PostgreSQL provider projects (`StoryForge.Data.PostgreSql`, `StoryForge.Databases.Data.PostgreSql`). There are 40 module migration files across calendar (3), databases (1 SQLite + 1 PostgreSQL), email (3), operations (15), organization (6), reporting (5), webhooks (3) and workforce (3). `runs.db`, `app.db`, audit, rate limits, Python inference state and the vault remain outside EF. The migration also preserves raw SQL where needed and uses a shared SQLite migration mechanism without a complete ledger, so the persistence layer is mixed rather than fully uniform.
- **Optional read-only PostgreSQL and SQL Server adapters are implemented.** Revision 6 described these as unimplemented; that is now corrected. `StoryForge.Databases` uses approved Npgsql 10.0.4, PgSqlParser 2.1.0, Microsoft.Data.SqlClient 7.1.2, ScriptDom 180.154.0 and Npgsql.EntityFrameworkCore.PostgreSQL 8.0.11 dependencies, with an owner-approved narrow licence exception for `Microsoft.Data.SqlClient.SNI.runtime` 7.1.2 recorded on 2026-12-28. The adapters are optional, fail-closed, parser-backed read-only paths for external data sources. Local opt-in integration checks passed on 2026-12-28 against PostgreSQL 16.16 and SQL Server 2022 containers; **live external host acceptance is not recorded**, there is no generic SQL route or `/databases` UI, and host metadata stores remain SQLite.
- **Report triggers and dated calendar overlays remain in scope.** Reporting supports on-demand, Operations time-schedule, Operations business-event and workflow `report.generate` generation with durable provenance, idempotency, human authority, attempts and retention; external delivery is still absent. Dated source records project into opt-in read-only calendar overlays with deep links. Live Google OAuth/sync and real feed-subscriber import remain unverified.
- **The application API grew to 466 OpenAPI path keys.** `openapi.app.json` has 463 `/api/` path keys and 631 methods, including 25 calendar-related, 40 reporting, 27 email, 16 webhook, 12 database, 161 organization-related, 51 workforce and 32 template-related path keys (category counts overlap). The Python runtime contract has 38 paths and 44 methods. The built-in workflow catalogue has 20 distinct step types (21 versioned definitions), and the MCP gateway exposes 23 tools.
- **UI maintainability improved, with a larger test surface.** The React client uses component-domain folders and an SCSS foundation (25 files, 3,037 lines, no flat CSS). UI tests are **648 in 99 files**; browser E2E remains **25**. The shared generated API schema grew to 54,002 lines, and all 31 READMEs were reviewed in the merged README refresh (12 READMEs plus `docs/inference-service.md` updated in PR #1285).
- **Automated verification remains strong with 17 CI checks.** All 17 checks passed on PR head `0684f358` in CI run `52863778733`: 1,562 Python tests passed on Ubuntu (8 skipped), 1,559 on Windows (11 skipped), 1,565 .NET host tests passed (6 skipped) plus 69 client, 6 stub and 7 contract tests (1,647 .NET total), 648 UI tests in 99 files and 25 browser E2E tests. Counting the shared Python suite once gives **3,857 primary tests plus 25 browser E2E tests**, up from 3,556 plus 25 in revision 6. The main-push run `52868729406` on `1ebb4d1a` failed the C# client job on attempts 1 and 2 while the other 16 checks passed on attempt 2; see §6.1.
- **Maintainability load grew with the scope.** The checked-in nightly maintainability baseline still contains **24 suppressions**, all expiring **2027-03-31**. The repository now has 25 .NET projects (including 11 Data projects), 40 module migrations and 12 host SQLite stores, plus Python `inference.db` and the vault. The committed coverage baseline records Python 88.02%, .NET 84.79% and UI 81.83% with a 2-point tolerance, but its measurement dates and test counts are stale relative to the current suite. Some design status headers are stale: `storyforge-data-ef-core.md` is marked proposed and `organization-workforce-governance.md` says nothing is implemented yet despite shipped code.
- **External acceptance is still incomplete.** No live provider/media acceptance run, independent penetration test, production code-signing certificate/trusted metadata, physical mobile device verification, full clean-environment walkthrough, second-reviewer handover review or owner/legal licence confirmation exists. Live email OAuth/SMTP/IMAP and trusted-relay DNS evidence, public-HTTPS webhook delivery, Google Calendar sync/subscriber import, and live PostgreSQL/SQL Server host acceptance remain unrecorded. The optional database dependencies also expand supply-chain diligence.
- **The history is not a human-effort baseline.** The repository records **641 commits from 5 to 30 December 2026**. Earlier commits carry AI-assistant attribution. The compressed history shows rapid assisted development, not a traditional team timeline.
- **Fresh research still shows large adjacent markets and a wide transaction range.** Market estimates range from about **$14.96B to $34.05B in 2026** depending on definition. Public SaaS traded at a **4.1x EV/TTM revenue median in 3Q26** (107 companies), while 2026 private software transactions showed a **3.48x revenue median across 19 deals**; 2015–2025 small SaaS under $5M revenue had a **2.6x revenue median**, and Acquire reported a **3.9x net-income multiple in 2025**. Competitor entry pricing is roughly **$9–$20 per user/month** for work management and **$12–$20 per month** for hosted automation entry tiers. Self-hosted demand evidence remains survey-based and fragmented.
- **Replacement cost is still not asset value.** A buyer can build a narrower alternative, license a competitor or wait. Without customers, recurring revenue, cleared brand/legal rights and independent security evidence, the asset range stays far below replacement cost.
- **The strongest commercial wedge is broader but still unproven.** Private, auditable, local-first workflow, operations, document, calendar, email, webhook, controlled database, organization governance and workforce work is a coherent niche. The added modules increase surface area and integration expectations; they do not remove the need for live acceptance, support, security review and customers.

### 1.3 Confidence at a glance

| Topic | Confidence | Why |
| --- | --- | --- |
| Repository metrics, test counts, CI gates | **High** | Counted from tracked files at `1ebb4d1a` and observed in CI run `52863778733` on matching application/test tree `0684f358`. |
| Existing capability status | **High to medium** | Checked against code, documentation, reports and tests; live provider, email, calendar OAuth/sync, public webhook, external database host, physical-device and production-signing paths are not exercised. |
| Replacement cost and timeline | **Medium** | Bottom-up estimate with explicit ranges; productivity and scope assumptions can move results by 25%–40%. |
| Software asset value | **Low to medium** | No revenue and few direct comparable sales; value depends on buyer fit. |
| Commercial scenarios B and C | **Low** | Speculative customer, pricing and retention assumptions. |
| External market and transaction research | **Medium** | Reputable secondary research retrieved 31 December 2026; definitions vary, private-deal samples are small and survey evidence has self-selection or sponsorship limits. |

## 2. Current platform capability inventory

### 2.1 Repository baseline metrics

Metrics are for source tree `1ebb4d1a` (30 December 2026), before this report was added. Line counts include blank lines and comments. Test counts come from CI run `52863778733` on PR head `0684f358`.

| Metric | Value | Notes |
| --- | --- | --- |
| Repository history | 641 commits, 5–30 December 2026 | Rapid, AI-assisted build history. |
| Handwritten C# production code | 279,585 lines in 892 `.cs` files | App 135,401/435; Operations 8,332/33 + Operations.Data 28,219/58; Reporting 9,588/45 + Reporting.Data 4,770/16; Calendar 3,697/20 + Calendar.Data 5,647/15; Conductor 18,907/57; Organization 9,017/15 + Organization.Data 7,910/21; Core 6,802/53; Databases 6,452/16 + Databases.Data 3,391/12 + Databases.Data.PostgreSql 358/3; Workforce 5,704/9 + Workforce.Data 5,130/10; Webhooks 2,012/10 + Webhooks.Data 5,379/17; Email 1,368/8 + Email.Data 6,068/13; Data 2,113/8 + Data.PostgreSql 316/3; Client 1,924/7; Contracts 1,080/8. Excludes 16,825 generated client lines in 206 files. |
| C# test code | 150,219 lines in 230 `.cs` files | Five test projects; CI runs four offline suites with 1,647 passing tests (1,565 StoryForge host, 69 client, 6 stub, 7 contract); host has 6 skipped. |
| Python production code | 34,415 lines in 128 `.py` files | FastAPI inference, providers, media, MCP, storage, security and secret helpers. |
| Python test and helper code | 37,667 lines in `tests/` (103 `.py` files); 14,424 lines in `scripts/` | 11,026 Python, 1,532 shell and 1,851 PowerShell script lines plus other script files. |
| UI production code | 74,203 lines in 376 TS/TSX files | Excludes test files and generated schema; includes organization hierarchy, workforce, governance/template pages, calendar, reporting, email, webhooks and operations screens. Plus 3,037 SCSS lines in 25 files (no flat CSS) and 54,002 lines in the generated API schema. |
| UI test code | 39,661 lines in 99 test files; 4,733 lines in 21 browser E2E spec/support files (11 spec files) | Vitest and Testing Library; 648 UI tests in 99 files; 25 Playwright browser E2E tests. |
| Organization subsystem | `StoryForge.Organization` 9,017 lines/15 files; `Organization.Data` 7,910 lines/21 files; host security/org endpoints and organization UI | Separate `organization.db` migrations 1–6; canonical registry with sync outbox/verify, metadata-only hierarchy, structure units/history/relationships, governance roles/responsibilities/authorities/assignments, templates with immutable versions/adoptions/update proposals; 161 organization-related app path keys (includes template/position overlap). |
| Workforce and AI workforce subsystem | `StoryForge.Workforce` 5,704 lines/9 files; `Workforce.Data` 5,130 lines/10 files; host Security/Workforce endpoints and workforce UI | Separate `workforce.db` migrations 1–3; human members/engagements/contacts/optional login links/end actions, jobs/versions/positions/vacancies/assignments/reporting chart, AI agent definitions/agents/capabilities/service bindings/lifecycle/assignments; `workforce bridge` preview/apply/revert; 51 workforce-related app path keys. Does not grant permissions or change security state. |
| EF Core persistence layer | 11 Data projects totaling about 69,301 C# lines; 40 module migration files | `StoryForge.Data` 2,113/8 + Data.PostgreSql 316/3; Operations.Data 28,219/58 (15 migrations); Reporting.Data 4,770/16 (5); Calendar.Data 5,647/15 (3); Email.Data 6,068/13 (3); Webhooks.Data 5,379/17 (3); Databases.Data 3,391/12 (1) + Databases.Data.PostgreSql 358/3 (1); Organization.Data 7,910/21 (6); Workforce.Data 5,130/10 (3). |
| Platform webhooks subsystem | `StoryForge.Webhooks` 2,012 C# lines/10 files + `Webhooks.Data` 5,379/17; host `Web/Webhooks` 6,147 lines/17 files; 16 webhook-related app API paths | `webhooks.db`; outbound signed deliveries, inbound HMAC receiver, trigger jobs and Webhooks UI. |
| Email workflow subsystem | `StoryForge.Email` 1,368 C# lines/8 files + `Email.Data` 6,068/13; host `Web/Email` 12,806 lines/51 files; 27 email app API paths | `email.db` migrations 1–3; local SMTP/IMAP, Gmail, Microsoft Graph, inbound ingestion, quarantine and triggers; Email page. |
| Read-only database subsystem | `StoryForge.Databases` 6,452 C# lines/16 files + `Databases.Data` 3,391/12 + `Databases.Data.PostgreSql` 358/3; host `Web/Databases` 5,672 lines/21 files; 12 database-related app API paths | `databases.db`; SQLite adapter/authorizer, saved queries, optional PostgreSQL/SQL Server read-only adapters, workflow step and reporting providers; no `/databases` UI or generic SQL route. |
| Platform calendar subsystem | `StoryForge.Calendar` 3,697 C# lines/20 files + `Calendar.Data` 5,647/15; host `Web/Calendar` 14,767 lines/44 files; 25 calendar-related app API paths | `calendar.db` migrations 1–3, feeds, optional Google sync, dated overlays and Calendar UI. |
| Document reporting subsystem | `StoryForge.Reporting` 9,588 C# lines/45 files + `Reporting.Data` 4,770/16; host `Web/Reporting` 9,078 lines/34 files; 40 reporting-related app API paths | `reporting.db` migrations 1–5, including trigger provenance and cleanup; XLSX/DOCX/PDF renderers, isolated PDF worker and Reporting UI. |
| Workflow packages and YAML | 5 default packages; 43 YAML files; 2,044 lines. Plus 2 archived story packages: 41 YAML files; 1,886 lines. | Default packages are `evaluate-retry-example`, `example-story`, `freelancer-onboarding-kit`, `statement-of-work` and `workflow-idea-research`. |
| Integration definitions | 21 YAML definitions, 990 lines | 11 inference providers and 10 media providers, including deterministic fakes. |
| Application API | 466 path keys in `openapi.app.json` (463 `/api/` paths, 631 methods) | Checked-in contract; drift gate in CI. Includes calendar, reporting, email, webhook, database, organization, workforce and template path keys with overlap. |
| Runtime API | 38 path keys, 44 methods in `openapi.json` | Python inference/media wire contract with drift gate, including calendar and integration admin secret routes. |
| MCP tools | 23 tools | 11 workflow/project/run/artifact tools, 9 operations read tools and 3 confirmed operations writes; plus resources and one prompt. |
| Design documents | 33 active files under `docs/design/` (27,331 lines) plus 7 archived files (2,833 lines) | Active designs include organization/workforce/governance, hierarchy, RBAC, EF Core data boundaries and UI component/SCSS architecture. |
| Documentation | 116 Markdown files under `docs/` before this report, 53,904 lines; 146 tracked Markdown files, 58,898 lines; reports/archive recursive 35 files, 12,710 lines | All 31 READMEs reviewed in the README refresh merged at `1ebb4d1a`. |
| Automated tests passed in CI | **3,857** primary tests plus **25** browser E2E | Python Ubuntu 1,562 passed/8 skipped; Windows 1,559 passed/11 skipped (same suite not double-counted); .NET 1,647; UI 648 in 99 files. CI run `52863778733` on `0684f358`. |
| CI checks | **17** | Python tests (Ubuntu/Windows), Ruff, dependency audit, OpenAPI drift, C# client, UI, Browser E2E, package build, package smoke (2 OS), full backup acceptance (2 OS), upgrade/rollback (Linux), release signing smoke (2 OS), SBOM and licence inventory. |

### 2.2 Current architecture and boundaries

The current code is a three-layer, local-first application. It is not a cloud multi-tenant service. One host owns one data directory. Runs execute one at a time from a durable SQLite store. The Python runtime has no project state. Domain modules own separate SQLite stores through EF Core `.Data` projects or explicit stores; the host composes them, serves the API and owns cross-store actions through explicit host services.

```text
Clients
  Desktop browser, Capacitor shell, CLI, API clients, webhook receivers and senders,
  calendar feed subscribers, MCP clients
        |  HTTP/HTTPS + SSE; MCP over stdio or /mcp; public tokenized .ics feed
        v
StoryForge.App (.NET 8 host, composition root)
  Web API (/api) + static UI + auth/TLS + SSE
  StoryForge.Core       workflow, project, artifact contracts
  StoryForge.Data       shared EF Core persistence infrastructure
  StoryForge.Conductor  package discovery, validation, run lifecycle
  StoryForge.Operations + Operations.Data
  StoryForge.Reporting  + Reporting.Data
  StoryForge.Calendar   + Calendar.Data
  StoryForge.Email      + Email.Data
  StoryForge.Webhooks   + Webhooks.Data
  StoryForge.Databases  + Databases.Data (+ optional PostgreSQL provider)
  StoryForge.Organization + Organization.Data
  StoryForge.Workforce  + Workforce.Data
  Optional PostgreSQL/SQL Server read-only adapters (external queries only)
  InferencePlatform.Client -> Python runtime (HTTP/HTTPS)
  Security audit service (in-process; loopback or authenticated remote listener)
  Diagnostics, settings, backups, CLI (workflow, project, audit, reporting, workforce, web)
        |
        +--> data/runs.db        projects, runs, steps, artifacts, approvals, batches, QA (outside EF)
        +--> data/app.db         users, roles, agents, tokens, connections, grants (outside EF)
        +--> data/audit.db       append-only hash-chained security audit log (outside EF)
        +--> data/operations.db  operations kernel (EF)
        +--> data/reporting.db   report definitions, templates, jobs, triggers, snapshots (EF)
        +--> data/calendar.db    calendars, events, feeds, sync bindings and outbox (EF)
        +--> data/email.db       email connections, drafts, approvals, sends, inbound (EF)
        +--> data/webhooks.db    subscriptions, deliveries, endpoints, receipts, triggers (EF)
        +--> data/databases.db   read-only connection metadata and saved queries (EF)
        +--> data/organization.db organization registry, hierarchy, governance, templates (EF)
        +--> data/workforce.db   human workforce, jobs, positions, assignments, AI workforce (EF)
        +--> data/rate-limits.db persistent login and pairing counters (outside EF)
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
        v  HTTPS (optional external providers, calendar and read-only databases; disabled by default)
  External model, image, speech and music providers; optional Google Calendar,
  Gmail, Microsoft Graph, trusted mail relays, public webhook destinations and
  PostgreSQL/SQL Server read-only databases
```

Key boundaries observed in the code and docs:

- **Host owns state and authority.** Organizations, RBAC, scopes, audit, projects, runs, artifacts, operations, reporting, calendar, email, webhooks, database metadata, organization registry/governance/templates, workforce records and documents are owned by the host. Domain modules own their stores and rules. The Python runtime resolves secrets only through explicit host/runtime routes and owns no project, calendar, email, webhook, database, organization or workforce domain state.
- **Organization and workforce are metadata and governance layers, not permission grants.** The organization registry syncs from `app.db` security state through an explicit bridge/outbox; hierarchy relationships are metadata-only; structure units, governance records and template versions are host-owned; workforce bridge preview/apply/revert projects records without changing security state. StoryForge application permissions remain in security/RBAC.
- **Persistence boundaries are mixed but explicit.** EF Core `.Data` projects own Operations, Reporting, Calendar, Email, Webhooks, Databases, Organization and Workforce stores; `StoryForge.Data` holds shared infrastructure. `runs.db`, `app.db`, audit, rate-limits, Python inference state and the vault remain raw/outside EF. `StoryForge.Data.PostgreSql` and `StoryForge.Databases.Data.PostgreSql` support persistence tests/optional provider paths, not a switch away from SQLite host stores.
- **Domain modules stay separated.** The host references Conductor, Operations, Reporting, Calendar, Email, Webhooks, Databases, Organization and Workforce. Each domain module references Core where applicable; Core does not reference the host or domain modules. Domain modules do not reference one another directly; cross-store actions go through host services.
- **Secret values are separated from metadata.** Email, webhook, read-only database, calendar and Operations connections store opaque vault references or write-only vault routes. Provider, connection and domain credentials stay in the managed runtime vault.
- **External integrations fail closed.** Gmail, Microsoft Graph, local SMTP/IMAP and inbound email polling are disabled by default. Calendar Google sync is disabled by default and two-way sync requires enablement. Email sender authentication fails closed without trusted relay IDs and From-domain-aligned evidence. Webhook destinations must be public HTTPS URLs and redirects are refused. database execution requires an approved saved query and parser/authorizer checks. PostgreSQL and SQL Server adapters are optional, read-only external paths with explicit connection/TLS configuration; they are not enabled by default and are not used for host metadata stores.
- **External boundaries remain the main uncertainty.** Live Gmail/Microsoft OAuth, live SMTP/IMAP, DNS authentication and trusted relay evidence, live public-HTTPS webhook delivery, live Google OAuth/sync and real feed subscriber import, live PostgreSQL/SQL Server host acceptance, live media providers, production signing/trusted update metadata, clean-machine installs, physical devices and legal/licence clearance are not validated end to end.

### 2.3 Capability inventory by maturity

#### Implemented and verified locally

- Declarative workflow packages, schema validation, five default packages, archived story packages, builder drafts/templates/publish/versions, organization scoping and import/export.
- Durable run engine with steps, attempts, events, leases, restart recovery, approvals/change rounds, retry and cancel, batches, artifacts/lineage, review/QA gates and exports.
- Python inference/media runtime with provider-neutral contracts, 21 integration definitions, deterministic fakes, vault, provider verification hardening and live acceptance harness (live execution not verified).
- Organizations, projects, members/invitations/ownership transfer, RBAC, service identities, organization agents, connection metadata/grants/defaults and preferences.
- Organization registry in `organization.db` with sync outbox and verify; metadata-only hierarchy limits; structure units with effective-dated history and relationships; governance roles, responsibilities, authorities and assignments; templates with immutable versions, adoptions and update proposals; host endpoints and UI pages; governance/template records do not grant StoryForge permissions.
- Workforce human members, engagements, contacts, optional login links and end actions; jobs/versions, positions, vacancies, assignments and reporting chart; AI agent definitions, workforce agents, capabilities, service bindings, lifecycle and assignments; `workforce bridge` preview/apply/revert; host endpoints and UI pages; workforce records do not grant StoryForge permissions.
- EF Core persistence for Operations, Reporting, Calendar, Email, Webhooks, Databases, Organization and Workforce stores; shared `StoryForge.Data` infrastructure; migration, backup/restore, purge, retention and repository-contract tests.
- Optional read-only PostgreSQL and SQL Server adapters with approved dependencies, parser-backed allowlists, fail-closed connection/TLS handling and opt-in local integration checks against PostgreSQL 16.16 and SQL Server 2022 containers on 2026-12-28.
- Local-owner mode, Network login/sessions/CSRF, TLS generation/import/CA, pairing/certificate pinning, API tokens, service identity scopes and MCP OAuth.
- Hash-chained audit store, optional remote audit listener, structured logs, health/readiness, diagnostics bundles and error fingerprints.
- MCP stdio and Streamable HTTP gateway with 23 tools, resources and prompt.
- Packaging, installers, upgrade/rollback scripts, encrypted full-instance backup/restore across all host stores, retention/schedule, signing hooks, update-check CLI, SBOM/licence and coverage evidence.
- Business operations M12 Phases 1–7: operations, records, commitments, teams/queues, work items, decisions, rules/triggers, resources, reservations, integrations, saved views/reports/exports, UI and MCP tools.
- Document and Reporting Services: definitions/templates, allowlisted providers, preview, durable jobs, snapshots, XLSX/DOCX/PDF renderers with isolated PDF worker, lineage, audit outbox, permissions, UI, packaged PDF self-test, scheduled/rule/workflow trigger provenance and Reporting trigger history.
- Platform calendar core and local workflows: native calendars/events, recurrence expansion, occurrence exceptions, participants/reminders, idempotency, ETag/`If-Match`, private-event busy projection, authenticated `.ics` export, tokenized subscription feeds with revocation/rate limits/ETag, Calendar page views, event form and share/sync UI, plus opt-in read-only dated overlays from projects, approval deadlines and report schedules.
- Platform webhooks: outbound subscription catalogue, public HTTPS/DNS-pinned delivery, HMAC signatures, bounded retries and history, vault-only secrets, inbound receiver with replay/timestamp checks, receipt dedupe, typed workflow triggers and management UI.
- Email workflow: organization connections, immutable draft versions, mandatory different-human approval, 24-hour approval expiry, audited send outbox, retries, sent markers, unknown-outcome exceptions, local SMTP/IMAP adapter with mandatory TLS and host allowlist, Gmail and Microsoft Graph OAuth providers with vault-only tokens, disabled-by-default inbound polling with allowlists, trusted sender-authentication quarantine, dedupe, review/release and workflow triggers, Email page and API.
- Read-only databases: organization-scoped connection/saved-query metadata, immutable versions, destination policy, vault references, bounded SQLite verify/schema/test preview and execution with mandatory authorizer and parameter/row/byte/timeout limits, optional PostgreSQL/SQL Server adapters, `database.query` host step and saved-query reporting providers; deterministic tests cover real local SQLite execution and opt-in local PostgreSQL/SQL Server containers.
- Optional Google Calendar connection/sync implementation: OAuth PKCE S256, state binding, `calendar.app.created` scope, vault reference storage, bindings, outbound outbox, mappings/conflicts, inbound two-way sync gated off by default, fake-provider tests and UI sharing/sync panel.
- UI component-domain and SCSS architecture migration: component-domain folders, SCSS foundation with 25 files and no flat CSS, 648 Vitest/Testing Library tests in 99 files and 25 browser E2E tests; README refresh merged in PR #1285.

#### Implemented but incompletely verified

- Gmail and Microsoft Graph email providers: real OAuth consent/callback, live send/receive, token refresh/revoke against real accounts and provider quota behaviour were not run; deterministic fake-provider tests only.
- Local SMTP/IMAP email adapter: deterministic local TLS fake servers cover verification, send, fetch and STARTTLS, but real mail-server deliverability and inbox interoperability are not recorded; live trusted-relay/DNS/SPF/DKIM/DMARC acceptance is absent.
- Webhooks: real public-HTTPS receiver delivery, external DNS/TLS behavior, signatures with real receivers and live inbound sender interoperability were not run; local fake receivers and deterministic tests only.
- Google Calendar OAuth and sync: real Google OAuth consent/callback, secondary-calendar creation, live outbound sync, live two-way sync and conflict resolution, and live vault restart were not run; deterministic fake provider only. Public calendar feed subscriber import was not tested with Outlook/Apple/Google clients.
- Read-only PostgreSQL and SQL Server adapters: opt-in local integration checks passed against containers on 2026-12-28, but live acceptance against externally hosted database instances, real network/TLS policies and production credentials is not recorded. There is no `/databases` UI or generic SQL route.
- Reporting: POC acceptance evidence is from Windows; cross-platform pixel parity is not claimed; Linux PDF/package smoke runs in CI; external report delivery is absent.
- Live provider/media output quality and media engines; physical Android/iOS behavior; production signing/trusted publisher/update UX; independent penetration test; full clean-environment walkthrough; complete manual accessibility/200% zoom.
- Optional remote audit delegation metadata is advisory; dependency advisories change upstream over time.

#### Prototype or incomplete functionality

- Organization hierarchy and structure are metadata and governance foundations: automatic conversion of legacy records is not implemented; templates do not deploy code or act as a marketplace/provisioning engine; governance authorities are records, not permissions; HR, payroll, benefits and timekeeping are not implemented.
- Workforce and AI workforce cover human/member records and AI identity metadata but not a full HR system; the bridge does not change security state; live organization-specific acceptance evidence is not recorded.
- EF Core adoption is partial: module stores use EF, while `runs.db`, `app.db`, audit, rate-limits, Python inference state and the vault remain outside EF; shared SQLite migration handling lacks a complete ledger for every shared-file migration; timing-sensitive tests remain a maintenance risk.
- Live email and webhook external acceptance remains incomplete; the Email page requires the Gmail mailbox address on send-only OAuth reconnect, and inbound polling is disabled by default.
- Google account labels remain empty; external events with recurrence or attendees are skipped on inbound sync; unknown-outcome reconciliation covers only documented write paths.
- Reporting has no external delivery; snapshot cleanup runs automatically in the host reporting loop with an additional operator CLI path; format coverage is a first slice.
- Live media/video/effect engines remain open work; archived story packages are compatibility only.
- Support ownership, release cadence and enterprise operating processes are drafts or manual; some design status headers are stale.

#### Documented but unimplemented designs

- Broader enterprise/cloud target architecture in design records is not implemented: multi-tenant cloud operation, SSO/SAML/OIDC/SCIM for the application, HA/failover, marketplace, billing and compliance certification programs.
- Full HR/payroll/benefits/timekeeping, automatic organization template provisioning and marketplace behavior are not implemented.
- Full story episode production, real effect/video engines and story-domain routes remain explicitly out of core 1.0.

#### Planned future functionality

- Enterprise/cloud expansion: SSO/SAML/OIDC/SCIM, cloud multi-tenancy, HA/failover, compliance certifications, broad connectors, marketplace, billing, support organization and incident-response program.
- Product expansion: external report delivery and scheduler extensions, more report formats and connectors, live calendar provider verification, richer calendar interoperability, live email/webhook and external database host acceptance, broader operations connectors and enterprise administration, HR/payroll integration and richer organization template provisioning.

### 2.4 Current strengths and weaknesses

**Strengths:**

- Unusually broad implemented scope for a small repository: workflow engine, durable run/audit trail, organizations/RBAC, organization hierarchy/governance/templates, workforce and AI workforce, operations kernel, reporting, calendar, email, webhooks, read-only SQLite plus optional PostgreSQL/SQL Server adapters, MCP, packaging and backup/upgrade.
- Strong local-first security posture: encrypted vault, managed secret references, fail-closed sender authentication, public-HTTPS webhook destinations, mandatory SQLite authorizer, opt-in parser-backed read-only adapters, hash-chained audit, TLS/pairing, scoped tokens, fail-closed calendar/email/integration secrets and explicit private-event projection.
- Verification depth: 17 CI checks, 3,857 primary tests and 25 browser E2E tests, deterministic fakes, package smoke, backup/restore, upgrade/rollback and signing smoke, coverage/SBOM gates and browser accessibility checks.
- Clear domain boundaries and maintainable modular growth: 12 host SQLite stores with explicit module ownership, 11 Data projects, isolated domain libraries, UI component-domain folders with SCSS ownership and a bounded suppression baseline.
- Concrete output and control layer: report documents (XLSX/DOCX/PDF), calendar `.ics`/subscription feeds, approved email sending, signed outbound webhooks, inbound workflow triggers, controlled read-only database queries and organization/workforce governance give the platform tangible business workflow reach.
- Documentation refresh: all 31 READMEs reviewed and the main README aligned with current architecture, workforce, organization and database capabilities.

**Weaknesses and limits:**

- No customers, revenue, pricing validation, retention or independent commercial proof.
- External acceptance gaps remain material: live provider/media, live Gmail/Microsoft Graph and SMTP/IMAP, trusted relay/DNS auth, live Google OAuth/sync, feed subscriber import, real public webhook delivery, live external PostgreSQL/SQL Server host acceptance, production signing, physical mobile, penetration testing, clean-machine walkthrough, handover and legal/licence confirmation.
- Workforce and organization features are governance foundations rather than full HR/payroll or automatic provisioning; additional maintenance and expectation risk comes from presenting broad people/agent data without HR workflows.
- Single-host, single-owner architecture: no cloud multi-tenancy, SSO, HA or support organization; key-person and bus-factor risk is high.
- Broad surface area creates maintenance load: 12 host SQLite stores, 25 .NET projects, 11 Data projects, 40 migrations, mixed raw/EF persistence, multiple language stacks and browser/document packaging dependencies.
- Test-suite timing sensitivity: the C# client job failed on both main-push attempts despite passing pre-merge; flakiness adds maintenance and CI credibility risk.
- Coverage and maintainability baselines are only partially current; 24 suppressions expire 2027-03-31; some design status headers still say proposed despite shipped code; generated UI API schema is 54,002 lines.
- Documentation volume is large and design/report reconciliation is ongoing even after the README refresh.

## 3. Human engineering replacement-cost estimate

### 3.1 Method and labor assumptions

This estimate uses the same bottom-up work breakdown and conventions as revisions 1–6. Each subsystem is sized from implemented scope, code volume, test volume, integration boundaries and security requirements. The three scenarios apply different productivity, quality and rate assumptions. The result is cross-checked against code size and complexity; it is not derived only from lines of code.

**Definitions:**

- **Productive person-month (PM):** 160 hours of useful engineering, QA, review or documentation work. It excludes leave, internal administration and idle time.
- **Staffed person-month:** one calendar month of a paid team member. The difference between staffed and productive months covers onboarding, internal coordination, leave and normal administrative work.
- **Fully loaded labor cost:** salary or total compensation, employer benefits, payroll taxes, tools, facilities/overhead and management. It is not an external agency hourly bill rate, which also includes vendor profit.
- **Geography:** baseline assumes a US-based remote team at mainstream professional rates. Nearshore or offshore delivery is discussed as a sensitivity, not used as the base case.

**Labor benchmark evidence (freshly retrieved 31 December 2026):**

| Benchmark | Data point | Use in this report |
| --- | --- | --- |
| BLS OEWS, May 2025 | Software developers median **$135,980**; QA analysts/testers median **$104,300**; information security analysts median **$129,180**; technical writers median **$90,390**; computer and information systems managers median **$175,140**. | Mainstream US wage anchors. Broad occupation groups; BLS does not publish seniority-specific pay. |
| BLS ECEC, September 2026 | Private-industry total compensation **$47.39/hour** (wages **$33.17**, benefits **$14.22**, about 30%); professional and technical services total **$76.95/hour** (wages **$52.51**, benefits **$24.44**, about 31.8%). | Converts wages to employer cost; facilities and tools are added separately in loaded rates. |
| BLS ECI, September 2026 | Private-industry compensation costs grew **3.4%** over 12 months (wages and salaries **3.1%**, benefits **3.9%**). | Confirms continued benefit and wage inflation; loaded rates remain conservative. |
| Accelerance outsource-rate reports, November 2026 and November 2025 | Global senior developer median about **$60/hour**; Latin America about **$58/hour** (2025 range $60–$75); Asia about **$35/hour** (2025 range $31–$41); architects/AI about **$75/hour**; Europe senior 2025 range $64–$76/hour. | Shows wide external vendor range; not equivalent to internal loaded cost. |
| Levels.fyi 2025 and Robert Half 2026 (carried forward) | US software engineer median total compensation about **$192.5K** (big-tech skew); mainstream starting base salary midpoints around **$142K** for software engineers and **$145.75K** for DevOps. | Upper-market and mainstream employer cross-checks; not the median baseline. |

**Scenario loaded rates:**

| Scenario | Loaded cost per staffed PM | Approximate annual loaded cost per FTE | Rationale |
| --- | --- | --- | --- |
| Optimistic | **$15,000** | **$180,000** | Experienced mainstream US team, small and stable, near BLS median wage plus burden and overhead. |
| Realistic | **$18,000** | **$216,000** | Senior-leaning US team with part-time QA, security, docs and release roles; above BLS median but below big-tech total compensation. |
| Conservative | **$22,500** | **$270,000** | Senior and specialist-heavy team and contractors, higher overhead, more review cycles and rework. |

### 3.2 Replacement-cost scenarios

Revision 7 adds five realistic direct increments: Organization Registry, Hierarchy, Structure, Governance and Templates (9.0 PM), Workforce and AI Workforce (8.0 PM), EF Core Persistence and Module Data Projects (4.0 PM), Optional Read-only PostgreSQL/SQL Server Adapters (2.0 PM) and UI Component-domain/SCSS Architecture Migration (1.0 PM). Existing subsystem estimates and loaded rates are unchanged. Realistic direct engineering rises from 135.0 to **159.0 PM** (+24.0 PM, +17.8%); shared overhead rises from 31.0 to **35.0 PM**.

| Item | Optimistic | Realistic | Conservative |
| --- | --- | --- | --- |
| Conditions | Experienced small team, favorable conditions, limited rework, reuse of mature open-source components. | Competent professional team, normal delivery conditions, normal integration and review cycles. | Senior/specialist team, additional architecture refinement, integration problems, debugging, security rework and longer stabilization. |
| Duration (central) | **21 months** (range 19–23) | **27 months** (range 24–30) | **36 months** (range 32–40) |
| Average staffed team | **7.1 FTE** | **8.0 FTE** | **9.5 FTE** |
| Staffed person-months | **148.4 PM** | **215.6 PM** | **341.9 PM** |
| Productive effort | **133.55 PM** | **194.0 PM** | **287.23 PM** |
| Utilization (productive share of staffed time) | **90%** | **90%** | **84%** |
| Engineering hours (productive) | **21,368** | **31,040** | **45,957** |
| Loaded cost per staffed PM | $15,000 | $18,000 | $22,500 |
| Effective cost per productive PM | about $16,667 | **$20,000** | about $26,790 |
| **Fully loaded labor cost** | **$2,226,000** | **$3,880,000** | **$7,694,000** |
| **Rounded valuation range** | **$1.9M–$2.6M** (central **$2.2M**) | **$3.4M–$4.4M** (central **$3.9M**) | **$6.2M–$8.8M** (central **$7.7M**) |

Optimistic direct engineering is scaled to **111.3 PM** (70% of realistic direct engineering); conservative direct engineering is scaled to **233.73 PM** (147% of realistic direct engineering), reflecting the scenario conditions. Optimistic shared overhead is **22.25 PM**; conservative shared overhead is **53.5 PM** (existing 47.5 plus 6.0 new shared overhead). Productive effort rises from 166.0 to 194.0 PM (+16.9%) and the realistic central cost rises from $3.32M to $3.88M (+$560,000, +16.9%).

**Team composition assumptions:**

- **Optimistic (about 7.1 FTE average over 21 months):** 1 lead/architect, 1 .NET backend engineer, 1 Python/runtime engineer, 1 frontend/mobile engineer, 1 operations/reporting/domain backend engineer, 1 organization/workforce/domain engineer, and shared capacity across QA, release, security review, documentation and coordination. The team is senior and stable.
- **Realistic (about 8.0 FTE average over 27 months):** direct engineering averages about 5.9 FTE (lead/architect, about two .NET/domain engineers, one Python engineer, one frontend/mobile engineer and one organization/workforce/persistence engineer with overlap across roles). The remaining staffed capacity covers QA, part-time security/architecture review, documentation, release engineering, onboarding and coordination.
- **Conservative (about 9.5 FTE average over 36 months):** direct engineering averages about 6.8 FTE; the remaining staffed capacity covers QA, security/architecture, documentation/release, integration, onboarding, leave and rework. Contract specialists may fill security, mobile, media, reporting/PDF, email deliverability, webhook, calendar interoperability, organization/workforce and database integration gaps.

### 3.3 Cost categories by scenario

Figures are rounded to the nearest $1,000; totals may differ by up to $1,000 because of rounding.

| Category | Optimistic PM | Optimistic cost | Realistic PM | Realistic cost | Conservative PM | Conservative cost |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Direct engineering (22 rows; 17 existing plus 5 increments) | 111.3 | $1,855,000 | 159.0 | $3,180,000 | 233.73 | $6,261,000 |
| Shared assurance and delivery overhead | 22.25 | $371,000 | 35.0 | $700,000 | 53.5 | $1,433,000 |
| **Total productive effort and cost** | **133.55** | **$2,226,000** | **194.0** | **$3,880,000** | **287.23** | **$7,694,000** |

**Realistic shared overhead detail:**

| Shared activity | What it covers | PM | Cost |
| --- | --- | ---: | ---: |
| Independent QA and test automation | Test strategy beyond developer tests, cross-layer/cross-platform regression, mock harness maintenance, package smoke including PDF self-test, organization/workforce/calendar/email/webhook/database contract tests, accessibility/browser checks, defect triage and flaky-test isolation. | 11.25 | $225,000 |
| Security and architecture review | Threat model, auth/RBAC review including organization/workforce boundaries, sender-auth/OAuth/webhook/SQLite/PostgreSQL/SQL Server adapter review, EF Core persistence and migration review, secrets/log review, dependency/SBOM review including the SNI licence exception, architecture boundary checks and remediation review. | 6.75 | $135,000 |
| Documentation and design assets | Architecture/design records, install/upgrade/operator guides, organization/workforce and database guidance, role guides, API reference, compatibility/support/handover material, UI reports, contributor process, release notes and README consistency. | 7.0 | $140,000 |
| Release engineering and CI gate development | Seventeen CI checks, lock files, dependency audits, OpenAPI/client drift checks, coverage/SBOM evidence, build/package validation, bundled Chromium/browser licence evidence, backup/upgrade/signing smoke, workflow scripts, Windows runner support and the Linux-only upgrade/rollback gate. | 3.5 | $70,000 |
| Integration, stabilization and coordination | Cross-team integration, milestone stabilization, performance/failure testing, timing-test stabilization, live-acceptance readiness, late defect fixes and handover. | 6.5 | $130,000 |
| **Overhead subtotal** | | **35.0** | **$700,000** |

**Exclusions:** these costs exclude GPU or workstation hardware, model and provider usage, cloud hosting, external penetration testing, SOC 2 or ISO audit fees, legal and trademark work, code-signing certificates, physical-device purchase/lab costs, clean-machine hardware, mail domain/DNS services, webhook public hosting, external PostgreSQL/SQL Server hosting, sales and marketing, customer support and working capital. At a senior North American bill rate of roughly $125–$250/hour, direct agency labor is roughly 1.0–2.0 times the realistic internal effective rate of about $125/hour, before differences in agency productivity and coordination.

### 3.4 Sensitivity

| Change in assumption | Approximate effect on realistic cost |
| --- | --- |
| Heavy use of AI coding assistants with strong human review | Could reduce productive effort by 15%–30%; increases review and provenance diligence. |
| Nearshore or offshore delivery at roughly $35–$75/hour bill rates | Could reduce cash cost by about 35%–55%; adds coordination, security and key-person risk. |
| Full enterprise requirements (SSO/SAML, SCIM, SOC 2 Type II, multi-tenant cloud) | Adds a separate 20–40 PM program and ongoing compliance cost; not part of this replacement baseline. |
| Scope reduction to a generic workflow engine without archived story packages or media runtime | Could remove roughly 10–18 productive PM from the direct scope. |
| Scope reduction removing document reporting | Could remove roughly 8–12 productive PM direct plus about 1–1.5 PM shared overhead. |
| Scope reduction removing the platform calendar module | Could remove roughly 6–10 productive PM direct plus about 0.5–1 PM shared overhead. |
| Scope reduction removing platform webhooks or email workflow | Could remove roughly 3–5 PM (webhooks) or 5–9 PM (email) direct plus shared overhead; live deliverability/DNS/webhook acceptance would leave scope. |
| Scope reduction removing organization hierarchy/governance/templates or workforce/AI workforce | Could remove roughly 6–9 PM or 5–8 PM direct plus a small share of QA/security overhead; full HR/payroll was not in baseline. |
| Scope reduction removing optional PostgreSQL/SQL Server adapters | Could remove roughly 1.5–2.5 productive PM direct plus dependency/licence review effort; SQLite remains. |
| Scope reduction reversing the UI component/SCSS migration | Could remove roughly 0.5–1.0 productive PM direct, at a future maintainability cost. |
| Live email/calendar/webhook/provider and PostgreSQL/SQL Server host acceptance and fixes | Adds roughly 2.5–4.5 PM of engineering support plus external accounts, domains, relays, database hosts and provider verification costs; not included in the replacement baseline. |
| Longer stabilization or higher defect rework | Moves the result toward the conservative case; late defects and flaky integration tests cost substantially more to fix than unit-stage defects. |

## 4. Subsystem-level engineering breakdown

This breakdown is for the **realistic** scenario. Costs use the effective rate of **$20,000 per productive PM** ($3.88M divided by 194.0 productive PM). Subsystem estimates include the developer tests written with each subsystem. Shared infrastructure is counted once. Independent QA, security/architecture review, documentation, release engineering and coordination are listed separately in §3.3 so they are not counted twice in the direct rows. Rows 18–19 include their module-specific UI/API wiring, while row 8 covers shared UI framework and existing screens; row 22 covers the cross-cutting UI architecture migration.

### 4.1 Direct engineering subsystems

| Subsystem | Existing functionality | Complexity | PM | Cost | Major technical challenges | Dependencies | Confidence |
| --- | --- | --- | ---: | ---: | --- | --- | --- |
| 1. Platform foundations, contracts and shared C# core | Solution structure, shared Core contracts, typed API/client generation, settings, dependency direction, build and test plumbing. | Medium-high | 4.0 | $80,000 | Stable contracts across C#, Python and TypeScript; keeping Core independent; generated-client drift. | None; foundation for all other C# work. | High-medium |
| 2. Declarative workflow packages, validation, builder and versioning | Package schema v2, typed models, inputs/outputs, loader/validator, five default packages plus two archived story packages, builder drafts, templates, import/export, publish and versions, organization scoping. | High | 7.0 | $140,000 | Safe package parsing without executable code; dependency and cycle detection; preserving package identity and snapshots; matching UI edits to YAML. | 1; host API/storage for builder; RBAC for builder writes. | High |
| 3. Durable runs, approvals, batches, artifacts, review, QA and exports | Run store and state machine, step attempts, events, leases, restart recovery, approvals/change rounds, retries, batches, artifact versions/lineage, review, QA gate, export lineage, project backup and dated project records. | High | 9.0 | $180,000 | Crash-safe run state; leases across processes; approval and change-request semantics; immutable content-addressed artifacts; backup consistency. | 1, 2; Python runtime contract; auth/RBAC; project model. | High-medium |
| 4. Python inference and media runtime | FastAPI service, provider-neutral contracts, 11 inference and 10 media definitions, provider adapters, deterministic fakes, capability/locality discovery, vault, response-validated verification with expiry/startup gating, live acceptance harness, streaming, usage/cost, timeline render and admin secret helpers. | High | 8.0 | $160,000 | Provider differences and failure modes; encrypted vault and key rotation; streaming and timeouts; real media engine integration; deterministic test fakes; provider verification state; secret route isolation. | 1 for contracts; host connection grants and settings; external providers. | Medium |
| 5. Security core: organizations, projects, RBAC, ownership, connections and preferences | Organizations, users, members, invitations, ownership transfer, built-in roles and permissions, project ownership/members/transfer, connection metadata/grants/defaults, preferences, active-organization isolation, organization/workforce/reporting/calendar/email/webhook/database permissions; `app.db` remains security authority. | High | 6.0 | $120,000 | Consistent permission model across org and project scope; avoid privilege escalation; 404 isolation; connection grants, domain visibility and credential references; security-to-organization sync boundary. | 1; storage in `app.db`; audit hooks; organization bridge. | High |
| 6. Authentication, Network mode, TLS, pairing, tokens, service identities and agents | Local owner mode, Network login/sessions/CSRF, TLS generation/import/CA, API tokens, device pairing and certificate pinning, service identity scopes, agent profiles/immutable revisions/attribution/UI. | High | 6.5 | $130,000 | Token and session security; CSRF and Host/Origin checks; native TLS pin bridge; agent scope restrictions; keeping approvals human-only. | 1, 5; UI settings; audit; host and Capacitor shell. | Medium-high |
| 7. Security audit, diagnostics, health and observability | Isolated `audit.db` hash chain, loopback `/v1` API and optional authenticated remote audit listener, scoped tokens, query/export/verify/purge, backup/restore; event coverage including organization/workforce and email/webhook/database events; structured logs, readiness, diagnostics bundles and error fingerprints. | Medium-high | 4.0 | $80,000 | Tamper-evident log and retention; secret redaction; producer coverage across host and Python; cross-store write window; host-process listener and advisory remote delegation. | 1, 5, 6; many host routes. | Medium |
| 8. Web UI and Capacitor connect shell | React 19/Vite SPA with catalog, builder, projects, artifacts, runs, approvals, batches, organizations, organization hierarchy/governance/templates, workforce, operations, settings, reporting, calendar, email, webhooks, auth pages; generated types; component-domain folders and SCSS foundation; mobile connect shell and native pin plugin. | High | 10.5 | $210,000 | Large stateful screens; consistent error/loading/denied states; API type drift; accessible responsive UI; native plugin and certificate pinning; organization/workforce/calendar/email/webhook states. | Host API and OpenAPI contract; auth; all domain routes. | Medium-high |
| 9. MCP gateway | Stdio gateway and Network-mode Streamable HTTP `/mcp`; OAuth 2.1/PKCE, consent, audience-bound tokens, delegation, 23 tools (including 12 operations tools), resources and prompt. | High | 3.0 | $60,000 | OAuth flows and audience binding; no permission bypass; per-request delegation; bounded content; safe HTTP bridge. | Host API and RBAC; auth; Python runtime; audit. | Medium |
| 10. Packaging, installers, upgrade, rollback and package smoke | Self-contained .NET folder package, UI bundle, Python runtime integration, pinned Chromium browser/licence/checksum evidence, versioned installs, upgrade without replacing data, rollback across 12 stores, package smoke including PDF self-test, real-package upgrade/rollback acceptance, ECDSA/Authenticode signing hooks and verified update-check CLI. | Medium | 2.5 | $50,000 | Cross-platform packaging; bundled runtime and browser payload; preserving data and legacy workflows across 25 projects; isolated smoke environment; production signing certificate/trusted publisher and update status UX. | Host, UI, Python runtime, workflows; CI runners. | Medium |
| 11. Business operations layer (M12 Phases 1-7) | Operations 8,332/33 + Operations.Data 28,219/58; host `Web/Operations` 16,163/50; `operations.db` migrations 1–15; operations, records, commitments, teams/queues, work items, decisions, links/timeline; run outbox/observation/evidence; business events, rules/triggers, automation identity and retries; report-generation rule action; calendars/time zone/risk; resources/reservations; integration connections, inbound verification, action outbox/exceptions; saved views, reports, bounded exports/audit; operations UI, permissions and generic MCP operations tools. | High | 39.5 | $790,000 | Cross-store workflow linkage; closed rule/action catalogue; reservation conflict atomicity; signed inbound adapters and unknown-outcome exceptions; safe export redaction and audit; migration/backup/reset proof across 15 migrations; report-rule durability. | 1, 3, 5, 7, 8, 9; workflow engine; audit; RBAC; UI. | Medium-high |
| 12. Document and Reporting Services | Reporting 9,588/45 + Reporting.Data 4,770/16; host `Web/Reporting` 9,078/34; `reporting.db` migrations 1–5; organization/project report definitions and templates with immutable published versions and archive/select; allowlisted project/Operations/database data providers; preview and durable generation worker with idempotent requests, leases, cancellation, refresh/regenerate, hidden pending artifacts, bounded snapshots and source references; XLSX/DOCX/PDF renderers with deterministic normalization and renderer/version descriptors; isolated PDF Chromium worker with network blocking, JS disable, timeout/output/memory caps; trigger provenance/idempotency and Reporting UI/API history; transactional audit outbox; reporting permissions and 40 reporting-related API paths; backup/restore and automatic host-loop snapshot cleanup plus operator CLI cleanup; bundled browser licence/evidence manifest. | High | 10.0 | $200,000 | Canonical document model across three formats; deterministic OOXML/PDF output; safe HTML/asset validation; cross-store artifact/document lifecycle and hidden pending state; worker lease/idempotency/cancellation/audit durability; trigger provenance; sensitive-field exclusion; PDF child-process isolation, packaging and memory/time limits; accessible complex UI. | 1, 3, 5, 7, 8, 11; project/operations/database data providers; artifact writer; audit; RBAC; packaging/CI. | Medium-high |
| 13. Platform Calendar module | Calendar 3,697/20 + Calendar.Data 5,647/15; host `Web/Calendar` 14,767/44; `calendar.db` migrations 1–3 for calendars, events, occurrence exceptions, participants, reminders, feeds, connections, bindings, mappings, conflicts and outbox; organization-scoped single-writer transactions, retention/purge; human-only calendar and event API with `calendar.read`/`calendar.write`/`calendar.manage`, DAILY/WEEKLY recurrence, exceptions, idempotency, ETag/`If-Match`, private-event busy projection; authenticated `.ics` export; tokenized subscription feeds with hash-only secret storage, revocation, rate limits and ETag; unified read-only operational overlays including project milestones, deliverable targets, approval deadlines and report schedules; Calendar page with day/week/month/agenda views and share/sync panel; optional Google Calendar OAuth PKCE, managed-vault references, outbound/two-way sync gated off by default, conflicts and circuit breaker; 25 calendar-related app API paths. | High | 8.5 | $170,000 | Correct recurrence/exception expansion and time-zone handling; cross-store overlay consistency; public feed token secrecy, revocation and generic 404 behavior; OAuth state/PKCE and scope minimization; durable outbox/idempotency and unknown-outcome reconciliation; conflict mapping and loop suppression; two-way sync feature gate; secret vault fail-closed behavior; accessible calendar UI and warning states. | 1, 3, 5, 6, 7, 8; host API/storage; audit; RBAC; managed runtime vault; external Google Calendar (unverified live). | Medium |
| 14. Platform Webhooks | Webhooks 2,012/10 + Webhooks.Data 5,379/17; host `Web/Webhooks` 6,147/17; `webhooks.db`; closed outbound event catalogue/subscriptions, public HTTPS destination policy, fresh DNS and public-address pinning, TLS validation, HMAC signatures, vault-only secrets, lease-based signed delivery with retries/backoff, status-code-only history, failed-only retry, unknown-outcome exceptions; inbound endpoints with HMAC/timestamp/replay checks, body/rate limits, receipt dedupe, closed input mapping and workflow-start trigger jobs; Webhooks UI; 16 webhook-related API paths. | High | 4.0 | $80,000 | SSRF-safe destination resolution and TLS validation; signature canonicalization and rotation; lease/idempotency and retry classification; unknown-outcome handling without automatic replay; inbound replay/dedupe fairness; cross-store run start through host boundary; accessible history/rotation UI. | 1, 3, 5, 7, 8, 9; host API/storage; audit; RBAC; managed vault; public HTTPS receivers (unverified live). | Medium |
| 15. Email Workflow and Providers | Email 1,368/8 + Email.Data 6,068/13; host `Web/Email` 12,806/51; `email.db` migration 3; organization connections, immutable draft versions/content hashes, different-human approval, 24-hour approval expiry, audited send outbox, retries, sent markers, provider/RFC ids, unknown-outcome exceptions; local SMTP/IMAP adapter with host allowlist, mandatory TLS/STARTTLS, AUTH LOGIN, size/recipient limits, bounded IMAP fetch and sent-marker loop suppression; disabled-by-default Gmail and Microsoft Graph OAuth PKCE providers with exact scopes and vault-only tokens; disabled inbound polling with bindings, sender allowlists, trustworthy relay/DNS-aligned auth quarantine, dedupe, review/release and workflow triggers; Email UI/API with 27 email-related paths. | High | 7.0 | $140,000 | Human approval and send-outbox correctness; unknown-outcome boundary around handoff; SMTP/IMAP protocol and TLS robustness; OAuth state/PKCE and exact-scope validation; provider-specific MIME/From identity; sender-auth trust boundary and forged-header rejection; inbound dedupe/quarantine and safe mapping; secret isolation; accessible multi-tab UI. | 1, 3, 5, 7, 8, 9; host API/storage; audit; RBAC; managed runtime vault; external mail providers/relays (unverified live). | Medium |
| 16. Read-only Database Connectivity | Databases 6,452/16 + Databases.Data 3,391/12 (and Databases.Data.PostgreSql 358/3); host `Web/Databases` 5,672/21; `databases.db`; organization-scoped connection metadata, saved-query metadata/immutable versions, destination policy and write-only vault references; SQLite adapter with bounded verify/schema discovery, human-only test preview, read-only execution, mandatory authorizer, relation/function allowlists and parameter/row/byte/timeout limits; host-mediated `database.query` workflow step; pinned saved-query reporting data providers; 12 database-related API paths; no generic SQL route or `/databases` UI. | High | 4.0 | $80,000 | SQLite authorizer correctness and read-only file handling; allowlist/bounded schema discovery; parameter typing and row/byte/timeout limits; keeping SQL/credentials out of packages and prompts; workflow/reporting integration through one service; destination policy and vault isolation; SQLite default plus optional adapters handled in row 21. | 1, 3, 5, 7, 8, 9, 11, 12; host API/storage; audit; RBAC; managed vault; external SQLite files (local only). | Medium |
| 17. Dated Sources, Report Triggers and Overlays (increment) | Incremental project milestone/deliverable target dates, approval due/overdue metadata, report schedule occurrences, opt-in calendar read-only overlays/deep links, Reporting trigger provenance/idempotency/retention, Operations time/event report rules and `report.generate` workflow step; excludes baseline Reporting/Operations/Calendar rows. | High | 1.5 | $30,000 | Cross-store record ownership without a second schedule store; due-date display only (no auto-expiry); idempotent trigger submission and outbox replay; pinned report/template/format and recorded human authority; overlay projection and deep-link consistency; retention/cleanup boundaries. | 3, 11, 12, 13; host API/storage; audit; RBAC. | Medium-high |
| 18. Organization registry, hierarchy, structure, governance and templates | Organization 9,017/15 + Organization.Data 7,910/21; `organization.db` migrations 1–6; canonical registry with sync outbox and verify; metadata-only hierarchy (active parent, max depth 8, removal blocked with children); structure units with effective-dated history/relationships; governance roles/responsibilities/authorities/assignments; templates with immutable versions/adoptions/update proposals; host security/org endpoints and module UI; 161 organization-related app path keys (with overlap). | High | 9.0 | $180,000 | Bidirectional sync/projection between `app.db` security authority and `organization.db`; hierarchy invariant enforcement; effective-dated structure and relationship semantics; immutable template versions and adoption/update proposal lifecycle; never granting application permissions from governance/template records; cross-store backup/restore and purge; accessible hierarchy/template UI. | 1, 5, 6, 7, 8, 20; host API/storage; audit; RBAC. | Medium-high |
| 19. Workforce and AI workforce | Workforce 5,704/9 + Workforce.Data 5,130/10; `workforce.db` migrations 1–3; human members, engagements, contacts, optional login links and end actions; jobs/versions, positions, vacancies, assignments and reporting chart; AI agent definitions, workforce agents, capabilities, service bindings, lifecycle and assignments; `workforce bridge` preview/apply/revert that never changes security state; host Security/Workforce endpoints and module UI; 51 workforce-related app path keys. | High | 8.0 | $160,000 | Keeping workforce records separate from security/RBAC and login authority; transactional bridge preview/apply/revert and audit; effective-dated assignments and reporting-chart consistency; AI identity lifecycle without permission grants; optional login-link lifecycle and end actions; backup/restore and UI state complexity; no HR/payroll/timekeeping scope. | 1, 5, 6, 7, 8, 20; host API/storage; audit; RBAC. | Medium |
| 20. EF Core persistence and module data projects | StoryForge.Data 2,113/8 + Data.PostgreSql 316/3; 11 Data projects (~69,301 lines); 40 module migration files across Operations (15), Organization (6), Reporting (5), Calendar (3), Email (3), Webhooks (3), Workforce (3), Databases (1 SQLite + 1 PostgreSQL); EF ownership for module stores; shared persistence infrastructure; `runs.db`, `app.db`, audit, rate-limits, Python inference state and vault remain outside EF. | High | 4.0 | $80,000 | Migrating existing SQLite data without breaking backups, reset/retention and upgrade/rollback; repository/transaction boundaries across modules; mixed shared-file SQLite migration mechanism without complete ledger; provider portability; keeping raw SQL where appropriate; preserving startup/performance behavior and deterministic tests. | 1, 3, 5, 7, 11–19; host composition; audit; packaging/CI. | Medium-high |
| 21. Optional read-only PostgreSQL and SQL Server adapters | Optional adapters in Databases domain/data projects; Npgsql 10.0.4, PgSqlParser 2.1.0, Microsoft.Data.SqlClient 7.1.2, ScriptDom 180.154.0 and Npgsql.EntityFrameworkCore.PostgreSQL 8.0.11; owner-approved narrow licence exception for Microsoft.Data.SqlClient.SNI.runtime 7.1.2 (2026-12-28); fail-closed connection/TLS and parser-backed allowlisted read-only queries; local opt-in integration checks passed against PostgreSQL 16.16 and SQL Server 2022 containers on 2026-12-28; no generic SQL route or `/databases` UI; host metadata stores stay SQLite. | High | 2.0 | $40,000 | Parser-based SQL allowlists per dialect; read-only enforcement without write side effects; TLS/connection policy and fail-closed defaults; dependency/licence/SBOM exception management; opt-in container integration harness; bounded result/schema discovery; keeping adapters out of host metadata persistence; live external host acceptance still absent. | 1, 5, 7, 8, 11, 12, 16, 20; managed vault; external PostgreSQL/SQL Server hosts (live acceptance unverified). | Medium |
| 22. UI component-domain and SCSS architecture migration | React component-domain folders, SCSS foundation (25 files/3,037 lines, no flat CSS), 99 UI test files/648 tests, 25 browser E2E tests; maintainability refactor of the client without changing product behavior. | Medium | 1.0 | $20,000 | Preserving behavior, styling and accessibility across large file moves; domain ownership of SCSS; stable API types and generated-schema drift; test coverage across moved components. | 8; UI tests and CI. | Medium-high |
| **Direct subtotal** | | | **159.0** | **$3,180,000** | | | |

### 4.2 Subsystem observations

- **Largest effort remains the business operations layer (39.5 PM), the web UI (10.5 PM), Document and Reporting Services (10.0 PM), Organization (9.0 PM), the run engine (9.0 PM), Platform Calendar (8.5 PM), Workforce (8.0 PM), the Python runtime (8.0 PM), Email Workflow and Providers (7.0 PM) and the workflow package/builder layer (7.0 PM).** These carry most user-visible behavior and integration surface.
- **New increments add 24.0 realistic PM (+17.8% over revision 6's 135.0 direct PM).** The five new rows cover roughly 54,000 additional C# lines, 11,700 additional TS/TSX lines, a restructured SCSS layer, 40 migrations and substantial tests/UI. Line count is not the only driver: organization/workforce security boundaries, template immutability, EF migration compatibility, SQL parser allowlists and the SNI licence exception create review and test effort.
- **Organization and workforce are governance foundations, not complete HR.** The domain depth is real: registry sync, hierarchy invariants, effective-dated structure, governance records, immutable template versions, human/AI workforce records and a non-security-affecting bridge. Missing HR/payroll/timekeeping, automatic template provisioning and permission-granting behavior limit enterprise replacement.
- **EF Core improves consistency but leaves a mixed persistence estate.** Module stores are EF-owned with explicit migrations; `runs.db`, `app.db`, audit, rate limits, inference state and vault remain raw. The 12-store backup/restore, purge, retention and upgrade paths are a continuing maintenance cost.
- **The read-only database module now reaches PostgreSQL and SQL Server, but cautiously.** Optional adapters are implemented with approved dependencies and local container checks; SQLite remains the default, host metadata stays SQLite, and live external database host acceptance is not recorded. This closes revision 6's implementation gap without creating a general SQL console.
- **UI architecture work improves maintainability.** Component-domain folders and a small SCSS foundation reduce cross-cutting file churn, while the generated API schema and 99 test files remain large. README refresh reduces documentation drift but does not replace design-status cleanup.
- **The platform is still more durable and auditable than commercial.** A buyer pays for distribution and customer proof more than raw feature breadth; the new modules strengthen the product surface but add live-acceptance and maintenance obligations.

## 5. Development timeline reconstruction

### 5.1 Realistic 27-month timeline

The realistic timeline is a reconstruction of what an independent team would need to build the current scope, not the compressed repository history. It includes onboarding, review, rework, integrations and stabilization. Effort estimates in staffed PM include the 90% productive utilization and shared overhead.

| Phase | Scope | Approx. staffed PM | Duration in parallel |
| --- | --- | ---: | --- |
| 1. Foundations and architecture | Solution scaffolding, contracts, package model, security and data boundaries, StoryForge.Data shared infrastructure, CI baseline. | 12 | Months 1–3 |
| 2. Workflow engine and Python runtime | Package validation/builder, durable runs/approvals/artifacts, inference/media runtime, vault, provider verification. | 32 | Months 2–8 |
| 3. Web client, auth and organizations | React SPA, Local/Network modes, TLS/pairing/tokens, organizations/RBAC/agents, settings and backups. | 30 | Months 4–13 |
| 4. Business operations layer | Operations, records, commitments, teams/queues, work items, decisions, rules/triggers, resources/reservations, integrations, reports and exports. | 42 | Months 6–18 |
| 5. Document reporting | Definitions/templates, providers, durable jobs, snapshots, triggers, XLSX/DOCX/PDF renderers and isolated PDF worker. | 18 | Months 10–19 |
| 6. Platform calendar | Domain library, recurrence/exceptions, feeds, Google OAuth/sync gates, calendar UI and dated overlays. | 14 | Months 13–21 |
| 7. Platform webhooks | Outbound signed delivery, retries/history, inbound receiver, trigger mapping and management UI. | 7 | Months 16–22 |
| 8. Email workflow and providers | Drafts/approval/outbox, local SMTP/IMAP, Gmail/Microsoft OAuth, inbound ingestion/quarantine/triggers and UI. | 10 | Months 18–24 |
| 9. Read-only databases and optional adapters | Metadata/saved queries, SQLite adapter/authorizer, optional PostgreSQL/SQL Server adapters, workflow step, reporting provider and API gates. | 9 | Months 20–25 |
| 10. Organization, workforce, governance/templates and persistence/UI foundation | Organization registry/hierarchy/structure/governance/templates, workforce/AI workforce bridge and UI, EF module data projects/migrations, UI component/SCSS architecture. | 24 | Months 21–27 |
| 11. QA, security, docs, release and stabilization | Independent test expansion, accessibility, packaging, upgrades, backup/restore, signing smoke, performance/failure testing, flaky-test stabilization, README/design reconciliation and handover. | 18 | Months 3–27 |
| **Total** | | **216** | **27 months, about 8.0 FTE average** |

### 5.2 Parallelization limits and commonly underestimated work

- **Shared contracts and review gates.** Workflow package contracts, OpenAPI contracts, RBAC catalog, audit schema and the security/organization/workforce boundary cross C#, Python, TypeScript and domain stores. Changes require coordinated review and drift tests.
- **Security and persistence boundaries are labor-intensive.** Vault wiring, sender-auth trust, OAuth PKCE, SSRF-safe webhook delivery, SQLite authorizer and PostgreSQL/SQL Server parser allowlists, audit redaction and fail-closed defaults each need adversarial tests and review. EF migration safety, backup/restore compatibility across 12 stores and cross-store sync add additional failure modes.
- **Mixed persistence and lifecycle work.** Twelve host SQLite stores plus Python inference state and vault require migration, retention, backup/restore, organization purge, reset-owner, idempotency and concurrency behavior; 40 migration files and some raw/EF coexistence are repeatedly more work than the visible UI suggests.
- **Cross-platform packaging and verification.** Self-contained .NET packaging, Python runtime integration, Chromium/PDF payload, Windows/Linux smoke, signing, upgrade/rollback and backup drills consume real release capacity.
- **Live acceptance is external work.** Email, calendar, webhook, PostgreSQL/SQL Server host, provider/media, clean-machine, mobile and signing acceptance need real accounts, domains, hosts, devices and reviewers; these are not cured by more unit tests.
- **Test timing and maintenance discipline.** The timing-sensitive C# client failures and 24 suppressions expiring 2027-03-31 need active management; stale coverage metadata and design status headers reduce confidence in future baseline comparisons.

## 6. Engineering quality and process assessment

### 6.1 CI gates and automated verification

On PR head `0684f358` (merged as `1ebb4d1a`; application and test trees match), CI run `52863778733` passed all **17 checks**: Python tests (Ubuntu/Windows), Ruff, Dependency audit, OpenAPI drift, C# client, UI, Browser E2E, Package build, Package smoke (Ubuntu/Windows), Full backup acceptance (Ubuntu/Windows), Upgrade rollback (Ubuntu), Release signing smoke (Ubuntu/Windows), and SBOM and licence inventory. The C# client job needed three attempts; the recorded passing run completed all checks.

| Suite | Result on `0684f358` (same application/test tree as `1ebb4d1a`) | Notes |
| --- | --- | --- |
| Python tests (Ubuntu) | 1,562 passed, 8 skipped | Includes provider, media, MCP, storage and domain secret tests. |
| Python tests (Windows) | 1,559 passed, 11 skipped | Same suite on Windows; not double-counted in the primary total. |
| .NET tests | 1,647 passed | StoryForge host 1,565 passed/6 skipped; InferencePlatform.Client.Tests 69; StubServer 6; ContractTests 7. |
| UI tests | 648 passed in 99 files | Vitest/Testing Library. |
| Browser E2E | 25 passed | Playwright against a real .NET host and mock runtime; includes accessibility checks. |
| **Primary total** | **3,857** | Python Ubuntu + .NET + UI, counting the multi-OS Python suite once. |
| **Browser E2E total** | **25** | Separate browser suite. |

Local validation recorded before merge was directionally consistent but not identical: Python 1,557 passed/13 skipped, UI 648 tests passed in 99 files on an idle rerun, browser E2E 25 passed and docs checks passed; Release build and .NET client/stub/contract suites passed. A full local Windows .NET run under concurrent load recorded 1,631 passed, 17 failed and 6 skipped, with timeouts that passed on rerun. CI is the clean reference result.

The main-push run `52868729406` on `1ebb4d1a` failed the C# client job on both attempt 1 and attempt 2. Attempt 1 reported 1,564 passed, 1 failed and 6 skipped, with `CalendarEntriesServiceTests.Proposed_dataset_returns_first_500_entries_within_target_latency` failing its p95 target below 500 ms. Attempt 2 completed with the C# client job failing again while all other 16 checks passed; the specific failed test in attempt 2 was not available from unauthenticated logs. This report treats the pre-merge 17-check pass as the principal validation evidence but records the repeated main-push failure as a material timing-stability and CI-health risk.

The URL, dependency and documentation gates are real: OpenAPI types are regenerated and compared, docs links are checked, dependency audit covers Python audit tooling and npm dev dependencies, SBOM/licence inventory is uploaded, and package smoke includes the PDF self-test and MCP gateway scenario. Code review is required by repository `AGENTS.md` and the branch/PR workflow even though GitHub does not require an approving review gate.

### 6.2 Limits of current verification

- Live external acceptance is not covered: text/image/speech/music providers, Gmail/Microsoft OAuth and send/receive, local SMTP/IMAP against real servers, trusted relay/DNS authentication, public-HTTPS webhook delivery, Google Calendar OAuth/sync, real feed subscriber import, live external PostgreSQL/SQL Server hosts, production signing/trusted publisher/update metadata, physical Android/iOS devices, fresh clean-machine walkthrough, independent penetration test and legal clearance.
- PostgreSQL/SQL Server adapters are exercised only through opt-in local containers; no live external database host, production TLS/network policy or real credential test is recorded. There is no `/databases` UI or generic SQL route.
- Browser E2E is deterministic and local; manual screen-reader and 200% zoom checks remain tracked in the accessibility report.
- Tests use deterministic fakes for cloud providers, webhook receivers and mail servers; passing tests show contract behavior, not real-world deliverability or provider policy compliance.
- Timing-sensitive C# calendar tests can fail under load; the C# client job needed repeated attempts pre-merge and failed on both main-push attempts.
- Organization/workforce bridge and UI tests are local; live organization-specific acceptance and unrestricted HR workflows are not covered.

### 6.3 Maintainability and technical debt signals

- **Production tree size:** 279,585 C# lines, 34,415 Python lines and 74,203 UI TS/TSX lines, plus 54,002 generated UI schema lines. Domain modules are mostly isolated and cohesive, but `StoryForge.App` (135,401 lines/435 files) and the UI carry many cross-cutting surfaces.
- **Store and project count:** 12 host SQLite stores (`runs.db`, `app.db`, `audit.db`, `operations.db`, `reporting.db`, `calendar.db`, `email.db`, `webhooks.db`, `databases.db`, `organization.db`, `workforce.db`, `rate-limits.db`) plus Python `inference.db` and the runtime vault; 25 .NET projects including 11 Data projects; 40 module migration files. Every store adds migration, backup/restore, retention, purge and lifecycle contract cost.
- **Mixed persistence:** EF Core owns module stores, while `runs.db`, `app.db`, audit, rate limits, inference and vault remain outside EF. Shared SQLite migration handling lacks a complete ledger for every shared-file migration. Backup compatibility and startup/performance behavior need ongoing tests.
- **Suppression baseline:** `.github/nightly-review-baseline.json` still records **24 suppressions**, all expiring **2027-03-31**, covering accepted large host/Python functions/modules and rollout exceptions. This report did not change the baseline or run a new nightly review; new modules should be watched for threshold crossings.
- **Coverage baseline:** `docs/quality/coverage-baseline.json` records floors of Python **88.02%**, .NET **84.79%** and UI **81.83%** with a 2-point tolerance. Its measurement dates (23–28 December) and recorded test counts (1,406 Python, 872 .NET, 558 UI) are stale compared with the current 3,857-test suite; the CI coverage gate passed, but metadata refresh is overdue.
- **Generated schema churn:** `openapi.app.json` has 466 paths and 631 methods; the generated UI schema is 54,002 lines. Drift checks keep it correct, but review noise and compile-time surface remain large.
- **Design and documentation drift:** 33 active design documents and 146 tracked Markdown files cover the system, but two status headers are stale: `docs/design/storyforge-data-ef-core.md` is still marked proposed, and `docs/design/organization-workforce-governance.md` is approved but still says nothing in it is implemented yet despite shipped code. READMEs were refreshed, but design/report reconciliation is incomplete.
- **Test stability:** repeated C# client failures on main-push attempts 1 and 2 and repeated pre-merge attempts show a timing-test reliability issue that adds CI cost and weakens signal.
- **Proof and operational debt:** no customers, independent security review, production signing, support ownership or live acceptance record; 24 suppressions and 12 stores add key-person maintenance burden.

### 6.4 Cost to establish an equivalent engineering process

The shared overhead estimate in §3.3 includes **35.0 realistic PM ($700,000)** for QA automation, security/architecture review, documentation/design assets, release/CI engineering and integration/stabilization. That is roughly **18.0%** of the 194.0 total productive PM and is part of the replacement-cost baseline. It excludes independent penetration testing, formal certification audits, legal review, production signing credentials, live provider/database accounts and sales/support staff.

## 7. Software asset valuation

### 7.1 Replacement cost is not asset value

The three standard valuation approaches apply differently to a pre-revenue, single-owner software asset:

- **Cost approach:** replacement cost gives an upper reference for what it would take to recreate the platform. It is not the price a buyer must pay because a buyer can build a narrower substitute, license a competitor or wait.
- **Market approach:** very early-stage software businesses and code assets trade at wide multiples with heavy buyer-specific diligence. Broker listings often show low absolute prices, and there is no reliable public benchmark for a 388,000-line multi-stack private platform.
- **Income approach:** discounted cash flow or relief-from-royalty requires credible future economic benefit. With no customers, pricing or validated willingness to pay, any revenue forecast is speculation.

### 7.2 Valuation bridge and range

```text
Realistic replacement cost (loaded labor)                 $3.880M
  less aggregate discount for buyer alternatives,
  missing market proof, obsolescence, verification gaps
  and key-person risk (about 43%-82%; central ~64%-67%)
                                                        ----------
Asset-only orderly sale range                              $0.7M-$2.2M
Conditional team-inclusive or strategic-buyer upside       up to ~$3.0M+
```

The bridge is illustrative; the aggregate discount range is not a strict arithmetic formula and varies with buyer fit. The defensible base range is **$0.7M–$2.2M**, with a central estimate of about **$1.3M–$1.4M** (about 33%–36% of realistic replacement cost; full range about 18%–57%, an aggregate discount of about 43%–82%). The upper end requires a buyer that values the workflow/agent/audit/operations/reporting/calendar/webhook/email/database/organization/workforce stack and can reuse most of it. A strategic buyer that also retains the founding engineer or team could justify **up to about $3.0M or more** if the roadmap fits its product; that is a conditional negotiation outcome, not a market-supported base value.

**Why not value it near replacement cost?**

1. A buyer can reproduce a narrower product for less than the full baseline by dropping archived story packages, media adapters, reporting formats, calendar Google sync, optional PostgreSQL/SQL Server adapters, local SMTP/IMAP customization, organization/workforce governance depth, webhook breadth and unused enterprise controls.
2. The asset has no customer contracts, recurring revenue, cleared trademark or support record; formal clearance and owner/legal confirmations remain outstanding.
3. Parts of the system remain unverified in production: live provider/media acceptance, live Gmail/Microsoft email, real SMTP/IMAP deliverability, trusted-relay/DNS authentication, live public webhook delivery, live Google Calendar OAuth/sync, real feed-subscriber import, live external PostgreSQL/SQL Server host acceptance, app visual review of all organization/workforce/calendar/email/webhook screens, physical mobile devices, production code signing/update metadata, independent penetration testing and full clean-environment/handover walkthrough.
4. Key-person and maintenance concentration increase transfer risk; 12 stores, 25 projects, 11 Data projects, 40 migrations, mixed EF/raw persistence and browser/document packaging raise ongoing maintenance cost.
5. AI-assisted development lowers the cost of generating code. Code volume alone is a weaker moat; process, domain fit, distribution and customers matter more.

### 7.3 Asset value drivers and detractors

**Drivers:** broad implemented business workflow platform; unusually deep local-first security and audit controls; strong test/CI/package discipline; modular domain boundaries; tangible document/calendar/email/webhook/database output and control layer; organization registry, hierarchy, structure, governance and templates; workforce and AI workforce perspective; EF Core persistence and optional PostgreSQL/SQL Server read-only adapters; UI component-domain/SCSS maintainability work; refreshed documentation; no paid-service dependency in the default install; reusable building blocks for a buyer in workflow, operations, professional services, reporting, HR/governance-adjacent operations or private AI orchestration.

**Detractors:** no customers or revenue; no independent security test or compliance certificates; incomplete external acceptance including live external PostgreSQL/SQL Server hosts; single-host/single-owner architecture; no SSO/SAML/SCIM, HA, marketplace or billing; organization/workforce are not full HR/payroll and templates do not provision organizations automatically; governance/workforce records do not grant permissions; broad surface area and 12 stores increase maintenance; 24 suppressions expiring 2027-03-31; timing-test flakiness; coverage metadata and design status drift; dependency/licence exception for SNI runtime; legal/brand/provenance confirmations outstanding; pre-revenue early-stage software transactions are illiquid.

### 7.4 Diligence risks that can reduce value

- **External verification debt.** Buyers will discount claims that rely only on fakes/local tests or local containers, especially email, webhooks, calendar OAuth/sync, live model/media quality and externally hosted PostgreSQL/SQL Server.
- **Licence and provenance.** The repository is proprietary with provisional legal wording and pending owner/legal confirmations; native pinning source origin, AI-assisted provenance and third-party notices need review. The approved PostgreSQL/SQL Server dependencies and narrow `Microsoft.Data.SqlClient.SNI.runtime` exception must remain in SBOM/licence diligence.
- **Security exposure.** A self-hosted platform with broad integrations and external database connectivity must prove secret isolation, parser/SQL safety and hardening through independent review; any incident or exposed instance materially hurts value.
- **Operational burden.** Single-owner maintenance, 12 stores, mixed raw/EF persistence and timing-sensitive tests create key-person risk; buyers may require handover, support ownership and RTO/RPO evidence.
- **Scope creep and expectations.** Organization/workforce could be read as HR software or automatic provisioning; templates and governance must be explained as metadata/governance foundations. New modules increase replacement cost and maintenance obligations; value rises only when buyers value the integrated scope.

## 8. Commercial platform valuation

### 8.1 Market context

External market, transaction, competitor pricing and local-first adoption research was freshly retrieved on **31 December 2026** for revision 7. Market estimates vary by definition from about **$14.96B in 2026** (business workflow automation) to **$34.05B** (broad workflow automation in 2026); business process automation is estimated near **$18.83B** in 2026 and enterprise workflow software near **$21.21B**. Forecasts commonly imply low-to-mid-teens CAGR, but vendor research definitions are inconsistent. Transaction evidence: SEG's 3Q26 public SaaS median was **4.1x EV/TTM revenue** across 107 companies (3.3x in 2Q26); Aventis reported a **3.48x revenue median across 19 private software deals** in 2026 (and 14.9x EBITDA across 4 deals); 2015–2025 small SaaS under $5M revenue had a **2.6x revenue median**; Acquire's 2025 report showed a **3.9x net-income multiple** for small SaaS. Competitor entry pricing is roughly **$9–$20 per user/month** for work management and **$12–$20 per month** for hosted automation entry tiers (annual billing; not apples-to-apples). Local-first demand research from selfh.st's 2026 survey (**6,221 responses**, **60.5%** use AI to help self-host) and Cloudian's survey of **203 IT leaders** (**93%** repatriated or evaluating AI workloads; **73%** shifting workloads on-prem/hybrid) supports interest, but both surveys have self-selection or vendor-sponsorship limits and do not prove willingness to pay. Details and links are in §13.1.

### 8.2 Competitive landscape

| Alternative | Strength | StoryForge position |
| --- | --- | --- |
| Horizontal workflow/automation (n8n, Windmill, Make, Zapier) | Broad connectors, hosted convenience, large ecosystems, lower entry pricing ($12–$20/month hosted automation tiers; $10–$20/user/month work tools). | StoryForge is narrower on connectors and hosted SaaS, but stronger on declarative packages, approval gates, audit, lineage, private deployment and governed organization/workforce records. |
| Work-management suites (Asana, Monday, ClickUp, Microsoft Planner, Google) | Collaboration, notifications, mobile UX, bundled email/calendar and broad adoption. | StoryForge adds operations records, rules, reservations, report docs, calendar overlays, organization governance and workforce metadata, but lacks polished collaboration/email/calendar parity, full HR and SSO/compliance. |
| HR/HCM and GRC platforms (Workday, BambooHR, Rippling, ServiceNow, GRC suites) | Deep HR, payroll, identity, compliance, workflow and reporting with enterprise integrations. | StoryForge has governance roles/authorities and workforce metadata but no payroll, benefits, timekeeping, SSO/SCIM or compliance certifications; it is not an HR system of record. |
| AI/orchestration frameworks and local runners (LangChain/LangGraph, Dify, Flowise, Open WebUI) | Developer mindshare, fast prototyping, model flexibility, community. | StoryForge emphasizes deterministic packages, provider neutrality, vault, approvals, audit and operations; less developer ecosystem and live provider evidence. |
| Reporting/BI tools (Power BI, Looker Studio, Metabase, Excel) | Mature analytics, connectors, sharing. | StoryForge produces governed XLSX/DOCX/PDF documents from allowlisted project/operations/database providers and records audit; not a general BI platform. |
| Email/calendar/compliance suites (Microsoft 365, Google Workspace, dedicated email tools) | Native mail/calendar collaboration, deliverability and enterprise controls. | StoryForge adds approval-gated business email, inbound triggers, calendar feeds and audit around its workflows; no hosted mailbox or full collaboration parity. |
| Custom internal tools/scripts | Exact fit, low licence cost, full control. | StoryForge adds durability, validation, RBAC, audit, retries, UI and packaging; custom builds still compete for simple cases. |

### 8.3 Positioning and differentiation

StoryForge's defensible position is **private, auditable, local-first workflow and business operations with durable outputs**. The newest modules strengthen that position: organization registry/hierarchy, structure and governance records, templates with immutable versions, workforce and AI workforce metadata, approved email sends and inbound triggers, signed outbound webhooks, controlled read-only SQLite queries plus optional PostgreSQL/SQL Server adapters, report triggers and dated calendar overlays let a team model responsibility and connect internal and external events without moving core data or credentials to a cloud service.

The added surface does not make StoryForge a cloud collaboration suite or an HR system. Email live deliverability, public webhook interoperability, Google Calendar sync, live external database host acceptance, full HR/payroll, automatic template provisioning and enterprise identity/compliance remain gaps. The wedge is strongest for privacy-sensitive, regulated-adjacent or IP-sensitive teams, consultancies and internal operations groups with repeatable document, approval, scheduling, governance and integration work; it is weaker for buyers needing broad SaaS connectors, mature cloud collaboration, SSO, certifications, 24/7 support or high-scale multi-tenant deployment.

### 8.4 Customer segments

| Segment | Fit | Main requirement or barrier |
| --- | --- | --- |
| Privacy-sensitive professional teams (legal, consulting, finance/healthcare-adjacent operations) | Good conceptual fit for local/private deployment, approvals, audit, email/webhook boundaries, calendar feeds, organization governance and report generation. | Needs trust evidence, security review, support and industry-specific acceptance; StoryForge is not certified for regulated regimes. |
| Agencies and consultancies producing repeatable client documents | Good fit for typed packages, review/QA, branding, report triggers and XLSX/DOCX/PDF deliverables. | Needs reference customers, templates, onboarding and simple packaging/pricing. |
| Internal operations, scheduling and content teams | Fit for workflows plus operations tracking, reservations, private calendar overlays, approved email and reporting. | Competes with spreadsheets, bundled suites, BI and automation tools; switching cost is high; live email/calendar/webhook interoperability is limited. |
| Organizations modeling roles, responsibilities and AI/human work | Fit for organization hierarchy, structure, governance records, templates and workforce/AI assignments. | Must not be sold as full HR/payroll/HCM; no permission-granting, automatic provisioning or SSO/SCIM; needs live acceptance and policy fit. |
| AI engineering teams needing auditable orchestration | Fit for deterministic packages, provider neutrality, vault, approval gates, MCP and controlled database access. | Competes with frameworks and platform tooling; needs live provider proof and developer ecosystem. |
| Regulated enterprises | Low near-term fit without SSO, compliance certifications, support organization and incident-response evidence. | Requires a separate enterprise/compliance program and external audit budget. |

### 8.5 Pricing and deployment models

No pricing has been validated. Plausible commercial packaging is a self-hosted annual licence plus support, possibly with per-organization or per-seat components; there is no billing, metering or licence-enforcement code. The platform is local-first and single-host, so a self-hosted team licence fits the architecture better than usage-based cloud billing. Competitor entry prices of about $9–$20 per user/month for work management and $12–$20 per month for hosted automation are anchors for buyer expectations, not a pricing validation for StoryForge's broader, support-heavy deployment. Any pricing assumption in the scenarios is illustrative and not a forecast.

### 8.6 Deployment models and enterprise requirements

| Requirement | Current position | Commercial effect |
| --- | --- | --- |
| Self-hosted private deployment on a trusted LAN | Supported and documented: Local/Network modes, TLS, pairing, deployment guide, preflight, backup/restore across 12 stores, upgrade/rollback. | Strong fit for private deployments; full clean-machine walkthrough still pending; Windows rollback is local-only in CI. |
| Cloud SaaS multi-tenancy | Not built: one host owns one data directory and local organizations; no cloud sync, horizontal scale or tenant isolation. | Blocks SaaS business model without a separate engineering program. |
| Enterprise identity (SSO/SAML/OIDC/SCIM) | Not built for the application; MCP OAuth and local users/roles exist. | Blocks many enterprise buyers and raises security-review friction. |
| High availability, failover and scale | Single host and one run at a time; no HA/failover; reliability tests cover single-host load and recovery. | Enterprises expect HA, recovery targets/SLA and scale testing. |
| Backup and disaster recovery | Encrypted full-instance backup/restore with schedule/retention, Settings status/diagnostics and CI clean-instance drills on two OS, including reporting, calendar, email, webhook, database, organization and workforce data; partial host and project backups remain narrower. | Needs documented RPO/RTO, off-host/offline storage, clean-machine restore validation and support ownership. |
| Compliance certifications | None verified: no SOC 2, ISO 27001, HIPAA or similar report; security overview explicitly disclaims compliance. | Blocks many regulated buyers; requires sustained audit effort and cost. |
| Rate limiting and abuse controls | General `/api` limiter plus persistent login/pairing limits, MCP/inbound/webhook/feed bounds, upload/report bounds and database query bounds; general buckets are in-memory per host process. | Hosted or internet-facing deployment would still need distributed quotas, WAF/DDoS protection and hardening. |
| Support, SLA and release cadence | Signing hooks, CI signing smoke, manual verified update-check CLI and CI upgrade/rollback exist; production certificate/trusted publisher/timestamp, Settings/diagnostics update card, auto-update and paid support/SLA are absent. | Required for paid team/enterprise contracts; support ownership is still a draft. |
| Billing, metering and licensing | Absent. | Needed for commercial packaging and usage-based pricing. |
| Document reporting and delivery | Definitions/templates, XLSX/DOCX/PDF, durable jobs, lineage, audit, triggers and UI exist; external delivery is absent. | Useful governed reporting asset; limited against suites with scheduled distribution and broad connectors. |
| Email and webhooks | Approval-gated email with local SMTP/IMAP, Gmail and Microsoft Graph providers, inbound polling/triggers; signed outbound webhooks and inbound trigger endpoints with UI. Live external acceptance is not recorded. | Strong private integration story when live acceptance is completed; competes with mature ESP/iPaaS suites on connectors and deliverability tooling. |
| Read-only databases | SQLite verify/schema/preview/execution plus optional read-only PostgreSQL and SQL Server adapters, `database.query` step and reporting providers; no `/databases` UI or generic SQL route; live external host acceptance not recorded. | Broader controlled data-access reach than revision 6, but still limited by read-only scope, live acceptance and dependency/licence diligence. |
| Organization and workforce governance | Organization registry, metadata-only hierarchy, effective-dated structure, governance roles/authorities/assignments, immutable template versions/adoptions/proposals, workforce/AI workforce records and bridge/UI; no HR/payroll, automatic provisioning, marketplace or permission grants. | Useful differentiated governance layer; buyers expecting HCM, automated onboarding/provisioning or permission administration will find it incomplete. |
| Calendar interoperability | Native calendar/events/recurrence, authenticated `.ics` export and public subscription feeds verified locally; optional Google Calendar OAuth/outbound/two-way sync disabled by default and verified only with a fake provider. | Useful private scheduling and ICS bridge; live Google OAuth/sync, real subscriber import, attendee scheduling and full Microsoft 365/Google parity are not available or unverified. |

### 8.7 Adoption barriers, advantages and commercial conclusion

**Barriers to adoption:** missing connectors and marketplace; installed-base advantage of large vendors and bundled suites; local-first deployment is less convenient for buyers expecting a browser SaaS link; production signing/trusted publisher and update UX gaps; manual/local-mode accessibility and error-state limits remain; handover/ownership and legal confirmations pending; lack of SSO, compliance certifications and support organization; small team and vendor-risk concerns; unproven live provider/media output quality, physical mobile behavior, live email/webhook/Google Calendar interoperability and live database host acceptance; reporting lacks external delivery and broad format coverage; organization/workforce gaps versus established HR/HCM and governance suites; switching cost from incumbents.

Fresh local-first demand evidence from 31 December 2026 supports a privacy/private-deployment wedge: 60.5% of selfh.st respondents reported using AI to help self-host, and a Cloudian enterprise survey reported 93% of IT leaders repatriating or evaluating AI workloads. The samples are self-selected or vendor-commissioned and do not establish willingness to pay, support load or security maturity; self-hosted exposure remains a buyer diligence concern. This strengthens the case for audited fail-closed defaults and clear deployment hardening guidance, not a claim of validated demand.

## 9. Commercial scenarios

The three scenarios are deliberately different kinds of value. Scenario A is a technology asset sale today. Scenario B assumes a small, early commercial product. Scenario C assumes a mature platform with recurring revenue. Only the first is close to the current state; B and C are projections.

### 9.1 Scenario summary

| Item | A: Technology asset | B: Early commercial product | C: Established commercial platform |
| --- | --- | --- | --- |
| Valuation range | **$0.7M–$2.2M** (central **$1.3M–$1.4M**) | **$0.65M–$2.1M** (central about **$1.2M**) | **$18M–$55M** (central **$25M–$40M**) |
| Evidence level | Cost/market evidence, buyer-dependent | Mostly speculative operating assumptions with market multiples | Highly speculative; depends on scale, retention and capital |
| Revenue assumption | $0 | **$0.16M–$0.45M ARR** | **$5M–$10M ARR** |
| Customer assumption | None | 20–30 paying customers, ACV $8K–$15K | 100–250+ customers or mixed enterprise base |
| Required maturity | Current repository plus clean diligence, legal/brand clearance and production signing | Production-hardened, production-signed, supported, licensed product with references and live email/calendar/provider/webhook/database acceptance | Repeatable sales, enterprise readiness, compliance, support and ecosystem |
| Main risks | No market proof, alternative build, key person, IP diligence, live-verification gaps | Churn, support load, long sales cycles, competition, capital shortage | Incumbents, open-source alternatives, AI disruption, security incident, multiple compression |

### 9.2 Scenario A: Technology asset

**What is sold:** source code, architecture, tests, documentation, workflow packages, integration catalog, operations, reporting, calendar, email, webhooks, read-only database modules including optional PostgreSQL/SQL Server adapters, organization hierarchy/governance/templates, workforce/AI workforce, EF Core persistence layer, UI component/SCSS architecture and design assets. The buyer may or may not hire the owner or team. No customer contracts, revenue or brand goodwill are included.

| Item | Assessment |
| --- | --- |
| Estimated valuation range | **$0.7M–$2.2M**; central **$1.3M–$1.4M** for an asset-only orderly sale. Strategic team-inclusive case could reach **up to about $3.0M+** if a specific buyer values the roadmap and retains key expertise. |
| Basis | Risk-adjusted cost approach and small pre-revenue market evidence. No revenue multiple applies. See §7. |
| Likely buyer profiles | (1) Workflow/AI orchestration vendor adding deterministic local execution, audit and human-approval features; (2) media/AI content tooling vendor adding review, QA and lineage; (3) professional-services or operations software vendor adding governance, reporting and private deployment; (4) enterprise IT/private-cloud vendor needing auditable workflow, document, scheduling and integration boundaries; (5) HR/governance-adjacent or GRC platform adding private workflow and organization records without building HR/payroll; (6) acqui-hire that values the engineering process and team. |
| Required product maturity | Current codebase after owner/legal licence and provenance confirmations, passing tests, dependency audit/SBOM, production-signed release or clear signing plan, demo scripts, architecture overview, known-limitations list and shortlist of integration gaps; live email/webhook/calendar/provider and external PostgreSQL/SQL Server checks either completed or clearly disclosed. |
| Customer adoption assumptions | None. |
| Revenue assumptions | None. |
| Operating cost considerations | Low maintenance if the owner retains it; buyer absorbs integration and support costs. Maintenance is not free: dependencies, provider APIs, mail/calendar/webhook APIs, database dialects/parsers, EF migrations, SQLite authorization and security patches continue. |
| Major risks | Buyer can build a narrower alternative; no revenue proof; key-person dependence; code provenance/licence diligence; hidden verification gaps (live provider/media, email, webhooks, Google OAuth/sync, feed subscriber, organization/workforce UI visual review, physical mobile, manual accessibility states, independent penetration test, production signing/update UX); live external PostgreSQL/SQL Server acceptance; missing HR/payroll/SSO; 12-store/25-project maintenance load; timing-test flakiness; brand clearance/legal confirmations; technology obsolescence. |
| Milestones to reach the scenario | (1) Complete legal/provenance/owner confirmations and formal brand-clearance review; (2) reproducible build and production-signed demo package (or verified signing credentials); (3) live acceptance evidence for the modern modules including external database hosts, or written disclosure; (4) capability and gap memo; (5) target buyer shortlist and outreach; (6) technical due diligence and negotiated asset purchase or team-inclusive deal. |

### 9.3 Scenario B: Early commercial product

**Assumptions (explicit and speculative):** StoryForge launches a supported, signed self-hosted team/enterprise edition 18–24 months after this baseline. It sells to a focused niche such as private AI content operations, audit-heavy workflow teams or document-heavy professional services. Pricing is an annual licence plus support, not usage-based cloud billing.

| Item | Assumption |
| --- | --- |
| Valuation range | **$0.65M–$2.1M**, central about **$1.2M** |
| Customer assumptions | 20–30 paying customers after 12–18 months of selling; small team and mid-market mix; 3–5 referenceable customers. |
| Pricing and revenue | ACV **$8,000–$15,000**; at 20–30 customers, ARR is **$0.16M–$0.45M**; gross margin about 75%–80% before allocating all engineering. |
| Operating costs | 3–5 FTE for engineering, support and sales/GTM at about **$180K–$220K fully loaded per FTE**: roughly **$0.54M–$1.10M per year** for payroll and overhead, plus tools, travel and marketing. Likely cash-negative while building. |
| Valuation method | Fresh 31 December 2026 benchmarks support the same broad range: 2015–2025 small SaaS under $5M revenue had a median near **2.6x revenue**; Aventis reported a **3.48x revenue median across 19 private software deals in 2026**; Acquire reported a **3.9x net-income multiple** for small SaaS in 2025; SEG's 3Q26 public SaaS median was **4.1x EV/TTM revenue** across 107 companies. These samples are thin and do not directly value a $0.16M–$0.45M ARR private business; they delimit plausible ranges, not a precise multiple. |
| Valuation arithmetic | $0.16M–$0.45M revenue × 1.7x–4.1x ≈ **$0.27M–$1.85M**. If the business reaches positive owner earnings of $100K–$200K, a 2.5x–4x SDE range gives **$0.25M–$0.80M**; a higher-growth strategic case with stronger retention and live acceptance could support the upper end of the **$0.65M–$2.1M** range. |
| Required maturity | Live-verified email/webhook/calendar/provider/media and external PostgreSQL/SQL Server paths, production signing, support ownership, handover, legal clearance, reference customers, repeatable installation/upgrade experience and clear scope boundaries (no implied HR or cloud multi-tenancy). |
| Major risks | No validated pricing; long sales cycles; support load; competition from n8n/Windmill/Microsoft/Google and HR/work-management suites; security incident; key-person risk; extension of the pre-revenue period. |

### 9.4 Scenario C: Established commercial platform

**Assumptions:** $5M–$10M ARR after roughly 4–6 years, 100–250+ customers or a mixed enterprise base, strong net retention and a mature sales/support/compliance organization. This is a speculative projection, not a forecast.

**Valuation range:** **$18M–$55M**, central **$25M–$40M**, corresponding to roughly 3x–5.5x ARR at the midpoint of the assumed scale, with wide dispersion based on growth, retention, concentration and market conditions. The newer organization/workforce/governance/templates and database adapter modules could support a broader enterprise workflow positioning, but without live acceptance, full HR/SSO/compliance and customer proof this remains speculative. Scenario C is unchanged from revision 5 and is not supported by any customer evidence in this revision.

### 9.5 Transaction and public-market cross-check (refreshed 31 December 2026)

Fresh research shows both moderate private multiples and a lower-multiple public baseline. SEG's 3Q26 public SaaS median was **4.1x EV/TTM revenue** across 107 companies (up from 3.3x in 2Q26). Aventis's 2026 private-software sample showed a **3.48x revenue median across 19 deals** and a 14.9x EBITDA median across 4 deals; its 2015–2025 small-SaaS dataset showed **2.6x revenue** for companies under $5M revenue. Acquire's 2025 report showed a **3.9x net-income multiple** for small SaaS. These data points come from small, definition-varying samples and cannot be applied mechanically to a pre-revenue, multi-stack platform of this size; there is no reliable public benchmark for StoryForge's exact profile. Source links are in §13.1.

## 10. Remaining development, 1.0 readiness and external dependencies

### 10.1 Readiness against intended 1.0 areas

| Area | Local status | Remaining gap before production claim |
| --- | --- | --- |
| Workflow packages, builder and durable runs | Implemented and tested. | Live model quality; broader package acceptance. |
| Organizations, RBAC, agents and Network mode | Implemented and tested; `app.db` remains security authority. | SSO/SAML/SCIM, enterprise identity integration, independent security review. |
| Organization hierarchy, structure, governance and templates | Implemented locally: `organization.db` migrations 1–6, registry sync/verify, hierarchy rules, effective-dated structure, governance records, immutable template versions/adoptions/proposals, UI/API. | Automatic legacy conversion, template provisioning/marketplace, permission integration (intentionally absent), live organization-specific acceptance and independent security review. |
| Workforce and AI workforce | Implemented locally: `workforce.db` migrations 1–3, human/member records, jobs/positions/vacancies/assignments/reporting chart, AI workforce records, bridge preview/apply/revert, UI/API. | No HR/payroll/benefits/timekeeping; bridge never changes security state; live acceptance and scale evidence. |
| Operations | Implemented and tested, including report rules and EF migrations 1–15. | Live connectors, enterprise scale, support operations. |
| Reporting | Implemented: preview, jobs, XLSX/DOCX/PDF, triggers, lineage, UI. | External delivery, scheduler extensions, cross-platform pixel parity, live examples. |
| Platform calendar | Implemented locally, feeds and optional Google path. | Live Google OAuth/sync, real subscriber import, attendee/recurring inbound parity. |
| Platform webhooks | Implemented locally with outbound/inbound tests. | Live public-HTTPS delivery, real receiver/sender interoperability, production ops evidence. |
| Email workflow and providers | Implemented locally with fake providers/local TLS servers. | Live Gmail/Microsoft OAuth, real SMTP/IMAP deliverability, trusted relay/DNS authentication, mailbox acceptance. |
| Read-only databases | SQLite implemented and tested locally; optional PostgreSQL/SQL Server adapters implemented with local container checks on 2026-12-28; workflow/reporting integration. | Live external PostgreSQL/SQL Server host acceptance; no `/databases` UI or generic SQL route; dependency/licence/SBOM review for approved drivers remains ongoing. |
| EF Core persistence | Module stores and 40 migrations implemented; backup/restore and repository tests. | Partial adoption (`runs.db`, `app.db`, audit, rate-limits, inference, vault outside EF); mixed shared-file SQLite migration handling; performance/timing-test stability; no cloud provider switch for host metadata. |
| UI architecture and documentation | Component-domain folders, SCSS foundation, 648 UI tests, 25 E2E, README refresh merged. | Design status headers stale in two design records; manual accessibility and full visual review incomplete; generated schema churn. |
| Packaging, backup, signing, upgrade | Hooks and smoke tests implemented; full-instance backup covers all host stores. | Production code-signing certificate/trusted publisher/update metadata, full clean-machine acceptance, support ownership. |

### 10.2 External-dependent backlog: closed issues are relocation, not completion

The external-dependency register at [docs/backlog/README.md](../backlog/README.md) is the source for current issue status. It includes live provider/media acceptance, live email provider/inbox acceptance, live Google Calendar/feed acceptance, clean-environment and handover evidence, independent penetration testing, production signed releases, physical Android/iOS verification, role-based guide final acceptance, owner/legal licence confirmations and live public-HTTPS webhook checks. Unlike revision 6, the optional PostgreSQL (#1162) and SQL Server (#1163) adapters are now implemented locally; live acceptance against externally hosted database instances remains an external evidence gap, not a completion claim.

### 10.3 Conditional and future scope

Conditional upside includes live acceptance and remediation for email, webhooks, calendar, providers, external PostgreSQL/SQL Server hosts and clean machines; external report delivery; SSO/SAML/OIDC/SCIM; enterprise compliance and support; a cloud/multi-tenant program; HR/payroll/timekeeping integrations; and automatic organization template provisioning/marketplace behavior. Each requires separate decisions, engineering and budgets. None is included in the current replacement-cost baseline except where implementation already exists: organization/workforce/governance/templates, EF Core persistence, UI architecture migration and optional read-only PostgreSQL/SQL Server adapters are included as implemented scope, while full HR, automatic provisioning and host metadata multi-database support are not.

## 11. Methodology, assumptions, risks and confidence levels

### 11.1 How each estimate was calculated

Replacement cost is a bottom-up subsystem estimate cross-checked against repository line/file counts, test volume, integration boundaries and security requirements. Lines of code are a sizing input, not a direct price formula. Scenario rates apply loaded US labor assumptions and utilization. Asset value applies buyer-alternative, market-proof and verification discounts plus strategic-fit upside. Commercial scenarios B and C are explicit speculative cases anchored to small SaaS and public-market multiples; Scenario A is the only value close to the current pre-revenue state. External market and labor benchmarks were refreshed on 31 December 2026; see §13.1.

### 11.2 Financial terms and conventions

All amounts are USD; approximate values are rounded. Person-month and FTE definitions are in §3.1. "Asset-only orderly sale" assumes a negotiated sale with reasonable diligence and no customer contracts. "Strategic team-inclusive upside" assumes a buyer values the roadmap and retains key expertise; it is conditional, not a base value. "Potential commercial enterprise value" combines a revenue business today and scenario outcomes; no forecast is asserted.

### 11.3 Evidence reliability

Repository metrics, test counts and CI gates are high-confidence because they come from the tracked tree at `1ebb4d1a` and observed CI run `52863778733` on matching application/test tree `0684f358`. Capability status is verified against code, docs and tests, with live external paths explicitly marked unverified. Labor, replacement-cost and asset-value estimates carry medium and low-to-medium confidence. External market, transaction, pricing, labor and adoption research was freshly retrieved on 31 December 2026 with source links in §13.1; benchmarks have differing definitions, small private-deal samples and survey-method limits.

### 11.4 Confidence levels and factors that could change estimates

Confidence falls when assumptions move to buyer fit, pricing, retention and external acceptance. Factors that could raise value include live acceptance evidence including external PostgreSQL/SQL Server hosts, reference customers, production signing, SSO/compliance, independent security review, completed design-status/coverage reconciliation and a clean timing-test record. Factors that could lower value include security findings, maintenance burden, key-person loss, failed external acceptance, legal/provenance issues, dependency/licence complications and stronger low-cost competitors.

## 12. Baseline comparability and reassessment

### 12.1 Baseline record

This report is revision 7, assessed on 31 December 2026 against `main` at `1ebb4d1a` (30 December 2026), which includes the README refresh merged as PR #1285. Source and test metrics come from that tree before this report was added; test counts come from CI run `52863778733` on PR head `0684f358`, whose application/test tree matches the merged commit. Local validation and the repeated main-push C# client failures are recorded in §6.1. Earlier valuation baselines remain linked in §13.2.

### 12.2 Delta since revision 6

| Dimension | Revision 6 (28 Dec, `a4cc29b1`) | Revision 7 (31 Dec, `1ebb4d1a`) | Change |
| --- | --- | --- | --- |
| Commits | 600 | 641 | +41 (5–30 December 2026) |
| Handwritten C# production | 225,511 lines / 697 files | 279,585 lines / 892 files | +54,074 lines / +195 files, including organization/workforce/Data projects, EF migrations and optional database adapters |
| Python production | 34,383 lines / 128 files | 34,415 lines / 128 files | +32 lines |
| UI TS/TSX production | 62,488 lines / 345 files | 74,203 lines / 376 files | +11,715 lines / +31 files |
| UI generated schema | 40,533 lines | 54,002 lines | +13,469 lines |
| UI styles | 3,291 CSS lines | 3,037 SCSS lines / 25 files (no CSS) | Modular SCSS foundation replaces flat CSS; -254 lines |
| Application API paths / methods | 364 paths / 489 methods | 466 paths / 631 methods | +102 paths / +142 methods |
| Runtime API paths / methods | 38 paths / 44 methods | 38 paths / 44 methods | Unchanged |
| Built-in step types | 20 distinct step-type IDs (21 versioned definitions) | 20 distinct step-type IDs (21 versioned definitions) | Unchanged |
| Primary tests (unique) | 3,556 | 3,857 | +301 (Python counts similar; .NET +232; UI +69) |
| Browser E2E tests | 25 | 25 | Unchanged |
| CI checks | 17 | 17 | Same gate count; pre-merge run all green after repeated C# attempts; main-push C# client failed on attempts 1 and 2 (other 16 checks passed on attempt 2) |
| Realistic replacement cost | $3.32M central | $3.88M central | +$560k (+16.9%) |
| Software asset value | $0.6M–$1.9M (central $1.1M–$1.2M) | $0.7M–$2.2M (central $1.3M–$1.4M) | Higher scope, still pre-revenue |
| Commits/delivery scope | Webhooks, email providers/inbound, SQLite databases, report triggers, dated overlays | Organization hierarchy/structure/governance/templates, workforce/AI workforce, EF Core persistence, optional PostgreSQL/SQL Server adapters, UI component/SCSS migration, README refresh and fresh research | New governance, persistence and adapter scope; live-acceptance gaps remain |
| External acceptance | Live email/webhook/calendar/SQLite gaps; PostgreSQL/SQL Server unimplemented | Optional PostgreSQL/SQL Server adapters implemented and locally tested; live external database host acceptance and prior live gaps remain | Implementation gap closed for optional adapters; live evidence still absent |
| Maintainability baseline | 24 suppressions; coverage baseline stale; design status drift | 24 suppressions expiring 2027-03-31; coverage metadata still stale; 12 stores/25 projects/40 migrations; design status drift in two records; main-push C# client failures | Higher maintenance load, clearer metrics |

### 12.3 Reassessment triggers and delta template

Reassess when: live email/calendar/webhook/provider/external-database acceptance is recorded; a security review or penetration test, legal/licence confirmation or production signing milestone completes; a customer, contract or revenue exists; HR/payroll or automatic organization provisioning is implemented; coverage metadata, design status headers or timing tests are addressed; or a major architecture, dependency or security change lands. Use the same four headline measures, baseline metrics, test counts, CI check count, external-backlog status, freshness of external research and valuation bridge so revisions remain comparable.

## 13. Sources and repository evidence

### 13.1 External sources and research (freshly retrieved 31 December 2026)

External market, transaction, competitor pricing, labor and local-first adoption research was retrieved on 31 December 2026. Earlier source lists (S1–S74) in revision 5 and revision 6 remain historical records; the following sources support revision 7:

- **Labor and benefits:**
  - US Bureau of Labor Statistics, Occupational Employment and Wage Statistics, May 2025 national estimates: <https://www.bls.gov/oes/current/oes_nat.htm>.
  - US Bureau of Labor Statistics, Employer Costs for Employee Compensation, September 2026 release: <https://www.bls.gov/news.release/ecec.nr0.htm>.
  - US Bureau of Labor Statistics, Employment Cost Index, September 2026 release: <https://www.bls.gov/news.release/eci.nr0.htm>.
  - Accelerance, software engineering rates 2026 (November 2026): <https://www.accelerance.com/blog/software-engineering-rates-2026>; 2026 outsourcing rate trends (November 2025): <https://www.accelerance.com/blog/2026-outsourcing-rate-trends-asia-europe-latam>.
- **Market sizing:**
  - The Business Research Company, business workflow automation global market report: <https://www.thebusinessresearchcompany.com/report/business-workflow-automation-global-market-report>; business process automation: <https://www.thebusinessresearchcompany.com/report/business-process-automation-global-market-report>; enterprise workflow software: <https://www.thebusinessresearchcompany.com/report/enterprise-workflow-software-global-market-report>.
  - Global Market Insights, workflow automation market: <https://www.gminsights.com/industry-analysis/workflow-automation-market>.
- **Transactions, multiples and pricing:**
  - Software Equity Group, quarterly SaaS report (3Q26): <https://softwareequity.com/research/quarterly-saas-report>.
  - Aventis Advisors, software valuation multiples: <https://aventis-advisors.com/software-valuation-multiples>; SaaS valuation multiples: <https://aventis-advisors.com/saas-valuation-multiples>.
  - Acquire.com, 2025 multiples report: <https://blog.acquire.com/wp-content/uploads/2026/02/Acquire.com-Multiples-Report-2025.pdf>.
  - Vendor list pricing: Zapier <https://zapier.com/pricing>; Make <https://www.make.com/en/pricing>; n8n <https://n8n.io/pricing>; Asana <https://asana.com/pricing>; Monday <https://monday.com/pricing>; ClickUp <https://clickup.com/pricing>; Microsoft Power Automate <https://www.microsoft.com/en-us/power-platform/products/power-automate/pricing>.
- **Local-first and private AI demand:**
  - selfh.st, 2026 self-hosting survey results: <https://selfh.st/survey/2026-results>.
  - Cloudian, enterprise AI workload repatriation survey press release: <https://cloudian.com/press/enterprise-repatriating-ai-workloads.md>.

Research limits: market reports use inconsistent definitions; private-company multiples come from small samples and vary by deal structure; public SaaS multiples are not directly comparable to a pre-revenue private asset; competitor prices are list prices on selected annual tiers; and the demand surveys are self-selected or vendor-commissioned. These sources provide context and cross-checks, not proof of a market for StoryForge.

### 13.2 Repository evidence

- **Code and metrics:** `dotnet/src/` and `dotnet/tests/`, `src/inference/`, `tests/`, `scripts/`, `ui/src/`, `ui/e2e/`, `integrations/`, `workflows/` and `archive/workflows/` at `1ebb4d1a`; see §2.1 for line/file measurements.
- **Contracts and CI:** [`openapi.app.json`](../../openapi.app.json), [`openapi.json`](../../openapi.json), [`.github/workflows/ci.yml`](../../.github/workflows/ci.yml), [`tests/unit/test_ci_gates.py`](../../tests/unit/test_ci_gates.py), [`.github/nightly-review-baseline.json`](../../.github/nightly-review-baseline.json), [`docs/quality/coverage.md`](../quality/coverage.md) and CI run `52863778733` (pre-merge 17-check pass); main-push run `52868729406` failed the C# client job on attempts 1 and 2 (other 16 checks passed on attempt 2).
- **Documentation and guides:** [documentation index](../README.md), [`README.md`](../../README.md), [`dotnet/README.md`](../../dotnet/README.md), [`ui/README.md`](../../ui/README.md), [`workflows/README.md`](../../workflows/README.md), [external-dependency backlog](../backlog/README.md), [email workflow guide](../email-workflow.md), [webhook operations](../webhooks.md), [workflow authoring guide](../workflow-authoring.md), [operator guide](../operator-guide.md), [administrator guide](../admin-guide.md), [getting started](../getting-started.md), [security overview](../security-overview.md), [compatibility policy](../compatibility.md), [provenance register](../provenance.md), [supply-chain evidence](../supply-chain/README.md), [handover](../handover.md) and [support](../support.md).
- **Active design records for current scope:** [organization, workforce and governance architecture](../design/organization-workforce-governance.md), [organization hierarchy](../design/organization-hierarchy.md), [organization-aware roles and RBAC](../design/organization-rbac.md), [StoryForge.Data and EF Core adoption](../design/storyforge-data-ef-core.md), [StoryForge.Data shared database boundaries and Operations slices](../design/storyforge-data-shared-databases.md), [UI component and SCSS architecture](../design/ui-component-architecture.md), [read-only database connectivity](../design/read-only-databases.md), [platform webhooks](../design/platform-webhooks.md), [report generation triggers](../design/report-generation-triggers.md), [dated source records](../design/dated-source-records.md), [email integration foundation](../design/email-integration.md), [platform calendar](../design/platform-calendar.md), [document reporting services](../design/document-reporting-services.md) and [business operations layer](../design/business-operations-layer.md).
- **Prior reports and evidence:** [revision 6](archive/storyforge-full-platform-valuation-2026-12-28.md) (archived revision with webhooks/email/SQLite/trigger/overlay baseline), [revision 5](archive/storyforge-full-platform-valuation-2026-12-26.md) (full prior external source list), [revision 4](archive/storyforge-full-platform-valuation-2026-12-25.md), [revision 3](archive/storyforge-baseline-valuation-2026-12.md), [revision 2](archive/storyforge-baseline-valuation-2026-12-revision-2.md), [revision 1](archive/storyforge-baseline-valuation-2026-12-revision-1.md), [valuation improvement roadmap](archive/storyforge-valuation-improvement-roadmap-2026-12.md), [evaluation remediation](archive/evaluation-remediation-2026-12.md), [sale scenario analysis](storyforge-sale-scenarios-2026-12.md), [platform calendar interoperability verification](platform-calendar-interoperability-verification.md), [reporting POC evidence](archive/reporting-poc-evidence.md), [reporting audit durability](archive/reporting-audit-durability.md), [PDF renderer verification](archive/pdf-renderer-verification.md), [full-instance backup](full-instance-backup.md), [vault recovery](vault-recovery.md), [signing acceptance](signing-acceptance.md), [reliability and load](archive/reliability-load-2026-12.md), [upgrade and rollback acceptance](upgrade-rollback-acceptance.md), [accessibility verification](accessibility-verification.md), [live provider acceptance](live-provider-acceptance.md), [provider acceptance requirements](../provider-acceptance-requirements.md), [UI screenshots](ui-screenshots.md) and [UI icons](ui-icons.md).

This report is an engineering research estimate, not an appraisal, fairness opinion, legal opinion, investment recommendation or sale-price promise.
