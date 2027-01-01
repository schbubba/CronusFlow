# CronusFlow full-platform valuation assessment — January 2027 (revision 8)

**Assessment date:** 1 January 2027 (revision 8; SaaS update)

**Assessment type:** Full-platform valuation update covering the CronusFlow rebrand, the completed SaaS Phase 0 decisions, the Phase 1 hosted control plane, the hosted raw-store SQL Server provider foundation and lifecycle services, and the current SaaS commercial and operating plan.

**Repository baseline:** `main` at commit `3aeeb938` (1 January 2027). Source, test and documentation metrics come from that tree before this report was added. Remote GitHub Actions workflows are manually disabled, so current CI results are not available; the last full green CI baseline is revision 7 on 30 December 2026. New local verification evidence is listed in §6.

**Currency:** US dollars (USD), unless stated otherwise.

**Revision note:** Revision 8 replaces the pre-SaaS revision 7 baseline (commit `1ebb4d1a`, later removed from the active tree in #1386). It adds the brand migration and the implemented SaaS foundation to replacement cost and strategic asset value. It keeps the commercial conclusion honest: CronusFlow still has no customers, no revenue, no validated pricing and no managed SaaS proof. The SaaS feature is real implementation work and a credible option, not earning power today.

**Scope and status:** This is a research and documentation report. It does not change application code, database schemas, configuration or behavior, and it creates no issues or milestones. It is not a formal appraisal, fairness opinion, investment recommendation or sale-price promise. All projections are uncertain.

**Evidence labels used in this report:**

- **Verified:** The capability exists in the repository and passes automated tests or local checks observed on the matching tree.
- **Partially verified:** The code and tests exist, but at least one important production path is not exercised by automated tests or observed in a live environment.
- **Prototype or incomplete:** A narrow implementation exists, but it is not complete for production use.
- **Designed only:** A design document exists, but the capability is not built.
- **Planned:** Future or backlog work with no implementation.

## 1. Executive summary

CronusFlow is a substantial local-first business workflow platform with a new, partly built multi-tenant SaaS path. Replacement cost rose because the repository now includes a 29-project .NET estate, a hosted control plane, a 47-table SQL Server raw-store schema with lifecycle services, and a completed product rebrand. Demonstrated revenue and earnings-based market value is zero because there are no customers, revenue or validated pricing; the pre-revenue technology asset value is estimated separately below. The strongest asset value remains the breadth and discipline of the implemented platform; SaaS adds strategic optionality and a larger potential market, but also adds cloud cost, operational load and unproven launch work.

### 1.1 Four headline numbers

| Measure | Estimate | Basis and confidence |
| --- | --- | --- |
| **Replacement cost** (independent professional team, loaded labor) | Optimistic **$2.2M–$3.0M** (central **$2.6M**); Realistic **$3.9M–$5.1M** (central **$4.5M**); Conservative **$7.1M–$10.1M** (central **$8.9M**) | Bottom-up subsystem estimate, 154.3 to 331.55 productive person-months. Excludes cloud hosting, provider usage, vendor fees, audit/legal costs, signing credentials and sales. **Medium confidence.** |
| **Traditional development timeline** | **24 months** (about 7.1 FTE), **31 months** (about 8.0 FTE), or **41 months** (about 9.6 FTE), with ranges of about 22–26, 28–34 and 37–46 months | Staffed effort with onboarding, coordination, review and stabilization. **Medium confidence.** |
| **Software asset value** (pre-revenue IP and technology) | **$0.8M–$2.6M**; central estimate about **$1.6M–$1.7M** | Risk-adjusted cost and market evidence. About 18%–58% of realistic replacement cost. Strategic and team-inclusive upside is conditional on buyer fit. **Low-to-medium confidence.** |
| **Potential commercial enterprise value** | Today as a revenue business: **effectively $0**. Scenario A technology sale: **$0.8M–$2.6M** (central $1.6M–$1.7M). Scenario B early commercial product: **$0.75M–$2.5M** (central about $1.4M). Scenario C established platform: **$15M–$65M**, central **$30M–$45M** | B assumes $0.15M–$0.50M ARR. C assumes $5M–$12M ARR with SaaS-led recurring revenue. Both are speculative. |

### 1.2 Key findings

- **The SaaS feature is a real foundation, not a shipped hosted business.** Phase 0 decisions are recorded. The hosted control plane (`CronusFlow.Platform`, `CronusFlow.Platform.Data`) implements accounts, membership, roles, organization links, ownership transfer, provisioning queue, lifecycle state machine, support grants, export/deletion job contracts, object-storage contracts and module hooks. The raw-store SQL Server provider implements 47 tables (9 platform, 38 tenant), 36 foreign keys, 17 checks, 5 filtered indexes, RLS/role rules, a typed catalogue and validator, and hosted export, deletion, retention and project-backup/restore services.
- **The SaaS feature cannot be sold yet.** There is no hosted identity/OIDC/MFA session path, no billing or entitlements, no hosted ingress/runtime/operations, no public customer onboarding UI, no managed RDS proof and no live identity-provider acceptance. Hosted routes stay disabled by default and pooled mode stays disabled. #1359 remains blocked on an approved AWS account and budget.
- **Replacement cost rose by about $600,000 (15.5%) in the realistic case.** New direct engineering adds 26.0 productive PM (Phase 0 validation 2.0, Phase 1 control plane 5.0, raw-store provider/catalogue 8.0, hosted lifecycle services 9.0, rebrand compatibility layer 2.0). Shared overhead adds 4.0 PM for SaaS security/cloud review, evidence and migration QA. Realistic replacement cost is **$4.48M** versus $3.88M in revision 7.
- **Software asset value rose modestly, not proportionally.** The asset range is **$0.8M–$2.6M** with central **$1.6M–$1.7M**, up from $0.7M–$2.2M central $1.3M–$1.4M. The SaaS path increases strategic fit and reduces some buyer build risk, but there is still no customer proof, no managed cloud proof and substantial remaining work.
- **SaaS changes the commercial ceiling more than the current base value.** A working hosted service could support recurring revenue and a larger addressable market. It also introduces RDS SQL Server fixed cost (about **$2,120/month** cloud baseline before support and identity/billing fees), support staffing, identity/billing vendor risk, data-residency/legal work and much higher operational complexity. The current planning case needs roughly **42 monthly accounts at $50 contribution** just to cover the SQL Server cloud baseline, or about **92 accounts** with the illustrative $2,500 support reserve.
- **Reaching the minimum viable SaaS release still needs substantial engineering.** After credit for completed Phase 0, Phase 1 and the raw-store/lifecycle subset, remaining MVSR work is roughly **35–56 productive PM** before external cloud, legal, audit, identity/billing and support costs. Phase 7 optional enterprise work adds 10–16 PM and is not in MVSR.
- **The rebrand added compatibility discipline, not material standalone resale value.** The current scan on `3aeeb938` shows zero active-rename occurrences (the linked inventory is the pre-rename baseline); 1,476 remaining StoryForge hits are historical-retain (250), compatibility-retain (1,129) or compatibility-alias (97). The migration guide and legacy allowlist are useful diligence artifacts, but buyer value depends on the product, customers and distribution.
- **No customers, revenue, retention or independent commercial validation exist.** All commercial scenarios remain projections. External acceptance gaps remain material: live provider/media, email deliverability, calendar sync, public webhooks, external database hosts, production signing, physical mobile, independent security testing, clean-machine walkthrough, legal/licence confirmation, and the owner-controlled GitHub rename and visual-mark approval.

### 1.3 Confidence at a glance

| Area | Confidence | Why |
| --- | --- | --- |
| Repository metrics and implemented scope | High | Directly counted from the tracked tree and existing evidence reports. |
| Current local verification | Medium | Targeted local builds/tests passed; remote CI is disabled and no full-suite current run exists. |
| Replacement cost | Medium | Bottom-up scope is solid; loaded rates and productivity assumptions vary widely. |
| Software asset value | Low-to-medium | No market transaction, customer proof or validated pricing; buyer fit dominates. |
| SaaS commercial scenarios | Low | No hosted customer, billing system, managed proof or pricing validation. |
| External market and labor benchmarks | Low-to-medium | Carried from 31 December 2026 research; definitions and samples vary; no new independent validation on 1 January 2027. |

## 2. Current platform capability inventory

### 2.1 Repository baseline metrics

Metrics are for main tree `3aeeb938` on 1 January 2027, before this report was added. Line counts include blank lines and comments.

| Metric | Value | Notes |
| --- | --- | --- |
| Repository history | 671 commits, 6–31 December 2026 and 1 January 2027 | 30 commits landed after the revision 7 baseline `1ebb4d1a`. |
| C# production code | 311,228 lines in 1,128 `.cs` files | 29 projects under `dotnet/src`; includes Platform, Platform.Data and RawStore.SqlServer; excludes generated client code. |
| C# test code | 160,333 lines in 247 `.cs` files | Five test projects; last full CI baseline had 1,647 passing .NET tests. |
| Python production code | 34,596 lines in 128 `.py` files | FastAPI inference, providers, media, MCP, storage, security and secret helpers. |
| UI production code | about 74,200 TS/TSX lines in 376 files | Excludes test files and generated schema; includes CronusFlow label updates. Generated API schema is 54,002 lines; SCSS remains 25 files/3,037 lines. |
| UI test code | 99 test files; 25 browser E2E tests at last baseline | UI test count remains 648 tests in 99 files at the last recorded run; no UI source behavior change in the SaaS slices. |
| .NET projects | 29 source projects and 5 test projects (34 `.csproj` total) | Includes `CronusFlow.Platform`, `CronusFlow.Platform.Data`, `CronusFlow.RawStore.SqlServer`, `CronusFlow.Organization.Data.SqlServer` and generic `InferencePlatform.*` client/contract projects. |
| SQL Server raw-store provider | 16 files, about 7,930 lines | Typed catalogue for 47 tables (9 platform/38 tenant), 36 FKs, 17 checks, 5 filtered indexes, RLS/roles, idempotency, export, deletion, retention and hosted project backup. |
| Platform control plane | about 8,289 lines across Platform and Platform.Data | 13 control-plane entities plus schema-state table; accounts, membership, roles, organization links, ownership transfer, provisioning, lifecycle, support access, export/deletion jobs, platform audit. |
| Active design documents | 48 Markdown files under `docs/design/` | Includes SaaS architecture, domain model, security model, commercial model, roadmap, Phase 0 decision log, Phase 1/2 map, raw-store plans and lifecycle contracts. |
| Active integrations and workflows | 11 inference providers, 10 media providers, 5 default workflow packages | Integrations and default workflows remain compatibility-preserving after the rebrand. |
| Rebrand scan (current tree) | 0 active rename occurrences | The linked inventory is a pre-rename baseline. Current `3aeeb938` scan: remaining 1,476 StoryForge occurrences are historical-retain (250), compatibility-retain (1,129) and compatibility-alias (97); 152 retained identifiers and 41 alias identifiers. |

### 2.2 Current architecture and boundaries

- **Dual product mode.** Self-hosted remains the local-first single-host product with SQLite host stores and local authentication. Hosted mode separates the platform control plane (`platform.db`) from customer business data and uses a SQL Server raw-store provider for the 47 hosted tables. Self-hosted SQLite behavior and schema remain unchanged.
- **Control plane owns commercial/account lifecycle, not customer data.** The platform schema holds accounts, members, roles, organization links, ownership transfers, provisioning jobs, tenant lifecycle events, support access grants, export/deletion job records and platform audit. Boundary tests verify that fresh platform initialization creates no customer organization/project/run tables and that the platform projects do not reference customer modules.
- **Raw-store isolation is layered.** The hosted SQL Server path has separate platform and tenant databases/roles, RLS policies, explicit server-side scope, a scoped-session guard and transactional `SESSION_CONTEXT` clearing. The catalogue and validator are fail-closed and driven by one typed source. Local SQL Server 2022 container tests pass; managed RDS behavior is not proven.
- **Hosted lifecycle services exist for the raw stores.** Organization export builds a verified `.sfexport` v1 archive with 30 included tables and 8 exclusions, content-addressed files and strict verification. Deletion runs 12 module purge hooks in dependency order, verifies zero rows/objects, writes a deletion certificate, supports retry/resume and reapply after restore. Retention enforces windows, caps, a per-organization applock lease, evidence JSON and a `retention_purge` DeletionJob path. Hosted project backup uses v2 (23 tables) with legacy v1 (13 tables) restore.
- **Hosted identity, runtime and billing are still missing.** No OIDC login, hosted shared session store, MFA enforcement, tenant resolution service, hosted auth UI, billing/subscriptions/entitlements, usage ledger, hosted ingress/runtime/operations or customer onboarding UI exists. The commercial model is design only.
- **Self-hosted domain breadth remains the main product asset.** Workflow packages/builder, durable runs, approvals, Q&A/review, operations, reporting, calendar, webhooks, email, read-only databases, organization hierarchy/governance/templates, workforce/AI workforce, MCP gateway and encrypted backup/restore remain implemented and tested in the local/self-hosted product.
- **Rebrand compatibility is explicit.** Active product surfaces use CronusFlow; legacy schema IDs, wire headers, problem URLs, MCP URIs, SQL identifiers, backup/vault formats, audit identities, storage keys and native app IDs stay unchanged. `/api/info` keeps `product: "StoryForge"` during the transition while clients accept both names.

### 2.3 Capability inventory by maturity

#### Implemented and verified locally

- Self-hosted workflow engine, builder, durable runs, approvals, batches, artifacts, review/QA, project backup and export lineage.
- Organization/RBAC, hierarchy, governance, templates, workforce and AI workforce metadata, EF Core module stores and optional read-only PostgreSQL/SQL Server adapters.
- Operations, reporting (XLSX/DOCX/PDF), platform calendar, webhooks, email workflow and read-only SQLite databases.
- CronusFlow rebrand with migration guide, compatibility aliases, legacy allowlist and documentation.
- SaaS Phase 0 decisions and evidence; Phase 1 control plane with account/tenant lifecycle, provisioning queue, support/export/deletion contracts, module hooks and object-storage contracts.
- Hosted raw-store SQL Server provider foundation, typed 47-table catalogue/validator, lifecycle services and local SQL Server 2022 container tests.

#### Implemented but incompletely verified

- Live external paths for email (Gmail/Microsoft OAuth, SMTP/IMAP and trusted-relay/DNS), Google Calendar OAuth/sync, public-HTTPS webhook delivery, external PostgreSQL/SQL Server read-only hosts, live model/media providers, production signing/update metadata and physical mobile devices.
- Hosted raw-store behavior on a real managed RDS target, TLS required, Multi-AZ, PITR/encrypted snapshot restore and operator recovery.
- Current full-suite verification after the rebrand and SaaS slices: local targeted suites pass, but remote CI is disabled and no current full-suite run is recorded.
- UI/mobile visual review after the text rebrand; placeholder brand artwork and stale screenshots remain pending owner visual-mark approval.

#### Prototype or incomplete functionality

- Hosted SaaS mode: control plane and raw-store lifecycle are present, but there is no hosted customer identity, tenant-resolution service, hosted runtime/ingress, billing/entitlements, usage metering, customer billing UI, support consent UI or onboarding flow, and hosted routes/pooled mode remain disabled.
- Dedicated single-tenant hosted offer and PostgreSQL pooled option are design/planning paths only.

#### Designed only

- Commercial subscriptions, plans/plan versions, entitlement snapshots, usage ledger, billing-provider adapter, grace/suspension/dunning flows and commercial exception workflow.
- Hosted OIDC/MFA/session store, tenant resolution, support access UI and hosted auth audit/rate limits.
- Multi-host workers, public ingress, observability, managed secret storage, per-tenant quotas and cloud operations runbooks.
- Enterprise SSO/SAML/SCIM, SIEM export and compliance certification programs.

#### Planned future functionality

- Remaining MVSR phases: Phase 2 identity, remaining Phase 3 data-plane/shared-state and module parity, Phase 4 hosted runtime/operations, Phase 5 commercial billing, Phase 6 onboarding/admin/support UX, Phase 8 launch security/DR gates.
- Optional Phase 7 enterprise enhancements and dedicated hosted pilot track.
- Live acceptance and remediation for external providers, clean-machine/handover, legal/licence and independent security review.

### 2.4 Current strengths and weaknesses

**Strengths:**

- Unusually broad implemented scope for a small repository: workflow/operations/reporting/calendar/email/webhooks/databases/organization/workforce plus an emerging SaaS control plane and hosted data plane.
- Strong local-first security posture with hash-chained audit, encrypted vault, scoped tokens, TLS/pairing, fail-closed integrations and a typed, validator-enforced SQL Server raw-store catalogue.
- The SaaS foundation reuses the existing organization boundary and contracts rather than creating a separate product; account lifecycle, provisioning queue, module hooks, export/deletion/retention and object-storage contracts are coherent.
- Strong local verification discipline where run: SQL Server lifecycle 29/29 combined and 10/10 lifecycle, Phase 1 control-plane 51 passed with 2 skipped, targeted .NET 43, OpenAPI 11, Python brand/docs/MCP/package 23 + 98 passed with 2 skipped, Release build 0 warnings/errors, Ruff and docs links pass.
- Clear migration and compatibility documentation for the rebrand, with a zero active-rename inventory.
- Modular source estate with 29 projects and explicit domain boundaries, plus reusable raw-store lifecycle services for export, deletion, retention and project backup.

**Weaknesses and limits:**

- No customers, revenue, pricing validation, retention or independent commercial proof.
- SaaS is a foundation, not a product: no hosted identity, billing, ingress or customer onboarding; hosted routes and pooled mode are disabled.
- The managed RDS/PITR proof (#1359) is blocked on an approved AWS account and budget; local SQL Server container results are not managed proof.
- Hosted SQL Server fixed cost is high relative to early customer counts, and identity/billing vendor fees, support staffing and legal/DPA work are not contracted or budgeted.
- External acceptance gaps remain material across providers, email, calendar, webhooks, external databases, clean-machine acceptance, production signing, physical mobile, independent security testing and legal/licence confirmation.
- Broad surface area creates maintenance load: 29 source projects, mixed SQLite/EF/SQL Server persistence, 48 design docs, known non-blocking duplication in archive/job helpers and host scope-token binding noted by the independent auditor.
- Remote CI is disabled; current full-suite, package-smoke and clean-environment evidence is incomplete, and the C# client job was already disabled before this period.
- Owner blockers remain: GitHub repository rename/redirects (#1388), approved visual mark and refreshed UI/E2E evidence (#1390), package smoke/upgrade-rollback checks (#1393) and legal/licence wording (#997/#1394 follow-up).

## 3. Human engineering replacement-cost estimate

### 3.1 Method and labor assumptions

This estimate uses the same bottom-up work breakdown and conventions as revisions 1–7. Each subsystem is sized from implemented scope, code volume, test volume, integration boundaries and security requirements. The three scenarios apply different productivity, quality and rate assumptions. The result is cross-checked against code size and complexity; it is not derived only from lines of code.

**Definitions:**

- **Productive person-month (PM):** 160 hours of useful engineering, QA, review or documentation work. It excludes leave, internal administration and idle time.
- **Staffed person-month:** one calendar month of a paid team member. The difference between staffed and productive months covers onboarding, internal coordination, leave and normal administrative work.
- **Fully loaded labor cost:** salary or total compensation, employer benefits, payroll taxes, tools, facilities/overhead and management.
- **Geography:** baseline assumes a US-based remote team at mainstream professional rates. Nearshore or offshore delivery is a sensitivity, not the base case.

**Labor benchmark evidence (retrieved 31 December 2026; carried forward):**

| Benchmark | Data point | Use in this report |
| --- | --- | --- |
| BLS OEWS, May 2025 | Software developers median **$135,980**; QA analysts/testers median **$104,300**; information security analysts median **$129,180**; technical writers median **$90,390**; computer/information systems managers median **$175,140**. | Mainstream US wage anchors. Broad occupation groups; BLS does not publish seniority-specific pay. |
| BLS ECEC, September 2026 | Private-industry total compensation **$47.39/hour** (wages **$33.17**, benefits **$14.22**); professional/technical services total **$76.95/hour** (wages **$52.51**, benefits **$24.44**). | Converts wages to employer cost; facilities and tools are added separately. |
| BLS ECI, September 2026 | Private-industry compensation costs grew **3.4%** over 12 months. | Confirms wage/benefit inflation; loaded rates remain conservative. |
| Accelerance outsource-rate reports, November 2026/2025 | Global senior developer median about **$60/hour**; Latin America about **$58/hour**; Asia about **$35/hour**; architects/AI about **$75/hour**. | Wide vendor range; not equivalent to internal loaded cost. |
| Levels.fyi 2025 and Robert Half 2026 | US software engineer median total compensation about **$192.5K**; mainstream starting base midpoints around **$142K** for software engineers and **$145.75K** for DevOps. | Upper-market cross-checks; not the median baseline. |

**Scenario loaded rates (unchanged):**

| Scenario | Loaded cost per staffed PM | Approximate annual loaded cost per FTE | Rationale |
| --- | --- | --- | --- |
| Optimistic | **$15,000** | **$180,000** | Experienced mainstream US team, small and stable, near BLS median wage plus burden and overhead. |
| Realistic | **$18,000** | **$216,000** | Senior-leaning US team with part-time QA, security, docs and release roles. |
| Conservative | **$22,500** | **$270,000** | Senior/specialist-heavy team, higher overhead, more review cycles and rework. |

### 3.2 Replacement-cost scenario summary

| Measure | Optimistic | Realistic | Conservative |
| --- | --- | --- | --- |
| Productivity factor on realistic direct work | 0.70 | 1.00 | 1.47 |
| Direct engineering, productive PM | 129.5 | **185.0** | 271.95 |
| Shared overhead, productive PM | 24.8 | **39.0** | 59.6 |
| Total productive PM | 154.3 | **224.0** | 331.55 |
| Shared overhead as share of direct | 19.2% | 21.1% | 21.9% |
| Staffed PM (productivity factor 0.90 / 0.90 / 0.84) | 171.4 | **248.9** | 394.7 |
| Calendar months (central) | 24 | **31** | 41 |
| Average team size (FTE) | 7.1 | **8.0** | 9.6 |
| Estimated productive engineering hours | 24,688 | **35,840** | 53,048 |
| Effective loaded cost per productive PM | about $16,670 | **about $20,000** | about $26,790 |
| **Replacement cost** | **about $2.57M** | **about $4.48M** | **about $8.88M** |
| **Rounded range** | **$2.2M–$3.0M** (central **$2.6M**) | **$3.9M–$5.1M** (central **$4.5M**) | **$7.1M–$10.1M** (central **$8.9M**) |

**Why the realistic total is $4.48M, not the old $3.88M:** the pre-SaaS platform remains 159.0 direct PM. New verified work adds **26.0 direct PM** and **4.0 shared overhead PM**. Total productive effort rises from 194.0 to 224.0 PM, or 15.5%. At $20,000 per productive PM the new total is $4.48M. The SaaS increment accounts for $600,000 of replacement cost, or 13.4% of the new central total.

### 3.3 Cost categories

| Category | Optimistic | Realistic | Conservative | Notes |
| --- | --- | --- | --- | --- |
| Direct engineering, QA and tests | $2,158,000 | **$3,700,000** | $7,285,000 | Subsystem work in §4; includes design, implementation, tests, review fixes and technical docs. |
| Shared overhead, architecture, security and release | $413,000 | **$780,000** | $1,596,000 | Shared review, security/cloud planning, evidence, migration QA, release and stabilization. |
| **Total replacement cost** | **$2,571,000** | **$4,480,000** | **$8,881,000** | Rounded to $2.6M, $4.5M and $8.9M. |
| Excluded | — | — | — | Cloud hosting/RDS, identity/billing fees, model/media usage, signing credentials, legal/DPA/tax advice, insurance, pen test, SOC 2/ISO audit, sales/marketing and customer support operations. |

**Timeline caveat:** the 22–26, 28–34 and 37–46 month ranges assume a durable team acquiring the existing codebase and reconstructing it to comparable scope and quality. They are not the elapsed time of the original AI-assisted build. An AI-assisted team can compress typing and boilerplate, but review, integration, security, external acceptance and product decisions remain human-bounded.

**Sensitivity notes:**

- **AI coding leverage:** if AI tools raise effective output by 20%–35% while review and integration effort remain stable, realistic direct labor could fall by roughly 10%–20%. The estimate does not assume that reduction.
- **Offshore/nearshore mix:** a larger junior/offshore mix could reduce loaded cost per PM, but adds architecture, security review and coordination overhead; savings are not linear.
- **Scope additions:** optional Phase 7 enterprise work (10–16 PM), dedicated hosted pilot track (8–14 PM) and independent security/compliance preparation are not included in replacement cost.
- **Rework risk:** the conservative case includes higher rework consistent with earlier independent auditor findings and unproven hosted paths.

## 4. Subsystem-level engineering breakdown

Rows 1–22 carry the pre-SaaS baseline from revision 7 with current CronusFlow naming. Rows 23–27 are the new verified work. PM values are realistic productive months; costs use $20,000 per productive PM.

| # | Subsystem | Scope | Complexity | PM | Cost | Confidence |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | Platform foundations, contracts and shared C# core | Solution structure, Core contracts, typed API/client generation, settings, dependency direction, build/test plumbing. | Medium-high | 4.0 | $80,000 | High-medium |
| 2 | Declarative workflow packages, validation, builder and versioning | Package schema v2, typed models, inputs/outputs, loader/validator, 5 default packages, builder drafts, templates, import/export, publish and versions, organization scoping. | High | 7.0 | $140,000 | High |
| 3 | Durable runs, approvals, batches, artifacts, review, QA and exports | Run store/state machine, attempts, events, leases, recovery, approvals/change rounds, retries, batches, artifact versions/lineage, review, QA gate, export lineage, project backup and dated records. | High | 9.0 | $180,000 | High-medium |
| 4 | Python inference and media runtime | FastAPI service, provider-neutral contracts, 11 inference/10 media definitions, adapters, deterministic fakes, capability/locality discovery, vault, verification with expiry/startup gating, live acceptance harness, streaming, usage/cost, timeline render, admin secret helpers. | High | 8.0 | $160,000 | Medium |
| 5 | Security core: organizations, projects, RBAC, ownership, connections and preferences | Organizations, users, members, invitations, ownership transfer, built-in roles/permissions, project ownership, connection metadata/grants/defaults, preferences, active-organization isolation and domain permissions; `app.db` remains security authority. | High | 6.0 | $120,000 | High-medium |
| 6 | Authentication, Network mode, TLS, pairing, tokens, service identities and agents | Local owner mode, Network login/sessions/CSRF, TLS generate/import/CA, API tokens, device pairing and pinning, service identities/scopes, agent profiles/revisions/attribution/UI. | High | 6.5 | $130,000 | Medium-high |
| 7 | Security audit, diagnostics, health and observability | Isolated `audit.db` hash chain, loopback `/v1` API and optional authenticated remote listener, scoped tokens, query/export/verify/purge, backup/restore, event coverage, structured logs, readiness, diagnostics bundles and error fingerprints. | Medium-high | 4.0 | $80,000 | Medium |
| 8 | Web UI and Capacitor connect shell | React 19/Vite SPA across catalog, builder, projects, artifacts, runs, approvals, batches, organizations, operations, reporting, calendar, email, webhooks, settings and auth; generated types, SCSS domains, mobile connect shell and pin plugin. | High | 10.5 | $210,000 | Medium-high |
| 9 | MCP gateway | Stdio gateway and Network Streamable HTTP `/mcp`; OAuth 2.1/PKCE, consent, audience-bound tokens, delegation, 23 tools (12 operations), resources and prompt. | High | 3.0 | $60,000 | Medium |
| 10 | Packaging, installers, upgrade, rollback and package smoke | Self-contained .NET folder package, UI bundle, Python runtime integration, pinned Chromium/browser provenance, versioned installs, upgrade without replacing data, 12-store rollback, package smoke/PDF self-test, real-package acceptance, signing hooks and update-check CLI. | Medium | 2.5 | $50,000 | Medium |
| 11 | Business operations layer (M12 Phases 1–7) | Operations/Data/host endpoints and UI, `operations.db` migrations 1–15, records, commitments, teams/queues, work items, decisions, links/timeline, run outbox/evidence, business events, rules/triggers, retries, report action, calendars/time zones/risk, resources/reservations, integration connections, inbound verification, action outbox/exceptions, saved views, reports, bounded exports/audit and generic MCP tools. | High | 39.5 | $790,000 | Medium-high |
| 12 | Document and Reporting Services | Reporting/Data/host endpoints and UI, `reporting.db` migrations 1–5, trigger provenance/cleanup, XLSX/DOCX/PDF renderers, isolated PDF worker, reporting export and MCP read tools. | High | 10.0 | $200,000 | Medium |
| 13 | Platform Calendar module | Calendar/Data/host endpoints and UI, `calendar.db` migrations 1–3, feeds, optional Google sync, dated overlays, scheduling and MCP read tools. | High | 8.5 | $170,000 | Medium |
| 14 | Platform Webhooks | Webhooks/Data/host endpoints and UI, `webhooks.db`, signed outbound deliveries, inbound HMAC receiver, trigger jobs and retries. | High | 4.0 | $80,000 | Medium |
| 15 | Email Workflow and Providers | Email/Data/host endpoints and UI, `email.db` migrations 1–3, local SMTP/IMAP, Gmail, Microsoft Graph, inbound ingestion, quarantine, sender-auth gating, triggers and retries. | High | 7.0 | $140,000 | Medium |
| 16 | Read-only Database Connectivity | Databases/Data/PostgreSql and host endpoints, `databases.db`, SQLite authorizer, saved queries, optional read-only PostgreSQL/SQL Server adapters, workflow step and reporting providers; no generic SQL route. | High | 4.0 | $80,000 | Medium |
| 17 | Dated Sources, Report Triggers and Overlays (increment) | Dated source records, reporting trigger provenance/cleanup, dated overlays and schedule/calendar integration. | High | 1.5 | $30,000 | Medium |
| 18 | Organization registry, hierarchy, structure, governance and templates | `organization.db` migrations 1–6, canonical registry sync outbox/verify, metadata-only hierarchy, structure units/history/relationships, governance roles/responsibilities/authorities/assignments, templates with immutable versions/adoptions/update proposals, endpoints and UI. | High | 9.0 | $180,000 | Medium |
| 19 | Workforce and AI workforce | `workforce.db` migrations 1–3, human members/engagements/contacts/optional login links/end actions, jobs/versions/positions/vacancies/assignments/reporting chart, AI agents/capabilities/service bindings/lifecycle, bridge preview/apply/revert, endpoints, UI and MCP tools. | High | 8.0 | $160,000 | Medium |
| 20 | EF Core persistence and module data projects | 11 Data projects, 40 module migration files, EF ownership for module stores, shared persistence infrastructure; SQLite host stores outside EF; provider portability and deterministic tests. | High | 4.0 | $80,000 | Medium-high |
| 21 | Optional read-only PostgreSQL and SQL Server adapters | Optional adapters, fail-closed connection/TLS, parser-backed allowlisted read-only queries, local opt-in container checks, licence/SBOM exception management; no host metadata switch. | High | 2.0 | $40,000 | Medium |
| 22 | UI component-domain and SCSS architecture migration | Component-domain folders, SCSS foundation (25 files/3,037 lines), 99 UI test files/648 tests, 25 browser E2E tests; maintainability refactor without behavior change. | Medium | 1.0 | $20,000 | Medium-high |
| 23 | **SaaS Phase 0 validation and local proofs** | SaaS architecture/raw-store isolation/security/billing-vendor/cost/commercial design records, decision log, table inventory, local SQL Server RLS/stress/EF viability proofs, hosted raw-store lifecycle contracts and test evidence. | Medium-high | **2.0** | **$40,000** | High-medium |
| 24 | **SaaS Phase 1 hosted control plane** | `CronusFlow.Platform` and Platform.Data: 13 entities plus schema state, accounts, membership/roles, organization links, ownership transfer, provisioning queue/worker/idempotency, tenant lifecycle, support grants, export/deletion state machines, module registry, object-storage contracts and platform audit. | High | **5.0** | **$100,000** | High-medium |
| 25 | **Hosted raw-store SQL Server provider and catalogue** | `CronusFlow.RawStore.SqlServer`: 47 hosted tables (9 platform/38 tenant), RLS/roles, scoped-session guard, transactional context reset, typed catalogue/validator, idempotency, migrations/schema validation and local SQL Server 2022 container checks. | High | **8.0** | **$160,000** | Medium-high |
| 26 | **Hosted lifecycle services** | Verified `.sfexport` v1 organization export with content-addressed files; deletion over 12 module hooks with zero-row/object proof and certificate; retention lease/caps/evidence; hosted project backup v2 (23 tables) and legacy v1 restore (13 tables). | High | **9.0** | **$180,000** | High-medium |
| 27 | **CronusFlow rebrand, compatibility and migration layer** | Active rename with legacy schema/wire/SQL/backup/vault/audit/storage/native identifier compatibility, `/api/info` transition, dual OAuth issuer identifiers, migration guide, inventory, alias allowlist and verification; excludes mechanical replacement of unchanged code. | Medium | **2.0** | **$40,000** | High-medium |
| | **Direct subtotal** | | | **185.0** | **$3,700,000** | |

**Subsystem observations:**

- The 27-row breakdown shows why the platform is expensive to reproduce: breadth across workflow, operations, reporting, calendar, email, webhooks, databases, organization/governance, workforce and now multi-tenant control/data planes.
- Operations (39.5 PM) remains the largest single subsystem; reporting, calendar, UI, organization and workforce together add another material layer of complexity.
- The SaaS increment is **26.0 PM** direct: Phase 0 2.0, Phase 1 control plane 5.0, raw-store provider/catalogue 8.0, lifecycle services 9.0 and rebrand compatibility 2.0. Those estimates reflect implemented slices, not the whole SaaS programme.
- Rows 23–27 are not independent saleable products. Their value is as part of the integrated platform and option; selling them alone would require extraction, hardening, documentation and customer-facing operations.

## 5. Development timeline and team shape

### 5.1 Realistic timeline

The realistic path assumes a stable, senior-leaning team of about **8 FTE** at **90% productive utilization** (248.9 staffed PM for 224.0 productive PM). Calendar duration is about **31 months** (range about 28–34). The SaaS row parallels later self-hosted hardening but adds architecture, security, cloud and migration work.

| Phase | Staffed PM (realistic) | Calendar window (months) | Main output |
| --- | --- | --- | --- |
| 1. Foundations and contracts | 12 | 1–3 | Solution, Core contracts, client generation, build/test plumbing. |
| 2. Workflow core, runs, artifacts and security | 32 | 2–9 | Packages/builder, runs/approvals/artifacts, RBAC/auth/audit. |
| 3. Runtime, providers and integrations | 30 | 6–15 | Python inference/media runtime, vault, provider verification and adapters. |
| 4. Web UI, MCP and mobile connect | 42 | 7–20 | React SPA domains, generated types, MCP gateway, Capacitor shell. |
| 5. Packaging and release | 10 | 14–22 | Installers, upgrade/rollback, signing hooks and package smoke. |
| 6. Operations and reporting/calendar | 42 | 12–26 | Operations layer, reports/PDF, calendars/overlays. |
| 7. Email, webhooks, databases and workforce/org | 32 | 15–27 | Email workflow, webhooks, read-only databases, organization/governance and workforce. |
| 8. Persistence and optional adapters | 7 | 18–27 | EF data projects, read-only PostgreSQL/SQL Server adapters. |
| 9. Hardening, audit, docs and stabilization | 9 | 20–29 | Security review fixes, audit coverage, documentation and release stabilization. |
| 10. SaaS Phase 0/1, raw-store and lifecycle | 33 | 20–31 | Phase 0 records, control plane, hosted SQL Server provider/catalogue, export/deletion/retention/backup and rebrand compatibility. |
| **Total** | **249** | **31 months** | **Realistic replacement team: about 8.0 FTE over 31 months.** |

### 5.2 Scenario team shapes

| Scenario | Productive PM | Staffed PM | Team utilization | Team size | Duration (range) |
| --- | --- | --- | --- | --- | --- |
| Optimistic | 154.3 | 171.4 | 90% | 7.1 FTE | 24 months (22–26) |
| Realistic | 224.0 | 248.9 | 90% | 8.0 FTE | 31 months (28–34) |
| Conservative | 331.55 | 394.7 | 84% | 9.6 FTE | 41 months (37–46) |

The SaaS addition extends the realistic effort by about **4–5 months** relative to revision 7's 26–27 month realistic timeline. It also raises the minimum durable team because control-plane, data-plane and hosted lifecycle work need parallel specialists (backend, SQL Server/RLS, security/cloud, UI and QA). A smaller team can reduce burn but lengthens the schedule and increases key-person risk.

## 6. Engineering quality and current verification

### 6.1 Repository and test footprint

- **Code:** 311,228 C# production lines (1,128 files), 160,333 C# test lines (247 files), 34,596 Python production lines (128 files) and about 74,200 UI production TS/TSX lines (376 files). The C# estate grew by 31,643 lines and 236 files since revision 7, driven mainly by Platform, Platform.Data, RawStore.SqlServer and SQL Server organization test/catalogue work.
- **Tests:** At the last full CI baseline (30 December 2026), 17 checks and 3,857 tests passed. Since then, remote workflows are manually disabled in the repository and the C# client job was disabled earlier. No current full-suite or remote CI result exists; the evidence below is local and focused.
- **Rebrand verification:** Current scan on `3aeeb938` shows **0 active rename occurrences** (1,476 historical/compatibility-retain/alias occurrences, 152 retained identifiers, 41 aliases); the linked inventory is the pre-rename baseline. Release build reported 0 warnings/errors; filtered .NET tests 43 passed; OpenAPI contract tests 11 passed; focused Python tests 23 and 98 passed (2 skipped); Ruff and docs link checks passed.
- **Phase 1 control-plane evidence:** App build 0 warnings/errors; filter `Platform|ArchitectureBoundaryTests` **51 passed, 0 failed, 2 skipped**. The two skips are existing opt-in live SQL Server tests matched by the word `Platform`, not hosted SaaS tests.
- **Raw-store SQL Server evidence:** Local SQL Server 2022 container at `127.0.0.1:14334`; existing SQL/catalogue tests 19/19 passed and lifecycle tests 10/10 passed (combined 29/29). The container used explicit `CRONUSFLOW_TEST_SQLSERVER_*` env values; no secret is recorded.
- **Documentation:** 48 active design documents, a repository rebrand guide, SaaS Phase 0/1 evidence reports and a managed-RDS blocker report. Docs link check passes on the final tree.

### 6.2 What is genuinely verified

- Local SQL Server schema creation, catalogue/validator alignment, RLS/role/context reset behavior, tenant isolation negative tests and lifecycle services (export, deletion, retention, project backup/restore) passed against the local container.
- Control-plane domain behavior for accounts, roles, ownership transfer, provisioning idempotency/crash recovery/lease reclaim, support access, export/deletion state machines, module registry and object-storage contracts passed automated tests.
- Rebrand compatibility is protected by inventory, alias/allowlist and contract tests; active surfaces use CronusFlow while legacy wire/schema/storage identities stay compatible.
- Self-hosted build and focused suites pass after the rebrand; docs links and whitespace checks pass.

### 6.3 What is not verified

- No current full remote CI run; GitHub Actions workflows are manually disabled, and no current full-suite, package-smoke, upgrade/rollback or clean-environment acceptance result exists.
- No managed RDS SQL Server proof: #1359 is blocked on an approved AWS account, budget and credentials. Local container results are not RDS, TLS, Multi-AZ, PITR, encrypted snapshot restore or measured RPO/RTO evidence.
- No live hosted identity provider, hosted tenant-resolution/session path, billing provider, hosted ingress/runtime or pooled PostgreSQL forced-RLS proof.
- No live end-to-end acceptance for email OAuth/SMTP, calendar Google sync, webhook delivery, external DB hosts, model/media providers, production signing, physical devices or clean-machine install.
- No independent security/penetration test, legal/DPA/tax review, compliance certification or licence/trademark clearance.
- No UI/visual review of the rebrand in this task; owner approval for visual mark/refreshed screenshots remains pending. Node modules were absent in the worktree, so UI tests and E2E were not run.

### 6.4 Maintainability and quality observations

- The architecture is modular and contract-heavy, with clear project boundaries, typed raw-store catalogue and boundary tests. That is a major quality strength for reconstruction and diligence.
- The hosted path adds a second persistence/provider model (SQLite/EF plus SQL Server raw-store) and more operational state. This is the main future maintenance and failure-mode risk.
- Test volume is large, but full CI is currently unavailable. The project should not present pre-SaaS 3,857-test CI results as current SaaS coverage; the targeted new evidence is the credible current record.
- Non-blocking duplication in archive/export helpers and host scope-token binding repetition was noted by independent review. It does not block the foundation but adds refactor cost if hosted paths scale.
- Documentation is unusually strong, but the report set is large; future buyers should verify current status against code and tests rather than assuming every design is implemented.

## 7. Software asset valuation

### 7.1 Why replacement cost is not asset value

Replacement cost answers what it would cost to rebuild the platform. Asset value answers what a rational buyer would pay for the existing asset, given its condition, risk, lack of revenue, external gaps and alternative build options. The asset value therefore applies large risk discounts to realistic replacement cost.

### 7.2 Updated asset value bridge

| Step | Value | Basis |
| --- | --- | --- |
| Realistic replacement cost | **$4.48M** | §3–§4. |
| Functional breadth and quality credit | retained | Broad working platform, modular boundaries, strong local tests and docs. |
| Pre-revenue / no market proof discount | applied | No customers, revenue, retention or pricing validation. |
| SaaS foundation option credit | + modest | Control plane, raw-store provider/catalogue, lifecycle and rebrand are real, reusable work; but no hosted product, billing or managed proof. |
| External acceptance and handover discount | applied | Live providers, managed cloud, clean-machine, signing, mobile, security and legal gaps. |
| Key-person and owner-dependency discount | applied | Small owner-led history; owner controls GitHub repo rename, visual mark, licences and accounts. |
| **Technology asset value range** | **$0.8M–$2.6M** | About **18%–58%** of realistic replacement cost. |
| **Central estimate** | **$1.6M–$1.7M** | About **36%–38%** of realistic replacement cost. |
| Strategic / team-inclusive upside | **up to about $3.5M+** | Conditional on buyer fit, key team retention, customer pipeline or adjacent distribution; not standalone. |

**Comparison to revision 7:** the range rose from $0.7M–$2.2M (central $1.3M–$1.4M) to $0.8M–$2.6M (central $1.6M–$1.7M). The lower bound rose modestly because the codebase and delivered SaaS foundation are larger; the upper bound rises because a credible hosted option increases strategic fit. The base central value rises only about 15%–25%, not by the full $600k replacement-cost increase, because most SaaS risk and remaining cost are still ahead.

### 7.3 Value drivers and detractors

**Positive drivers:** working breadth across high-value business domains; modular contracts and tests; real multi-tenant control/data-plane foundation; raw-store lifecycle services that are hard to design correctly; compatibility discipline after rebrand; documentation and evidence; option value of self-hosted plus hosted SaaS.

**Negative drivers:** zero revenue and customers; unproven hosted product and managed proof; no billing or entitlements; cloud cost and support burden; large remaining MVSR work; external contractual/technical gaps; key-person and owner dependencies; disabled remote CI; maintenance surface of 29 source projects; no legal/trademark clearance; no independent security or compliance certification.

### 7.4 Likely buyer categories and fit

| Buyer type | Fit | Likely value posture |
| --- | --- | --- |
| Strategic workflow/operations vendor | Medium-high | Could value breadth and tenant/control-plane groundwork; likely pays for code/team and customer pathway, not unvalidated SaaS projections. |
| Local-first/privacy-focused software company | Medium | Values self-hosted depth and organization/workforce/reporting modules; may discount hosted baggage and external gaps. |
| Cloud/SaaS platform seeking feature breadth | Medium-low | Interested in workflows/reporting/operations, but would need hosted hardening, identity/billing and managed proof; may prefer acqui-hire. |
| Individual operator or small studio | Low-medium | Cost to acquire below rebuild; operational burden and support obligations are high. |
| Open-source/commercial dual licensee | Low-medium | Needs license clarity and project governance; current proprietary all-rights-reserved status and owner control limit fit. |

## 8. Commercial platform assessment

### 8.1 Market context (carried from 31 December 2026 research)

No new independent market study was retrieved for this revision; the external benchmarks below come from the revision 7 research and should be treated as directional, not as a forecast for CronusFlow.

- **Workflow automation market:** a published market estimate spans roughly **$14.96B to $34.05B** over its forecast window, reflecting demand for workflow orchestration, integrations and operations automation. Broad market size does not equal serviceable demand for a new horizontal platform.
- **Competitor entry pricing:** many workflow/automation products advertise self-serve entry prices around **$9–$20 per user per month**, with hosted automation plans around **$12–$20 per month** at low usage tiers. These are list entry prices, not like-for-like quotes for CronusFlow's breadth, administration, governance or self-hosted option.
- **Self-hosted demand signals:** self-hosted software surveys (including selfh.st and Cloudian data-protection research) indicate continued interest in data ownership, privacy and hybrid deployment. They support the existence of a self-hosted segment, not willingness to pay CronusFlow's price.
- **Public SaaS multiples:** SEG's 3Q26 public SaaS index reported a median about **4.1x EV/TTM revenue**. Aventis private SaaS data reported about **3.48x revenue** overall and about **2.6x for small SaaS under $5M revenue**. Acquire's small business data pointed to about **3.9x net income** for small companies. These multiples apply only when revenue, retention and growth exist; they do not support pre-revenue revenue-multiple claims.

### 8.2 What the SaaS feature changes

**Before this revision:** CronusFlow was a broad local-first platform. A buyer could see working software, but no multi-tenant architecture. Any hosted service would start from zero design and infrastructure.

**After this revision:** the repository contains a real hosted control plane and hosted raw-store SQL Server path with typed schema/catalogue, tenant isolation, lifecycle services, export/deletion/retention and backup/restore. It materially lowers the design risk of a hosted offer and creates reusable contracts for identity, billing, onboarding and operations. It also preserves a clean link to existing organizations, projects, runs, artifacts and module ownership.

**What has not changed:** no customer can buy or use hosted CronusFlow today. There is no hosted login/session path, billing, entitlement enforcement, usage metering, public onboarding, hosted runtime/ingress, managed target proof or support channel. The hosted path needs substantial engineering and external approvals. The self-hosted product remains the only sellable artifact.

### 8.3 SaaS unit economics and operating constraints

From the [hosted cost model](hosted-cost-model-2027-01-01.md):

| Cost item | Planning figure | Notes |
| --- | --- | --- |
| SQL Server hosted baseline | about **$2,120/month** (about **$25.4k/year**) | Multi-AZ `db.m6i.xlarge` compute, storage, backup and supporting resources; excludes support, identity/billing fees and growth headroom. |
| PostgreSQL alternative | about **$853/month** | Planning calculation only; pooled PostgreSQL proof is not done and SQL Server remains the hosted default. |
| Hosted support reserve | **$2,500/month** pilot; **$10k–$15k/month** early GA | Business-hours/maintainer-led pilot; before GA requires named support lead, backup maintainer and escalation/on-call plan. Not an approved SLA or spend. |
| Break-even at $25 contribution/account | **85 accounts** cloud-only; about **185 accounts** with pilot support reserve | Unit contribution before identity/billing fees, model/media usage, payment fees and acquisition cost. |
| Break-even at $50 contribution/account | **42 accounts** cloud-only; about **92 accounts** with pilot support reserve | Same exclusions. Higher contribution can come from higher plan or dedicated tenancy. |

**Implication:** the fixed SQL Server and support costs make a $12–$20/month low-tier self-serve hosted plan unattractive at small scale. A credible hosted offer should target higher-value teams or organizations that need administration, governance, reporting, integrations or compliance-friendly deployment, with prices set after customer discovery. The PostgreSQL path could lower infrastructure cost later, but it needs its own pooled proof and is not a shortcut around the SQL Server gates.

### 8.4 Vendor and legal planning

From the [identity and billing vendor evaluation](identity-billing-vendor-evaluation-2027-01-01.md) and [Phase 0 security, legal and support review](phase0-security-legal-support-review-2027-01-01.md):

- **Identity direction:** WorkOS is the leading planning choice, pending final commercial, security and DPA review and a paid/account decision. No account or contract exists. Hosted identity (OIDC/MFA/session/tenant resolution) is Phase 2 and not built.
- **Billing direction:** Paddle is the leading planning choice as merchant of record for tax/invoicing and card handling, pending fee, payout, data-processing and terms review. No account or contract exists. No billing/subscription/entitlement/usage-ledger code exists.
- **Legal/licence:** `LICENSE` is proprietary/all-rights-reserved; final wording and contracting entity are unsettled. Counsel review is required before paid hosted launch for terms, acceptable use, privacy/DPA, subprocessors, residency, retention/deletion, refunds/dunning, liability/indemnity, tax and SLA disclaimers. No legal clearance, DPA or compliance certification exists.
- **Support:** current [support policy](../support.md) remains best-effort GitHub issues for self-hosted only; hosted support is not offered or advertised. Paid hosted support needs named owner/backup, channel, hours, severity targets, incident/status communication, consented support access and funding.
- **Residency:** single-region customer data in `us-east-1` is the planning model, with vendor metadata/backups possibly outside the region and disclosed. This is not a multi-region or sovereignty guarantee.

### 8.5 Advantages and adoption barriers

**Potential advantages:** unusually broad self-hosted feature set (workflow, operations, reporting, calendar, email, webhooks, governance, workforce, MCP); local-first privacy option alongside hosted control plane; integrated organization/project/artifact model; no requirement to send all customer data to a third-party SaaS; one product can serve self-hosted and hosted buyers.

**Barriers:** crowded automation market with lower entry prices; buyers already use bundled suites; no track record, brand awareness, case studies or support; hosted launch blocked by identity, billing, managed proof and operations; high SQL Server fixed cost; legal/DPA/tax work; support staffing; buyer hesitation on proprietary single-owner project; switching cost from incumbents; AI/media provider costs and pricing uncertainty; need to prove reliability, backups, deletion and security independently.

## 9. Commercial scenarios

All scenarios are **illuminating projections, not forecasts**. They do not claim or predict revenue. They show how the valuation changes if the remaining work and market proof are achieved.

### 9.1 Scenario A — Technology asset in its current state (most defensible today)

**Assumptions:** no customers and no revenue; sale of the codebase/IP, optionally with key-person transition. Self-hosted product is usable; hosted SaaS is a disabled foundation. Buyer must absorb external gaps, future development and commercial risk.

| Measure | Estimate |
| --- | --- |
| Replacement cost (realistic) | $4.48M central ($3.9M–$5.1M) |
| **Asset value range** | **$0.8M–$2.6M** |
| **Central estimate** | **$1.6M–$1.7M** |
| Strategic/team-inclusive upside | up to about **$3.5M+**, conditional |
| Likely transaction forms | Asset/IP sale, acqui-hire, strategic license/partnership; not a revenue-multiple sale. |

### 9.2 Scenario B — Early commercial product, self-hosted plus hosted SaaS (12–24 months)

**Assumptions:** finish a practical subset of remaining MVSR work, complete managed proof and legal/DPA, launch a controlled hosted pilot and sell self-hosted licences. The product is still early; support is maintainer-led; repeatability and retention are not yet proven.

| Driver | Assumption range |
| --- | --- |
| Time to scenario | about 12–24 months after this report |
| Paying customers | about 20–35 organizations |
| Mix | Mostly self-hosted plus a small hosted pilot cohort |
| ACV | Self-hosted roughly $8k–$15k; hosted roughly $3k–$12k; blended assumption must be set by real pricing |
| ARR | **$0.15M–$0.50M** |
| Revenue multiple | **1.7x–4.1x**, with small/early SaaS toward the low-to-mid end |
| **Indicative enterprise value** | **$0.75M–$2.5M**; central about **$1.4M** |
| Key conditions | Real customer contracts, positive contribution, low churn, support load manageable, hosted security/DR evidence and clean handover. |

**Valuation bridge and caution:** $0.15M–$0.50M ARR at 1.7x–4.1x gives about $0.26M–$2.05M. The stated $0.75M floor reflects the asset/team floor and whole-team acquisition value, and the $2.5M upper bound includes strategic/team-inclusive fit above a pure ARR multiple. At this scale the business may still be cash-negative after salaries, support, cloud, vendors and acquisition. A buyer may value it as a team/product option rather than as a clean multiple of ARR. If ARR grows but churn/support costs are high, value can stay near the low end or below Scenario A's strategic range.

### 9.3 Scenario C — Established SaaS-led platform (3–5 years)

**Assumptions:** hosted SaaS becomes the primary growth engine, self-hosted remains for privacy/enterprise buyers, support and security programs are staffed, compliance/enterprise features are delivered, and the company proves repeatable sales and retention. This is the only scenario where standard SaaS multiples become meaningful.

| Driver | Assumption range |
| --- | --- |
| Time to scenario | roughly 3–5 years with sustained execution and capital |
| ARR | **$5M–$12M** |
| Valuation multiple | roughly **3.0x–5.5x ARR**, depending on growth, net revenue retention, gross margin and risk |
| **Indicative enterprise value** | **$15M–$65M**; central **$30M–$45M** |
| Capital/operating requirement | Substantial and unmodelled: team growth, cloud/support, identity/billing fees, legal/DPA, security/compliance, sales and marketing; likely $3M–$8M+ cumulative depending on pace and geography. |
| Key risks | Competitive pricing pressure, long enterprise sales cycles, hosted cost/support load, security incident, vendor dependency, founder/key-person dependency, churn, legal/licence constraints and macro market conditions. |

**Valuation range:** $5M–$12M ARR at 3.0x–5.5x gives about $15M–$66M (rounded to $15M–$65M); the central range depends on growth, retention, gross margin and risk rather than a mechanical midpoint.

**What must be true for Scenario C:** hosted GA with managed RDS/PITR proof; live identity and billing; all launched modules have their own isolation/RLS proof and security review; independent security testing with no open critical/high finding; DPA/terms/tax/legal approval; funded support/incident process; audited retention/export/deletion; referenceable customers with retention; repeatable acquisition; and enough capital to survive the build. None of these is proven today. Scenario C is therefore **highly speculative** and should not drive a current asking price.

### 9.4 Scenario comparison

| Scenario | ARR assumption | Value range | Central | Confidence |
| --- | --- | --- | --- | --- |
| A — Technology asset (today) | $0 | $0.8M–$2.6M | $1.6M–$1.7M | Low-to-medium |
| B — Early commercial product (self-hosted + hosted) | $0.15M–$0.50M | $0.75M–$2.5M | about $1.4M | Low |
| C — Established SaaS-led platform | $5M–$12M | $15M–$65M | $30M–$45M | Low (highly speculative) |

The SaaS feature raises Scenario C's ceiling and makes Scenario B more credible than a self-hosted-only plan. It does not materially lift the current liquidation value, because the hosted business remains unbuilt, unproven and unfunded in several external areas.

## 10. Remaining SaaS work, readiness gaps and dependencies

### 10.1 Completed versus remaining scope

| Area | Status at 1 January 2027 | Remaining engineering (rough planning) | External or gating items |
| --- | --- | --- | --- |
| Phase 0 architecture, isolation, security, cost, vendor and commercial decisions | **Completed records and local proofs** | Maintenance as decisions change | Legal/DPA review, approved AWS account/budget, vendor contracts |
| Phase 1 hosted control plane | **Completed foundation** | Integration with identity/billing/UI; further hardening | Hosted traffic disabled; no production deployment |
| Hosted raw-store SQL Server provider/catalogue (47 tables) | **Completed foundation** | Remaining module/parity work and managed-target verification | Managed RDS proof #1359 blocked |
| Hosted lifecycle services (export/deletion/retention/project backup) | **Completed host-side services** | Hosted API/runtime/UI wiring and operator tooling | Managed backup/PITR and restore proof; live acceptance |
| Phase 2 hosted identity | **Not started** | about **5–8 PM** | WorkOS or equivalent account/contract, DPA/security review, live IdP test |
| Remaining Phase 3 data-plane/shared-state/module parity | **Partially built** (raw-store foundation done) | about **8–14 PM** | Per-module RLS/proof, pooled PostgreSQL proof if pursued, managed schema validation |
| Phase 4 hosted runtime, ingress, workers and operations | **Not built** | about **8–12 PM** | Cloud account/budget, observability, secrets, backup/DR operations |
| Phase 5 billing, plans, entitlements, quotas and usage ledger | **Not built** | about **6–9 PM** | Billing provider selection/contract, tax/refund/DPA review, pricing validation |
| Phase 6 onboarding, admin, support and customer UI | **Not built** | about **5–8 PM** | Support process/channel and consent UI; visual mark/UI review |
| Phase 8 launch, security, DR and external acceptance | **Not built** | about **3–5 PM** | Independent security/pen test, legal review, production signing, clean-environment acceptance |
| **Remaining MVSR engineering (post-credit)** | | **roughly 35–56 productive PM** plus overhead | Plus cloud, vendor, legal, audit, support, sales and marketing costs |
| Optional Phase 7 enterprise | **Planned, excluded** | **10–16 PM** | SSO/SAML/SCIM, SIEM export, enterprise controls |
| Dedicated hosted pilot track | **Planned, excluded** | **8–14 PM** | Requires managed proof and approved budget |

**Budget view:** the original implementation roadmap MVSR range was 48.5–74.5 PM. Completed Phase 1 (about 5 PM) and the raw-store/lifecycle subset (about 8–13 PM of the Phase 3 range) reduce it; with partial Phase 0 planning credit, the listed remaining phase ranges in §10.1 sum to **35–56 PM** before overhead and external costs. Phase 0 is completed, but its engineering credit is largely consumed by partial phase overlap, so no extra deduction is taken. The ranges are broad because module parity and managed proof may reveal rework. Hosted operations, support and vendor costs recur after launch and are not part of replacement cost.

### 10.2 Readiness gates that keep hosted SaaS disabled

The [Phase 0 security, legal and support review](phase0-security-legal-support-review-2027-01-01.md) records pooled no-go criteria. Current status is **no-go for hosted pooled traffic** while any of these remains open:

1. Tenant isolation fails or is unproven on the managed RDS target, including missing/wrong tenant context and context surviving connection pool reuse.
2. Pooled SQL Server has an unresolved isolation, role/context reset or schema-initialization blocker, or the managed target lacks confirmed build/collation/provider limits; pooled PostgreSQL remains disabled until its own forced-RLS proof passes.
3. A hosted module lacks its own RLS/role proof, security review and approvals.
4. Backup/restore, export or deletion can expose another tenant's data or leave data/files/secrets behind.
5. Any open critical/high independent security finding or required untested T1–T22 control remains.
6. Identity, billing or residency terms are not accepted in DPA/terms, or a vendor prevents the disclosed single-region model.
7. Account roles, ownership transfer, support access or break-glass lack consent, audit or last-owner safeguards.
8. Support staffing, process or incident reporting is unfunded/undocumented for paid launch, or an SLA is promised without approval.
9. Counsel has not reviewed licence, terms, privacy/DPA, retention/deletion, refunds and residency wording, or compliance certification is claimed without audit.

### 10.3 External blockers and owner actions

- **#1359 managed RDS/PITR proof:** blocked on an approved AWS account, budget and credentials; needs pinned RDS SQL Server 2022 build/instance/storage, RLS/`SESSION_CONTEXT`/`sp_getapplock` confirmation, TLS-required live tests, 7-day PITR, 30-day encrypted snapshots, isolated restore, schema/reference validation, deletion reapply before customer access and measured RPO/RTO.
- **Identity and billing vendors:** no account or contract; commercial/security/DPA review pending.
- **Legal and licence:** final contracting entity, licence wording, terms, privacy/DPA, subprocessors, refunds/tax/residency and trademark/visual identity remain owner/counsel work.
- **Owner GitHub and visual mark:** repository rename/redirects (#1388) and visual-mark approval plus refreshed screenshots (#1390) were not completed in this report's baseline; old name remains in repo slug and historical compatibility references.
- **Packaging/clean environment:** package smoke/upgrade-rollback (#1393) and clean-machine acceptance remain unrun in the current environment; UI dependencies were not installed here.
- **Support and launch funding:** hosted support is not offered today; named support lead, backup maintainer, on-call/escalation, channel, incident process and budget must be in place before paid launch.
- **Security/compliance:** independent penetration test, incident response evidence, backup/restore exercise and any future SOC 2/ISO/HIPAA/PCI claims need separate scope and budget; none is claimed.

## 11. Method, confidence and limitations

### 11.1 Method

1. Count tracked files, source, test and documentation metrics on the matching main tree.
2. Read current SaaS architecture, commercial model, roadmap, Phase 0 decisions, Phase 1/raw-store evidence, cost model, vendor evaluation, security/legal/support review and managed-RDS status.
3. Carry forward the revision 7 bottom-up replacement-cost method and external benchmarks, updating scope for the 30 commits landed after that baseline.
4. Add verified SaaS/rebrand scope to direct and overhead estimates; recalculate all scenarios, team sizes, timelines and asset-value discounts.
5. Compare the result with market multiples, hosted unit economics and commercial scenarios; keep pre-revenue and speculative cases separate.
6. State verified evidence, limits and blockers explicitly; do not convert plans or designs into implemented claims.

### 11.2 Limitations

- **Not an appraisal or fairness opinion.** No independent market survey, buyer outreach, formal IP audit, quality-of-earnings review, tax analysis or legal due diligence was performed.
- **No current full CI suite.** Remote workflows are manually disabled. Local focused checks are strong evidence for the changed slices but do not replace a full green CI run across all projects, UI, package smoke and clean install.
- **No hosted production proof.** Local SQL Server container tests are not managed RDS/Multi-AZ/PITR proof. No hosted identity, billing, ingress, traffic or customer onboarding exists.
- **External benchmarks are dated.** Labor and market data were retrieved 31 December 2026 and carried forward; definitions, samples, geography and market conditions vary. No new live benchmark validation was done on 1 January 2027.
- **Rates and productivity are assumptions.** Replacement cost varies widely with geography, team seniority, AI tooling, rework, scope interpretation and whether adjacent capabilities are rebuilt identically.
- **Asset value is judgmental.** No comparable transaction exists for this exact codebase. Discount percentages are informed judgment, not observed prices.
- **Commercial scenarios are illustrative.** They are not forecasts, guidance, commitments or promises of revenue or sale price. Scenario C especially depends on unproven execution, funding and market acceptance.
- **No legal, tax, security or compliance conclusion.** The report records planning status and blockers; it does not provide legal advice or certify compliance/security.
- **Rebrand status is repository-level.** UI visual review, owner GitHub rename/redirects, visual mark and some screenshot/evidence updates remain outside this report.

## 12. Baseline comparability: delta since revision 7

| Item | Revision 7 (30 December 2026, `1ebb4d1a`) | Revision 8 (1 January 2027, `3aeeb938`) | Change |
| --- | --- | --- | --- |
| Commits in history | 641 | 671 | +30 |
| C# production lines/files | 279,585 / 892 | 311,228 / 1,128 | +31,643 / +236 |
| C# test lines/files | 150,219 / 230 | 160,333 / 247 | +10,114 / +17 |
| Python production lines/files | 34,415 / 128 | 34,596 / 128 | +181 |
| UI production lines/files (excl. generated) | about 74,203 / 376 | about 74,216 / 376 | +13 |
| .NET source projects | 25 | 29 | +4 |
| Active design documents | 33 | 48 | +15 |
| Product name on active surfaces | StoryForge | CronusFlow | Rebrand with compatibility aliases; 0 active-rename occurrences |
| SaaS status | Architecture/design starting; no implementation | Phase 0 decisions + Phase 1 control plane + hosted raw-store provider/catalogue + lifecycle services; hosted routes/pooled mode disabled | Real foundation, not a launched product |
| Managed RDS proof | Planned/not run | #1359 blocked on approved AWS account/budget | Still not proven |
| Billing/entitlements/identity | Design only | Billing/entitlements/identity still not built; vendor direction only | No commercial code |
| Remote CI | 17 green checks, 3,857 tests | Workflows manually disabled; targeted local evidence only | Current CI unavailable |
| Replacement cost, realistic central | $3.88M | **$4.48M** | +$0.60M (+15.5%) |
| Technology asset value | $0.7M–$2.2M; central $1.3M–$1.4M | **$0.8M–$2.6M; central $1.6M–$1.7M** | Higher option value; still pre-revenue |
| Scenario B early commercial | Reference scenario | **$0.75M–$2.5M** central about $1.4M | Adds hosted SaaS to commercial mix |
| Scenario C established platform | Reference scenario | **$15M–$65M** central $30M–$45M at $5M–$12M ARR | Higher ceiling; highly speculative |
| Remaining MVSR engineering | 48.5–74.5 PM total | **roughly 35–56 PM** after credit for completed work | Less remaining, same strong conditions |

**What changed in the conclusion:** the platform is more valuable as a strategic option and costs more to reproduce. It still cannot be valued as a revenue-generating SaaS business. The central pre-revenue asset value rose only modestly because the remaining SaaS work, managed proof, commercial proof and external gaps are still large. The biggest value unlock is not more code alone; it is completing the launch gates, proving managed security/data protection, securing legal/vendor/support readiness and obtaining paying customers with retention.

## 13. Repository evidence and references

### 13.1 Current repository records

- [SaaS architecture](../design/saas-architecture.md), [commercial model](../design/saas-commercial-model.md), [implementation roadmap](../design/saas-implementation-roadmap.md), [Phase 0 decision log](../design/saas-phase0-decision-log.md), [Phase 1/Phase 2 issue map](../design/saas-phase1-phase2-issue-map.md), [security model](../design/saas-security-model.md) and [raw-store isolation decision](../design/saas-raw-store-isolation.md).
- [Phase 1 control-plane evidence](saas-phase1-control-plane-evidence-2027-01-01.md); [raw-store lifecycle evidence](raw-store-sqlserver-phase1-lifecycle-evidence-2027-01-01.md); [raw-store SQL Server evidence](raw-store-sqlserver-evidence-2027-01-01.md).
- [Managed RDS SQL Server proof status](managed-rds-sql-server-proof-status-2027-01-01.md); [hosted cost model](hosted-cost-model-2027-01-01.md); [identity and billing vendor evaluation](identity-billing-vendor-evaluation-2027-01-01.md); [Phase 0 security, legal and support review](phase0-security-legal-support-review-2027-01-01.md).
- [CronusFlow rebrand plan](../design/cronusflow-rebrand-plan.md); [CronusFlow migration guide](../cronusflow-migration.md); [pre-rename rebrand inventory](../design/cronusflow-rebrand-inventory.md).
- [External-dependency backlog](../backlog/README.md); [support policy](../support.md); [documentation index](../README.md).
- Self-hosted design and evidence records under `docs/design/` and `docs/reports/`.

### 13.2 External benchmark sources (revision 7 research, retrieved 31 December 2026)

- U.S. Bureau of Labor Statistics: Occupational Employment and Wage Statistics (May 2025); Employer Costs for Employee Compensation (September 2026); Employment Cost Index (September 2026).
- Accelerance outsource-rate reports (November 2026/2025); Levels.fyi 2025 US compensation data; Robert Half 2026 salary guidance.
- SEG public SaaS index (3Q26 EV/TTM revenue median); Aventis private SaaS revenue multiples; Acquire small-business multiples.
- Published workflow-automation market sizing; public competitor list pricing for workflow/automation products; selfh.st self-hosted survey and Cloudian data-protection survey.

These external sources are directional. They were not independently re-verified for this revision, and they do not predict CronusFlow demand, pricing or sale value.

### 13.3 Final statement

CronusFlow has a larger and more strategically useful asset than it had before the SaaS programme: a real hosted control plane, hosted raw-store schema/provider/lifecycle foundation and completed rebrand, added to a broad working local-first platform. It still has **no customers, no revenue, no validated pricing, no managed SaaS proof and no authority to offer hosted service**. The defensible current value remains the technology-asset range of **$0.8M–$2.6M (central $1.6M–$1.7M)**. The SaaS path raises the long-term ceiling only if the remaining engineering, external gates, legal/vendor/support readiness and customer proof are completed.

*End of report. Report prepared as an engineering research estimate on 1 January 2027; not a formal appraisal, fairness opinion, investment recommendation or sale-price promise.*
