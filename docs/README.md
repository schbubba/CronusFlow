# Documentation index

This page separates current guides and policies from design records and
historical material. For a task, start with the current guides; use design
records for engineering detail and treat historical summaries and valuation
snapshots as records, not current instructions.

Status: index checked against the documentation tree on 2027-01-01. See
`scripts/check_docs_links.py` for the relative-link and anchor check.

## Current guides and policies

| Document | Use |
|---|---|
| [Getting started: end-user guide](getting-started.md) | First setup, projects, running workflows, approvals, artifacts, QA and export. |
| [Administrator guide](admin-guide.md) | Organizations, onboarding and lifecycle, members, invitations, roles, agents, service identities, projects and operations. |
| [Operator guide](operator-guide.md) | Install, run, Network mode, remote runtime, providers, backups, upgrades, rollback, diagnostics, TLS, signing and hardening. |
| [Webhook operations](webhooks.md) | Outbound webhook subscriptions, signing secrets and rotation, receiver verification, delivery history, retry and exception resolution, retention and limits. |
| [Self-hosted deployment guide](deployment-guide.md) | Supported topologies, preflight checks, systemd/Windows supervision, firewall, HTTPS reverse proxy, remote runtime, backup/upgrade hooks, certificate rotation and acceptance. |
| [Security overview](security-overview.md) | Assets, actors, trust boundaries, implemented controls, residual risks, independent testing status and operator hardening checklist. |
| [Security policy and disclosure](../SECURITY.md) | Private vulnerability reporting path, supported versions, response expectations, safe-harbor intent and out-of-scope conditions. |
| [Compatibility, deprecation and release notes](compatibility.md) | Contract versions, API v1 freeze trigger, deprecation window, package migration path and changelog process. |
| [Maintainer handover](handover.md) | Ownership map, release checklist, incident escalation, external accounts, known risks and decision index. |
| [Support model](support.md) | Support channel, severity definitions, internal response targets, triage and escalation. |
| [External-dependency backlog](backlog/README.md) | Backlog items deferred for external services, credentials, devices, clean environments or legal review; not completion claims. |
| [Install, upgrade and roll back](install-and-upgrade.md) | Packaging, installation, runtime setup, MCP gateway, upgrade, rollback, signing and test limits. |
| [Network security mode](security-network-mode.md) | Local and Network access modes, first setup, pairing, users, MCP OAuth, rate limits and trust boundary. |
| [Email workflow](email-workflow.md) | Project-scoped drafts, mandatory human approval, audited sending, local SMTP/IMAP connections, optional Gmail and Microsoft Graph providers, and inbound polling/quarantine/workflow triggers. |
| [Workflow builder](workflow-builder.md) | Creating, editing, validating, testing and publishing workflow packages in the app. |
| [Workflow authoring guide](workflow-authoring.md) | Package layout, schema rules, step and model authoring, examples, validation and acceptance runs. |
| [Python inference service](inference-service.md) | Runtime configuration, providers, wire contract, API, authentication and branch workflow. |
| [Provider credentials](design/provider-credentials.md) | Managed credential vault and deprecated environment fallback. |
| [Provider acceptance requirements](provider-acceptance-requirements.md) | What a provider or media engine must pass before it counts as supported. |
| [Live provider and media acceptance](reports/live-provider-acceptance.md) | Opt-in live acceptance harness, safe operator procedure and current blocked status. |
| [Provider catalog research](provider-catalog-research.md) | Provider and adapter research notes; background reference. |
| [Integration responsibility model](integration-responsibility-model.md) | Who owns integration, provider and customer responsibilities. |
| [Provenance and IP register](provenance.md) | Asset provenance, licence decisions, open legal confirmations and maintenance steps. |
| [Supply-chain evidence and licence policy](supply-chain/README.md) | SBOM and licence inventory generation, policy and known limits. |
| [Coverage baseline and reporting](quality/coverage.md) | Coverage gates, tolerance and reporting. |
| [UI screenshots](reports/ui-screenshots.md) | Current screenshot report and baseline. |
| [UI icon system](reports/ui-icons.md) | Icon assets and brand icon report. |
| [Workflow packages](../workflows/README.md) | Package index, evaluate step and archived package notes. |
| [.NET application and CLI](../dotnet/README.md) | Host commands, API, configuration, storage and backup/restore details. |
| [UI](../ui/README.md) | Web client, organization/builder UI notes, browser E2E suite and Capacitor shell development notes. |
| [Changelog](../CHANGELOG.md) | Release notes and unreleased changes. |
| [Licence](../LICENSE), [Notice](../NOTICE), [Third-party notices](third-party-notices.md), [Contributing](../CONTRIBUTING.md) | Outbound licence, third-party notice and contribution/IP terms. |
| [OpenAPI inference contract](../openapi.json), [application API contract](../openapi.app.json) | Checked-in machine contracts. |
| [CI workflow](../.github/workflows/ci.yml) | Required and additional checks. |

