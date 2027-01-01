# UI component and SCSS architecture

Status: **Implemented and verified (2026-12-30).**
This document records the inventory and target architecture for issue #1263.
The decisions below were confirmed on 2026-12-30. The migration landed through
the linked backlog issues and reviewed pull requests. Final verification
results are recorded below. The baseline inventory and migration mapping in
this document preserve pre-migration paths as a historical record; they are not
current locations.

Baseline: `main` at commit `fd74b443`, 2026-12-30.

## Purpose and boundaries

Issue #1263 asks for feature-based ownership of UI components and a consistent
SCSS styling architecture. This architecture keeps the existing React and Vite
stack, routes, DOM behavior, accessibility rules, light/dark appearance and
responsive layouts. It does not add a redesign, a component framework, new
product behavior or a theme-selection control.

The work is split into this architecture record and seven backlog issues under
#1263:

| Backlog issue | Scope |
| --- | --- |
| [#1266](https://github.com/schbubba/CronusFlow/issues/1266) | SCSS foundation, split global styles and `PageHeader` CSS Module example. |
| [#1268](https://github.com/schbubba/CronusFlow/issues/1268) | Shared components and three shared hooks. |
| [#1273](https://github.com/schbubba/CronusFlow/issues/1273) | Settings and diagnostics components. |
| [#1274](https://github.com/schbubba/CronusFlow/issues/1274) | Approvals, artifacts and run components. |
| [#1275](https://github.com/schbubba/CronusFlow/issues/1275) | Project components. |
| [#1269](https://github.com/schbubba/CronusFlow/issues/1269) | Workflows, webhooks, email and existing page feature folders. |
| [#1276](https://github.com/schbubba/CronusFlow/issues/1276) | Final verification and contributor documentation. |

## Confirmed decisions

These structure choices were confirmed on 2026-12-30:

1. Batch execution components (`BatchCreateForm`, `BatchItemsEditor`) live in
   `components/runs/` because a batch manages runs.
2. `WorkflowInputEditor` and `WorkflowRunForm` live in
   `components/workflows/runs/`.
3. Email components, including `EmailInboundPanel`,
   `EmailInboundBindingForm` and `EmailConnectionsTab`, live in
   `components/email/`.
4. `ConnectHost`, `HostSummary` and `DeliverableList` live in
   `components/shared/`.
5. The three shared hooks move from `lib/` to `src/hooks/`.
6. `PageHeader.module.scss` is the first component-scoped CSS Module example;
   classes used by other components or E2E stay global.
7. Move the route-private contents of existing `pages/<feature>/` folders into
   `components/<feature>/`; keep page coordinator files in `pages/`.
8. Move `organizationProjects.ts` and its test to `lib/` because webhooks and
   organizations share it.
9. Production code must not import from `pages/`. Keep the existing
   `RunAgentAttribution.test.tsx` import of `RunPage` as a test-only integration
   exception.
10. Add explicit `[data-theme='light']` and `[data-theme='dark']` token selectors
    only; add no new UI control or JavaScript behavior.
11. Define shared tokens and convert existing rules to them only when computed
    values stay identical.
12. Split the implementation into the seven backlog issues listed above,
    matching migration batches 2 to 8.

## Baseline recorded on 2026-12-30

| Check | Result |
| --- | --- |
| `npm test -- --reporter=dot` in `ui/` | Pass: 99 test files, 647 tests (44.46 s) |
| `npm run build` in `ui/` | Pass: TypeScript and Vite build; 379 modules; CSS 43.27 kB; JS 1,267.93 kB; existing large-chunk warning |
| `npm run build:shell` in `ui/` | Pass: 92 modules; connect shell built |
| `npm run typecheck:e2e` in `ui/` | Pass |
| Full browser E2E (`npm run test:e2e`) | Not rerun for this architecture-only record. It needs a built host and the Playwright harness. Existing evidence is in [UI screenshots](../reports/ui-screenshots.md) and [accessibility verification](../reports/accessibility-verification.md); CI runs `Browser E2E`. |

No new screenshots were captured because this change has no UI diff. The
existing light/dark and desktop/tablet/mobile baseline is in
[UI screenshots](../reports/ui-screenshots.md), with icon views in
[UI icon system](../reports/ui-icons.md).

## Baseline inventory (before #1266)

### File counts and layout

| Area | Files | Notes |
| --- | --- | --- |
| `ui/src/components/` | 160 total: 134 non-test, 26 test | 102 files are flat at the top level (85 non-test, 17 test). Existing folders: `reporting` (22), `step-editor` (17), `diagnostic-occurrences` (10), `webhooks` (9). |
| `ui/src/pages/` | 200 total: 146 non-test, 54 test | 90 files sit at the top level (51 non-test). Feature folders: `organizations` (42), `calendar` (29), `workflow-builder` (22), `operations` (13), `workforce` (3), `email` (1). |
| `ui/src/lib/` | 47 non-test files plus tests | Formatting, API-adjacent helpers, host/native helpers, permission/context providers and shared hooks. |
| `ui/src/api/` | 41 non-test files plus tests | Domain API modules, generated OpenAPI types and HTTP/session helpers. |
| Styling | 1 global stylesheet (removed by #1266) | 3,423 lines, 544 rule or at-rule blocks, 17 custom properties in `:root`, 16 overrides in the dark media block, 14 hard-coded color declarations outside the token blocks. No CSS Modules, no Sass and no `style={{...}}` inline style usage. |

### Baseline styling conventions

- `ui/src/main.tsx` and `ui/src/connect.tsx` both imported the pre-#1266 global
  stylesheet.
- The pre-#1266 global stylesheet owned all global classes, light/dark custom
  properties, responsive media queries, coarse-pointer targets,
  reduced-motion overrides and feature-specific selectors for every page.
- Light and dark colors use CSS custom properties under `:root` and
  `@media (prefers-color-scheme: dark)`. `ui/src/styles.test.ts` read the file
  directly and checked contrast tokens plus exact regex patterns for focus,
  reduced motion, table scrolling and coarse-pointer targets.
- Spacing, typography sizes, borders, shadows and breakpoints are mostly
  literal values in the stylesheet. Several hard-coded colors remain in the
  shared dark brand tile, warning borders, overlay/shadow colors and diff
  addition/removal backgrounds.
- Global class names are part of the current DOM contract in places:
  `BrandMark.test.tsx` asserts `brand-mark-tile*` classes, and E2E selectors
  use classes such as `.pairing`, `.approval-select`, `.report-builder-section`,
  `.one-time-token` and `.builder-draft-list`.
- `vite.config.ts` sets `test.css: false`, so unit tests do not load styles.
  Missing or reordered styles must be checked by the production build and
  browser tests, not by unit tests alone.

### Current import and dependency conventions

- Imports are relative. `ui/tsconfig.json` has no path aliases.
- There are no dynamic component imports or test mocks of component paths. The
  only dynamic imports are the native barcode scanner in `lib/native.ts` and
  `../../vite.config` in `lib/devHost.test.ts`.
- One cross-feature production boundary violation exists today:
  `components/webhooks/InboundEndpointsPanel.tsx` and
  `components/webhooks/SubscriptionsPanel.tsx` import
  `pages/organizations/organizationProjects.ts`. That helper is also used by
  organization pages and tests, so it belongs in `lib/`. The only other
  `components -> pages` import is a test-only integration import:
  `components/RunAgentAttribution.test.tsx` renders `pages/RunPage`.
- Component tests live next to their component in most cases. Page tests
  sometimes import a component directly (`ProjectExportPanel`,
  `DefinitionBindings`, `Feedback` types), so moves must update both source
  imports and test imports.
- Existing page feature folders co-locate route-private components, hooks and
  models for calendar, operations, organizations, workflow builder and
  workforce. Their contents move to `components/<feature>/` during migration;
  page coordinator files stay in `pages/`.

### Evaluation of existing component folders

| Folder | Files | Decision | Reason |
| --- | --- | --- | --- |
| `components/reporting` | 22 | Retain as `components/reporting/` | Cohesive reporting feature; used by `/reporting` and the project Reports section. `ReportingPage` and `ProjectPage` import its components; no reporting component imports a page module. |
| `components/webhooks` | 9 | Retain as `components/webhooks/` | Cohesive webhook feature. Move its organization-project lookup dependency to `lib/` in the same batch. |
| `components/step-editor` | 17 | Move to `components/workflows/builder/step-editor/` | It is the workflow builder step editor, with builder helpers and fixtures. Keep the subfolder intact rather than flattening 17 related files. |
| `components/diagnostic-occurrences` | 10 | Move to `components/diagnostics/occurrences/` | It is the diagnostics occurrences subfeature. Move `DiagnosticOccurrencesPanel` to `components/diagnostics/` so the panel and its detail/list pieces live together. |

### Existing page feature folders

| Source folder | Target | Notes |
| --- | --- | --- |
| `pages/calendar/` | `components/calendar/` | Move 29 view, hook, model and test files. Keep `pages/CalendarPage.tsx` as the route coordinator. |
| `pages/email/` | `components/email/` | Move `EmailConnectionsTab.tsx` here; flat email inbound components and tests come from `components/` as listed above. Keep `pages/EmailPage.tsx`. |
| `pages/operations/` | `components/operations/` | Move 13 section, form, hook, helper and test files. Keep page coordinator files in `pages/`. |
| `pages/organizations/` | `components/organizations/` | Move 42 files except `organizationProjects.ts` and its test, which go to `lib/`. Keep `pages/OrganizationsPage.tsx`. |
| `pages/workflow-builder/` | `components/workflows/builder/` | Move 22 builder views, controllers, hooks, models and tests with the existing builder components and `step-editor/`. Keep `pages/WorkflowBuilderPage.tsx`. |
| `pages/workforce/` | `components/workforce/` | Move `shared.tsx`, `testFixtures.ts` and `testMockApi.ts`. Keep workforce route pages in `pages/`. |

## Target structure

```text
ui/src/
  components/
    shared/
    approvals/
    artifacts/
    projects/
    runs/
    workflows/
      builder/
        step-editor/
      packages/
      runs/
    settings/
      connections/
      providers/
      host/
      security/
      user/
    diagnostics/
      occurrences/
    reporting/
    webhooks/
    email/
    calendar/
    operations/
    organizations/
    workforce/
  hooks/
  lib/
  pages/
  styles/
    abstracts/
    base/
    themes/
    components/
    utilities/
    main.scss
  test/
```

`pages/` keeps route coordinator entry files only. Feature views, hooks and
models live in their component domain. Do not create empty folders. Create
`hooks/` only with the three shared hooks moved from `lib/`: `useAsyncLoad`,
`useHostStatus` and `useProviderActions`. Domain hooks move with their feature
inside `components/<feature>/`. `lib/` keeps framework-agnostic helpers,
API-adjacent helpers, contexts and the moved `organizationProjects.ts`.

### Ownership rules

1. **`components/shared/`** holds genuinely reusable UI used by multiple
   unrelated feature domains or by the app shell. It must not import a feature
   component or a page module.
2. **`components/<domain>/`** holds feature UI. Cross-domain imports must go
   through shared components, `lib/` helpers or a parent domain, not into
   `pages/`.
3. **`pages/`** holds route coordinator entry files. Existing
   `pages/<feature>/` contents move into `components/<feature>/`; route-private
   views, hooks and models live with their owning feature component.
4. **Tests and feature helpers/models** move with their owner. Test names stay
   unchanged unless a rename is needed to match the moved file. Fixtures stay
   with the feature tests that use them.
5. **Imports remain relative** for this migration. No new path alias is added;
   every moved file and its importers are updated in the same batch. TypeScript
   and Vitest catch missed imports.
6. **Feature placement follows the confirmed decisions:** batches live with
   `components/runs/`; workflow inputs and run forms live under
   `components/workflows/runs/`; email lives under `components/email/`; and
   auth helpers plus `DeliverableList` live in `components/shared/`.
7. **Production code must not import from `pages/`.** Tests may import a page
   for integration coverage; keep the existing `RunAgentAttribution.test.tsx`
   import of `RunPage` as an explicit test-only integration exception.

### Mapping of all flat component modules

Every flat top-level file has one destination:

| Destination | Current modules |
| --- | --- |
| `components/shared/` | `BrandMark.tsx`, `ConfirmDialog.tsx`, `ConnectHost.tsx`, `DeliverableList.tsx`, `ErrorBoundary.tsx`, `Feedback.tsx`, `HostSummary.tsx`, `Layout.tsx`, `PageHeader.tsx`, `SectionNav.tsx`, `StatusBadge.tsx` |
| `components/approvals/` | `ApprovalOutcome.tsx`, `ApprovalQueueCard.tsx`, `ApprovalReviewPanel.tsx`, `ApprovalWorkspace.tsx` |
| `components/artifacts/` | `ArtifactDecisionPanel.tsx`, `ArtifactDetail.tsx`, `ArtifactDetailPane.tsx`, `ArtifactDiff.tsx`, `ArtifactFamilyList.tsx`, `ArtifactFilters.tsx`, `ArtifactPreview.tsx`, `ArtifactRatingPanel.tsx`, `ArtifactReviewPanel.tsx`, `ArtifactRevisionPanel.tsx` |
| `components/projects/` | `GrantCard.tsx`, `GrantForm.tsx`, `ProjectActions.tsx`, `ProjectApprovalsSection.tsx`, `ProjectArtifactsSection.tsx`, `ProjectConnectionsPanel.tsx`, `ProjectDeliverableTargetControl.tsx`, `ProjectDeliverables.tsx`, `ProjectEditForm.tsx`, `ProjectExportPanel.tsx`, `ProjectMilestonesSection.tsx`, `ProjectOverviewSection.tsx`, `ProjectQaPanel.tsx`, `ProjectRunsSection.tsx`, `ProjectUploads.tsx`, `QaBlockerList.tsx`, `projectDeliverablesModel.ts` |
| `components/runs/` | `BatchCreateForm.tsx`, `BatchItemsEditor.tsx`, `RunAgentAttribution.tsx`, `RunApprovalCard.tsx`, `RunDecisionsCard.tsx`, `RunDeliverables.tsx`, `RunEventsCard.tsx`, `RunFilters.tsx`, `RunHistory.tsx`, `RunRecoveryCard.tsx`, `RunSummaryCard.tsx`, `RunsTable.tsx` |
| `components/workflows/builder/` | `WorkflowBuilderControls.tsx`, `WorkflowBuilderModelEditor.tsx`, `WorkflowBuilderStepEditor.tsx`, `WorkflowModelEditorField.tsx`, `workflowModelEditorUtils.ts`; move `step-editor/` to `step-editor/` here; move `pages/workflow-builder/` contents here |
| `components/workflows/packages/` | `PackageDiagnostics.tsx`, `WorkflowPackageList.tsx`, `WorkflowPackageReference.tsx`, `WorkflowPackageScopeLabel.tsx`, `WorkflowPackageTags.tsx` |
| `components/workflows/runs/` | `WorkflowInputEditor.tsx`, `WorkflowRunForm.tsx` |
| `components/settings/connections/` | `ConnectionCard.tsx`, `ConnectionCredentialForm.tsx`, `ConnectionsPanel.tsx`, `CreateConnectionForm.tsx` |
| `components/settings/providers/` | `ProviderCard.tsx`, `ProviderSettingsPanel.tsx` |
| `components/settings/host/` | `FullInstanceBackupsPanel.tsx`, `HostBackupsPanel.tsx`, `HostDiagnosticsPanel.tsx`, `HostSettingsPanel.tsx`, `HostTlsPanel.tsx`, `SettingsHostCard.tsx` |
| `components/settings/security/` | `ApiTokensPanel.tsx`, `DeviceAccessPanel.tsx`, `PasswordChange.tsx` |
| `components/settings/user/` | `UserPreferencesPanel.tsx` |
| `components/diagnostics/` | `DiagnosticOccurrencesPanel.tsx`; move `diagnostic-occurrences/` to `occurrences/` here |
| `components/email/` | `EmailInboundBindingForm.tsx`, `EmailInboundPanel.tsx`; move `pages/email/EmailConnectionsTab.tsx` here |

`components/reporting/` and `components/webhooks/` remain in place, with import
updates and the helper move below.

Component tests move with their owner:

- Shared: `BrandMark.test.tsx`, `ConfirmDialog.test.tsx`,
  `ErrorBoundary.test.tsx`, `Feedback.test.tsx`, `Layout.test.tsx`,
  `SectionNav.test.tsx`.
- Artifacts: `ArtifactPreview.test.tsx`, `ArtifactReviewPanel.test.tsx`.
- Projects: `ProjectConnectionsPanel.test.tsx`, `ProjectDatedRecords.test.tsx`.
- Runs: `RunAgentAttribution.test.tsx`.
- Connections: `ConnectionsPanel.test.tsx`.
- Providers: `ProviderSettingsPanel.test.tsx`.
- User: `UserPreferencesPanel.test.tsx`.
- Diagnostics: `DiagnosticOccurrencesPanel.test.tsx`.
- Email: `EmailInboundPanel.test.tsx` (to `components/email/`).
- Workflow builder: `WorkflowBuilderStepEditor.test.tsx` (to
  `components/workflows/builder/`).

Move `pages/organizations/organizationProjects.ts` and its test to
`lib/organizationProjects.ts` and `lib/organizationProjects.test.ts`. Update the
two webhook components and the organization components that import it. This
removes the only current production `components -> pages` import.

## SCSS architecture

### Dependency and entry point

- Add `sass-embedded` as a locked dev dependency in `ui/package.json` and
  `ui/package-lock.json`. Vite 8 processes `.scss` through its Sass integration
  without a custom preprocessor configuration. Verify the install with Node 24
  and the existing Vite build before relying on it.
- Replace the pre-#1266 global stylesheet with `ui/src/styles/main.scss` as the
  single global entry imported by `main.tsx` and `connect.tsx`.
- Keep one compiled global stylesheet. Do not add a legacy `@import` chain.
  Use `@use` and `@forward` only.

### Styles tree

```text
ui/src/styles/
  abstracts/
    _breakpoints.scss   # Sass map/variables: 600, 700, 800, 900, 950, 1100 px
    _mixins.scss        # shared responsive/focus helpers that are actually used
  base/
    _reset.scss         # box sizing, html/body/root, media defaults
    _typography.scss    # headings, links, paragraphs, pre, code
    _accessibility.scss # focus-visible ring, reduced motion, sr-only
  themes/
    _tokens.scss        # semantic CSS custom properties for light/default theme
    _dark.scss          # dark overrides for system preference and explicit theme
  utilities/
    _layout.scss        # shell and layout utilities
    _responsive.scss    # coarse-pointer target and breakpoint-specific rules
  components/
    _shared.scss        # remaining global shared classes used by multiple features (for example breadcrumb, muted, actions, badges, dialogs, brand)
    _approvals.scss
    _artifacts.scss
    _projects.scss
    _runs.scss
    _workflows.scss
    _settings.scss
    _diagnostics.scss
    _reporting.scss
    _webhooks.scss
    _calendar.scss
    _operations.scss
    _organizations.scss
    _email.scss
  main.scss
```

`main.scss` loads partials with `@use` in a fixed order that preserves current
cascade behavior: abstracts, theme tokens, base/reset/typography, accessibility,
utilities, then component partials in the same relative order as the current
stylesheet, with `utilities/_responsive.scss` loaded after component rules so
coarse-pointer and narrow-screen overrides still win. Split rules by ownership,
not by arbitrary line count. Keep the
existing feature blocks (for example workflow builder and platform calendar)
together with their overrides so a media query does not move ahead of the
rules it overrides.

### Design tokens and themes

- **Colors:** keep the existing semantic names (`--bg`, `--panel`, `--text`,
  `--muted`, `--line`, `--accent`, `--accent-text`, `--focus`, `--control-line`,
  `--neutral`, `--neutral-border`, `--waiting-bg`, `--waiting-text`,
  `--waiting-border`, `--danger`, `--warning`) so current markup and the
  contrast contract remain stable.
- **Runtime theme switching:** keep system default via
  `@media (prefers-color-scheme: dark)` and add explicit
  `:root[data-theme='dark']` / `:root[data-theme='light']` token blocks in the
  theme partial, excluding the media dark block when light is forced. No UI
  control or JavaScript behavior change is added by this migration; existing
  `theme` preference metadata stays as it is.
- **Spacing, typography, borders and shadows:** define shared tokens for common
  values in `_tokens.scss` (spacing scale, font stack and text sizes, border
  width/radius, overlay shadow, control minimum size) and migrate existing rules
  to them without changing computed values. Keep the brand tile gradients and
  hard-coded brand colors local and documented as intentionally fixed dark-tile
  assets rather than theme colors.
- **Breakpoints:** Sass variables/map in `_breakpoints.scss` mirror the
  existing values (600, 700, 800, 900, 950, 1100 px). Migrating a media query
  must keep its exact breakpoint value and selector order.
- **Accessibility rules:** keep the 3 px focus-visible outline, 2 px offset,
  `prefers-reduced-motion` reset, scrollable table regions and 44 px coarse
  pointer targets as explicit base/utility rules and tests.
- **Contrast test:** update `styles.test.ts` to read the SCSS token sources (or
  compiled CSS) with the same light/dark contrast assertions and accessibility
  pattern checks. Do not weaken the assertions to make the move pass.

### Mixins, functions and modules

- Use a small `_mixins.scss` only for repeated patterns that exist after the
  split, such as focus-ring or coarse-pointer target grouping. Do not create a
  generic utility library or mixin wrappers that change generated CSS.
- Component-scoped styles use `*.module.scss` and local class names. Use them
  for new component-private styles and migrate existing components only when
  their classes are not part of global or E2E contracts.
- Keep global SCSS for the shell, shared layout, design primitives and current
  global DOM contracts (`brand-mark-tile*`, `pairing`, `approval-select`,
  `report-builder-section`, `one-time-token`, `builder-draft-list`) until a
  deliberate test/DOM update says otherwise.
- First representative module: `PageHeader.module.scss` beside `PageHeader.tsx`.
  It owns local `.pageHeader`, `.pageHeading` and `.pageActions` classes while
  `.breadcrumb`, `.muted` and `.actions` remain global shared classes used by
  other components. This proves CSS Modules work in the Vite, Vitest and shell
  builds without changing page header markup semantics or tests.

## Migration plan

Each backlog issue is implemented as a separate commit and pull request against
`main`. After each issue, run the focused tests for the moved area, the UI unit
suite, UI build, Sass shell build and E2E typecheck. Keep route behavior, DOM
roles and accessible names unchanged. Batch-specific tests are listed below;
the final verification section defines the completion gate.

| Batch | Backlog issue | Scope | Focused tests |
| --- | --- | --- | --- |
| 1. Architecture record (PR #1265) | #1263 | Inventory, confirmed decisions and backlog links | Documentation link check only |
| 2. SCSS foundation | #1266 | Add `sass-embedded`, create `src/styles/` partials and tokens/themes, replace the old global stylesheet, add `PageHeader.module.scss` example, update `styles.test.ts`, update `ui/AGENTS.md` styling notes | Styles test and shared component tests; browser visual spot check |
| 3. Shared + hooks | #1268 | Move shared components and tests to `components/shared/`; move `useAsyncLoad`, `useHostStatus`, `useProviderActions` to `hooks/`; update every import | Shared component and hook tests |
| 4. Settings + diagnostics | #1273 | Move connections, providers, host, security, user and diagnostics components/tests; move occurrences folder; remove any unused old path | Settings, host and diagnostics tests |
| 5. Approvals + artifacts + runs | #1274 | Move approvals, artifacts, runs and batch components/tests; update page and component imports | Approval, artifact, run and batch tests |
| 6. Projects | #1275 | Move project components, grants, QA blocker and model; update `ProjectPage` and reporting/project tests | Project, export and reporting tests |
| 7. Workflows + webhooks + email + page-feature moves | #1269 | Move workflow builder/packages/runs components, `step-editor` and `pages/workflow-builder/` contents; move `WorkflowInputEditor` with run forms; move webhook helper to `lib/`; move email components to `components/email/`; move `pages/calendar/`, `pages/operations/`, `pages/organizations/` and `pages/workforce/` contents to their component domains; keep route coordinators in `pages/` | Workflow builder, catalog, email, webhook, calendar, operations, organization and workforce tests |
| 8. Final verification and docs | #1276 | Update `ui/README.md`, `ui/AGENTS.md`, relevant design links; remove stale references; run full browser E2E and visual checks against the baseline | Full completion verification below |

No batch moves unrelated files or mixes a visual redesign with a path change.
If a batch reveals a boundary that needs a new folder, stop and update this
document before adding it.

## Migration risks and mitigations

| Risk | Mitigation |
| --- | --- |
| Splitting one stylesheet changes cascade order | Keep partial load order equal to current stylesheet order; keep feature overrides with their feature; compare built CSS and representative screenshots after foundation. |
| `styles.test.ts` reads the old global stylesheet with regexes | Update it in the same foundation batch to read the new sources while preserving every contrast and accessibility assertion. |
| Unit tests do not load CSS (`test.css: false`) | Rely on production build, shell build, Playwright/axe and visual checks; do not treat unit tests as CSS verification. |
| Relative imports break after deep moves | Move one feature group per batch, update all source and test imports, run typecheck and tests; no path alias migration mixed in. |
| CSS Modules rename classes used by tests/E2E | Keep contracted global classes global; introduce modules only for private classes, starting with `PageHeader`. |
| Cross-feature leaks and circular ownership | Move `organizationProjects` to `lib/`; check moved imports stay inside allowed boundaries; shared components cannot import feature modules. |
| Moving page feature folders breaks many relative imports and route references | Move one feature folder per commit, keep route coordinator files in `pages/`, update source and tests together, and run typecheck and focused tests after each move. |
| `sass-embedded` or Vite compatibility | Install and lock it early, verify both app and shell builds on Node 24 before moving components. |
| Existing large JS chunk warning and unrelated flaky tests | Record as baseline; do not treat them as caused by this reorganization; do not mix performance or unrelated test fixes into this issue. |
| Explicit theme tokens could alter appearance if wrong selector wins | Keep system dark media behavior exact, add explicit `data-theme` selectors with clear precedence, and verify light/dark screenshots. |

## Verification for completion

After all seven backlog issues are complete, verify:

- `npm ci`, `npm test`, `npm run build`, `npm run build:shell` and
  `npm run typecheck:e2e` in `ui/`.
- `npm run test:e2e` against the built host and Playwright harness, including
  `e2e/accessibility.spec.ts` and existing role/name journeys.
- Light and dark screenshots at 1280x900, 768x1024 and 390x844 for
  representative routes, compared with the existing
  [UI screenshots](../reports/ui-screenshots.md) baseline and updated only for
  justified differences (none expected).
- Search for stale references to the old global stylesheet, old component paths, empty
  `pages/<feature>/` folders and production imports from `components/` into
  `pages/`; confirm none remain.
- Contributor documentation (`ui/README.md` and `ui/AGENTS.md`) explains where
  new components, tests, helpers, hooks and styles live, global versus module
  style rules, tokens/themes and the verification commands.

## Final verification record (2026-12-30)

Final verification ran on the tree after the #1269 merge, including the final
cleanup of remaining route-private Operations views and helpers from `pages/`
to `components/operations/`:

- Route cleanup: `OperationDetailCommitment.tsx`, `OperationDetailRecords.tsx`,
  `OperationsTodayClientsSection.tsx`, `OperationsTodayOperationsSection.tsx`,
  `OperationsTodaySections.tsx`, `ReportRuleAuthoringSection.tsx`, the five
  `RulesFailures*Section.tsx` files, `rulesFailuresDisplay.ts` and their unit
  tests moved to `components/operations/`. `pages/` now contains route
  coordinator pages and their page tests only, and all imports are updated.
- `npm test` in `ui/`: 99 test files, 648 tests passed.
- `npm run build` in `ui/`: TypeScript and Vite build passed; output CSS
  48.37 kB, JS 1,268.04 kB with the existing large-chunk warning.
- `npm run build:shell` in `ui/`: connect-only shell build passed.
- `npm run typecheck:e2e` in `ui/`: passed.
- `npm run test:e2e` in `ui/`: 25 Playwright tests passed, including the 12
  accessibility tests in `e2e/accessibility.spec.ts` and
  `e2e/accessibility-controls.spec.ts` (WCAG 2.2 AA axe scans in light and dark
  themes, keyboard and focus checks, reduced motion, 200% zoom checks and
  horizontal overflow checks at 320, 360, 768 and 1280 px).
- Active stale-path search: no stale references to old flat component paths,
  old `pages/<feature>/` folders or the old global stylesheet remain; only the
  historical baseline/mapping in this document and archived reports keep old
  paths. No production `components -> pages` import remains. The test-only
  page imports are `RunAgentAttribution.test.tsx -> RunPage` and
  `OrganizationsAgents.test.tsx -> OrganizationsPage`.
- Visual comparison: 72 screenshots covered 12 representative routes at
  1280x900, 768x1024 and 390x844 in light and dark themes. Every route had one
  `h1`, no horizontal overflow, and the light/dark body tokens matched. The
  comparison with the [UI screenshots](../reports/ui-screenshots.md) baseline
  found no migration-caused layout or theme regression. Justified differences
  come from features added after the baseline date (in particular the later
  navigation sections and the standalone operations decisions section on
  Approvals), the `BrandMark` header icon, feature copy/scope changes and
  minimal E2E fixture data instead of the seeded demo data. Details are in the
  final addendum of the screenshot report.
- Contributor documentation: [ui/README.md](../../ui/README.md) and
  [ui/AGENTS.md](../../ui/AGENTS.md) describe directory ownership, component,
  test and helper placement, global versus CSS Module rules, tokens/themes and
  the verification commands.
