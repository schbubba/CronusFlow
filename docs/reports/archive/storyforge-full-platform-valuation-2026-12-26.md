# StoryForge full-platform valuation assessment — December 2026 (revision 5)

> **Archived:** moved to `docs/reports/archive/` on 2026-12-28. This is a historical record, not current instructions or current figures; see the [docs index](../../README.md) for current reports. For current figures, see [revision 7](../storyforge-full-platform-valuation-2026-12-31.md); any "current" wording in this file refers to its own snapshot date.


**Assessment date:** 26 December 2026 (revision 5; first baseline 21 December 2026)

**Assessment type:** Full-platform valuation update with refreshed external market, transaction, pricing and local-first adoption research, covering the platform calendar module, runtime secret hardening, maintainability splits and the 17-check CI workflow.

**Repository baseline:** `main` at commit `9a457e6` (26 December 2026). Source and test metrics come from `9a457e6`; test counts come from the successful CI run `52020457177` on tree `37b49b9`, which has the same application and test code as `9a457e6` and differs only in workflow and documentation updates.

**Currency:** US dollars (USD), unless stated otherwise.

**Revision note:** Revision 5 updates the December 2026 valuation for the platform calendar module (C1–C10), managed-vault Google Calendar wiring, Operations and calendar secret hardening, maintainability splits, and the removal of the slow Windows upgrade/rollback CI variant (17 CI checks remain). External market, transaction, competitor pricing and private/local-first adoption research was retrieved again on 26 December 2026. Replacement cost and asset value rise modestly because the calendar module adds real engineering scope. Commercial scenarios remain speculative: there are still no customers, revenue, retention or independent commercial validation. Earlier snapshots remain [revision 1](storyforge-baseline-valuation-2026-12-revision-1.md), [revision 2](storyforge-baseline-valuation-2026-12-revision-2.md), [revision 3](storyforge-baseline-valuation-2026-12.md), [revision 4](storyforge-full-platform-valuation-2026-12-25.md) and the [valuation improvement roadmap](storyforge-valuation-improvement-roadmap-2026-12.md).

**Scope and status:** This is a research and documentation report. It does not change application code, database schemas, configuration or behavior, and it does not create issues or milestones. It is not a formal appraisal, fairness opinion or investment recommendation. All projections are uncertain.

> **Scope decisions retained from 23 December 2026:** The owner retained StoryForge and cleaned user-visible legacy naming; compatibility paths remain. `short-drama-episode` and `short-drama-production` are archived under `archive/workflows/` and excluded from default distributions. Core 1.0 remains the workflow builder, organizations, general workflows, operations, document reporting and the platform calendar. The ten external-dependent backlog issues were closed as backlog relocation on 25 December 2026; closure is **not** a completion claim for live providers, production signing, physical devices, clean-environment acceptance, penetration testing or legal review.

**Evidence labels used in this report:**

- **Verified:** The capability exists in the repository and passes automated tests or CI gates observed on the matching tree.
- **Partially verified:** The code and tests exist, but at least one important production path is not exercised by automated tests or observed in CI.
- **Prototype or incomplete:** A narrow implementation exists, but it is not complete for production use.
- **Designed only:** A design document exists, but the capability is not built.
- **Planned:** Future or backlog work with no implementation.

## 1. Executive summary

StoryForge remains a substantial, process-heavy, local-first software platform and is still not a commercial business. The cost to reproduce the software is real and has increased with the platform calendar module. Demonstrated market value is still effectively zero because there are no customers, revenue or validated pricing.

### 1.1 Four headline numbers

| Measure | Estimate | Basis and confidence |
| --- | --- | --- |
| **Replacement cost** (independent professional team, loaded labor) | Optimistic **$1.4M–$1.9M** (central **$1.7M**); Realistic **$2.5M–$3.3M** (central **$2.9M**); Conservative **$4.7M–$6.7M** (central **$5.8M**) | Bottom-up subsystem estimate, 101 to 218 productive person-months. Excludes hardware, provider usage, legal work, certification audits, signing credentials and sales. **Medium confidence.** |
| **Traditional development timeline** | **18 months** (about 6.2 FTE), **23 months** (about 7.1 FTE), or **31 months** (about 8.4 FTE), with ranges of about 16–19, 21–25 and 27–35 months | Staffed effort with onboarding, coordination and stabilization. **Medium confidence.** |
| **Software asset value** (pre-revenue IP and technology) | **$0.5M–$1.7M**; central estimate about **$1.0M–$1.1M** | Risk-adjusted cost and market evidence. About 17%–58% of realistic replacement cost. Strategic and team-inclusive upside is conditional on a buyer fit. **Low-to-medium confidence.** |
| **Potential commercial enterprise value** | Today as a revenue business: **effectively $0** (no customers or revenue). Scenario A technology sale: **$0.5M–$1.7M** (central $1.0M–$1.1M). Scenario B early product: **$0.6M–$1.9M** (central about $1.1M). Scenario C established platform: **$18M–$55M**, central **$25M–$40M** | Scenario B assumes $0.16M–$0.45M ARR. Scenario C assumes $5M–$10M ARR with strong retention. Scenario C is a speculative projection, not a forecast. **Low confidence for projections.** |

### 1.2 Key findings

