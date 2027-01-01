# CronusFlow rebrand reference inventory

Status: discovery snapshot for issue #1387 against `main` commit
`be8a9d13b374c21d177700f83d2f6da9977579ac` (2027-01-01).

This inventory classifies active StoryForge references before any broad rename.
The scanner counts case-insensitive `storyforge` occurrences in tracked text
files and assigns every occurrence to one action category. It keeps historical
records and compatibility identifiers separate from rename work. The companion
decisions and migration steps are in
[CronusFlow rebrand plan](cronusflow-rebrand-plan.md).

Reproduce the complete file-level snapshot with:

```bash
python scripts/rebrand_inventory.py --summary --ref be8a9d13b374c21d177700f83d2f6da9977579ac
python scripts/rebrand_inventory.py --json /tmp/cronusflow-rebrand-inventory.json --ref be8a9d13b374c21d177700f83d2f6da9977579ac
```

Use `--ref HEAD` (the default) to inspect later progress. The scanner is
[scripts/rebrand_inventory.py](../../scripts/rebrand_inventory.py). It exits
nonzero on a count mismatch and excludes itself plus the two migration
reference documents from occurrence totals because they intentionally name the
old brand and retained identifiers. Binary screenshots, icons and other binary
assets are not scanned by the text pass; visible assets and screenshot baselines
need review in the UI follow-up (#1390).

## Totals

- **9,308** StoryForge occurrences in **1,545** tracked text files.
- **1,195** tracked paths contain `storyforge`: **1,183** files inside the
  `dotnet/src/StoryForge.*` project folders or `dotnet/tests/StoryForge.Tests`
  (26 source projects and 1 test project), and **12** paths outside those
  folders.
- No `CronusFlow` references existed in the repository at this snapshot.
- Zero occurrences are unclassified. Each tracked text file with matches has a
  per-category count in the scanner's JSON output, and the category counts sum
  to the total.

## Action categories

| Category | Occurrences | Files | Action |
|---|---:|---:|---|
| `historical-retain` | 245 | 63 | Keep the historically correct StoryForge name in `archive/`, dated evidence reports, `CHANGELOG.md` history, legal records pending owner/legal confirmation and the superseded brand decision. |
| `compatibility-retain` | 964 | 296 | Keep stable wire, schema, database, backup, vault, audit, persisted-key and compatibility-reference identifiers unchanged. |
| `compatibility-alias` | 543 | 75 | Add CronusFlow environment/config names while still accepting existing StoryForge names. |
| `rename-dotnet-build` | 5,788 | 1,179 | Rename .NET projects, namespaces, assemblies, executable, CLI/output metadata, tests, project paths and generated metadata. |
| `rename-ui-mobile` | 139 | 46 | Rename visible UI/mobile product naming, package metadata, brand assets, screenshots and client tests. |
| `rename-python-runtime` | 135 | 27 | Rename active Python runtime product text, logs, test fixtures and package metadata. |
| `rename-workflows-integrations` | 24 | 10 | Rename active workflow/example/integration content; schema IDs stay compatible. |
| `rename-release-deploy` | 201 | 33 | Rename release artifacts, packaging, installers, deployment examples and CI automation. |
| `rename-docs-active` | 1,269 | 72 | Update active guides, design records, current reports/templates, policy/licence text, links and maintained documentation. |
| **Total** | **9,308** | **1,545** | |

The file counts in a row do not add to 1,545 because one file can contain
occurrences in more than one category.

## Subsystems

| Top-level area | Occurrences |
|---|---:|
| `dotnet/` | 6,346 |
| `docs/` | 1,872 |
| `ui/` | 236 |
| `tests/` | 227 |
| `scripts/` | 215 |
| root files | 117 |
| `src/` (Python runtime) | 91 |
| `workflows/` | 72 |
| `archive/` | 49 |
| `.github/` | 46 |
| `schemas/` | 32 |
| `integrations/` | 5 |
| **Total** | **9,308** |

## Classification rules

The scanner applies these rules in order:

1. **Historical path**: `archive/`, `CHANGELOG.md`, dated evidence reports in
   `docs/reports/` (including accessibility verification, platform calendar
   interoperability, signing acceptance, UI screenshots and upgrade/rollback
   acceptance), `LICENSE`/`NOTICE` legal text pending owner/legal confirmation
   and `docs/design/brand-decision.md` stay `historical-retain`. The five
   current maintained reports/templates stay active: full-instance backup, vault
   recovery, live provider acceptance, UI icons and the external email
   acceptance template dated 2026-12-28.
2. **Retained contract**: the canonical compatibility list is in
   [compatibility.md](../compatibility.md#retained-identifiers) and the
   machine-readable allowlist is
   [legacy-brand-identifiers.json](legacy-brand-identifiers.json); those values
   stay `compatibility-retain`. The same category covers compatibility reference
   documents, exact compatibility helper files, legacy `/api/info` product
   validation lines, installer rollback executable fallbacks, retained calendar
   UID domains and legacy configuration paths. Deployment systemd unit names
   and example paths are treated as release/deployment renames even though they
   share the `storyforge-host`/`storyforge-runtime` text with retained producer
   names.
3. **Alias key**: environment names starting `STORYFORGE` (including
   `env:STORYFORGE_*` forms, except test-only `STORYFORGE_TEST_*`) and
   configuration keys `StoryForge:*`, plus JSON `"StoryForge":` keys, are
   `compatibility-alias`. Fake media model IDs are retained by the contract rule
   above.
4. **Active rename**: remaining occurrences map to their subsystem:
   `.NET`/OpenAPI to `rename-dotnet-build`, UI/mobile to `rename-ui-mobile`,
   Python source/tests to `rename-python-runtime`, workflows/integrations/
   schemas/samples to `rename-workflows-integrations`, scripts/CI/deploy
   examples to `rename-release-deploy`, and active docs/root policy files to
   `rename-docs-active`.

## Retained compatibility identifiers

The canonical policy list is [compatibility.md](../compatibility.md#retained-identifiers)
and the machine-readable allowlist is
[legacy-brand-identifiers.json](legacy-brand-identifiers.json). This baseline
snapshot lists the identifier families found at `be8a9d13`; keep it aligned
with those two sources.

These identifiers are technical contracts, persisted data, wire values or
protocol names. Do not rename them in a broad replacement. The compatibility
follow-up (#1391) records them in the legacy allowlist and adds tests.

The canonical policy list with scopes is [compatibility.md](../compatibility.md#retained-identifiers) and the machine-readable allowlist is
[legacy-brand-identifiers.json](legacy-brand-identifiers.json). This baseline snapshot records where the
identifiers were found at `be8a9d13`; keep it aligned with those two sources.

### Schema and contract IDs

`storyforge.data-model/v1`, `storyforge.workflow/v1`,
`storyforge.workflow/v2`, `storyforge.workflow-runtime/v1`,
`storyforge.diagnostic/v1`, `storyforge.audit/v1`,
`storyforge.report-definition/v1`, `storyforge.report-template/v1`,
`storyforge.report-branding/v1`, `storyforge.report-input-snapshot/v1`,
`storyforge.report-document-model/v1`, `storyforge.vocabulary-report/1`,
`storyforge.live-provider-acceptance/1`, `storyforge.provenance-assets/v1`
and `storyforge.legacy-brand-identifiers/v1`. Test fixtures in the same schema
family (`storyforge.workflow/v9`, `storyforge.workflow-runtime/v2`,
`storyforge.diagnostic/v2`) also stay in that namespace.

### Wire headers, problem URIs and MCP resource URIs

- Headers: `X-StoryForge-Event-Id`, `X-StoryForge-Event-Type`,
  `X-StoryForge-Signature`, `X-StoryForge-Timestamp`,
  `X-StoryForge-Delivery-Id`, `X-StoryForge-Operation`,
  `X-StoryForge-Sent-Marker`, `X-StoryForge-Delegation`,
  `X-StoryForge-Delegated-Actor`, `X-StoryForge-Bridge-Secret`,
  `X-STORYFORGE-TRUNCATED`; internal headers `x-storyforge-bridge-secret`,
  `x-storyforge-delegation` and `x-storyforge-delegated-actor`.
- Problem/schema URLs under `https://storyforge.local/problems/` and
  `https://storyforge.local/schemas/audit-event-v1.schema.json`.
- MCP resource URIs under `storyforge://workflows/`, `storyforge://projects/`
  and `storyforge://runs/`.
- The `/api/info` `product` value `StoryForge` is handled as a transition
  compatibility value until the UI accepts both names and the cutover is
  coordinated.

### Database objects, roles, functions and sentinels

`storyforge_schema`, `storyforge_schema_organization`,
`storyforge_schema_raw_store_platform`, `storyforge_schema_raw_store_tenant`,
`storyforge_tenant_app`, `storyforge_raw_tenant_app`,
`storyforge_raw_platform_app`, `storyforge_platform`,
`storyforge_rawstore_owner`, `storyforge_organization_owner`,
`__storyforge_platform__`, `fn_storyforge_tenant_predicate`,
`fn_storyforge_raw_tenant_predicate`, `dbo.fn_storyforge_tenant_predicate`,
`dbo.fn_storyforge_raw_tenant_predicate` and `dbo.storyforge_schema`.

### Backup, vault, audit, identity and persisted keys

- Backup formats: `storyforge-host-backup`, `storyforge-project`.
- Vault/keychain formats: `storyforge-secret-vault`, `storyforge-vault-key`,
  `storyforge-vault-transfer`.
- Audit/trusted-scope identities: `storyforge-host`, `storyforge-platform-host`.
- Capability audience: `storyforge-runtime`.
- Native/browser persisted keys: `storyforge_native`,
  `storyforge.pinnedOrigin`, `storyforge.pinnedFingerprint`,
  `storyforge.calendar.overlaySources`.
- Fake media model IDs persisted in provenance and fixtures:
  `storyforge-fake-image-v1`, `storyforge-fake-music-v1`,
  `storyforge-fake-sfx-v1`, `storyforge-fake-speech-v1` and
  `storyforge-fake-video-v1`.
- `storyforge_reader` in `docs/admin-guide.md` is only an example name for an
  operator-created read-only database role, not an application-managed schema
  object. It updates with the active admin guide in #1394; existing external
  roles are not changed by the app.
- The existing compatibility identifiers in
  [legacy-brand-identifiers.json](legacy-brand-identifiers.json) stay in force:
  install roots `storivaraos`/`StorivaraOS`, `STORIVARA_HOST`, `storivara.host`,
  `storivara.hostFingerprint`, `storivara.lastExport.v1.`,
  `dev.storivara.os`, `dev.storivara.capacitornative`, `storivara.identity`
  and `storivara.actor`.

## Configuration and environment aliases

There are **126 distinct env/config tokens in 75 files** assigned to
`compatibility-alias` (including active reports that show env/config examples). New CronusFlow names are added and old names stay
accepted (new name wins if both are set):

- `.NET` sections: `StoryForge:Inference`, `StoryForge:RateLimiting`,
  `StoryForge:Audit`, `StoryForge:GoogleCalendar`, `StoryForge:Email*`,
  `StoryForge:Backup*` and `StoryForge:Update*`; add matching `CronusFlow:`
  sections and fallback.
- Host/runtime environment: `STORYFORGE__INFERENCE__*`,
  `STORYFORGE__AUDIT__*`, `STORYFORGE__UPDATE__*`, `STORYFORGE__BACKUP__*`,
  `STORYFORGE__RATELIMITING__*`, `STORYFORGE__GOOGLECALENDAR__*`,
  `STORYFORGE__PYTHON`, `STORYFORGE_MCP_*`, `STORYFORGE_SIGN_*`,
  `STORYFORGE_RELEASE_SIGNING_KEY_FILE`, `STORYFORGE_CERT_PASSWORD`,
  `STORYFORGE_VAULT_PASSPHRASE`, `STORYFORGE_BACKUP_PASSPHRASE*`,
  `STORYFORGE_EMAIL_*`, `STORYFORGE_GOOGLE_CALENDAR_*`,
  `STORYFORGE_LIVE_*`, `STORYFORGE_OPERATIONS_TIMER_SECONDS`,
  `STORYFORGE_WEBHOOK_RETENTION_DAYS`, `STORYFORGE_DATABASE_POLICY`,
  `STORYFORGE_ADMIN_TOKEN`, `STORYFORGE_URL` and `STORYFORGE_INTEGRATION_SECRET_*`.
- Test-only `STORYFORGE_TEST_*` names are not compatibility aliases; rename
  them with tests and CI in the release/tooling follow-up (#1393). Fake media
  model IDs `storyforge-fake-*-v1` are retained provenance contracts; update
  only human-readable fixture labels if needed.

## Paths outside the .NET StoryForge folders

- `docs/deploy/nginx.storyforge.conf.example`
- `docs/deploy/storyforge-host.service.example`
- `docs/deploy/storyforge-runtime.service.example`
- `docs/design/storyforge-data-ef-core.md`
- `docs/design/storyforge-data-shared-databases.md`
- `ui/native/capacitor-native/StoryforgeCapacitorNative.podspec`
- `ui/native/capacitor-native/android/src/main/java/dev/storivara/capacitornative/StoryForgeNativePlugin.java` (retained Android package `dev.storivara.capacitornative`)
- `ui/native/capacitor-native/ios/Sources/StoryForgeNativePlugin/SSLPinningHttpRequestHandler.swift`
- `ui/native/capacitor-native/ios/Sources/StoryForgeNativePlugin/StoryForgeNativePlugin.swift`
- `ui/native/capacitor-native/ios/Sources/StoryForgeNativePlugin/StoryForgePinningSupport.swift`
- `ui/public/brand/storyforge-emblem.svg`
- `ui/public/brand/storyforge-hammer.svg`

## Highest-volume files

| File | Occurrences | Main categories |
|---|---:|---|
| `dotnet/tests/StoryForge.Tests/ArchitectureBoundaryTests.cs` | 184 | `rename-dotnet-build` |
| `dotnet/README.md` | 176 | `rename-dotnet-build`, alias, retained |
| `docs/design/storyforge-data-ef-core.md` | 156 | `rename-docs-active`, retained |
| `docs/install-and-upgrade.md` | 121 | alias, `rename-docs-active`, retained |
| `dotnet/src/StoryForge.Data/StoryForgeSchema.cs` | 97 | `rename-dotnet-build`, retained |
| `dotnet/src/StoryForge.App/Web/WebCommand.cs` | 88 | `rename-dotnet-build`, alias |
| `dotnet/InferencePlatform.sln` | 81 | `rename-dotnet-build` |
| `docs/design/platform-calendar.md` | 80 | `rename-docs-active`, retained |
| `dotnet/tests/StoryForge.Tests/packages.lock.json` | 77 | `rename-dotnet-build` |
| `docs/operator-guide.md` | 70 | alias, `rename-docs-active`, retained |

The scanner JSON contains the remaining 1,535 files with per-file category
counts, so implementation issues can check off work without a blind global
search and replace.
