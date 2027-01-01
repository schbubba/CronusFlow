# CronusFlow rebrand plan

Status: active discovery and migration plan for issue #1387, written on
2027-01-01 against `main` commit `be8a9d13`. This plan supersedes the
retain-StoryForge product-name decision from #988. StoryForge remains the
shipped product name until the focused implementation issues land and are
verified. The old decision stays in [brand-decision.md](brand-decision.md) as
history and as the existing compatibility baseline.

The complete occurrence snapshot and classification are in the
[CronusFlow rebrand reference inventory](cronusflow-rebrand-inventory.md).
Reproduce it with [scripts/rebrand_inventory.py](../../scripts/rebrand_inventory.py).

## 1. Goal and constraints

Establish **CronusFlow** as the canonical product and platform name across
active user-facing surfaces, source/build identities, release and deployment
assets, maintained documentation and automation. Keep existing installations,
integrations, data and scripts working where practical.

The migration follows these constraints from #1387:

- No blind global replacement. Classify and review references first.
- Keep database tables, persisted identifiers, schema IDs, public wire headers,
  token scopes and other compatibility contracts unless a migration requires a
  change.
- Preserve historical records, archived workflows and dated reports when
  StoryForge is historically correct.
- Split implementation into focused issues and pull requests. This plan does not
  land one enormous rename.
- Do not claim external account, legal, signing or clean-environment work is
  complete without the required evidence.

## 2. Naming and compatibility decisions

**Decision status:** CronusFlow is the owner-directed product name in #1387.
The compatibility and scope decisions below are the proposed migration baseline
for owner review. Merging this discovery pull request approves them before the
implementation issues rename active code; owner-only inputs remain listed in
section 7.