- **The platform is broad and now includes a platform calendar module.** Handwritten production code is about 259,000 lines across C# (169,700), Python (33,540) and TypeScript/TSX (55,615, excluding the generated API schema), plus about 169,500 lines of test code, 14,841 lines of generated C# client (179 files), 30,905 lines of generated UI schema, 3,191 CSS lines, 43 YAML files for five default workflow packages, 21 integration definitions, 92 Markdown files under `docs/` before this report (38,798 lines) and 29 design documents (19,970 lines).
- **The platform calendar module is implemented and verified locally.** `StoryForge.Calendar` owns a separate `calendar.db` store with migrations 1–3 for calendars, events, occurrence exceptions, participants and reminders, feeds, connections, bindings, mappings, conflicts and outbox. The host adds human-only calendar and event routes with `calendar.read`, `calendar.write` and `calendar.manage`, recurrence exceptions, idempotency, ETag/`If-Match`, private-event busy projection, authenticated `.ics` export, hash-token subscription feeds with one-time secrets and revocation, day/week/month/agenda UI and read-only operational overlays. Optional Google Calendar OAuth/PKCE, secondary-calendar binding and outbound/two-way sync use the managed runtime vault and remain disabled by default. **Live Google OAuth, live sync, real feed-subscriber import and browser visual review are not verified.**
- **Runtime secret and contract hardening landed.** Operations and calendar secrets moved to the managed vault with admin-only runtime set/resolve routes and no environment fallback; the shared scoped secret-service helper replaced duplicate wrappers; Google Calendar configuration is validated at host startup; the app OpenAPI contract now has 301 path keys (298 `/api/` paths, 392 methods), including 25 calendar-related paths and the public `/calendar/feeds/{token}.ics` route. The runtime API has 32 paths.
- **Automated verification remains strong with 17 CI checks.** The Windows `Upgrade rollback` CI variant was removed on 26 December because it took 17.8 minutes per pull request; the Linux variant remains. On tree `37b49b9`, all 17 checks passed: 1,546 Python tests on Ubuntu (8 skipped), 1,543 on Windows (11 skipped), 1,203 .NET tests, 545 UI tests in 82 files and 22 browser E2E tests. That is 3,294 primary tests plus 22 browser E2E tests. The automatic main push run on `9a457e6` passed all 17 checks on rerun attempt 2 after an initial run with two .NET test failures that passed on rerun. Nightly maintainability scan reports **0 active findings**; the checked-in baseline still has 24 suppressions and was not changed.
- **Calendar maintainability findings were resolved.** Oversized calendar modules and the calendar UI overlay were split into cohesive partials and helpers, leaving calendar production modules at or below their thresholds (800 lines for C#, 500 lines for TypeScript).
- **External acceptance is still incomplete.** No live provider/media acceptance run, independent penetration test, production code-signing certificate/trusted metadata, physical mobile device verification, full fresh-environment clean-machine walkthrough, second-reviewer handover review or owner/legal licence confirmation exists. The calendar adds unverified live Google OAuth/sync, feed-subscriber import and browser visual review.
- **The history is not a human-effort baseline.** The repository records 583 commits from 5 to 26 December 2026. Earlier commits carry AI-assistant attribution. The compressed history shows rapid assisted development, not a traditional team timeline.
- **New external research confirms large adjacent markets and a wide transaction range.** Workflow automation market estimates vary by definition from about $14.96B in 2026 (business workflow automation) to $34.05B (broad workflow automation); M&A evidence spans roughly 0.9x to 19x revenue/ARR across specific deals, while broader software M&A medians were 2.6x revenue for small deals and public SaaS traded at a 4.1x EV/TTM revenue median in 3Q26. Competitor pricing spans about $9–$20 per user/month for work management and roughly $12–$50 per month for hosted automation entry tiers. The evidence shows active demand and pricing anchors, not a proven market for StoryForge.
- **Replacement cost is still not asset value.** A buyer can build a narrower alternative, license a competitor or wait. Without customers, recurring revenue, cleared brand/legal rights and independent security evidence, the asset range stays far below replacement cost.
- **The strongest commercial wedge remains private, auditable, local-first workflow, operations and document work.** The calendar and reporting additions strengthen the output layer: repeatable scheduled work, operational dates, ICS feeds, optional private Google sync and versioned XLSX/DOCX/PDF deliverables. Horizontal workflow, work-management and reporting markets remain crowded, and local-first deployment transfers security operations to the buyer.

### 1.3 Confidence at a glance

| Topic | Confidence | Why |
| --- | --- | --- |
| Repository metrics, test counts, CI gates | **High** | Counted from tracked files and observed in CI on `37b49b9`; application code matches `9a457e6`. |
| Existing capability status | **High to medium** | Checked against code, documentation, reports and tests; live provider, calendar OAuth/sync, physical-device and production-signing paths are not exercised. |
| Replacement cost and timeline | **Medium** | Bottom-up estimate with explicit ranges; productivity and scope assumptions can move results by 25%–40%. |
| Software asset value | **Low to medium** | No revenue and few direct comparable sales; value depends on buyer fit. |
| Commercial scenarios B and C | **Low** | Speculative customer, pricing and retention assumptions. |
| External market and transaction research | **Medium** | Reputable secondary research and reported deal terms, but definitions vary and private-company multiples are incomplete. |

## 2. Current platform capability inventory

### 2.1 Repository baseline metrics

Metrics are for the source tree at `9a457e6` (26 December 2026), before this report was added. Line counts include blank lines and comments. JSON and YAML counts include contracts, lock files, schemas and workflow definitions, not only application logic. Test counts are from CI run `52020457177` on `37b49b9`.

| Metric | Value | Notes |
| --- | --- | --- |
| Repository history | 583 commits, 5–26 December 2026 | Rapid, AI-assisted build history. |
| Handwritten C# production code | 169,700 lines in 590 `.cs` files | App 89,298/301; Operations 34,318/91; Conductor 15,961/46; Reporting 12,532/53; Calendar 8,984/34; Core 5,603/50; Client 1,924/7; Contracts 1,080/8. Excludes 14,841 generated client lines in 179 files. |
| C# test code | 101,342 lines in 170 `.cs` files | Five test projects; CI runs four offline suites with 1,203 passing tests (1,121 StoryForge, 69 client, 6 stub, 7 contract), including 20 calendar-related test/support files (13,327 lines). |
| Python production code | 33,540 lines in 128 `.py` files | FastAPI inference, providers, media, MCP, storage, security and calendar secret helpers. |
| Python test and helper code | 36,727 lines in `tests/`; 14,409 lines in `scripts/` | Unit, integration and mock tests plus CI/operator scripts (11,026 Python, 1,532 shell, 1,851 PowerShell). |
| UI production code | 55,615 lines in 330 TS/TSX files | Excludes test files and generated schema; includes calendar pages/components. Plus 3,191 CSS lines and 30,905 lines in the generated API schema. |
| UI test code | 31,468 lines in 82 test files; 3,872 lines in 14 browser E2E spec/support files | Vitest and Testing Library; 545 UI tests in 82 files; 22 Playwright browser E2E tests. |
| Platform calendar subsystem | 8,984 C# lines in `StoryForge.Calendar`; 14,174 lines in 43 host `Web/Calendar` files; 4,749 UI production lines in 27 files (calendar directory production plus `CalendarPage.tsx`); 13,327 C# calendar test/support lines (20 files) and 2,007 UI calendar test lines (4 files) | Separate `calendar.db` migrations 1–3; 25 calendar-related app API paths; feed/OAuth/sync/conflict routes and UI sharing/sync panel. |
| Document reporting subsystem | 12,532 C# lines in `StoryForge.Reporting`; 6,421 lines in host reporting endpoints/services; 10,113 test lines; 4,649 UI production lines | Plus reporting UI tests and one reporting browser E2E spec; `reporting.db` schema migration 4; 31 reporting API path keys (39 methods); 3 reporting permissions. |
| Workflow packages and YAML | 5 default packages; 43 YAML files; 2,044 lines. Plus 2 archived story packages: 41 YAML files; 1,886 lines. | Default distribution has five general packages; `short-drama-episode` and `short-drama-production` are archived. |
| Integration definitions | 21 YAML definitions | 11 inference providers and 10 media providers, including deterministic fakes. |
| Application API | 301 path keys in `openapi.app.json` (298 `/api/` paths, 392 methods) | Checked-in contract; drift gate in CI. Includes 25 calendar-related paths and 31 reporting path keys; also `/pair`, `/openapi.app.json` and public feed route. |
| Runtime API | 32 path keys, 35 methods in `openapi.json` | Python inference/media wire contract with drift gate, including calendar and integration admin secret routes. |
| MCP tools | 23 tools | 11 workflow/project/run/artifact tools, 9 operations read tools and 3 confirmed operations writes; plus resources and one prompt. |
| Design documents | 29 files under `docs/design/`, 19,970 lines | Includes implemented designs, reporting and calendar designs and unbuilt target designs. |
| Documentation | 92 Markdown files under `docs/`, 38,798 lines | Plus root and component READMEs. Total Markdown before this report: 122 files, 43,444 lines; 25 report files, 9,508 lines. |
| Automated tests passed in CI | **3,294** primary tests plus **22** browser E2E | Python Ubuntu 1,546 passed/8 skipped; Windows 1,543 passed/11 skipped; .NET 1,203; UI 545 in 82 files. CI run `52020457177` on `37b49b9`. |
| CI checks | **17** | Python tests (Ubuntu/Windows), Ruff, dependency audit, OpenAPI drift, C# client, UI, Browser E2E, package build, package smoke (2 OS), full backup acceptance (2 OS), upgrade/rollback (Linux), release signing smoke (2 OS), SBOM and licence inventory. |

### 2.2 Current architecture and boundaries

The current code is a three-layer, local-first application. It is not a cloud multi-tenant service. One host owns one data directory. Runs execute one at a time from a durable SQLite store. The Python runtime has no project state. Reporting adds a host-owned reporting module, a bounded reporting database and organization/project document storage, with PDF rendering isolated in a child process. The platform calendar adds a separate host-owned calendar database, a pure domain library and an optional Google provider path that stores only vault references.

```text
Clients
  Desktop browser, Capacitor shell, CLI, API clients, calendar feed subscribers
        |  HTTP/HTTPS + SSE; MCP over stdio or /mcp; public tokenized .ics feed
        v
StoryForge.App (.NET 8 host, composition root)
  Web API (/api) + static UI + auth/TLS + SSE
  StoryForge.Core       workflow, project, artifact contracts
  StoryForge.Calendar   calendars, events, recurrence, iCalendar, feeds, sync models
  StoryForge.Conductor  package discovery, validation, run lifecycle
  StoryForge.Operations operations kernel, rules, resources, integrations
  StoryForge.Reporting  report definitions/templates, data providers,
                        snapshots, durable jobs, XLSX/DOCX/PDF renderers
  InferencePlatform.Client -> Python runtime (HTTP/HTTPS)
  Security audit service (in-process; loopback or authenticated remote listener)
  Diagnostics, settings, backups, CLI (workflow, project, audit, reporting, calendar, web)
        |
        +--> data/runs.db   projects, runs, steps, artifacts, approvals, batches, QA
        +--> data/app.db    users, orgs, roles, agents, tokens, connections, grants
        +--> data/audit.db  append-only hash-chained security audit log
        +--> data/operations.db  operations, work items, rules, resources, integrations
        +--> data/reporting.db   report definitions, templates, jobs, snapshots,
        |                       requests, source references, audit outbox
        +--> data/calendar.db    calendars, events, occurrence exceptions, participants,
        |                        reminders, feeds, connections, bindings, mappings,
        |                        conflicts and sync outbox
        +--> data/rate-limits.db persistent login and pairing rate-limit counters
        +--> data/projects/<projectId>/  artifact bytes and package snapshots
        +--> data/organizations/<orgId>/documents/  organization-generated documents
        +--> data/workflows, data/workflow-builder  org packages and drafts
        |
        v  HTTP/HTTPS + bearer token
Python inference service (FastAPI)
  Workflow step runtime, provider adapters, media adapters
  Provider config and verification (inference.db), encrypted vault (data/secrets)
  Calendar and integration admin secret set/resolve routes
  MCP stdio gateway and loopback adapter bridge
        |
        v  HTTPS (optional for calendar; Google disabled by default)
  External model, image, speech and music providers; optional Google Calendar
```

Key boundaries observed in the code and docs:

- **Host owns state and authority.** Organizations, RBAC, scopes, audit, projects, runs, artifacts, reporting definitions/templates/jobs/documents and calendar data are owned by the host. The Python runtime resolves secrets only through explicit host/runtime routes and does not own project or calendar state.
- **Calendar is isolated by dependency direction.** `StoryForge.Calendar` depends on Core; Operations, Conductor and Reporting do not reference Calendar. Host calendar routes and worker live under `Web/Calendar`, and the UI calendar lives under `ui/src/pages/calendar` plus `CalendarPage.tsx`.
- **Reporting is isolated but coupled at host boundaries.** The reporting module owns definitions, snapshots, renderers and its audit outbox, while project/operations data enters through allowlisted providers.
- **Operations has its own store and outbox.** Integration connections, inbound endpoints, action outbox, exceptions, resources/reservations and rules use `operations.db`, with secret values referenced from the managed vault.
- **Secret values are separated from metadata.** Calendar and Operations connections store opaque vault references. Admin-only runtime routes set/resolve secrets; no environment fallback exists for user calendar or integration secrets.
- **Optional external calendar sync is fail-closed and gated.** Google Calendar is disabled by default, two-way sync requires enablement, and missing or corrupt vault entries stop dispatch rather than falling back to weaker storage.
- **External boundaries remain the main uncertainty.** Google OAuth/sync, live model/media providers, production signing/trusted update metadata, clean-machine installs, physical devices and legal/licence clearance are not validated end to end.

### 2.3 Capability inventory by maturity

#### Implemented and verified

- Declarative workflow packages, schema validation, five default packages, archived story packages, builder drafts/templates/publish/versions, organization scoping and import/export.
- Durable run engine with steps, attempts, events, leases, restart recovery, approvals/change rounds, batches, artifacts/lineage, review/QA gates and exports.
- Python inference/media runtime with provider-neutral contracts, 21 integration definitions, fake engines, vault, provider verification hardening and live acceptance harness (live execution not verified).
- Organizations, projects, members/invitations/ownership transfer, RBAC, service identities, organization agents, connection metadata/grants/defaults and preferences.
- Local-owner mode, Network login/sessions/CSRF, TLS generation/import/CA, pairing/certificate pinning, API tokens, service identity scopes and MCP OAuth.
- Hash-chained audit store, optional remote audit listener, structured logs, health/readiness, diagnostics bundles and error fingerprints.
- MCP stdio and Streamable HTTP gateway with 23 tools, resources and prompt.
- Packaging, installers, upgrade/rollback scripts, encrypted full-instance backup/restore, retention/schedule, signing hooks, update-check CLI, SBOM/licence and coverage evidence.
- Business operations M12 Phases 1–7: operations, records, commitments, teams/queues, work items, decisions, rules/triggers, reservations, integration connections/outbox/exceptions, saved views/reports/exports, UI and MCP tools.
- Document and Reporting Services first slice: definitions/templates, allowlisted providers, preview, durable jobs, snapshots, XLSX/DOCX/PDF renderers with isolated PDF worker, lineage, audit outbox, permissions, UI and packaged PDF self-test.
- Platform calendar core and local workflows: native calendars/events, recurrence expansion, occurrence exceptions, participants/reminders, idempotency, ETag/`If-Match`, organization-scoped transactions, retention/purge/backup hooks, unified read-only entries with operational overlays, private-event busy projection, authenticated `.ics` export, tokenized subscription feeds with revocation/rate limits/ETag, Calendar page views, event form and share/sync UI.
- Optional Google Calendar connection and sync implementation: OAuth PKCE S256, state binding, `calendar.app.created` scope, vault reference storage, bindings, outbound outbox, mappings/conflicts, inbound two-way sync gated off by default, fake-provider tests and UI sharing/sync panel.

#### Implemented but incompletely verified

- Google Calendar OAuth and sync: real Google OAuth consent/callback, secondary-calendar creation, live outbound sync, live two-way sync and conflict resolution, and live vault restart were not run; deterministic fake provider only. Two-way sync remains gated off.
- Public calendar feed subscriber import: HTTP responses from the local host were checked, but no Outlook/Apple/Google subscriber client was used.
- Calendar UI visual review: typecheck, production build and component tests passed; no browser visual/keyboard review of the split UI was performed.
- Reporting: POC acceptance evidence is from Windows; cross-platform pixel parity is not claimed; Linux PDF/package smoke runs in CI.
- Live provider/media output quality and media engines; physical Android/iOS behavior; production signing/trusted publisher/update UX; independent penetration test; full clean-environment walkthrough; complete manual accessibility/200% zoom.
- Optional remote audit delegation metadata is advisory; dependency advisories change upstream over time.

#### Prototype or incomplete functionality

- Google account labels remain empty; external events with recurrence or attendees are skipped on inbound sync; unknown-outcome reconciliation covers only documented write paths.
- Calendar integration has no automated external subscriber or live provider acceptance.
- Reporting has no scheduler, workflow trigger or external delivery; snapshot cleanup is manual; format coverage is first slice.
- Live media/video/effect engines remain open work; archived story packages are compatibility only.
- Support ownership, release cadence and enterprise operating processes are drafts or manual.

#### Documented but unimplemented designs

- Generic platform webhook capability, email integration foundation, read-only database connectivity adapters, dated source records for milestones/approval deadlines/scheduled deliverables and scheduled or workflow-triggered report generation are design/spike topics, not implemented features.
- Full story episode production, real effect/video engines and story-domain routes remain explicitly out of core 1.0.

#### Planned future functionality

- Enterprise/cloud expansion: SSO/SAML/OIDC/SCIM, cloud multi-tenancy, HA/failover, compliance certifications, broad connectors, marketplace, billing, support organization and incident-response program.
- Product expansion: reporting scheduler/delivery, more report formats and connectors, live calendar provider verification, richer calendar interoperability, broader operations connectors and enterprise administration.

### 2.4 Current strengths and weaknesses

**Strengths:**

- Unusually broad implemented scope for a small repository: workflow engine, durable run/audit trail, organizations/RBAC, operations kernel, reporting, calendar, MCP, packaging and backup/upgrade.
- Strong local-first security posture: encrypted vault, managed secret references, hash-chained audit, TLS/pairing, scoped tokens, fail-closed calendar/integration secrets and explicit private-event projection.
- Verification depth: 17 CI checks, 3,294 primary tests and 22 browser E2E tests, deterministic fakes, package smoke, backup/restore, upgrade/rollback and signing smoke, coverage/SBOM gates and browser accessibility checks.
- Clear domain boundaries and recent maintainability work: Calendar is isolated from Operations/Reporting; oversized calendar modules were split; nightly active findings are at zero.
- Concrete output layer: report documents (XLSX/DOCX/PDF) and calendar `.ics`/subscription feeds give the platform tangible deliverables beyond workflow execution.

**Weaknesses and limits:**

- No customers, revenue, pricing validation, retention or independent commercial proof.
- External acceptance gaps remain material: live provider/media, live Google OAuth/sync, feed subscriber import, production signing, physical mobile, penetration testing, clean-machine walkthrough, handover and legal/licence confirmation.
- Single-host, single-owner architecture: no cloud multi-tenancy, SSO, HA or support organization; key-person and bus-factor risk is high.
- Broad surface area creates maintenance load: large host/UI projects, many SQLite stores, multiple language stacks and browser/document packaging dependencies.
- Reporting and calendar lack several enterprise features: scheduler/delivery for reports, broad connectors, calendar attendee/recurring inbound interoperability, live provider verification and admin automation.
- Documentation volume is large; outdated or historical claims require ongoing reconciliation.

## 3. Human engineering replacement-cost estimate

### 3.1 Method and labor assumptions

This estimate uses the same bottom-up work breakdown and conventions as revisions 1–4. Each subsystem is sized from implemented scope, code volume, test volume, integration boundaries and security requirements. The three scenarios apply different productivity, quality and rate assumptions. The result is cross-checked against code size and complexity; it is not derived only from lines of code.

**Definitions:**

- **Productive person-month (PM):** 160 hours of useful engineering, QA, review or documentation work. It excludes leave, internal administration and idle time.
- **Staffed person-month:** one calendar month of a paid team member. The difference between staffed and productive months covers onboarding, internal coordination, leave and normal administrative work.
- **Fully loaded labor cost:** salary or total compensation, employer benefits, payroll taxes, tools, facilities/overhead and management. It is not an external agency hourly bill rate, which also includes vendor profit.
- **Geography:** baseline assumes a US-based remote team at mainstream professional rates. Nearshore or offshore delivery is discussed as a sensitivity, not used as the base case.

**Labor benchmark evidence (unchanged from the December 2026 baseline; sources S1–S10 in revision 3 §13):**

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

Revision 5 adds the 13th direct subsystem, Platform Calendar (8.5 realistic PM), and 0.75 PM of calendar shared overhead. The calendar estimate covers the isolated `StoryForge.Calendar` domain library (recurrence, occurrence exceptions, iCalendar and sync models), `calendar.db` migrations and retention/backup, host calendar API/CRUD/feeds/OAuth/sync outbox/conflicts/vault routes, Calendar UI views/forms/sharing-and-sync panel, and calendar tests. Existing subsystems and rates are unchanged.

| Item | Optimistic | Realistic | Conservative |
| --- | --- | --- | --- |
| Conditions | Experienced small team, favorable conditions, limited rework, reuse of mature open-source components. | Competent professional team, normal delivery conditions, normal integration and review cycles. | Senior/specialist team, additional architecture refinement, integration problems, debugging, security rework and longer stabilization. |
| Calendar duration (central) | **18 months** (range 16–19) | **23 months** (range 21–25) | **31 months** (range 27–35) |
| Average staffed team | **6.2 FTE** | **7.1 FTE** | **8.4 FTE** |
| Staffed person-months | **111.9 PM** | **162.5 PM** | **259.2 PM** |
| Productive effort | **100.7 PM** | **146.25 PM** | **217.7 PM** |
| Utilization (productive share of staffed time) | **90%** | **90%** | **84%** |
| Engineering hours (productive) | **16,112** | **23,400** | **34,832** |
| Loaded cost per staffed PM | $15,000 | $18,000 | $22,500 |
| Effective cost per productive PM | about $16,667 | **$20,000** | about $26,790 |
| **Fully loaded labor cost** | **$1,678,000** | **$2,925,000** | **$5,832,000** |
| **Rounded valuation range** | **$1.4M–$1.9M** (central **$1.7M**) | **$2.5M–$3.3M** (central **$2.9M**) | **$4.7M–$6.7M** (central **$5.8M**) |

Optimistic direct engineering is scaled to **82.95 PM** (70% of realistic direct engineering); conservative direct engineering is scaled to **174.2 PM** (147% of realistic direct engineering), reflecting the scenario conditions. Optimistic shared overhead is **17.75 PM**; conservative shared overhead is **43.5 PM** (42.5 PM existing plus 1.0 PM calendar). Compared with revision 4, productive effort rises from 137.0 to 146.25 PM (+6.8%) and the realistic central cost rises from $2.74M to $2.925M (+$185,000, +6.8%).

**Team composition assumptions:**

- **Optimistic (6.2 FTE average):** 1 lead/architect, 1 .NET backend engineer, 1 Python/runtime engineer, 1 frontend/mobile engineer, 1 operations/reporting backend engineer, and shared capacity across QA, release, security review, documentation, calendar support and coordination. The team is senior and stable.
- **Realistic (7.1 FTE average over 23 months):** direct engineering averages about 5.1 FTE (lead/architect, about two .NET/operations/reporting engineers, one Python engineer, and one frontend/mobile engineer with overlap across roles, including calendar work). The remaining staffed capacity covers QA, part-time security/architecture review, documentation, release engineering, onboarding and coordination.
- **Conservative (8.4 FTE average over 31 months):** direct engineering averages about 5.6 FTE; the remaining staffed capacity covers QA, security/architecture, documentation/release, integration, onboarding, leave and rework. Contract specialists may fill security, mobile, media, reporting/PDF, calendar interoperability and integration gaps.

### 3.3 Cost categories by scenario

Figures are rounded to the nearest $1,000; totals may differ by up to $1,000 because of rounding.

| Category | Optimistic PM | Optimistic cost | Realistic PM | Realistic cost | Conservative PM | Conservative cost |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Direct engineering (13 subsystems) | 82.95 | $1,382,000 | 118.5 | $2,370,000 | 174.2 | $4,667,000 |
| Shared assurance and delivery overhead | 17.75 | $296,000 | 27.75 | $555,000 | 43.5 | $1,165,000 |
| **Total productive effort and cost** | **100.7** | **$1,678,000** | **146.25** | **$2,925,000** | **217.7** | **$5,832,000** |

**Realistic shared overhead detail:**

| Shared activity | What it covers | PM | Cost |
| --- | --- | ---: | ---: |
| Independent QA and test automation | Test strategy beyond developer tests, cross-layer/cross-platform regression, mock harness maintenance, package smoke including PDF self-test, calendar feed/sync contract tests, accessibility/browser checks, defect triage. | 8.75 | $175,000 |
| Security and architecture review | Threat model, auth/RBAC review including reporting permissions, calendar feed-token/OAuth/purge isolation and secrets/log review, dependency/PDF browser supply-chain review, architecture boundary checks, remediation review, pre-release security testing. | 5.25 | $105,000 |
| Documentation and design assets | Architecture/design records, install/upgrade/operator guides, reporting and calendar reports/user guidance, role guides, API reference, compatibility/support/handover material, UI reports, contributor process, release notes. | 5.6 | $112,000 |
| Release engineering and CI gate development | Seventeen CI checks, lock files, dependency audits, OpenAPI/client drift checks, coverage/SBOM evidence, build/package validation, bundled Chromium/browser licence evidence, backup/upgrade/signing smoke, workflow scripts, Windows runner support and the Linux-only upgrade/rollback gate. | 3.05 | $61,000 |
| Integration, stabilization and coordination | Cross-team integration, milestone stabilization, performance/failure testing, calendar live-acceptance readiness, late defect fixes, handover. | 5.1 | $102,000 |
| **Overhead subtotal** | | **27.75** | **$555,000** |

**Exclusions:** these costs exclude GPU or workstation hardware, model and provider usage, cloud hosting, external penetration testing, SOC 2 or ISO audit fees, legal and trademark work, code-signing certificates, physical-device purchase/lab costs, clean-machine hardware, sales and marketing, customer support, and working capital. At a senior North American bill rate of $125–$250/hour (S10), direct agency labor is roughly 1.0–2.0 times the realistic internal effective rate of about $125/hour, before differences in agency productivity and coordination.

### 3.4 Sensitivity

| Change in assumption | Approximate effect on realistic cost |
| --- | --- |
| Heavy use of AI coding assistants with strong human review | Could reduce productive effort by 15%–30%; increases review and provenance diligence. |
| Nearshore or offshore delivery at $45–$75/hour bill rates | Could reduce cash cost by about 35%–55%; adds coordination, security and key-person risk. |
| Full enterprise requirements (SSO/SAML, SCIM, SOC 2 Type II, multi-tenant cloud) | Adds a separate 20–40 PM program and ongoing compliance cost; not part of this replacement baseline. |
| Scope reduction to a generic workflow engine without story packages or media runtime | Could remove roughly 10–18 productive PM from the direct scope. |
| Scope reduction removing document reporting | Could remove roughly 8–12 productive PM direct plus about 1–1.5 PM shared overhead. |
| Scope reduction removing the platform calendar module | Could remove roughly 6–10 productive PM direct plus about 0.5–1 PM shared overhead; live Google OAuth/sync and feed verification would also leave the scope. |
| Live Google OAuth/Calendar acceptance and fixes | Adds roughly 0.5–1.0 PM of engineering support plus Google Cloud project, test-account and verification costs; not included in the replacement baseline. |
| Longer stabilization or higher defect rework | Moves the result toward the conservative case; late defects cost substantially more to fix than unit-stage defects. |

## 4. Subsystem-level engineering breakdown

This breakdown is for the **realistic** scenario. Costs use the effective rate of **$20,000 per productive PM** ($2.925M divided by 146.25 productive PM). Subsystem estimates include the developer tests written with each subsystem. Shared infrastructure is counted once. Independent QA, security/architecture review, documentation, release engineering and coordination are listed separately in §3.3 so they are not counted twice in the direct rows.

### 4.1 Direct engineering subsystems

| Subsystem | Existing functionality | Complexity | PM | Cost | Major technical challenges | Dependencies | Confidence |
| --- | --- | --- | ---: | ---: | --- | --- | --- |
| 1. Platform foundations, contracts and shared C# core | Solution structure, shared Core contracts, typed API/client generation, settings, dependency direction, build and test plumbing. | Medium-high | 4.0 | $80,000 | Stable contracts across C#, Python and TypeScript; keeping Core independent; generated-client drift. | None; foundation for all other C# work. | High-medium |
| 2. Declarative workflow packages, validation, builder and versioning | Package schema v2, typed models, inputs/outputs, loader/validator, five default packages plus two archived story packages, builder drafts, templates, import/export, publish and versions, organization scoping. | High | 7.0 | $140,000 | Safe package parsing without executable code; dependency and cycle detection; preserving package identity and snapshots; matching UI edits to YAML. | 1; host API/storage for builder; RBAC for builder writes. | High |
| 3. Durable runs, approvals, batches, artifacts, review, QA and exports | Run store and state machine, step attempts, events, leases, restart recovery, approvals/change rounds, retries, batches, artifact versions/lineage, review, QA gate, export lineage, project backup. | High | 9.0 | $180,000 | Crash-safe run state; leases across processes; approval and change-request semantics; immutable content-addressed artifacts; backup consistency. | 1, 2; Python runtime contract; auth/RBAC; project model. | High-medium |
| 4. Python inference and media runtime | FastAPI service, provider-neutral contracts, 11 inference and 10 media definitions, provider adapters, deterministic fakes, capability/locality discovery, vault, response-validated verification with expiry/startup gating, live acceptance harness, streaming, usage/cost, timeline render, calendar/integration admin secret helpers. | High | 8.0 | $160,000 | Provider differences and failure modes; encrypted vault and key rotation; streaming and timeouts; real media engine integration; deterministic test fakes; provider verification state; secret route isolation. | 1 for contracts; host connection grants and settings; external providers. | Medium |
| 5. Organizations, projects, RBAC, ownership, connections and preferences | Organizations, users, members, invitations, ownership transfer, built-in roles and permissions, project ownership/members/transfer, connection metadata/grants/defaults, preferences, active-organization isolation, reporting and calendar permissions. | High | 6.0 | $120,000 | Consistent permission model across org and project scope; avoid privilege escalation; 404 isolation; connection grants, report/calendar visibility and credential references. | 1; storage in `app.db`; audit hooks. | High |
| 6. Authentication, Network mode, TLS, pairing, tokens, service identities and agents | Local owner mode, Network login/sessions/CSRF, TLS generation/import/CA, API tokens, device pairing and certificate pinning, service identity scopes, agent profiles/immutable revisions/attribution/UI. | High | 6.5 | $130,000 | Token and session security; CSRF and Host/Origin checks; native TLS pin bridge; agent scope restrictions; keeping approvals human-only. | 1, 5; UI settings; audit; host and Capacitor shell. | Medium-high |
| 7. Security audit, diagnostics, health and observability | Isolated `audit.db` hash chain, loopback `/v1` API and optional authenticated remote audit listener, scoped tokens, query/export/verify/purge, backup/restore; expanded event coverage including reporting and calendar events; structured logs, readiness, diagnostics bundles, error fingerprints. | Medium-high | 4.0 | $80,000 | Tamper-evident log and retention; secret redaction; producer coverage across host and Python; cross-store write window; host-process listener and advisory remote delegation. | 1, 5, 6; many host routes. | Medium |
| 8. Web UI and Capacitor connect shell | React 19/Vite SPA with catalog, builder, projects, artifacts, runs, approvals, batches, organizations, operations, settings, reporting, calendar, auth pages; generated types; mobile connect shell and native pin plugin. | High | 10.5 | $210,000 | Large stateful screens; consistent error/loading/denied states; API type drift; accessible responsive UI; native plugin and certificate pinning; reporting editor/preview/history states; calendar views, event form and sharing/sync warnings. | Host API and OpenAPI contract; auth; all domain routes. | Medium-high |
| 9. MCP gateway | Stdio gateway and Network-mode Streamable HTTP `/mcp`; OAuth 2.1/PKCE, consent, audience-bound tokens, delegation, 23 tools (including 12 operations tools), resources, prompt. | High | 3.0 | $60,000 | OAuth flows and audience binding; no permission bypass; per-request delegation; bounded content; safe HTTP bridge. | Host API and RBAC; auth; Python runtime; audit. | Medium |
| 10. Packaging, installers, upgrade, rollback and package smoke | Self-contained .NET folder package, UI bundle, Python runtime integration, pinned Chromium browser/licence/checksum evidence, versioned installs, upgrade without replacing data, rollback, package smoke including PDF self-test, real-package upgrade/rollback acceptance, ECDSA/Authenticode signing hooks and verified update-check CLI. | Medium | 2.5 | $50,000 | Cross-platform packaging; bundled runtime and browser payload; preserving data and legacy workflows; isolated smoke environment; production signing certificate/trusted publisher and update status UX. | Host, UI, Python runtime, workflows; CI runners. | Medium |
| 11. Business operations layer (M12 Phases 1-7) | `operations.db` migrations 1-14; operations, records, commitments, teams/queues, work items, decisions, links/timeline; run outbox/observation/evidence; business events, rules/triggers, automation identity and retries; calendars/time zone/risk (operations calendar views, not platform calendar); resources/reservations; integration connections, inbound verification, action outbox/exceptions; saved views, reports, bounded exports/audit; operations UI, 12 permissions and 12 generic MCP operations tools. | High | 39.5 | $790,000 | Cross-store workflow linkage; closed rule/action catalogue; reservation conflict atomicity; signed inbound adapters and unknown-outcome exceptions; safe export redaction and audit; migration/backup/reset proof across 14 migrations. | 1, 3, 5, 7, 8, 9; workflow engine; audit; RBAC; UI. | Medium-high |
| 12. Document and Reporting Services | `reporting.db` schema migration 4; organization/project report definitions and templates with immutable published versions and archive/select; allowlisted project/Operations data providers; preview and durable generation worker with idempotent requests, leases, cancellation, refresh/regenerate, hidden pending artifacts, bounded snapshots and source references; XLSX/DOCX/PDF renderers with deterministic normalization and renderer/version descriptors; isolated PDF Chromium worker with network blocking, JS disable, timeout/output/memory caps; transactional audit outbox; 3 reporting permissions; 31 reporting API path keys; reporting UI workspace/project Reports section; backup/restore and manual snapshot cleanup; bundled browser licence/evidence manifest. | High | 10.0 | $200,000 | Canonical document model across three formats; deterministic OOXML/PDF output; safe HTML/asset validation; cross-store artifact/document lifecycle and hidden pending state; worker lease/idempotency/cancellation/audit durability; sensitive-field exclusion; PDF child-process isolation, packaging and memory/time limits; accessible complex UI. | 1, 3, 5, 7, 8, 11; project/operations data providers; artifact writer; audit; RBAC; packaging/CI. | Medium-high |
| 13. Platform Calendar module | `StoryForge.Calendar` pure domain library (8,984 lines); `calendar.db` migrations 1–3 for calendars, events, occurrence exceptions, participants, reminders, feeds, connections, bindings, mappings, conflicts and outbox; organization-scoped single-writer transactions, retention/purge; human-only calendar and event API with `calendar.read`/`calendar.write`/`calendar.manage`, DAILY/WEEKLY recurrence, exceptions, idempotency, ETag/`If-Match`, private-event busy projection; authenticated `.ics` export; tokenized subscription feeds with hash-only secret storage, revocation, rate limits and ETag; unified read-only operational overlays; Calendar page with day/week/month/agenda views and share/sync panel; optional Google Calendar OAuth PKCE, managed-vault references, outbound/two-way sync gated off by default, conflicts and circuit breaker; 25 calendar-related app API paths. | High | 8.5 | $170,000 | Correct recurrence/exception expansion and time-zone handling; cross-store overlay consistency; public feed token secrecy, revocation and generic 404 behavior; OAuth state/PKCE and scope minimization; durable outbox/idempotency and unknown-outcome reconciliation; conflict mapping and loop suppression; two-way sync feature gate; secret vault fail-closed behavior; accessible calendar UI and warning states. | 1, 3, 5, 6, 7, 8; host API/storage; audit; RBAC; managed runtime vault; external Google Calendar (unverified live). | Medium |
| **Direct subtotal** | | | **118.5** | **$2,370,000** | | | |

### 4.2 Subsystem observations

- **Largest effort remains the business operations layer (39.5 PM), the web UI (10.5 PM), Document and Reporting Services (10.0 PM), the run engine (9.0 PM), Platform Calendar (8.5 PM), the Python runtime (8.0 PM) and workflow package/builder layer (7.0 PM).** These carry most user-visible behavior and integration surface.
- **The host remains the largest component by code.** `StoryForge.App` has 301 production files and 89,298 C# lines; `StoryForge.Operations` has 91 files and 34,318 lines; `StoryForge.Calendar` has 34 files and 8,984 lines; the calendar host layer adds 43 files and 14,174 lines; `StoryForge.Reporting` adds 53 files and 12,532 lines. Splitting modules reduced oversized files but increased total file count and import boilerplate; this is a maintainability consideration, not a correctness failure.
- **Calendar is a real subsystem, not a small overlay.** It has its own domain library, SQLite database and migrations, public feed surface with secret-token security, OAuth/sync state machines, conflict model, backup/purge hooks, UI and cross-subsystem read-only overlays. Its 8.5 PM estimate is lower than reporting's 10.0 PM because it has fewer document renderers and no isolated browser worker, but its OAuth/sync and public-token security carry comparable risk.
- **Reporting is a real subsystem, not a thin export.** It owns data publication, a dedicated SQLite database, durable jobs, snapshots, renderers, document lifecycle, authorization, audit events, UI and browser packaging. The estimate reflects that scope and its cross-cutting tests.
- **The security and identity subsystem is larger than a typical local app** because of organizations, roles, service identities, agents, TLS, pairing, OAuth for MCP and Google Calendar, report and calendar permissions, PDF isolation, managed-vault secret routes and hash-chained audit. This is a real differentiator and a real cost driver.
- **The Python runtime has a wide provider surface but limited live verification.** Provider and media adapter framework, deterministic fakes, vault and verification harness are implemented. Real video/effect engines remain open work.
- **Confidence is lowest for live Google OAuth/sync and feed-subscriber behavior, live provider/media behavior, production signing, physical mobile behavior and cross-platform PDF rendering**, because external contracts, live engines/devices and platform font/browser differences are harder to observe than local tests.

## 5. Development timeline reconstruction

### 5.1 Realistic 23-month timeline

A replacement team must recreate current scope, including the calendar module, while keeping the same safety and verification properties. Calendar work can overlap partially with operations and reporting because its module boundary is separate, but it still shares the host, UI shell, auth/RBAC, audit, vault and packaging.

| Phase | Months | Focus | Main deliverables |
| --- | --- | --- | --- |
| 1. Foundation and identity | 1–3 | Solution, contracts, organization/RBAC skeleton, local owner and Network auth | Shared core, settings, typed client generation, ability to isolate orgs/projects and audit writes. |
| 2. Workflow packages and durable runs | 2–6 | Package schema/validator, default packages, builder API, run state machine, approvals, artifacts, batches, review/QA | Crash-safe run engine, package import/export, immutable artifact store and approval semantics. |
| 3. Python runtime and security core | 4–9 | FastAPI step runtime, 21 provider/media definitions and fakes, vault, audit/diagnostics, MCP gateway | Deterministic step execution, response validation, secret references, hash-chained audit, MCP tools/resources. |
| 4. Web UI shell and workflows | 6–12 | React/Vite SPA, catalog/builder/projects/runs/approvals/batches/settings, generated types, accessibility and responsive states | Usable end-to-end workflow authoring and run/review UI; Capacitor connect shell foundation. |
| 5. Business operations | 8–17 | Operations schema/kernel, work items, commitments, rules/triggers, resources/reservations, integrations/outbox/exceptions, reports/exports, operations UI | M12 Phases 1–7 with organization isolation, recovery and backup/reset proof. |
| 6. Document and Reporting Services | 10–15 | Reporting database, definitions/templates, providers, durable generation worker, XLSX/DOCX/PDF renderers and isolated PDF worker, reporting UI | Versioned reporting definitions and documents, artifact/document lineage, audit outbox, packaged browser self-test. |
| 7. Platform Calendar | 11–19 | `calendar.db` migrations and calendar domain, host API/feeds/OAuth/sync, managed vault, UI views and sharing panel, operational overlays | Native calendars/events/recurrence/exceptions, ICS export, hash-token feeds, optional Google connection/sync gated off by default, retention/purge/backup hooks. |
| 8. Packaging, backup and release | 17–21 | Installers, package smoke, encrypted full-backup/restore, upgrade/rollback scripts, signing hooks, update-check CLI, SBOM/licence evidence | Repeatable Windows/Linux package, two-version upgrade/rollback and recovery evidence, signing smoke. |
| 9. Stabilization and external acceptance | 21–23 | Cross-layer regression, failure injection, load/recovery, security review, external acceptance, documentation, handover | Defect burn-down, clean-environment walkthrough, live provider/calendar acceptance, security evidence, operator docs. |

### 5.2 Parallelization limits and commonly underestimated work

- **Separate modules help, shared surfaces limit concurrency.** Calendar can proceed on a separate database and domain library, but it still needs host composition, auth/RBAC, vault, audit, UI navigation and backup/packaging changes. Reporting similarly touches artifacts and project/operations data. Adding people after the architecture is set does not compress these integration points linearly.
- **Database migrations and cross-store invariants are serialized in practice.** Run, operations, reporting, calendar, audit and vault writes need explicit ordering, recovery and tests. Late schema changes create expensive cross-store migration and backup compatibility work.
- **External acceptance is calendar-time work, not just coding.** Google Cloud project setup, consent/verification, test accounts, live OAuth/redirect checks and real subscriber imports can wait on external parties. Deterministic fakes are good for development but do not replace live acceptance.
- **Security and documentation are first-class deliverables.** Public feed tokens, OAuth state/PKCE, vault fail-closed behavior, PDF child-process isolation, permission matrices and secret redaction need review before release, not after.
- **Calendar and reporting validation require real outputs.** Recurrence/time-zone boundaries, ICS parsing by real clients, printable/rendered report layout and browser PDF behavior need inspection beyond unit tests.
- **Stabilization is usually underestimated.** Packaging, upgrade/rollback with seeded data, restart recovery, load behavior, browser accessibility and cross-platform differences consume a noticeable share of the final months.

## 6. Engineering quality and process assessment

### 6.1 CI gates and automated verification

The workflow in `.github/workflows/ci.yml` runs on pull requests and on `main`. `Python tests`, `OpenAPI drift` and `C# client` are the required checks. The other fourteen checks are treated as regressions when red. On 26 December the slow Windows `Upgrade rollback` variant was removed, leaving **17 checks**; the Linux upgrade/rollback job remains and the local Windows script `scripts/upgrade-rollback.ps1` is retained for manual use. On tree `37b49b9` (same application and test code as baseline `9a457e6`), all **17 of 17 checks passed** in run `52020457177`. The automatic main push run `52021055261` on `9a457e6` also passed all **17 of 17 checks on rerun attempt 2** after its initial attempt had two .NET test failures that passed on rerun (see §6.2).

| # | CI check | What it verifies | Observed evidence on `37b49b9` |
| ---: | --- | --- | --- |
| 1 | **Python tests** | Pinned Python environment, `pip check`, full pytest suite with coverage and ffmpeg on Ubuntu. | 1,546 passed, 8 skipped; coverage gate passed. |
| 2 | **Python tests (Windows)** | Same suite on Windows with ffmpeg for OS-specific launcher, path and assembly tests. | 1,543 passed, 11 skipped. |
| 3 | **Ruff** | Lint over `src`, `tests` and `scripts`, plus `scripts/check_docs_links.py`. | Passed. |
| 4 | **Dependency audit** | High/critical advisory scan for .NET, Python lock files and npm packages. | Passed. |
| 5 | **OpenAPI drift** | Re-export the app API schema and fail on a diff. | Passed (includes reporting and calendar paths). |
| 6 | **C# client** | Regenerate Kiota client and compare; build solution; run four offline .NET suites with coverage. | 1,121 StoryForge + 69 client + 6 stub + 7 contract = **1,203 passed**; coverage gate passed. Calendar tests are included in StoryForge.Tests. |
| 7 | **UI** | Regenerate TypeScript types and compare; run Vitest with coverage; build app and connect shell. | 545 tests in 82 files passed; build and coverage gate passed. |
| 8 | **Browser E2E** | Playwright browser journeys against the real host and deterministic mock runtime, including accessibility and reporting journeys. | 22 tests passed, including 12 automated accessibility tests and the reporting UI journey. Calendar UI visual review is not part of this job. |
| 9 | **Package build** | Build sdist and wheel; install into clean environment; `pip check`; import package; load shipped catalog. | Passed. |
| 10 | **Package smoke (ubuntu-latest)** | Build UI, install runtime/MCP set, build/unpack package with bundled browser payload, start host, run offline MCP acceptance and packaged PDF self-test. | Passed. |
| 11 | **Package smoke (windows-latest)** | Same packaged start-up and PDF self-test on Windows. | Passed. |
| 12 | **Full backup acceptance (ubuntu-latest)** | Encrypted full-instance backup, clean-instance restore and retention drill, including reporting and calendar data. | Passed. |
| 13 | **Full backup acceptance (windows-latest)** | Same backup/restore drill on Windows. | Passed. |
| 14 | **Upgrade rollback (ubuntu-latest)** | Install/upgrade two real packages, inject failed upgrade, roll back and verify seeded data. | Passed; Linux-only gate. Windows local script retained but not run in pull-request CI. |
| 15 | **Release signing smoke (ubuntu-latest)** | Ephemeral ECDSA signing, detached signature/metadata verification, tamper rejection and unsigned marker. | Passed. |
| 16 | **Release signing smoke (windows-latest)** | Same smoke flow plus Authenticode signer/certificate checks with ephemeral test certificate. | Passed. |
| 17 | **SBOM and licence inventory** | Generate software bill of materials and third-party licence evidence from locked dependencies, including reporting libraries, calendar dependencies and Playwright package. | Passed. |

Additional process assets exist outside the 17 pull-request checks:

- **Nightly maintainability review** updates one rolling report issue (#641). On the current tree, the scan reports **0 active findings**, **24 baselined findings matched** and 0 expired suppressions. The evaluation remediation baseline on `f8c78d8` had 14 active findings; the calendar modules and calendar UI overlay were split in #1139, and stale baseline suppression `ProjectPage.tsx` was removed without adding new baseline entries. Findings do not fail the build, but script or report errors do; see the [evaluation remediation report](evaluation-remediation-2026-12.md).
- **Weekly review cycle** opens and checks review tracking issues.
- **Pinned dependency sets:** hashed requirements for runtime, MCP, CI and audit; deterministic NuGet lock files; npm lock file and an override for a patched transitive package; locked ClosedXML/Open XML reporting dependencies.
- **Independent review rule:** `AGENTS.md` requires an independent `freebuff-auditor` review of every diff before commit, push or merge, plus branch-from-main, pull request, required checks and squash merge. This is an operating rule, not a GitHub gate.
- **Documentation, coverage and supply-chain verification:** OpenAPI drift and generated TypeScript/C# client drift checks verify API contracts. `scripts/check_integration_docs.py` and `scripts/check_docs_links.py` run in Python tests/Ruff, and `scripts/check_shipped_catalog.py` runs in Package build. The published coverage baseline recorded on 23 December 2026 is Python 88.02%, .NET 84.79% and UI 82.86% with a 2.0-point tolerance; the baseline file has not been refreshed after the reporting or calendar additions, but CI coverage gates passed on `37b49b9`. CI generates SBOM and third-party licence evidence.
- **Reporting evidence:** separate reports record renderer adapters, deterministic normalization, PDF comparison/verification, audit durability and the POC acceptance matrix with measurements.
- **Calendar evidence:** the [platform calendar interoperability verification report](../platform-calendar-interoperability-verification.md) records C7–C10 feed, Google OAuth/connection, outbound/two-way sync and managed-vault evidence, including 136 passing C# calendar tests, contract tests, runtime secret-route tests and UI component/build checks. It also records the limits: no live Google OAuth/sync, no real feed subscriber and no browser visual review. The maintainability splits in #1139 kept the calendar production files within thresholds.

### 6.2 Limits of current verification

- **Windows upgrade/rollback is no longer a CI gate.** The Windows variant took about 17.8 minutes per pull request (run `52016406666`) and was removed on 26 December; the Linux variant covers the upgrade/rollback script path in CI, while `scripts/upgrade-rollback.ps1` must be run locally when packaging or Windows installer changes. A passing Linux gate does not prove Windows-specific rollback behavior. PR #1140 checks completed in roughly 5 minutes in the observed run.
- **Main-push monitoring and flake triage remain necessary.** The automatic main push run `52021055261` on `9a457e6` initially failed the `C# client` job with two .NET test failures: `CalendarEntriesServiceTests.Provider_failure_and_timeout_become_partial_source_status_without_losing_other_sources` (expected a `forbidden` source status, observed `unavailable`) and `WorkflowOrganizationScopingTests.Host_backup_restore_keeps_org_workflow_ownership_and_run_data` (expected `Created`, observed `InternalServerError`). A rerun of the failed job passed all 1,203 .NET tests, leaving 17 of 17 checks green on attempt 2. This indicates timing-sensitive or intermittent test behavior under CI that still needs triage; it is not evidence of a deterministic regression on `9a457e6`.
- The Python skip count varies by OS (8 skipped Ubuntu, 11 Windows). Mock/fake engines mean not all runtime behavior is exercised; live model, image, speech and music providers are not in automated suites, and no live acceptance run is recorded.
- Browser E2E covers 22 tests including 12 accessibility tests and the reporting journey, but it is not exhaustive cross-browser verification. Manual accessibility follow-up was recorded on 2026-12-24; some local-mode controls and provider/connection error states were not manually exercised. Calendar UI visual, keyboard and zoom review was not run.
- Calendar verification uses a deterministic fake provider and local test host. Live Google OAuth consent/callback, secondary-calendar creation and sync, live two-way sync/conflict resolution, live vault restart on a real runtime, real Outlook/Apple/Google feed import and account-label display are not verified. Two-way sync remains disabled by default.
- Physical Android and iOS device verification is not automated and is not recorded.
- Coverage reporting is gated with the 23 December baseline values above; it measures line coverage only, not every path or live provider behavior, and the baseline file was not refreshed after reporting or calendar additions.
- Some design documents describe target behavior; the presence of a design is not verification. Reporting performance evidence comes from one Windows workstation; Linux PDF verification and package smoke run in CI, but cross-platform pixel parity is not claimed.
- Audit coverage and consistency guarantees are expanded and documented, but optional remote audit runs in the host process, delegated metadata is advisory, and dependency audit snapshots change when upstream advisories are disclosed.
- No independent penetration test, production signing certificate/trusted metadata, full fresh-machine clean-environment walkthrough or second-reviewer handover walkthrough is recorded. The C7–C10 live calendar acceptance item is already recorded in the external-dependency register (live Google OAuth/sync, live vault restart and manual subscriber import); calendar UI browser visual review is an additional acceptance gap.

### 6.3 Maintainability and technical debt signals

- **Repository history is compressed and AI-assisted:** 583 commits over 5–26 December 2026. This history shows fast assisted development, not a human team baseline; it also raises provenance and review diligence.
- **Large modules were split:** `StoryForge.App` has 301 production files and 89,298 C# lines; `StoryForge.Operations` has 91 files and 34,318 lines; `StoryForge.Calendar` has 34 files and 8,984 lines; the calendar host layer adds 43 files and 14,174 lines; `StoryForge.Reporting` has 53 files and 12,532 lines. Splitting meets nightly size thresholds, and active findings are at zero, but file count and import overhead increase.
- **Calendar adds meaningful surface:** 25 calendar-related API path keys, 3 permissions, `calendar.db` migrations 1–3, 20 C# calendar test/support files (13,327 lines), 27 UI production files (4,749 lines including `CalendarPage.tsx`), 4 UI test files (2,007 lines) and a sharing/sync panel. Its feed-token, OAuth, outbox, conflict, vault and retention lifecycles are the main new maintenance responsibility.
- **Reporting retains meaningful surface:** 31 API path keys, three permissions, migration 4, reporting tests and 4,649 UI production lines. Its worker, snapshot, artifact/document and audit-outbox lifecycle remains a major maintenance responsibility.
- **Dependency and platform risk:** Playwright/Chromium is a large bundled browser payload with licence and checksum obligations; ClosedXML/Open XML add document-format dependencies. Lock files and SBOM/licence gates help but do not remove upgrade work.
- **Some operational and acceptance functions remain CLI/API-only or manual:** verified update check CLI, CLI restore with a read-only backup panel in Settings, release-owner signing configuration, manual reporting snapshot cleanup, and manual Windows upgrade/rollback execution outside CI.
- **Document volume is high:** 92 docs and 29 design documents before this report. Keeping design status accurate is maintenance work; some documents describe historical target names and gaps.
- **Ownership and continuity are concentrated in a single owner.** Bus factor is a major risk for maintenance and valuation.
- **External API and model behavior can change outside the repository.** Lock files protect packages, not external provider contracts, browser fonts or model outputs.

### 6.4 Cost to establish an equivalent engineering process

| Process element | Estimated one-time effort | Ongoing effort | Embodied in repo? | Must be recreated or supplied? |
| --- | --- | --- | --- | --- |
| CI workflows and 17 gates | 2.0–3.0 PM | 15%–20% of one release engineer | Workflow file, scripts and checks are committed. | Repository rulesets, secrets, runner accounts, dependency databases, branch protection, local Windows upgrade/rollback execution. |
| Automated test architecture (independent harness, mocks, smoke) | 5.0–7.0 PM | 20%–30% of engineering capacity | Test suites, mocks, fake engines, browser E2E, load/failure tests, coverage baselines, reporting POC tests, calendar interop tests and lock files are present. | Live-provider accounts, Google Cloud project, real calendar subscriber clients, device lab, external test data, ongoing maintenance. |
| Security and dependency review | 2.5–3.5 PM | Continuous; external audit periodic | Audit service, RBAC/rate-limit tests, remote audit/split-key tests, PDF isolation tests, feed/OAuth/vault tests, dependency scripts, security overview and provenance register are present. | External pen test, certifications, security staffing, incident response process. |
| Build, packaging and release gates | 2.0–2.5 PM | 10%–15% of release capacity | Package/install/upgrade/rollback scripts, browser payload evidence, backup/restore and signing smoke tests are present. | Production signing certificates, trusted publisher/timestamp accounts, artifact storage, update service. |
| Documentation and design records | 2.5–3.5 PM | 5%–10% of engineering capacity | 92 docs, 29 designs, role guides, reporting/calendar reports, compatibility/support/handover material, README and component guides. | Review cadence, publishing, support knowledge base, user-facing training. |
| Independent review and branch discipline | Included in coordination | 10%–20% of engineering capacity | `AGENTS.md` defines the rule; recent history shows PR and fix discipline. | Reviewers, time, escalation path, management support. |
| **Indicative total** | **~14–20 PM initial ($280K–$405K realistic)** | **~0.8–1.5 FTE for a 6-person team** | Much of the technical machinery is reusable by a buyer. | Governance, external services and people are not in the repository. |

In the replacement estimate, these costs are already included in the 27.75 PM shared assurance overhead (about $555,000). An organization buying the asset would not need to rebuild the test suites and CI scripts, but it would still need to recreate repository settings, external accounts, security operations and review staffing.

## 7. Software asset valuation

### 7.1 Replacement cost is not asset value

Replacement cost answers: "What would it cost to build this again?" Asset value answers: "What would a willing buyer pay for it today?" A buyer can choose not to buy, build a smaller alternative, license a competitor, hire a team or wait. A pre-revenue codebase also carries execution risk: it has not proved demand, retention, support cost or a repeatable sales path.

Three standard approaches frame the answer:

- **Cost approach:** replacement or reproduction cost, adjusted for obsolescence and remaining usefulness. WIPO describes this as most useful for very early assets with limited commercial proof, but weak for predicting future revenue (S11). UK guidance warns that cost alone does not measure market value (S14).
- **Market approach:** compare with prices paid for similar assets. Because StoryForge has no revenue, SaaS revenue multiples do not apply today. Very small pre-revenue software sales exist, but they usually price near cleanup and transfer value, often under $25,000 on broker marketplaces (S16), and one 2026 compilation reports closed pre-revenue sales clustering from about $500 to $4,500 (S17). These are directional signals of low negotiating power, not direct comparables for an approximately 259,000-line multi-stack platform. New transaction evidence in §9.3 shows both low-multiple and high-multiple SaaS deals, but no reliable pre-revenue platform benchmark.
- **Income approach:** discounted cash flow or relief-from-royalty. With no customers, pricing or validated willingness to pay, any revenue forecast would be speculation. WIPO notes the income method is most common for IP valuation but requires credible future economic benefit (S15). It is not a reliable primary method for this baseline.

### 7.2 Valuation bridge and range

```text
Realistic replacement cost (loaded labor)                 $2.925M
  less buyer alternative-build option / obsolescence     (20%–40%)
  less missing market proof, brand and verification gaps  (20%–50%)
  plus strategic fit of architecture, security and tests  (0%–25%)
                                                        ----------
Asset-only orderly sale range                              $0.50M–$1.70M
Conditional team-inclusive or strategic-buyer upside       up to ~$2.3M+
```

The bridge is illustrative; discount ranges are not a strict formula, and the ranges overlap because discount factors depend on the buyer. The defensible base range is **$0.5M–$1.7M**, with a central estimate of about **$1.0M–$1.1M** (about 34%–38% of realistic replacement cost; full range about 17%–58%). The upper end requires a buyer that values the workflow/agent/audit/operations/reporting/calendar stack and can reuse most of it. A strategic buyer that also retains the founding engineer or team could justify **up to about $2.3M or more** if the roadmap fits its product; that is a conditional negotiation outcome, not a market-supported base value.

**Why not value it near replacement cost?**

1. A buyer can reproduce a narrower product for less than the full baseline by dropping archived story packages, media adapters, reporting formats, calendar Google sync and unused enterprise controls.
2. The asset has no customer contracts, recurring revenue, cleared trademark or support record; formal clearance and owner/legal confirmations remain in the external-dependency backlog.
3. Parts of the system remain unverified in production: live provider/media acceptance, live Google Calendar OAuth/sync, real feed-subscriber import, browser visual review of calendar UI, physical mobile devices, production code signing/update metadata, independent penetration testing and full clean-environment/handover walkthrough.
4. Key-person and maintenance concentration increase transfer risk; intermittent main-push CI failures (two .NET tests failed once on `9a457e6` and passed on rerun) and the removal of the Windows rollback CI gate are reminders that maintenance is not free.
5. AI-assisted development lowers the cost of generating code. Code volume alone is a weaker moat; process, domain fit, distribution and customers matter more.

### 7.3 Asset value drivers and detractors

| Asset area | Strength | Effect on value |
| --- | --- | --- |
| Source code and architecture | Clear boundaries, three-language stack, modular core, strong contracts, isolated reporting module and PDF worker, isolated calendar domain/stores. | Positive for technical diligence; limited by single-host scope, large host project and calendar external verification gaps. |
| Declarative workflow system | Portable YAML packages, typed models, 18 step types, snapshots, validation, builder and versioning. | Reusable core asset; more valuable to a workflow/AI product buyer than to a generic acquirer. |
| Document and Reporting Services | Versioned definitions/templates, durable jobs, XLSX/DOCX/PDF renderers, deterministic normalization, lineage, redacted data providers, reporting permissions/audit, organization/project documents, UI and POC evidence. | Adds a concrete output layer and buyer-facing deliverable capability; value limited by no scheduler/delivery, first-slice formats, single-host scope and no customer proof. |
| Platform Calendar module | Separate domain library and `calendar.db`, native calendars/events/recurrence/exceptions, idempotency/ETag, private-event busy projection, ICS export, hash-token subscription feeds with revocation/rate limits, operational overlays, day/week/month/agenda UI and sharing/sync panel, optional Google OAuth/outbound/two-way sync through managed vault. | Adds scheduling, operational-date and interoperability capability; value limited by unverified live Google OAuth/sync, no real subscriber import, two-way sync gated off, browser visual review pending, single-host scope and no customer proof. |
| Business operations layer | Separate `operations.db`, 14 migrations, operations/work items/commitments, rules/triggers, calendars/risk, resources/reservations, integrations/outbox, saved views/reports/exports, full UI and generic MCP tools. | Meaningful expansion for workflow/operations buyers; value limited by reference-only adapters, single-host scope and no customer proof. |
| Organizations, identity, agents and audit | RBAC, scopes, service identities, organization agents, human approvals, hash-chained audit, vault, reporting and calendar permissions, MCP OAuth, managed-vault secret routes with fail-closed behavior. | Strong differentiator for regulated or privacy-sensitive buyers; partly beyond minimum local product needs. |
| Integration capabilities | 21 inference/media definitions, deterministic fakes, provider catalog/vault and verification gating; operations connections/inbound adapters/outbox; platform calendar ICS feeds, public subscription feeds and optional Google Calendar sync. | Useful for reference integrations and private workflows; still narrow compared with business platforms. Live Google sync is unverified, and there are no CRM/ERP/payment/email/database connectors. |
| Security and release hardening | Rate limits, expanded audit coverage, optional remote audit with split runtime keys, trust-boundary/security overview, disclosure policy, encrypted full-instance backup/restore covering all stores, real-package upgrade/rollback on Linux, Windows local script, signing hooks/update-check CLI, SBOM/licence and coverage evidence, PDF browser evidence, calendar feed/OAuth/vault tests. | Raises buyer confidence and reduces operational gaps; production signing, independent pentest, live acceptances and Windows CI rollback verification are still missing. |
| Automated testing and CI | 3,294 primary tests plus 22 browser E2E, 17 CI checks, coverage baselines, lock files, drift checks, package smoke with PDF self-test, backup/upgrade/signing acceptance, reporting POC and calendar interop tests. | Lowers integration risk and cost to maintain; adds transferable value. |
| Documentation and design assets | 92 docs, 29 designs, architecture decisions, role guides, reporting and calendar evidence, compatibility policy, support/handover drafts, provenance register. | Valuable transfer material and evidence of process; also a maintenance burden and not a substitute for external acceptance. |

### 7.4 Diligence risks that can reduce value

- **No revenue or customer evidence:** the central value detractor. Reporting, operations and calendar breadth do not prove willingness to pay.
- **External acceptance gaps:** no live provider/media run, independent penetration test, production signing/trusted update metadata, physical device matrix, full clean-machine walkthrough, second-reviewer handover or owner/legal clearance. Calendar adds live Google OAuth/sync, real subscriber import, live vault restart and browser visual review gaps. Buyers will discount or require escrow/holdback.
- **Provenance and licence diligence:** AI-assisted history, contributor/contractor IP records, native pinning origin, bundled Chromium/Playwright licence, document-library terms and provider/runtime terms need confirmation; current documents are not legal clearance.
- **Single-owner concentration and key-person risk:** ownership map names one repository owner; bus factor affects maintenance and transfer.
- **Self-hosted single-host architecture:** no cloud multi-tenancy, horizontal scale, enterprise SSO, compliance certifications or support organization; buyers wanting SaaS economics must fund a separate program.
- **Maintenance and verification gaps:** rolling #641 currently reports zero active findings, but docs/design volume is high, the coverage baseline is stale relative to recent additions, Windows upgrade/rollback is local-only, and intermittent .NET test failures required a main-push rerun on `9a457e6`.
- **External dependency drift:** provider APIs, Google Calendar APIs/consent rules, models, browser/font stacks and package advisories change outside repository control.

## 8. Commercial platform valuation

### 8.1 Market context

External research was retrieved again on 26 December 2026. Earlier market evidence (sources S18–S55, retrieved 21–22 December 2026) remains applicable, and the new sources confirm that workflow, operations, project-management, reporting and embedded-analytics markets are large and growing. Definitions differ widely across publishers, categories overlap heavily with each other and with StoryForge's scope, and vendor summaries are not audited financial statements. The figures are context, not a StoryForge total addressable market or a forecast.

| Source (retrieved 26 Dec 2026) | Market definition | Headline data | Reading for StoryForge |
| --- | --- | --- | --- |
| Global Market Insights, workflow automation (S56) | Broad workflow automation software and services | **$29.74B in 2025**, **$34.05B in 2026**, **11.7% CAGR 2026–2035** | Large, growing adjacent market; broad definition spans many vendor types. |
| The Business Research Company, business workflow automation (S57) | Narrower business workflow automation | **$13.06B in 2025**, **$14.96B in 2026**, **14.3% CAGR**, **$25.5B by 2030** | Shows how much the estimate depends on definition; do not add to the GMI figure. |
| Grand View Research, business process management (S58) | BPM software and services | **$16.0B in 2025**, **$17.5B in 2026**, **10.3% CAGR to $34.7B in 2033** | Supports durable demand for process orchestration and operations control. |
| Grand View Research, project management software (S59) | Project and work management | **$7.9B in 2025**, **$8.7B in 2026**, **11.1% CAGR to $19.8B in 2033** | Adjacent to operations/reservations/calendar; crowded with low-priced suites. |
| Precedence Research, embedded analytics (S60) | Embedded analytics and BI | **$23.41B in 2025**, **$27.09B in 2026**, **$100.98B by 2035**, **15.74% CAGR** | Adjacent reporting/BI context; much broader than document reporting. |
| The Business Research Company, embedded analytics (S61) | Embedded analytics, apparently broader scope | **$77.58B in 2025**, **$91.28B in 2026**, **$175.79B by 2030**, **17.8% CAGR** | Definition gap versus Precedence is over 3x for the same year; treat market-size claims cautiously. |

StoryForge does not have a unique category. It competes for attention against broad automation suites, integration platforms, work-management tools, AI orchestration frameworks, self-hosted workflow engines, document-generation services and bundled productivity/calendar suites. The new research confirms active demand and many funded competitors, not a defensible niche for StoryForge.

### 8.2 Competitive landscape

The market includes horizontal workflow and integration suites (Microsoft Power Automate, ServiceNow, Salesforce, UiPath, Zapier, Make, Workato, n8n, Retool, Camunda, Windmill), work-management and operations tools (monday.com, Asana, Smartsheet, ClickUp, Airtable, Notion), AI application/workflow platforms (Dify and similar), document and report generation services (PandaDoc, Docmosis, ReportingCloud), and calendar/productivity suites (Google Workspace, Microsoft 365). StoryForge is much smaller and unproven commercially; its differentiation is architectural, not market share.

Representative public list pricing retrieved on 26 December 2026:

| Vendor / category | Published entry or tier pricing | Notes |
| --- | --- | --- |
| Zapier (automation) | Professional **$19.99/month** billed annually; 750 tasks/month | Task-based tiering; free tier exists. |
| Make (automation) | Core **$12/month**; 10,000 credits/month | Credit-based usage; annual/monthly variants and add-ons. |
| n8n (workflow, self-host option) | Starter **€20/month** billed annually (2,500 executions); Pro **€50/month** billed annually (10,000 executions) | Self-hosted/open-source option and enterprise sales-led tier. |
| Camunda (workflow/BPM) | Enterprise sales-led; no public entry list price observed | Enterprise process orchestration and developer tooling. |
| Temporal (durable workflow) | Usage-based actions **from $50 per million** | Developer infrastructure pricing; not a full business suite. |
| Windmill (self-host workflow) | Open-source self-hosting; enterprise pricing sales-led | Open-source self-host competitor and price anchor. |
| Retool (internal tools/workflow) | Team **$10/builder + $5/internal user/month** billed annually; Business **$50 + $15** | Builder plus internal-user pricing; enterprise sales-led. |
| Airtable (work management/database) | Team **$20/user/month** billed annually | Seat-based; free and business tiers exist. |
| monday.com (work management) | Basic **$9/seat/month** billed annually; Standard **$12** | Seat-based tiers; free tier exists. |
| Smartsheet (work management) | Pro **$9/member/month** billed annually; Business **$19**; Enterprise **$32** | Seat-based; advanced features move to higher tiers. |
| Asana (work management) | Starter **$10.99/user/month** billed annually; Advanced **$24.99** | Seat-based; free tier exists. |
| ClickUp (work management) | Core **$9/user/month** billed annually; Business **$17** | Seat-based; unlimited plan exists. |
| Notion (workspace) | Plus **$10/user/month** billed annually; Business **$20** | Workspace/document collaboration. |
| PandaDoc (documents) | Starter **$19/seat/month** billed annually (one-seat minimum); Business **$49** | Document workflow/e-signature; not a direct report engine. |
| Docmosis (document generation) | From **$49/month** (pricing page updated 1 June 2026) | Developer/document-generation API and self-host/cloud options. |
| ReportingCloud (reporting) | Basic **$39/month** (300 documents), Standard **$69** (1,000), Premium **$109** (20,000) | Usage-tiered document/report generation. |
| Dify (AI app/workflow platform) | Cloud Professional **$590/year**; Team **$1,590/year** | Self-host community edition and enterprise tier; seat/usage limits apply. |
| Google Workspace / Microsoft 365 (calendar/productivity) | Bundled with productivity subscriptions; APIs have quotas/limits | Calendar is a bundled feature, not a standalone purchase anchor. |

These prices are list snapshots, not normalized like-for-like comparisons: plan features, complexity, AI/model usage, storage and enterprise controls differ. The pattern is clear: work management and automation entry prices cluster around **$9–$20 per user/month** (or about $12–$50/month for automation tiers), document-generation services price around **$39–$109/month** at entry tiers, and enterprise process platforms are sales-led. Software plus enterprise suites bundle calendar and storage, which makes a standalone calendar feature hard to sell separately.

### 8.3 Positioning and differentiation

StoryForge is best positioned as a **private, auditable, local-first workflow, operations and document operations platform** for teams that need deterministic packages, human approval gates, traceable artifacts, organization-scoped agents, scoped authorization, hash-chained audit, self-hosted deployment, reusable versioned XLSX/DOCX/PDF generation and private scheduling/calendar interoperability. The reporting and calendar additions strengthen the wedge: a team can run an approved workflow, retain lineage, coordinate operational dates and reservations, publish an ICS feed or generate a versioned branded document, and audit who requested, downloaded or changed it without sending core data or credentials to a cloud service.

The calendar also provides an interoperability bridge: authenticated `.ics` export and hash-token subscription feeds can be imported into common calendar clients, while optional Google Calendar sync is gated off by default and stores credentials only as vault references. That matters to privacy-sensitive teams, but it does not yet match native Google/Microsoft collaboration, attendee scheduling, room/equipment ecosystems or broad connectors. The wedge is strongest for privacy-sensitive, regulated or IP-sensitive teams and consultancies/internal operations groups with repeatable document and scheduling workflows; it is weaker for buyers that need broad SaaS connectors, a polished cloud collaboration experience, mature marketplace, SSO, compliance certificates, 24/7 support or high-scale multi-tenant deployment.

### 8.4 Customer segments

| Segment | Fit | Main requirement or barrier |
| --- | --- | --- |
| Privacy-sensitive professional teams (legal, consulting, healthcare-adjacent operations, finance-adjacent operations) | Good conceptual fit for local/private deployment, approvals, audit, calendar feeds and report generation. | Needs trust evidence, security review, support and industry-specific acceptance; StoryForge is not certified for regulated regimes. |
| Agencies and consultancies producing repeatable client documents | Good fit for typed packages, review/QA, branding, scheduling and XLSX/DOCX/PDF deliverables. | Needs reference customers, templates, onboarding and simple packaging/pricing. |
| Internal operations, scheduling and content teams | Fit for workflows plus operations tracking, reservations, private calendar overlays and reporting. | Competes with spreadsheets, bundled calendar/work-management suites and BI tools; switching cost is high; live Google/Outlook interop is limited. |
| AI engineering teams needing auditable orchestration | Fit for deterministic packages, provider neutrality, vault, approval gates and MCP. | Competes with frameworks and existing platform tooling; needs live provider proof and developer ecosystem. |
| Regulated enterprises | Low near-term fit without SSO, compliance certifications, support organization and incident-response evidence. | Requires a separate enterprise/compliance program and external audit budget. |

### 8.5 Pricing and deployment models

No pricing has been validated. Plausible commercial packaging would be a self-hosted annual licence plus support, possibly with a per-organization or per-seat component; there is no billing, metering or licence-enforcement code in the platform today. The platform is local-first and single-host, so a self-hosted team licence fits the architecture better than usage-based cloud billing. Any pricing assumption in the scenarios is illustrative and not a forecast.

The new list-price snapshot creates both an anchor and pressure. At $9–$20 per user/month for horizontal work management and $12–$50/month for automation entry tiers, buyers compare StoryForge with inexpensive or open-source tools (n8n, Windmill) and bundled Google/Microsoft suites. A private deployment with operations, reporting, calendar feeds and audit can justify a team/enterprise licence, but only if a narrow niche values the integration and trust package and accepts the deployment/support burden. Scenario B's $8K–$15K ACV is an illustrative assumption for such a niche, not evidence of willingness to pay.

### 8.6 Deployment models and enterprise requirements

| Requirement | Current position | Commercial effect |
| --- | --- | --- |
| Self-hosted private deployment on a trusted LAN | Supported and documented: Local/Network modes, TLS, pairing, deployment guide, preflight, backup/restore, upgrade/rollback. | Strong fit for private deployments; full clean-machine walkthrough still pending; Windows rollback is local-only in CI. |
| Cloud SaaS multi-tenancy | Not built: one host owns one data directory and local organizations; no cloud sync, horizontal scale or tenant isolation. | Blocks SaaS business model without a separate engineering program. |
| Enterprise identity (SSO/SAML/OIDC/SCIM) | Not built for the application; MCP OAuth and local users/roles exist. | Blocks many enterprise buyers and raises security-review friction. |
| High availability, failover and scale | Single host and one run at a time; no HA/failover; reliability tests cover single-host load and recovery. | Enterprises expect HA, recovery targets/SLA and scale testing. |
| Backup and disaster recovery | Encrypted full-instance backup/restore with schedule/retention, Settings status/diagnostics and CI clean-instance drills on two OS, including reporting and calendar data; partial host and project backups remain narrower. | Needs documented RPO/RTO, off-host/offline storage, clean-machine restore validation and support ownership. |
| Compliance certifications | None verified: no SOC 2, ISO 27001, HIPAA or similar report; security overview explicitly disclaims compliance. | Blocks many regulated buyers; requires sustained audit effort and cost. |
| Rate limiting and abuse controls | General `/api` limiter plus persistent login/pairing limits, MCP/inbound limits, feed rate limits and upload/report bounds; general buckets are in-memory per host process. | Hosted or internet-facing deployment would still need distributed quotas, WAF/DDoS protection and hardening. |
| Support, SLA and release cadence | Signing hooks, CI signing smoke, manual verified update-check CLI and CI upgrade/rollback exist; production certificate/trusted publisher/timestamp, Settings/diagnostics update card, auto-update and paid support/SLA are absent. | Required for paid team/enterprise contracts; support ownership is still a draft. |
| Billing, metering and licensing | Absent. | Needed for commercial packaging and usage-based pricing. |
| Document reporting and delivery | Definitions/templates, XLSX/DOCX/PDF, durable jobs, lineage, audit and UI exist; no scheduler, workflow trigger or external delivery. | Useful on-demand reporting asset; limited against suites with scheduled distribution and broad connectors. |
| Calendar interoperability | Native calendar/events/recurrence, authenticated `.ics` export and public subscription feeds verified locally; optional Google Calendar OAuth/outbound/two-way sync disabled by default and verified only with a fake provider. | Useful private scheduling and ICS bridge; live Google OAuth/sync, real subscriber import, attendee scheduling and full Microsoft 365/Google parity are not available or unverified. |

### 8.7 Adoption barriers, advantages and commercial conclusion

**Barriers to adoption:** missing connectors and marketplace; installed-base advantage of large vendors and bundled suites; local-first deployment is less convenient for buyers expecting a browser SaaS link; production signing/trusted publisher and update UX gaps; some manual/local-mode accessibility and error-state limits; handover/ownership and legal confirmations still pending; lack of SSO, compliance certifications and support organization; small team and vendor-risk concerns; unproven live provider/media output quality, physical mobile behavior and live Google Calendar interoperability; reporting lacks scheduling/delivery and broad format coverage; calendar expectations include native Outlook/Google collaboration and attendee workflows that StoryForge does not fully match; switching cost from incumbent tools.

What the new research says about the local-first/privacy thesis:

- **Privacy demand is real but fragmented.** The UK Business Data Survey 2026 (S71) reports that surveyed UK businesses store data on-premise (27%), public cloud (31%), private cloud (19%) and external data centres (29%); categories are not a simple mutually exclusive split. Cloudian's 2026 enterprise AI infrastructure survey (S72, 203 enterprise respondents) reports 74% concerned about shadow AI, 24% reporting confidential data uploaded to public AI tools, and 91% preferring on-premise, private or hybrid infrastructure for sensitive-data AI applications. Cloudian is a storage vendor, so its survey is vendor-sponsored and should be read as directional.
- **Self-hosting can shift security risk to the buyer.** A Cloud Security Alliance research note in May 2026 (S73) reported more than 12,000 exposed Open WebUI instances, 2,650 Flowise instances, 300 Langflow instances and 31% of more than 5,200 queried Ollama servers responding to unauthenticated prompt requests. Misconfigured self-hosted AI infrastructure is an observed attack surface, not a hypothetical one.
- **Representative adoption rates are not established.** A November 2025 MDPI study of 2,158 self-hosting users (S74) documents motivations and practices among a self-selected community; it does not establish broad market adoption. No robust public estimate of local-first business-workflow platform adoption was verified.

The evidence supports a privacy/local-first wedge, but it does not prove that buyers will pay a premium for StoryForge or accept its deployment/support burden. Security exposure evidence cuts both ways: it strengthens the case for audited, fail-closed defaults, and it raises buyer diligence on StoryForge's own hardening and live verification.

**Potential advantages:** deterministic and auditable AI workflows, strong security isolation and audit, local/private deployment, human approval gates, org-level agents without an uncontrolled autonomous loop, MCP integration, strong automated verification including browser E2E and durable backup/recovery, reusable workflow builder, versioned multi-format reporting with lineage and audit, and private scheduling/ICS/calendar feeds with optional vault-backed Google sync. These advantages matter most to buyers sensitive to data location, reproducibility or review evidence.

**Current commercial value:** without customers, revenue or a validated pricing model, enterprise value as an operating business is effectively **$0** in a market-based sense. The platform has option value if the owner funds a focused product launch. The largest value creation levers, in order, are: (1) formal brand clearance and a sharp initial buyer segment, (2) 5–10 reference customers with repeatable pricing, (3) live provider/media and Google Calendar/subscriber acceptance, production signing and an independent security assessment, and (4) enterprise controls such as SSO, support and compliance evidence. Reporting and calendar strengthen the product wedge but do not replace customer proof.

## 9. Commercial scenarios

The three scenarios are deliberately different kinds of value. Scenario A is a technology asset sale today. Scenario B assumes a small, early commercial product. Scenario C assumes a mature platform with recurring revenue. Only the first is close to the current state; B and C are projections.

### 9.1 Scenario summary

| Item | A: Technology asset | B: Early commercial product | C: Established commercial platform |
| --- | --- | --- | --- |
| Valuation range | **$0.5M–$1.7M** (central **$1.0M–$1.1M**) | **$0.6M–$1.9M** (central about **$1.1M**) | **$18M–$55M** (central **$25M–$40M**) |
| Evidence level | Cost/market evidence, buyer-dependent | Mostly speculative operating assumptions with market multiples | Highly speculative; depends on scale, retention and capital |
| Revenue assumption | $0 | **$0.16M–$0.45M ARR** | **$5M–$10M ARR** |
| Customer assumption | None | 20–30 paying customers, ACV $8K–$15K | 100–250+ customers or mixed enterprise base |
| Required maturity | Current repository plus clean diligence, legal/brand clearance and production signing | Production-hardened, production-signed, supported, licensed product with references and live calendar/provider acceptance | Repeatable sales, enterprise readiness, compliance, support and ecosystem |
| Main risks | No market proof, alternative build, key person, IP diligence, calendar live-verification gaps | Churn, support load, long sales cycles, competition, capital shortage | Incumbents, open-source alternatives, AI disruption, security incident, multiple compression |

### 9.2 Scenario A: Technology asset

**What is sold:** source code, architecture, tests, documentation, workflow packages, integration catalog, operations, reporting and calendar modules and design assets. The buyer may or may not hire the owner or team. No customer contracts, revenue or brand goodwill are included.

| Item | Assessment |
| --- | --- |
| Estimated valuation range | **$0.5M–$1.7M**; central **$1.0M–$1.1M** for an asset-only orderly sale. Strategic team-inclusive case could reach **up to about $2.3M+** if a specific buyer values the roadmap and retains key expertise. |
| Basis | Risk-adjusted cost approach and small pre-revenue market evidence. No revenue multiple applies. See §7. |
| Likely buyer profiles | (1) Workflow/AI orchestration vendor adding deterministic local execution, audit and human-approval features; (2) media/AI content tooling vendor adding review, QA and lineage; (3) systems integrator or consultancy wanting a private deployment platform; (4) enterprise IT/private-cloud vendor needing auditable AI workflow, document generation and scheduling; (5) acqui-hire that values the engineering process and team. |
| Required product maturity | Current codebase after owner/legal licence and provenance confirmations, passing tests, dependency audit/SBOM, production-signed release or clear signing plan, demo scripts, architecture overview, known-limitations list and shortlist of integration gaps; live Google Calendar and feed-subscriber checks either completed or clearly disclosed. |
| Customer adoption assumptions | None. |
| Revenue assumptions | None. |
| Operating cost considerations | Low maintenance if the owner retains it; buyer absorbs integration and support costs. Maintenance is not free: dependencies, provider APIs, Google Calendar APIs, browser/font payloads and security patches continue. |
| Major risks | Buyer can build a narrower alternative; no revenue proof; key-person dependence; code provenance/licence diligence; hidden verification gaps (live provider/media, live Google OAuth/sync, real feed subscriber, calendar UI visual review, physical mobile, some manual accessibility states, independent penetration test, production signing/update UX); brand clearance/legal confirmations; technology obsolescence. |
| Milestones to reach the scenario | (1) Complete legal/provenance/owner confirmations and formal brand-clearance review; (2) reproducible build and production-signed demo package (or verified signing credentials); (3) a clear capability and gap memo including calendar live-verification status; (4) target buyer shortlist and outreach; (5) technical due diligence and negotiated asset purchase or team-inclusive deal. |

### 9.3 Scenario B: Early commercial product

**Assumptions (explicit and speculative):** StoryForge launches a supported, signed self-hosted team/enterprise edition 18–24 months after this baseline. It sells to a focused niche such as private AI content operations, audit-heavy workflow teams or document-heavy professional services. Pricing is an annual licence plus support, not usage-based cloud billing.

| Item | Assumption |
| --- | --- |
| Valuation range | **$0.6M–$1.9M**, central about **$1.1M** |
| Customer assumptions | 20–30 paying customers after 12–18 months of selling; small team and mid-market mix; 3–5 referenceable customers. |
| Pricing and revenue | ACV **$8,000–$15,000**; at 20–30 customers, ARR is **$0.16M–$0.45M**; gross margin about 75%–80% before allocating all engineering. |
| Operating costs | 3–5 FTE for engineering, support and sales/GTM at about **$180K–$220K fully loaded per FTE**: roughly **$0.54M–$1.10M per year** for payroll and overhead, plus modest tools, travel and marketing. Likely cash-negative while building; owner may subsidize or take lower cash compensation. |
| Valuation method | Small private SaaS evidence: EV/revenue for deals under $5M has a median near **2.6x** (pooled multi-year, small sample; quartiles 1.7x–5.8x, S45), corroborated by Berkery Noyes 2023–25 software M&A evidence where deals of **$10M–$160M** had a median **2.6x revenue** while deals above $160M had **5.4x** (S69). FE International describes 2026 private SaaS broadly at 2x–7x ARR and sub-$5M businesses usually priced on SDE/profit, with **2.5x–4x SDE** under $1M ARR (S47). Acquire.com reports a median profit multiple near **3.9x** and typical guidance of 1x–3x revenue for small businesses (S48). SEG's 3Q26 public SaaS median was **4.1x EV/TTM revenue** (S70), an upper cross-check that does not directly apply to a sub-$0.5M ARR private company. Specific private deals are listed in §9.5. |
| Valuation arithmetic | $0.16M–$0.45M revenue × 1.7x–4.1x ≈ **$0.27M–$1.85M**. If the business reaches positive owner earnings of $100K–$200K, a 2.5x–4x SDE range gives **$0.25M–$0.80M**. The planning range **$0.6M–$1.9M** rounds and blends these methods with the larger implemented IP base of about $0.5M–$1.7M before customer proof. The upper half requires validated revenue and retention; stronger growth could support higher multiples, but that is not the base case. |
| Required product maturity | Production-signed installers and verified update flow; support process; licence and billing; independent penetration test; reliable live provider/media validation; live Google Calendar OAuth/sync if calendar sync is sold; real subscriber import; onboarding docs/templates; at least one enterprise control set (SSO or audit export); brand clearance and website. |
| Main risks | Long sales cycle, support burden, churn, competition from incumbents and open-source, capital shortage, key-person loss, security incident, product scope that is too broad for a small team. |
| Milestones to B | Production signing/update UX, external security and live-provider/calendar evidence, clean-environment/handover readiness, legal/brand clearance, initial reference customers with repeatable pricing, support process, release cadence and focused GTM. |

### 9.4 Scenario C: Established commercial platform

**Assumptions (highly speculative, not a forecast):** 3–5 years after launch, StoryForge has a repeatable enterprise/team customer base, 100–250+ customers or a mixed enterprise base, $5M–$10M ARR with strong retention, a support and compliance organization, enterprise identity connectors, cloud/private-cloud options and broad integrations. It may add more workflow, operations, reporting and calendar capabilities, marketplace/partner content and professional services.

| Item | Assessment |
| --- | --- |
| Valuation range | **$18M–$55M**, central **$25M–$40M**; speculative |
| Basis | Revenue multiples and comparable operating metrics from public and private SaaS evidence; depends on scale, growth, retention, margins and market conditions. SEG's 3Q26 public SaaS median was **4.1x EV/TTM revenue**, and selected vertical/workflow deals reached roughly **4.6x–15.7x revenue/ARR** (S63–S68), but those outcomes depended on growth, retention, strategic fit and scale. The base range stays conservative for a small, capital-constrained company facing incumbents; a high-growth strategic outcome could exceed the upper end. |
| Main risks | Incumbent competition, price pressure, open-source alternatives, AI platform disruption, security incident, compliance cost, multiple compression, execution and capital risk. |
| Milestones to C | Enterprise readiness, compliance certifications, support/SLA, repeatable sales and marketing, strong retention, ecosystem/connectors, mature security and legal operations, plus reporting scheduling/delivery and complete calendar interoperability. |

### 9.5 Transaction and public-market cross-check (new research)

New M&A and market evidence retrieved on 26 December 2026 gives a wide but useful cross-check. Most reported ratios are **indicative price/revenue or price/ARR figures**, not clean enterprise-value/revenue multiples: some use cash consideration, some equity value, some include earnouts, and revenue/ARR periods differ. Private transaction data is incomplete.

| Evidence | Date and terms | Indicative ratio | What it shows |
| --- | --- | --- | --- |
| Thryv acquires Keap (S62) | October 2024; **$80M cash**; Keap reported about **$85M TTM revenue** | About **0.94x revenue** | Mature SMB CRM/automation asset; low multiple despite revenue scale. |
| Battery Ventures acquires TrueContext (S63–S65) | March 2024; **C$150M equity value** (about **US$110M**); about **US$24.4M 2023 revenue** | About **4.6x revenue** on equity value; Jahani estimates about **4.0x EV/revenue** on $24M TTM revenue | Vertical field-service workflow; strategic take-private; equity basis is not a clean EV/revenue multiple. |
| Wolters Kluwer acquires Brightflag (S66) | May 2025; **€425M cash**; **€22M unaudited 2024 revenue** and **€27M April 2025 ARR** per Wolters Kluwer | About **19x revenue / 15.7x ARR** | High-growth legal-spend workflow at strategic premium; shows upside for scaled vertical SaaS. |
| Digi acquires Jolt (S67) | August 2025; about **$145.5M cash**; **more than $20M ARR** | Less than **7.3x ARR** | Restaurant operations SaaS; strategic add-on. |
| Netcall acquires Skore (S68) | January 2024; **£2M initial**, up to **£6.225M** with earnout; **£651K ARR** | About **3.1x ARR initial**, up to about **9.6x maximum** | Small process-mapping SaaS; size lowers base multiple and upside is contingent. |
| Berkery Noyes software M&A review (S69) | 2023–25 median **3.2x revenue**, **15x EBITDA**; **$10M–$160M** deals median **2.6x revenue** versus **5.4x** for **$160M+** | Median revenue multiple, not transaction-specific | Size matters; small deals trade lower. |
| SEG 3Q26 SaaS report (S70) | Public SaaS median **4.1x EV/TTM revenue**, up from 3.3x in 2Q26; **2,756** TTM SaaS M&A transactions | Public-market median | Upper cross-check for scaled public SaaS; not a small private-company benchmark. |

Implications for StoryForge:

- At **$0.16M–$0.45M ARR** (Scenario B), pure revenue multiples of roughly 1.7x–4.1x imply about **$0.27M–$1.85M**, while the asset/IP base is about **$0.5M–$1.7M**. Small-deal medians (2.6x revenue) and SDE multiples for sub-$1M ARR support a planning range of **$0.6M–$1.9M**, not a strategic high-growth valuation.
- At **$5M–$10M ARR** (Scenario C), a 4.1x public SaaS median implies about **$20M–$41M**, consistent with the central **$25M–$40M** range; reported vertical workflow deals show **4.6x–15.7x revenue/ARR** is possible with scale, growth or strategic fit, supporting the upper range only under strong execution.
- The 0.94x revenue Keap deal and Skore's small-deal base show that revenue alone does not guarantee a high multiple. Growth, retention, size, profitability and strategic fit drive the spread; StoryForge has none of those proven yet.

**Scenario summary conclusion:** The weighted current expected value is far below the headline Scenario C range. It comes from customers, revenue, retention, brand, sales execution and trust. A buyer will not pay full replacement cost for a pre-revenue asset, and Scenario C is impossible without substantial capital, hiring and market validation.

## 10. Remaining development, 1.0 readiness and external dependencies

### 10.1 Readiness against intended 1.0 areas

This assessment uses the target v1 architecture in `docs/design/architecture.md` as the reference for intended 1.0 scope. Its phase table records Phases 0, 2, 3 and 4 done, and Phases 1, 5, 6 and 8 partial; target Phase 7 (full episode production) remains out of scope per the archived story-package decision. Document reporting and the platform calendar are implemented first slices with local acceptance evidence.

| 1.0 area | Current status at revision 5 |
| --- | --- |
| Complete workflow builder | **Strong, external acceptance gaps:** templates, drafts, all sections, validation, test runs, publish, versions, import/export, org scoping, authoring guide, usability fixes, UI tests and browser E2E. Remaining external items: live provider/media acceptance and full clean-environment walkthrough. |
| Organizations | **Mostly complete:** organizations, members, invitations, roles, ownership transfer, active-org isolation, agents UI, service-identity management UI, onboarding/lifecycle/recovery UX. Remaining external: clean-environment walkthrough and handover ownership/confirmations. |
| Declarative workflow execution | **Complete for validated paths:** run durability, leases, approvals, retries, batches, artifacts, review/QA; reliability load/failure/restart tests; expanded audit coverage and remote audit with split keys; general API rate limiting; provider verification hardening. Remaining external: live provider/media acceptance. |
| General-purpose workflows | **Engine is generic; content is broader:** 18 step types, five default packages, authoring guide and examples; archived story packages excluded. Remaining external: live provider/media acceptance. |
| Document and reporting services | **First slice implemented and verified:** definitions/templates, data providers, durable jobs, XLSX/DOCX/PDF, lineage, permissions, audit outbox, UI, packaged PDF self-test, POC acceptance matrix with measurements. Limits: no scheduler/delivery, first-slice formats, manual cleanup, 768 MB PDF cap, cross-platform pixel parity not claimed. |
| Platform calendar | **Implemented and locally verified; live acceptance gaps:** native calendars/events/recurrence/exceptions, idempotency/ETag, private busy projection, authenticated `.ics` export, hash-token subscription feeds with revocation/rate limits, read-only operational overlays, day/week/month/agenda UI and sharing/sync panel, optional Google Calendar OAuth/outbound/two-way sync through managed vault disabled by default. Limits: live Google OAuth/sync unverified, real subscriber import unverified, calendar UI visual review not run, two-way sync gated off, account labels empty, inbound recurring/attendee events skipped. |
| Security and authorization | **Strong foundation:** RBAC, scopes, agents, TLS, pairing, audit, vault, rate limits, remote audit/key split, reporting and calendar permissions/isolation, managed-vault secret routes with fail-closed behavior, trust-boundary docs, security overview, disclosure policy; dependency audits pass. Remaining external: independent penetration test and production signing. |
| Operational reliability | **Stronger core:** restart recovery, leases, package smoke, encrypted full-instance backup/restore with schedule/retention covering all stores including calendar, Linux real-package upgrade/rollback CI (Windows script local), load/failure report, signing hooks and verified update-check CLI. Remaining external: production signing/trusted metadata, physical mobile verification, clean-environment walkthrough, Windows rollback execution when packaging changes. |
| Documentation and UI quality | **Strong volume and evidence:** 92 docs, 29 designs, role guides, compat/changelog/handover/support drafts, brand decision, provenance register, reporting and calendar evidence; UI tests, 22 browser E2E including 12 accessibility tests; manual local accessibility follow-up recorded; maintainability 0 active findings on current tree. Remaining external: calendar UI visual review, clean-environment/handover/legal; main push run on `9a457e6` passed 17/17 on rerun after two intermittent .NET failures. |
| Business operations (M12) | **Complete through Phase 7:** operations kernel, work items, commitments, rules/triggers, calendars/risk, resources/reservations, integrations, saved views/reports/exports, operations UI, 12 permissions, generic MCP tools, browser E2E and hardening proofs. Production connectors, live vendor acceptance, cloud/multi-tenancy and optional post-M12 hardening remain out of core. |

### 10.2 External-dependent backlog: closed issues are relocation, not completion

On 25 December 2026 the ten external-dependent backlog items were closed and recorded in [docs/backlog/README.md](../../backlog/README.md): #971, #975, #979, #980, #985, #986, #997 and program trackers #961, #962, #963. The closure means the items are tracked in the register instead of open GitHub issues. It does not mean the external acceptance is complete. The register also records the C7–C10 live calendar acceptance item (former #1110–#1113). The rolling maintainability issue #641 remains open in the tracker.

| Item | External input still needed | Internal engineering envelope (PM) |
| --- | --- | ---: |
| #971 Independent penetration test and remediation | Independent tester and testing budget; report, triage, fixes and retest. | 1.5–2.5 (remediation; external fee excluded) |
| #975 Live provider and media acceptance | Real provider credentials, hosted accounts, local model server/media engine installs; pass text, image, speech and music cases. | 0.5–1.5 (operator setup/triage/fixes; verification hardening and harness delivered in PR #1099) |
| #979 Production signed releases and verified update check | Production code-signing certificate/key, trusted publisher/timestamp, release metadata key and hosting; actual signed artifacts/evidence. | 1.0–2.0 (signing setup, verification and deferred update UX/diagnostics/background follow-ups) |
| #980 Physical Android and iOS verification | Physical devices and test hosts; device matrix and fixes. | 0.5–1.0 |
| #985 Role-based guide final acceptance | Fresh physical machine or VM, explicit LAN/firewall, trusted-browser HTTPS sign-in and live provider walkthrough. | 1.5–2.5 |
| #986 Handover and support-readiness package | Owner confirmations, named subsystem/backup owners, alternate admin, external account/key inventory and second reviewer. | 0.5–1.0 |
| #997 Owner/legal licence confirmations and metadata | Owner/legal review, legal name/wording, IP/AI provenance, native-pinning origin/attribution, trademark and provider/runtime terms. | 0.1–0.5 (post-confirmation metadata edits; legal fees excluded) |
| C7–C10 live calendar acceptance (already in the register; former #1110–#1113) | Google Cloud project, approved redirect URI, live test accounts, real OAuth consent/callback, live outbound and gated two-way sync, live vault restart, real Outlook/Apple/Google subscriber import and browser visual review; triage/fixes. | 0.5–1.0 |
| **Remaining internal engineering** | **External inputs and costs are additional**; the register now includes C7–C10 live calendar acceptance in addition to the items above. | **6.1–12.0 PM ($0.12M–$0.24M loaded at $20K/PM)** |

Excluded from the internal envelope: independent tester fee, legal/trademark fees, code-signing certificate/HSM and timestamp account, provider usage, Google Cloud/test-account costs, physical devices/test hosts, clean VM/hardware, certification audits and sales. The external register also lists the delivered evidence for each item. No claim of completion should be made until the named evidence exists.

### 10.3 Conditional and future scope

- **Out of core 1.0 by owner decision:** full story episode production, real effect/video engines, story-domain routes/review inbox unless separately funded; archived story packages remain available for compatibility only.
- **Enterprise/cloud expansion:** cloud multi-tenancy, SSO/SAML/OIDC/SCIM, compliance certifications, HA/failover, broad connectors, marketplace, billing and support organization would add a separate 20–40+ PM program plus ongoing costs; not included in this replacement baseline.
- **Reporting expansion:** scheduling, workflow-triggered generation, external delivery, additional formats, field-level encryption and richer connectors are future work; the current first slice is implemented and tested.
- **Calendar expansion:** live Google OAuth/sync verification and hardening, real subscriber import, richer two-way interoperability including recurring/attendee events, account labels, multi-provider sync, admin automation and browser visual review are future or verification work; the local-first calendar and ICS/feed surface are implemented now.

## 11. Methodology, assumptions, risks and confidence levels

### 11.1 How each estimate was calculated

Replacement cost uses a bottom-up subsystem estimate multiplied by scenario loaded labor rates, then adds shared assurance and delivery overhead. Subsystem PM estimates are cross-checked against code size, test size, integration surface and security/compliance complexity. Asset value uses a risk-adjusted cost bridge and small pre-revenue market evidence. Commercial scenarios B and C use revenue-multiple, owner-earnings and transaction evidence refreshed in §9.5 on 26 December 2026; they are scenarios, not forecasts.

### 11.2 Financial terms and conventions

- 160-hour productive PM; staffed PM includes leave, admin and coordination.
- Loaded monthly rates: Optimistic $15,000; Realistic $18,000; Conservative $22,500 per staffed PM.
- Realistic effective cost per productive PM: about $20,000 ($2.925M / 146.25 PM).
- All figures in USD except where other currencies are stated in source evidence; rounding may cause small table differences.
- No discount for lack of marketability, key-person discount, tax or deal costs is modeled explicitly; these are embedded qualitatively in ranges.
- External fees and purchases are excluded from engineering replacement cost.
- Reported transaction ratios are indicative price/revenue or price/ARR figures unless explicitly stated as clean enterprise-value multiples; deal structures and periods differ.

### 11.3 Evidence reliability

Repository metrics are high-confidence counts from tracked files at `9a457e6`. Capability status is checked against code, docs, tests and reports; live provider/media, live Google OAuth/sync, real feed-subscriber import, calendar UI visual review, physical mobile, production signing and independent security evidence are not observed. Reporting performance evidence is from one Windows workstation; Linux PDF and package smoke run in CI, but cross-platform pixel parity is not claimed. CI evidence comes from run `52020457177` on `37b49b9` (17 of 17 passed) and the automatic main push run `52021055261` on `9a457e6`, which passed all 17 checks on rerun attempt 2 after its initial attempt reported two .NET test failures. Main push flakiness is recorded rather than hidden. External labor evidence is dated 21–22 December 2026; new external market, transaction, pricing and adoption research was retrieved on 26 December 2026. Market estimates and deal ratios are dated, definition-sensitive secondary evidence.

### 11.4 Confidence levels and factors that could change estimates

| Topic | Confidence | Factors that could change the estimate |
| --- | --- | --- |
| Repository metrics and CI | High | Main push flakiness/rerun need (two .NET failures on `9a457e6` initial run, passed on rerun); test counts change with new work. |
| Capability status | High to medium | Live provider/media acceptance, live Google OAuth/sync, real subscriber import, calendar UI review, physical devices, signing, independent security test, clean-environment walkthrough. |
| Replacement cost | Medium | Calendar OAuth/sync/feed scope and complexity, reporting scope, AI-assistant productivity, team seniority/geography, rework, browser/document dependency work. |
| Asset value | Low to medium | Buyer fit, legal/provenance clearance, code-quality diligence, external security evidence, key-person retention, calendar live-verification gaps. |
| Commercial B/C scenarios | Low | Customer demand, pricing, churn, support cost, competition, capital, market multiples and transaction conditions. |
| External market/transaction research | Medium | Definition differences, secondary projections, incomplete private deal data, cash/equity/earnout basis, future market movement. |

## 12. Baseline comparability and reassessment

### 12.1 Baseline record

| Field | Value |
| --- | --- |
| Assessment date | 26 December 2026 (revision 5) |
| Repository baseline | `main` at `9a457e6`; source/test metrics from `9a457e6`; CI test counts from run `52020457177` on tree `37b49b9` (same application/test code) |
| Previous baseline | Revision 4 at `e8bf555`/`6fa9f4f` (25 December 2026) |
| Product status | Pre-revenue, no customers; local-first host platform with M12 operations, reporting first slice, platform calendar module, managed-vault secret hardening, maintainability splits and external-dependency register; core and calendar live acceptance gaps remain |
| Backlog status | Ten external-dependent issues (#961–#963, #971, #975, #979, #980, #985, #986, #997) closed as relocation to `docs/backlog/README.md`, not completion; rolling #641 open; the register also includes C7–C10 live calendar acceptance (former #1110–#1113) |
| Code metrics | 169,700 handwritten C# lines (590 files); 14,841 generated C# lines (179 files); 33,540 Python lines (128 files); 55,615 UI TS/TSX lines (330 files) plus 30,905 generated schema lines; 101,342 C# test lines; 36,727 Python test lines; 31,468 UI test lines; 3,872 browser E2E spec/support lines; 14,409 script lines |
| Workflow and integration assets | 5 default workflow packages plus 2 archived story packages; 21 integration definitions (11 inference, 10 media); 18 step types; 23 MCP tools; 301 OpenAPI path keys (298 `/api/` paths, 392 methods), including 25 calendar-related paths and 31 reporting path keys; 32 runtime API path keys |
| Automated verification | 3,294 primary passing tests (1,546 Python Ubuntu, 1,203 .NET, 545 UI) plus 22 browser E2E; 8 Python skips Ubuntu, 11 Windows; 17 CI checks passed on `37b49b9`; main push run on `9a457e6` passed 17/17 on rerun attempt 2 after 2 initial .NET failures (see §6.2, §11.3 and §13.2) |
| Documentation | 92 Markdown files under `docs/` (38,798 lines), 29 design documents, 25 report files before this report (26 including it) |
| Replacement cost | Optimistic $1.4M–$1.9M (central $1.7M); Realistic $2.5M–$3.3M (central $2.9M); Conservative $4.7M–$6.7M (central $5.8M) |
| Software asset value | $0.5M–$1.7M; central about $1.0M–$1.1M; conditional team-inclusive/strategic upside up to about $2.3M+ |
| Commercial scenarios | A $0.5M–$1.7M; B $0.6M–$1.9M; C $18M–$55M (speculative projection) |

### 12.2 Delta since revision 4

| Metric | Revision 4 (`e8bf555`/`6fa9f4f`, 25 Dec 2026) | Revision 5 (`9a457e6`/`37b49b9`, 26 Dec 2026) | Change and explanation |
| --- | --- | --- | --- |
| Handwritten production lines | 227,316 (C# 144,943; Python 33,018; UI 49,355) | 258,855 (C# 169,700; Python 33,540; UI 55,615) | Platform calendar module and host/UI, plus module splits and secret hardening; +31,539 lines. |
| Tests passed | 3,101 primary + 21 browser E2E | 3,294 primary + 22 browser E2E | Calendar/secret tests, calendar UI tests and one reporting/calendar-adjacent browser journey; +193 primary, +1 E2E. |
| CI checks | 18 of 18 on `6fa9f4f`/`a45f9b4`; main push caveat on `e8bf555` | 17 checks; 17/17 passed on `37b49b9`; main push run on `9a457e6` passed 17/17 on rerun attempt 2 after 2 intermittent .NET failures | Slow Windows upgrade/rollback variant removed; Linux gate retained; main push flake triage remains necessary. |
| Docs and design documents | 87 docs, 28 designs, 21 report files | 92 docs, 29 designs, 25 reports before this report (26 including revision 5) | Calendar design/verification, evaluation remediation, feature-opportunity/backlog reports and updates. |
| Platform calendar | Not implemented (design/earlier issues) | Implemented and locally verified; Google live OAuth/sync and real subscriber import unverified | `StoryForge.Calendar`, `calendar.db` migrations 1–3, feeds/ICS/OAuth/sync UI, managed-vault adapter, operational overlays. |
| Maintainability | 14 active findings on `f8c78d8`; 25 baseline entries with one stale | 0 active findings; 24 baselined matched; 24 valid suppressions | Calendar modules and UI overlay split; stale `ProjectPage.tsx` entry removed; no new baseline entries. |
| Secret/runtime hardening | Operations calendar secret route; environment fallback; scattered wrappers | Managed-vault operations/calendar secrets with admin-only runtime set/resolve, shared scoped wrapper and fail-closed behavior | Removes environment fallback; adds runtime calendar secret routes and tests. |
| Replacement cost | Realistic $2.4M–$3.1M (central $2.7M) | Realistic $2.5M–$3.3M (central $2.9M) | Calendar subsystem 8.5 direct PM + 0.75 overhead; +6.8% productive effort. |
| Software asset value | $0.5M–$1.6M; central $0.9M–$1.0M | $0.5M–$1.7M; central $1.0M–$1.1M | Modest cost-bridge increase; discount for missing market proof remains. |
| Scenario B / C | B $0.6M–$1.8M; C $18M–$55M | B $0.6M–$1.9M; C $18M–$55M | B upper blends larger asset base; C remains speculative; new external evidence cross-checked. |
| Customers and ARR | None; $0 | None; $0 | No commercial proof added. |

### 12.3 Reassessment triggers and delta template

The next reassessment is due when any of these occur:

- An external acceptance item in [docs/backlog/README.md](../../backlog/README.md), including C7–C10 live calendar acceptance, completes with evidence (penetration test, live providers, live Google OAuth/sync, real subscriber import, production signing, physical devices, clean-environment/handover, legal clearance).
- A customer, revenue, pricing or partnership event.
- A major reporting or calendar capability expansion (report scheduler/delivery, new formats, broader calendar provider interoperability/attendee sync, field-level encryption, live connectors) or another major subsystem.
- A material change in main-branch verification health.
- Funding, acquisition, partnership or material market movement.

Future reports should keep the conventions above unless explicitly changed and explained: 160-hour productive PM, separate staffed/productive PM, loaded monthly rates by scenario, evidence status labels, the same 13 subsystem list, and a dated source list. Use the same delta table structure to compare baselines.

## 13. Sources and repository evidence

### 13.1 External sources

Labor and earlier market/competitive sources S1–S55 remain recorded in [revision 3 §13](storyforge-baseline-valuation-2026-12.md#13-sources-and-repository-evidence) (retrieved 21–22 December 2026). New or refreshed sources retrieved on 26 December 2026:

- **S56.** Global Market Insights, [Workflow Automation Market Size, Forecasts Report 2026–2035](https://www.gminsights.com/industry-analysis/workflow-automation-market), dated 1 October 2026: $29.74B in 2025, $34.05B in 2026, 11.7% CAGR 2026–2035, $92.27B by 2035.
- **S57.** The Business Research Company, [Business Workflow Automation Global Market Report 2026](https://www.thebusinessresearchcompany.com/report/business-workflow-automation-global-market-report), page updated 24 September 2026: $13.06B in 2025, $14.96B in 2026, 14.3% CAGR, $25.5B by 2030.
- **S58.** Grand View Research, [Business Process Management Market Report, 2026–2033](https://www.grandviewresearch.com/industry-analysis/business-process-management-bpm-market), dated 29 July 2026: $16.0B in 2025, $17.5B in 2026, 10.3% CAGR to $34.7B in 2033.
- **S59.** Grand View Research, [Project Management Software Market Report](https://www.grandviewresearch.com/industry-analysis/project-management-software-market), dated 28 July 2026: $7.9B in 2025, $8.7B in 2026, 11.1% CAGR to $19.8B in 2033.
- **S60.** Precedence Research, [Embedded Analytics Market](https://www.precedenceresearch.com/embedded-analytics-market), retrieved 26 December 2026: $23.41B in 2025, $27.09B in 2026, $100.98B by 2035, 15.74% CAGR.
- **S61.** The Business Research Company, [Embedded Analytics Global Market Report](https://www.thebusinessresearchcompany.com/report/embedded-analytics-global-market-report), retrieved 26 December 2026: $77.58B in 2025, $91.28B in 2026, $175.79B by 2030, 17.8% CAGR (broader definition than S60).
- **S62.** Thryv Holdings, [Thryv Holdings Announces Strategic Acquisition of Keap](https://www.thryv.com/news/thryv-holdings-announces-strategic-acquisition-of-keap), 29 October 2024: total transaction value $80M cash; Keap approximately $85M trailing-twelve-month revenue through 30 June 2024.
- **S63.** TrueContext Corporation, [TrueContext Announces Definitive Agreement to Be Acquired by Battery Ventures in An All-Cash Transaction](http://truecontext.com/about/newsroom/truecontext-announces-definitive-agreement-to-be-acquired-by-battery-ventures-in-an-all-cash-transaction), 13 March 2024: C$1.07 per share, approximately C$150M total equity value.
- **S64.** Business Wire, [Battery Ventures Completes C$150 Million Acquisition of Field-Service, Workflow-Automation Company TrueContext](https://www.businesswire.com/news/home/20240517101555/en/Battery-Ventures-Completes-C%24150-Million-Acquisition-of-Field-Service-Workflow-Automation-Company-TrueContext), 17 May 2024.
- **S65.** Jahani and Associates, [Document and Workflow Automation Technology M&A Transactions by US-Based Acquirers](https://jahaniandassociates.com/document-and-workflow-automation-technology-ma-transactions-by-us-based-acquirers), 19 July 2024: TrueContext approximately US$110M value, US$24M TTM revenue, enterprise-value/revenue multiple about 4x, EBITDA -US$1.3M. Revenue corroborated by [Ottawa Business Journal, 19 March 2024](https://obj.ca/truecontext-posts-14-revenue-increase-in-final-full-year-as-public-company/) (US$24.37M 2023 revenue). Ratios are indicative, not clean EV/revenue multiples.
- **S66.** Wolters Kluwer, [Wolters Kluwer to acquire global legal software provider Brightflag](https://www.wolterskluwer.com/en/news/wolters-kluwer-to-acquire-global-legal-software-provider-brightflag), 29 May 2025: approximately €425M cash; unaudited 2024 revenue of €22M and April 2025 ARR of €27M per the release. Ratios are indicative.
- **S67.** Digi International, [Digi Acquires Jolt to Accelerate ARR Growth and Strengthen SmartSense's Market-Leading Offerings](https://www.sec.gov/Archives/edgar/data/854775/000085477525000022/digiinternationalacquiresj.htm), SEC Form 8-K exhibit filed 19 August 2025: approximately $145.5M cash, net of Jolt's cash; Jolt had more than $20M ARR at FY ended 31 January 2025.
- **S68.** Netcall plc, [Acquisition of Skore Labs Limited](https://www.investormeetcompany.com/companies/cloudflare-inc/rns/2230838/view), RNS 23 January 2024: initial consideration £2M, maximum up to £6.225M with earnout; Skore ARR £651K for year ended 31 December 2023. See also [Netcall announcement](http://netcall.com/news/netcall-acquires-process-improvement-provider-skore).
- **S69.** Berkery, Noyes & Co., [Full Year 2025 Software Industry Trends](https://berkerynoyes.com/full-year-2025-software-industry-trends) and [PDF report](https://d3fbjrz68b519c.cloudfront.net/wp-content/uploads/2026/01/07125915/SoftwareFY2025pdfv1.5.pdf), January 2026: 2023–25 median 3.2x revenue and 15x EBITDA; $10M–$160M deals median 2.6x revenue versus 5.4x for $160M+ deals.
- **S70.** Software Equity Group, [SaaS M&A and Public Market Report — 3Q26](https://softwareequity.com/research/quarterly-saas-report), dated 23 October 2026: SEG SaaS Index median EV/TTM revenue 4.1x in 3Q26, up from 3.3x in 2Q26; 2,756 TTM SaaS M&A transactions reported.
- **S71.** UK Department for Science, Innovation and Technology, [UK Business Data Survey 2026](https://www.gov.uk/government/statistics/uk-business-data-survey-2026/uk-business-data-survey-2026), published 18 June 2026, fieldwork October 2025–January 2026: businesses handling digitised data reported public cloud (31%), on-premises servers (27%), private cloud (19%), external data centres (29%); categories are not mutually exclusive.
- **S72.** Cloudian, [Enterprise Survey Finds 93% Are Repatriating AI Workloads](https://cloudian.com/press/enterprise-repatriating-ai-workloads), 3 March 2026, and [Enterprise AI Infrastructure Survey report](https://portal.climbcs.com/content/Climb-WP/Content/Vendor-Page/cloudian/Cloudian-AI-Infrastructure-Survey_Report.pdf), February 2026: survey of 203 enterprise respondents; 74% rate shadow AI as critical/significant concern, 24% report documented confidential-data uploads to cloud AI tools, 91% prefer on-premises/private/hybrid infrastructure for sensitive-data AI. Vendor-sponsored; directional only.
- **S73.** Cloud Security Alliance, [Exposed AI Infrastructure: Self-Hosted Services Under Attack](https://labs.cloudsecurityalliance.org/research/csa-research-note-exposed-ai-infrastructure-selfhosted-secur), May 2026: over 12,000 Open WebUI instances, 2,650 Flowise deployments and 300 Langflow servers found exposed; 31% of more than 5,200 queried Ollama servers responded to unauthenticated prompt requests.
- **S74.** MDPI, [A Model of Factors Influencing Continuance Intention and Actual Usage of Self-Hosted Software Solutions](https://www.mdpi.com/2071-1050/17/22/10009), November 2025: survey of 2,158 active self-hosting users (fielded May–July 2025), self-selected sample; not a representative adoption estimate.
- **Vendor pricing pages (retrieved 26 December 2026):** [Zapier](https://zapier.com/pricing), [Make](https://www.make.com/en/pricing), [n8n](https://n8n.io/pricing/), [Camunda](https://camunda.com/pricing/), [Temporal](https://temporal.io/pricing), [Windmill](https://www.windmill.dev/pricing), [Retool](https://retool.com/pricing), [Airtable](https://www.airtable.com/pricing), [monday.com](https://monday.com/pricing), [Smartsheet](https://www.smartsheet.com/pricing), [Asana](https://asana.com/pricing), [ClickUp](https://clickup.com/pricing), [Notion](https://www.notion.com/pricing), [PandaDoc](https://www.pandadoc.com/pricing/), [Docmosis](https://www.docmosis.com/pricing), [ReportingCloud](https://reporting.cloud/Home/Pricing), [Dify](https://dify.ai/pricing), [Google Workspace](https://workspace.google.com/pricing.html) and [Microsoft 365 Business](https://www.microsoft.com/microsoft-365/business/compare-all-microsoft-365-business-plans).

### 13.2 Repository evidence

- Repository snapshot: `main` at `9a457e6` (26 December 2026); source/test CI run `52020457177` on tree `37b49b9`: all 17 checks passed; Python 1,546 passed/8 skipped Ubuntu and 1,543 passed/11 skipped Windows; .NET 1,203 (1,121 StoryForge, 69 client, 6 stub, 7 contract); UI 545 in 82 files; Browser E2E 22. Automatic main push run `52021055261` on `9a457e6`: initial attempt had C# client failure (2 failed, 1,119 passed in StoryForge.Tests: `CalendarEntriesServiceTests.Provider_failure_and_timeout_become_partial_source_status_without_losing_other_sources` and `WorkflowOrganizationScopingTests.Host_backup_restore_keeps_org_workflow_ownership_and_run_data`); all other 16 checks passed. Rerun attempt 2 of the failed C# client job passed all 1,203 .NET tests (1,121 StoryForge, 69 client, 6 stub, 7 contract) in job 160849844182, leaving the run 17 of 17 green. The initial two failures are treated as intermittent/timing-sensitive test behavior requiring follow-up rather than a deterministic failure.
- Calendar evidence: [Platform calendar interoperability verification](../platform-calendar-interoperability-verification.md), [unified platform calendar design](../../design/platform-calendar.md) and [evaluation remediation report](evaluation-remediation-2026-12.md).
- Reporting evidence: [Reporting POC and acceptance evidence](reporting-poc-evidence.md), [Reporting foundation R7/R8](reporting-foundation-r7-r8.md), [Reporting foundation R11](reporting-foundation-r11.md), [Reporting audit durability](reporting-audit-durability.md), [PDF renderer decision](pdf-renderer-decision-2026-12-24.md) and [PDF renderer verification](pdf-renderer-verification.md).
- [External-dependency backlog](../../backlog/README.md), [evaluation remediation report](evaluation-remediation-2026-12.md) and [revision 3 baseline valuation](storyforge-baseline-valuation-2026-12.md), plus [revision 2](storyforge-baseline-valuation-2026-12-revision-2.md), [revision 1](storyforge-baseline-valuation-2026-12-revision-1.md), [revision 4](storyforge-full-platform-valuation-2026-12-25.md) and [valuation improvement roadmap](storyforge-valuation-improvement-roadmap-2026-12.md).
- Verification and operations evidence: [accessibility verification](../accessibility-verification.md), [full-instance backup](../full-instance-backup.md), [vault recovery](../vault-recovery.md), [signing acceptance](../signing-acceptance.md), [reliability and load](reliability-load-2026-12.md), [upgrade/rollback acceptance](../upgrade-rollback-acceptance.md), [maintainability burn-down](maintainability-burndown-2026-12.md), [live provider acceptance](../live-provider-acceptance.md), [quality coverage baseline](../../quality/coverage.md), [security overview](../../security-overview.md) and [provider acceptance requirements](../../provider-acceptance-requirements.md).
- Architecture and policy: [target architecture](../../design/architecture.md), [business operations layer](../../design/business-operations-layer.md), [document reporting services](../../design/document-reporting-services.md), [document reporting Phase 0 decisions](../../design/archive/document-reporting-phase0-decisions.md), [platform calendar design](../../design/platform-calendar.md), [compatibility policy](../../compatibility.md), [provenance register](../../provenance.md), [handover](../../handover.md), [support](../../support.md), [getting started](../../getting-started.md), [administrator guide](../../admin-guide.md) and [operator guide](../../operator-guide.md).
- [`README.md`](../../../README.md): current capabilities, limitations, architecture and contributing checks. [`CHANGELOG.md`](../../../CHANGELOG.md): release notes and unreleased changes. [`.github/workflows/ci.yml`](../../../.github/workflows/ci.yml): seventeen CI checks and review workflows. [`AGENTS.md`](../../../AGENTS.md): review, branch, PR, CI and merge process. [`tests/unit/test_ci_gates.py`](../../../tests/unit/test_ci_gates.py): CI gate guard tests, including Linux-only upgrade rollback.

This report is an engineering research estimate, not an appraisal, fairness opinion, legal opinion, investment recommendation or sale-price promise.