## Design records

These documents contain current design detail, target designs or decision
records. Several have their own status header; check before relying on planned
behavior, because a proposal or future item in a design record is not shipped
behavior. Current operating steps live in the guides above.

- [Target architecture](design/architecture.md)
- [Brand decision](design/brand-decision.md)
- [Business operations layer](design/business-operations-layer.md)
- [Declarative agents](design/declarative-agents.md)
- [Declarative integration catalog](design/declarative-integrations.md)
- [Dated source records for milestones, approval deadlines and scheduled deliverables](design/dated-source-records.md)
- [Declarative workflow packages](design/declarative-workflows.md)
- [Deployment topologies](design/deployment-topologies.md)
- [Diagnostics](design/diagnostics.md)
- [Document and reporting services](design/document-reporting-services.md)
- [Email integration foundation](design/email-integration.md)
- [Label taxonomy](design/label-taxonomy.md)
- [MCP server](design/mcp-server.md)
- [Organization, workforce and governance architecture](design/organization-workforce-governance.md)
- [Organization-aware roles and RBAC](design/organization-rbac.md)
- [Organization hierarchy](design/organization-hierarchy.md)
- [Organization SQL Server EF provider path](design/organization-sqlserver-provider.md)
- [Organization SQL Server key widths and string bounds](design/organization-sqlserver-key-widths.md)
- [Organization SQL Server collation and case-rule audit](design/organization-sqlserver-collation-audit.md)
- [Platform webhooks](design/platform-webhooks.md)
- [Protected workflows](design/protected-workflows.md)
- [Provider specialization](design/provider-specialization.md)
- [Read-only database connectivity](design/read-only-databases.md)
- [Resource-aware scheduling](design/resource-aware-scheduling.md)
- [Review cadence](design/review-cadence.md)
- [SaaS architecture](design/saas-architecture.md) (planning record for issue #1290)
- [SaaS commercial model](design/saas-commercial-model.md)
- [SaaS domain model](design/saas-domain-model.md)
- [SaaS implementation roadmap](design/saas-implementation-roadmap.md)
- [SaaS control-plane operator runbook](saas-control-plane-runbook.md) (bootstrap, administration and `P0-ACCT-1` ownership transfer)
- [SaaS platform module lifecycle and object-storage contracts](design/saas-platform-module-lifecycle-contracts.md) (module hooks and consumer notes for #1355–#1358)
- [Phase 1 raw-store SQL Server port plan](design/saas-phase1-raw-store-sqlserver-port-plan.md) (planning record and created issue breakdown)
- [Phase 1 and Phase 2 SaaS issue map](design/saas-phase1-phase2-issue-map.md) (created GitHub issues for roadmap phases 1 and 2)
- [SaaS Phase 0 decision log](design/saas-phase0-decision-log.md) (outcomes, owners and due dates)
- [SaaS raw-store isolation decision](design/saas-raw-store-isolation.md) (draft Phase 0 decision record)
- [SaaS security model](design/saas-security-model.md)
- [Scheduled and triggered report generation](design/report-generation-triggers.md)
- [Security audit](design/security-audit.md)
- [StoryForge.Data and Entity Framework Core adoption](design/storyforge-data-ef-core.md)
- [StoryForge.Data shared database boundaries and Operations slices](design/storyforge-data-shared-databases.md)
- [Story-production scope decision](design/story-production-scope.md)
- [Unified platform calendar](design/platform-calendar.md)
- [UI component and SCSS architecture](design/ui-component-architecture.md)
- [User ownership layer](design/user-ownership-layer.md)
- [Weekly review cycle](design/weekly-review-cycle.md)
- [Workflow organization scoping](design/workflow-organization-scoping.md)

## Archived design records

The folder index is [Archived design records](design/archive/README.md).

These design records are completed gate decisions, implemented historical plans
or retired prototypes. They are kept for the record and are not current
instructions; use the current guides and active design records above.

- [Business operations Phase 0 decisions](design/archive/business-operations-phase0-decisions.md)
- [Diagnostics evaluation](design/archive/diagnostics-evaluation.md)
- [Document reporting Phase 0 decisions](design/archive/document-reporting-phase0-decisions.md)
- [Rebrand plan](design/archive/rebrand-plan.md) (historical planning; current brand is in the brand decision)
- [Vocabulary frequency](design/archive/vocabulary-frequency.md)
- [Workflow stages plan](design/archive/workflow-stages-plan.md)

## Historical milestone summaries

These are historical records of completed milestones. They are not current
operating guides; use the current guides for today's behavior.

- [M3 QA and review summary](m3-qa-and-review-summary.md)
- [M4 versions and revisions summary](m4-versions-and-revisions-summary.md)
- [M5 jobs and batches summary](m5-jobs-and-batches-summary.md)
- [M6 model and provider management summary](m6-model-and-provider-management-summary.md)
- [M7 packaging and interface summary](m7-packaging-and-interface-summary.md)
- [M8 security and runtime configuration summary](m8-security-and-runtime-configuration-summary.md)
- [M8 tools and distribution summary](m8-tools-and-distribution-summary.md)
- [M9 media production summary](m9-media-production-summary.md)

## Reports and snapshots

- [UI screenshots](reports/ui-screenshots.md) and [UI icon system](reports/ui-icons.md)
  are current UI reports.
- [Accessibility verification](reports/accessibility-verification.md) records
  automated axe/keyboard coverage, fixes and the remaining manual
  screen-reader and zoom checks.
- [Full-instance backup and recovery](reports/full-instance-backup.md) and
  [vault recovery](reports/vault-recovery.md) record encrypted backup/restore,
  schedule/retention, vault export/import/rotation and remaining limits.
- [Upgrade and rollback acceptance](reports/upgrade-rollback-acceptance.md)
  records real-package two-version install, failed-upgrade and rollback
  coverage.
- [Signing and update-check acceptance](reports/signing-acceptance.md) records
  signing hooks, verification tooling, test-key smoke results and production
  signing limits.
- [Platform calendar interoperability verification](reports/platform-calendar-interoperability-verification.md)
  records C7–C10 feed, Google connection and sync test evidence, named owners
  and the limits of live verification.
- External acceptance evidence templates (28 December 2026):
  [handover names](reports/external-acceptance-handover-2026-12-28.md),
  [clean environment](reports/external-acceptance-clean-environment-2026-12-28.md),
  [live email](reports/external-acceptance-live-email-2026-12-28.md),
  [live calendar](reports/external-acceptance-live-calendar-2026-12-28.md) and
  [live webhooks](reports/external-acceptance-live-webhooks-2026-12-28.md) are
  dated placeholders to fill during real runs; they record no acceptance yet.
- [SQL Server EF module viability proof](reports/sql-server-ef-module-viability-2026-12-31.md)
  records the #1299 local Organization module proof: 46 checks, bounded blockers
  and managed-target work still required; it is not pooled enablement evidence.
- [SQL Server RLS stress proof](reports/sql-server-rls-stress-proof-2027-01-01.md)
  records the #1325 local Organization slice stress, pool-ceiling, lock-wait
  and concurrent-initialization evidence; it is not managed RDS evidence.
- [SQL Server pooled raw-store slice proof](reports/sql-server-raw-store-pooled-proof-2027-01-01.md)
  records the #1298 local raw-store slice proof: 45 pass, 1 blocked key-width
  check, port list and no-go for pooled hosted enablement; it is not managed
  RDS evidence.
- [Backup, recovery, export and deletion validation](reports/backup-recovery-export-deletion-validation-2027-01-01.md)
  records the #1305 backup/export/deletion validation, local backup evidence
  and hosted gaps; the decision log records the approved `P0-RAW-4` baseline.
- [Identity, billing and residency evaluation](reports/identity-billing-vendor-evaluation-2027-01-01.md)
  records the #1300/#1329 vendor evaluation, WorkOS/Paddle selection direction,
  single-region customer data residency with vendor metadata/backup disclosure
  and follow-ups; no contract or account exists yet.
- [Hosted cost model](reports/hosted-cost-model-2027-01-01.md)
  records the #1303 planning assumptions, AWS list-price baseline, AI/support
  scenarios and break-even density; it is not approved pricing.
- [Phase 0 security, legal and support review](reports/phase0-security-legal-support-review-2027-01-01.md)
  records the #1302 threat-model additions T17–T22, pooled no-go criteria,
  legal/licence review scope and hosted support/SLA planning assumptions; it
  is not legal clearance or an SLA.
- [SaaS Phase 1 control-plane acceptance evidence](reports/saas-phase1-control-plane-evidence-2027-01-01.md)
- [Managed RDS SQL Server proof status](reports/managed-rds-sql-server-proof-status-2027-01-01.md)
  records the #1323 external cloud-account blocker and next steps; no managed
  RDS proof has run yet.
- [Full-platform valuation, revision 7 (31 December 2026 snapshot)](reports/storyforge-full-platform-valuation-2026-12-31.md)
  updates the December 2026 valuation with organization hierarchy/governance/templates,
  workforce and AI workforce, EF Core persistence, optional read-only PostgreSQL and
  SQL Server adapters, UI architecture, maintainability evidence, current metrics,
  fresh market and labor research and the 17-check CI workflow; it is a research
  estimate, not an appraisal or sale-price promise.
- [Sale scenario analysis (December 2026)](reports/storyforge-sale-scenarios-2026-12.md)
  consolidates current software-asset sale and established commercial-business
  scenarios; they are planning estimates, not appraisals or offers.

## Archived reports

The folder index is [Archived reports](reports/archive/README.md).

These reports record completed reviews, decisions, evidence and superseded
snapshots. They are kept for the record and are not current operating
instructions or current figures.

- [Reliability and load](reports/archive/reliability-load-2026-12.md) records measured
  single-host load, failure injection, SSE/DB contention and restart recovery.
- [Maintainability burn-down report](reports/archive/maintainability-burndown-2026-12.md)
  records the #990 snapshot resolution and remaining rolling findings.
- [Evaluation remediation report](reports/archive/evaluation-remediation-2026-12.md)
  records the 2026-12-26 baseline, documentation audit, maintainability review,
  resolved baseline cleanup and remaining gaps.
- [Workflow builder usability report](reports/archive/workflow-builder-usability-2026-12-23.md)
  records the authoring walkthrough, fixes and remaining limits.
- [Reporting foundation R7/R8](reports/archive/reporting-foundation-r7-r8.md)
- [Reporting foundation R11](reports/archive/reporting-foundation-r11.md)
  records the XLSX and DOCX renderer adapters, determinism normalization,
  golden test coverage and dependency licence evidence.
- [Reporting audit durability](reports/archive/reporting-audit-durability.md)
  records the transactional audit outbox and replay tests for the R11 follow-up.
- [PDF renderer decision](reports/archive/pdf-renderer-decision-2026-12-24.md)
  records the R9 WeasyPrint and Playwright/Chromium comparison, measured
  Windows results, Linux packaging review, licence findings and R10 limits.
- [PDF renderer verification](reports/archive/pdf-renderer-verification.md)
  records the R10 Playwright/Chromium adapter implementation, isolation and
  limits, Windows self-test evidence, bundled browser licences/checksums and
  Linux CI verification.
- [Reporting POC and acceptance evidence](reports/archive/reporting-poc-evidence.md)
  records the R13 project and Operations POC results, Section 9 acceptance
  matrix, performance measurements and backup/restore acceptance.
- [Cross-architecture design review, December 2026](reports/archive/cross-architecture-design-review-2026-12.md)
  records the independent review and decision package for the four proposed
  design records merged in PR #1173.
- [Full-platform valuation, revision 6 (28 December 2026 snapshot)](reports/archive/storyforge-full-platform-valuation-2026-12-28.md)
  is the historical report for platform webhooks, email workflow and providers,
  read-only SQLite database connectivity, dated calendar overlays, report triggers
  and the 17-check CI workflow. Revision 6 predates the organization/workforce,
  EF Core persistence and adapter merges; see revision 7 for current figures.
- [Full-platform valuation, revision 5 (26 December 2026 snapshot)](reports/archive/storyforge-full-platform-valuation-2026-12-26.md)
  is the historical report for the platform calendar module, secret hardening,
  maintainability splits and refreshed external market, transaction, pricing and
  local-first adoption research. Revision 5 predates the webhook, report-trigger,
  email and database merges; see revision 6 for its snapshot figures and revision 7
  for current figures.
- [Full-platform valuation, revision 4 (25 December 2026 snapshot)](reports/archive/storyforge-full-platform-valuation-2026-12-25.md)
  is the historical report for the reporting subsystem, current metrics,
  verification evidence and the external-dependency backlog. Revision 4 predates
  the 26 December platform calendar C1–C10 merges; see revision 5 for current
  figures and the
  [evaluation remediation report](reports/archive/evaluation-remediation-2026-12.md) for
  the reconciled baseline.
- [No-paid-dependency feature opportunities](reports/archive/no-paid-dependency-feature-opportunities-2026-12.md)
  evaluates candidate features, reuse, cost classification and the ranked
  zero-paid backlog with new issues #1124–#1135.
- [Baseline valuation, revision 1](reports/archive/storyforge-baseline-valuation-2026-12-revision-1.md),
  [revision 2](reports/archive/storyforge-baseline-valuation-2026-12-revision-2.md),
  [revision 3](reports/archive/storyforge-baseline-valuation-2026-12.md) and
  [valuation improvement roadmap](reports/archive/storyforge-valuation-improvement-roadmap-2026-12.md)
  are earlier snapshots from December 2026. Counts and findings in them can
  be superseded by later issues; they are not current guarantees or a sale-price
  promise.

## Research and closure archive

These files record closed research and unscheduled backlog topics. They are
not a task tracker; scheduled work uses GitHub issues.

- [Research and open backlog archive](research/README.md)
- [Dynamic threat intelligence](research/dynamic-threat-intelligence.md)
- [Mobile shell device verification](research/mobile-shell-device-verification.md)
- [Opt-in platform telemetry](research/opt-in-platform-telemetry.md)
- [Platform diagnostics](research/platform-diagnostics.md)
- [Rebrand research](research/rebrand.md)
- [RTX 2080 SUPER baseline](research/rtx-2080-super-baseline.md)
- [RTX 2080 SUPER nvdriver evaluation](research/rtx-2080-super-nvdriver-evaluation.md)
- [Workflow organization scoping research](research/workflow-organization-scoping.md)