| ID | Decision |
|---|---|
| D1 | **Canonical name:** `CronusFlow` in product, UI, documentation and prose; `cronusflow` for new lowercase machine names where safe; `CRONUSFLOW` for new environment variables and `.NET` config sections. StoryForge stays only in historical records, compatibility identifiers and the transition notes listed below. |
| D2 | **Supersession:** issue #1387 supersedes the 2026-12-23 retain-StoryForge decision in [brand-decision.md](brand-decision.md). The old record remains as history; the existing legacy compatibility allowlist stays valid and is extended by #1391. |
| D3 | **Code/build naming:** rename `StoryForge.*` .NET projects, namespaces, assemblies, folders, executable and test project to `CronusFlow.*`, with `CronusFlow.App` as the host executable and `CronusFlow.sln` as the solution. Keep the generic `InferencePlatform.Client`, `InferencePlatform.Contracts` and `InferencePlatform.Client.Generated` protocol/SDK projects unchanged unless separately approved; they contain no StoryForge brand. Keep `/api` route paths unchanged. |
| D4 | **Config/env aliases:** add `CRONUSFLOW_*` and `CronusFlow:*` names while continuing to accept `STORYFORGE_*` and `StoryForge:*`. New names take precedence when both are set. Existing generated configs and old keys stay valid for rollback. Test-only `STORYFORGE_TEST_*` names are renamed with tests/CI, not aliased. |
| D5 | **Wire and persisted contracts:** keep all identifiers listed in [the inventory](cronusflow-rebrand-inventory.md#retained-compatibility-identifiers) unchanged. This includes schema IDs, headers, problem/schema URIs, MCP `storyforge://` resources, application-managed SQL schema/roles/functions, fake media model IDs (`storyforge-fake-*-v1`, persisted in media provenance), backup and vault formats, audit/trusted-scope identities, capability audience, storage keys and native app/package IDs. `storyforge_reader` in the admin guide is only an example name for an operator-created read-only database role, not an application schema object; update that example in #1394 while leaving any existing external roles untouched. |
| D6 | **`/api/info` transition:** the host keeps the existing `product: "StoryForge"` wire value during the compatibility window. Updated UI accepts both `StoryForge` and `CronusFlow`; any new display field is additive. A value change needs a separate coordinated API decision or version. |
| D7 | **UI/mobile:** visible titles, labels, messages, UI/native package metadata, asset paths and screenshots change to CronusFlow. Keep `dev.storivara.os`, Android package `dev.storivara.capacitornative`, `storivara.*` storage keys, `storyforge_native`, `storyforge.pinnedOrigin`, `storyforge.pinnedFingerprint` and `storyforge.calendar.overlaySources`. A replacement CronusFlow visual mark needs owner approval; the existing StoryForge emblem/hammer files are old-brand assets. |
| D8 | **Runtime catalog paths:** new defaults use CronusFlow (`%APPDATA%/CronusFlow/integrations` on Windows and `~/.config/cronusflow/integrations` elsewhere) while reading the legacy StoryForge paths as fallback. No user file is moved or deleted automatically. |
| D9 | **Install/data roots and upgrade:** keep existing `storivaraos`/`StorivaraOS` install and data roots, database files, workflow preservation and rollback behavior. New package/archive/executable/service names use CronusFlow. Existing installations must upgrade and roll back with data intact; old config names remain accepted. |
| D10 | **Release/distribution:** use `cronusflow-<version>-<runtime>` archives, `CronusFlow.App`, `cronusflow-host` and `cronusflow-runtime` service units and `/opt/cronusflow` examples. No container files exist in this repository at the snapshot; any external image registry rename is an owner action. |
| D11 | **Repository identity:** coordinate the owner-controlled GitHub rename from `schbubba/StoryForge` to the target slug `schbubba/CronusFlow` (same owner account; confirm availability at execution). Verify redirects for old URLs, update links/remotes/security advisories and record external account or registration updates. Do not delete GitHub records. |
| D12 | **Historical records:** keep `archive/`, dated evidence reports, past `CHANGELOG.md` entries, superseded decision records and existing legacy compatibility history unchanged. Current maintained reports and acceptance templates update with active docs (#1394). New release notes document the migration and any breaking changes. |

## 3. Inventory result

The discovery snapshot covers **9,308 occurrences in 1,545 tracked text files**
and **1,195 tracked paths** at `be8a9d13`. The full category, subsystem,
compatibility-identifier, path and hotspot details are in
[the inventory](cronusflow-rebrand-inventory.md). The important split is:

- **245** historical/legal occurrences stay unchanged.
- **964** retained-contract occurrences stay unchanged.
- **543** env/config occurrences gain CronusFlow aliases.
- **7,556** occurrences are rename work across .NET build/code, UI/mobile,
  Python runtime, workflows/integrations, release/deployment and active docs.
- **0** occurrences are unclassified.

The scanner and per-file JSON output are the source for checking completion in
each focused issue. Do not treat a simple repository-wide text replace as the
migration.

## 4. Focused implementation issues

The discovery work is complete in this issue's first pull request. The
remaining implementation is split into these linked issues; **#1387 stays open
as the tracking epic** until all slices and final verification are complete.

| Issue | Phase / subsystem | Scope | Dependencies and notes |
|---|---|---|---|
| [#1389](https://github.com/schbubba/CronusFlow/issues/1389) | .NET source and build | Rename projects, namespaces, assemblies, folders, host executable, solution, tests, generated output and references. | Coordinates with #1391 aliases and #1393 packaging; keeps retained contracts. |
| [#1391](https://github.com/schbubba/CronusFlow/issues/1391) | Compatibility and aliases | Add env/config aliases, `/api/info` transition, legacy allowlist/tests and compatibility docs. | Should land early; coordinates with #1389/#1392. |
| [#1392](https://github.com/schbubba/CronusFlow/issues/1392) | Python runtime, MCP and integrations | Rename active runtime/MCP text, diagnostics, tests and fixtures; add CronusFlow integration override defaults with legacy fallback. | Coordinates with #1391 aliases and #1393 test variables. |
| [#1393](https://github.com/schbubba/CronusFlow/issues/1393) | Release, packaging, deployment and CI | Rename archives, installers, service/deployment examples, CI paths and test-only values; verify upgrade and rollback preservation. | Depends on #1389 executable name and #1391 aliases; coordinates with #1388. |
| [#1390](https://github.com/schbubba/CronusFlow/issues/1390) | UI, mobile and visual assets | Rename visible UI/mobile branding, packages, assets, tests and screenshots; accept both `/api/info` names; keep native/storage IDs. | Blocked on owner approval of the replacement visual mark for final assets. |
| [#1394](https://github.com/schbubba/CronusFlow/issues/1394) | Active documentation and examples | Update guides, design records, links, workflow/integration content, release notes and upgrade/rollback docs; add migration changelog entry. | Coordinates with all rename issues; legal wording in LICENSE/NOTICE needs owner/legal confirmation. |
| [#1388](https://github.com/schbubba/CronusFlow/issues/1388) | Repository identity and external accounts | Coordinate the GitHub repository rename, metadata, links, redirect verification and external registrations. | Owner account/external action; coordinate cutover after code/docs/release slices. |
| #1387 | Tracking, final verification and closeout | Run the final search gate, full local CI-equivalent checks, package/upgrade verification, release-note review and acceptance checklist. | Remains open until every follow-up is merged and verified or an external blocker is recorded. |

Suggested order: #1391, #1389, #1392, #1393, #1390 (after mark approval), #1394,
#1388, then final #1387 verification. Issues can overlap when their changed
files do not conflict, but the final diff must keep the contract rules in this
plan.

## 5. Upgrade, migration and rollback

### Existing installations and data

- Install roots remain `storivaraos` (Linux) and `StorivaraOS` (Windows). Do not
  move, rename or rewrite databases, project data, workflows, credentials,
  certificates, pins or backups during the rebrand.
- New CronusFlow packages and executables replace the application binaries and
  UI, but upgrade/rollback uses the same current-installation structure and
  preserves the previous version for rollback. Existing config names remain
  accepted.
- Backup formats (`storyforge-host-backup`, `storyforge-project`) and vault
  formats remain readable. Rollback to a StoryForge build keeps working with the
  same data and config; new aliases are additive.

### Configuration

- Document the `STORYFORGE*` → `CRONUSFLOW*` and `StoryForge:*` → `CronusFlow:*`
  mapping and precedence (new value wins). Keep old keys during the deprecation
  window and describe rollback consequences.
- Keep old generated configuration names or dual-write until rollback support
  can read the new names; do not silently drop old settings.
- Integration catalog overrides use the new default paths with legacy path
  fallback; files stay in place.

### Clients, APIs and integrations

- Existing API routes, schema IDs, wire headers, problem URLs, MCP resource URIs
  and error formats stay stable. New clients accept the legacy `/api/info`
  product value; host changes wait for a coordinated cutover or versioned route.
- OAuth/email/calendar callback URLs and external app IDs stay unchanged.
  External display-name changes are recorded as owner/account actions.
- Existing installed mobile apps keep their app/package IDs, certificate pins
  and saved-host state.

### Repository and release cutover

1. Land compatibility groundwork and code/runtime changes.
2. Land packaging, installer and deployment examples with the new artifact,
   executable and service names; verify upgrade and rollback.
3. Land UI branding and refreshed screenshot/icon evidence after owner mark
   approval.
4. Update active documentation and examples; publish release notes, migration
   guide and rollback notes.
5. Coordinate GitHub rename/metadata and external link/account updates; verify
   GitHub redirects.
6. Run final verification and close #1387 only when every acceptance criterion
   is met or a genuine external blocker is documented.

## 6. Verification plan

- **Per issue:** focused unit/integration tests, `ruff check`, `dotnet build`
  and affected .NET tests, UI tests/build where changed, and relevant packaging
  smoke checks. Regenerate OpenAPI and the C#/UI clients when metadata changes.
- **Compatibility gates:** tests prove old/new config precedence, legacy
  storage/backup/vault read paths, retained schema/header/URI values,
  `/api/info` dual acceptance and rollback-safe config behavior.
- **Final acceptance for #1387:**
  - `python scripts/rebrand_inventory.py --summary` shows zero unintended active
    StoryForge occurrences; remaining hits are historical, migration-plan or
    allowlisted compatibility identifiers. The scanner excludes the migration
    plan, inventory and scanner itself; any additional allowlist entry must be
    reviewed.
  - Full local CI-equivalent checks pass: `ruff`, Python tests, OpenAPI drift,
    C# build/tests, UI tests/build and relevant E2E checks.
  - Package build/smoke, clean-environment install/upgrade and rollback checks
    pass on available platforms; any unavailable external platform is recorded
    as not run with the reason, not claimed.
  - `docs/compatibility.md`, `docs/install-and-upgrade.md`,
    `docs/deployment-guide.md`, `CHANGELOG.md` and handover docs describe the
    breaking changes, migration steps, preserved identifiers and rollback.
  - Final repository search and review confirm no unintended StoryForge
    references in active product code or maintained documentation.

## 7. Open owner, external and legal inputs

- **CronusFlow visual mark:** owner approval is required before replacing the
  StoryForge emblem/hammer assets and refreshing screenshots (#1390).
- **GitHub repository rename and metadata:** owner/account action with redirect
  verification (#1388).
- **External accounts and registries:** update metadata hosting, signing,
  OAuth/application display names, update channels and any external package/
  container registry; no container files are tracked here.
- **Legal/licence wording:** `LICENSE`, `NOTICE` and copyright holder changes
  need owner/legal confirmation; existing legal follow-ups remain separate.
- **External verification:** clean-environment, signed-production and
  live-provider acceptance remain external evidence items where they need
  external inputs; do not claim them without evidence.

This plan does not change runtime code, product branding or compatibility
behavior by itself. It records the discovery decisions so the focused issues can
implement and verify the CronusFlow rebrand safely.
