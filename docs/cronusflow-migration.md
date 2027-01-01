# CronusFlow migration, release and rollback guide

Status: migration guide for the StoryForge-to-CronusFlow product rebrand
(epic #1387, focused issues #1388–#1394). The compatibility baseline remains in
[compatibility.md](compatibility.md) and the historical #988 retention decision
remains in [design/brand-decision.md](design/brand-decision.md). The discovery
snapshot and decisions are in
[design/cronusflow-rebrand-plan.md](design/cronusflow-rebrand-plan.md) and
[design/cronusflow-rebrand-inventory.md](design/cronusflow-rebrand-inventory.md).

## Release summary and breaking changes

CronusFlow is the new product, repository, package and distribution name.
Existing installations keep their data and compatibility identifiers. The
following names change and can affect scripts, services, remotes or automation
that name them directly:

| Area | Before (StoryForge) | After (CronusFlow) |
|---|---|---|
| .NET solution | `dotnet/InferencePlatform.sln` | `dotnet/CronusFlow.sln` |
| .NET projects and namespaces | `StoryForge.*` | `CronusFlow.*` |
| Host executable | `StoryForge.App` / `StoryForge.App.dll` | `CronusFlow.App` / `CronusFlow.App.dll` |
| Generic SDK projects | `InferencePlatform.Client`, `InferencePlatform.Contracts`, `InferencePlatform.Client.Generated` | Unchanged |
| UI package | `storyforge-ui` | `cronusflow-ui` |
| Local native package | `@storyforge/capacitor-native` | `@cronusflow/capacitor-native` |
| Native plugin names | `StoryForgeNative`, `StoryForgeNativePlugin` | `CronusFlowNative`, `CronusFlowNativePlugin` |
| Release archives and staging folders | `storyforge-<version>-<runtime>` | `cronusflow-<version>-<runtime>` |
| Service and deployment examples | `storyforge-host`, `storyforge-runtime`, `storyforge-host.service.example`, `nginx.storyforge.conf.example` | `cronusflow-host`, `cronusflow-runtime`, `cronusflow-host.service.example`, `nginx.cronusflow.conf.example` |
| Example install paths | `/opt/storyforge`, `/etc/storyforge` | `/opt/cronusflow`, `/etc/cronusflow` |
| Repository slug | `schbubba/StoryForge` | `schbubba/CronusFlow` (renamed; old URLs redirect) |
| Active configuration names | `STORYFORGE_*`, `StoryForge:*` | `CRONUSFLOW_*`, `CronusFlow:*` (legacy names accepted) |
| Test-only variables | `STORYFORGE_TEST_*` | `CRONUSFLOW_TEST_*` (test/CI only; no runtime alias) |

Product titles, headings, messages, CLI help, updates and active documentation
now use CronusFlow. Existing retained identifiers listed below do not change.
The `/api` route paths do not change.

## Preserved compatibility contracts

Do not remove, rename or migrate these values during the rebrand. The
canonical policy list is [Retained identifiers](compatibility.md#retained-identifiers)
in the compatibility policy; the machine-readable allowlist is
[legacy-brand-identifiers.json](design/legacy-brand-identifiers.json). In short:

- schema and contract IDs keep the `storyforge.*` family, including
  `storyforge.report-definition/v1-draft`;
- wire headers (`X-StoryForge-*` / `x-storyforge-*`), `https://storyforge.local/*`
  problem/schema URLs and MCP URIs under `storyforge://` stay;
- database objects (`storyforge_schema`, `__storyforge_platform__`), roles,
  functions, SQL constraints and the `storyforge` provider seed stay;
- backup, vault, audit, capability and fake-media identifiers stay;
- persisted browser keys, calendar UID domain, integration override fallback
  paths and install/native identifiers (`storivaraos`/`StorivaraOS`,
  `dev.storivara.os`, `dev.storivara.capacitornative`) stay.
- `/api/info` `product` remains `StoryForge` during the transition; updated
  clients accept both names and show CronusFlow in the UI.
- `storyforge_reader` in the admin guide is only an example operator-created
  read-only role; the docs example uses `cronusflow_reader`, and existing
  external roles are untouched.

## Configuration aliases and precedence

- New names: `CRONUSFLOW_*` environment variables and `CronusFlow:*`
  configuration sections (including `CronusFlow:Inference`,
  `CronusFlow:RateLimiting`, `CronusFlow:Audit`, `CronusFlow:GoogleCalendar`,
  `CronusFlow:Email*`, `CronusFlow:Backup*` and `CronusFlow:Update*`).
- Legacy names: `STORYFORGE_*` and `StoryForge:*` remain accepted during the
  transition.
- Precedence: when both names are set, the new CronusFlow name wins. If only the
  legacy name is set, the host or runtime uses it. Existing generated config
  files and old keys remain valid for rollback.
- Python integration overrides default to `%APPDATA%/CronusFlow/integrations`
  on Windows and `~/.config/cronusflow/integrations` elsewhere. The legacy
  `%APPDATA%/StoryForge/integrations` and
  `~/.config/storyforge/integrations` directories remain readable as fallback;
  files are not moved or deleted automatically.
- `/api/info` keeps `product: "StoryForge"` during the compatibility window.
  Updated UI clients accept both `StoryForge` and `CronusFlow` and display
  CronusFlow. Changing the wire value requires a coordinated API decision or a
  versioned route.
- Test-only `STORYFORGE_TEST_*` names become `CRONUSFLOW_TEST_*` in tests and
  CI; they are not runtime aliases.

## Upgrade steps

1. **Back up first.** Stop the host/runtime and back up the data root and any
   external configuration. Existing data roots stay `storivaraos`/`StorivaraOS`;
   do not relocate databases, project data, workflows, credentials,
   certificates, pins or backups.
2. **Install the CronusFlow package.** Use the new `cronusflow-<version>-<runtime>`
   archive. The installers keep the same install root and previous version for
   rollback, preserve legacy workflows and start the new executable
   `CronusFlow.App`.
3. **Use new names or keep old config.** Move configuration to
   `CRONUSFLOW_*`/`CronusFlow:*` when convenient. Keep the old names until you
   no longer need rollback to a StoryForge build; old names still work with the
   new build.
4. **Update local service/unit examples.** If you copied the example units or
   reverse-proxy config, update names and paths to the CronusFlow examples
   (`cronusflow-host`, `cronusflow-runtime`, `/opt/cronusflow`,
   `/etc/cronusflow`) and reload systemd/nginx. The app does not edit or migrate
   your external unit files.
5. **Check integrations and clients.** Existing API paths, schema IDs, headers,
   problem URLs, MCP URIs and stored data stay valid. Update any script or
   automation that names the old executable, archive, UI package, native plugin
   or repository URL.
6. **Refresh integrations catalog overrides only if desired.** Put new or edited
   overrides in the CronusFlow catalog directory; old overrides remain readable
   from the legacy directory.

## Rollback steps and limits

- Stop the host/runtime and point the installation back to the previous version
  with the installer's rollback option or by restoring the previous
  `current` version link. The installers keep previous versions and data.
- Data, databases, workflows, credentials, certificates, backups, vault files
  and persisted browser/native keys are unchanged, so a previous StoryForge build
  reads the same data root.
- If new configuration keys were added while running CronusFlow, add the matching
  legacy `STORYFORGE_*`/`StoryForge:*` values or keep the old keys alongside
  them before rolling back; an older StoryForge build does not know the new
  names. Do not delete the old configuration until rollback is no longer needed.
- Rollback does not delete new CronusFlow packages, release artifacts or
  refreshed service examples. Remove them only after verifying the rollback.
- Cross-schema data changes follow the existing
  [compatibility and rollback rules](compatibility.md#storage-schema-initialization-and-rollback);
  a schema-incompatible change still requires restoring the pre-change backup
  with the older build.

## Repository identity and external accounts

The GitHub repository slug is `schbubba/CronusFlow` (same owner account). The
owner renamed the repository from `schbubba/StoryForge`; old repository URLs
redirect to the new slug. Active repository links, clone examples and security
advisory links in this tree use the new slug; dated historical reports may keep
old URLs. Consumers may need to update local remotes, CI checkouts,
release-download URLs, webhook/status links and bookmarks if a redirect is not
preserved.

External account and registration work needs the owner or account access and is
**not** claimed complete by the code rebrand:

- OAuth/application display names and callback/consent screens for Google,
  Microsoft and any other configured providers.
- Update metadata hosting, download domains, signing/update channels and
  trusted publishing entries.
- Package, container and native registries or distribution accounts; no
  container files are tracked in this repository.
- Legal/licence and copyright/ownership wording in `LICENSE` and `NOTICE`
  (left unchanged pending owner/legal confirmation), third-party notices review
  and trademark/name clearance.
- Replacement CronusFlow visual mark approval: the existing emblem/hammer
  assets remain placeholder artwork renamed to `cronusflow-emblem.svg` and
  `cronusflow-hammer.svg`; owner approval of the final visual mark is required
  before final screenshots/artwork are claimed complete.
- Clean-environment, live-provider, signed-production and external acceptance
  evidence remain separate external verification items; do not claim them
  without evidence.

## Verification and release notes

- `python scripts/check_docs_links.py` checks relative links and anchors in
  active documentation.
- Contract and compatibility tests guard schema IDs, headers, URLs, SQL
  identifiers, backup/vault formats, configuration alias precedence and
  `/api/info` acceptance.
- `.NET` build/tests, Python tests/Ruff, UI build/tests and package/upgrade smoke
  checks run in the focused issues and CI; record any unavailable platform or
  external check instead of claiming it passed.
- The release summary is recorded in [CHANGELOG.md](../CHANGELOG.md) under
  `Unreleased`. Historical records, archived workflows, dated evidence reports
  and the superseded #988 brand decision stay unchanged.
