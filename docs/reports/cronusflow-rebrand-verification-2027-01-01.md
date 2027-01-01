# CronusFlow rebrand verification and closeout record

Status: local verification record for rebrand epic #1387 and focused issues
#1388–#1394. Baseline: `main` at `df549e4b` (1 January 2027), verified on
branch `chore/finish-rebrand-before-phase2`. This report records the checks
that ran and the owner decisions and external follow-ups that remain. It
does not claim remote CI, clean-machine acceptance, signing or owner approval.

Related records: [rebrand plan](../design/cronusflow-rebrand-plan.md),
[pre-rename inventory](../design/cronusflow-rebrand-inventory.md),
[migration guide](../cronusflow-migration.md),
[compatibility policy](../compatibility.md) and
[external-dependency backlog](../backlog/README.md).

## 1. Rebrand scan

Command: `python scripts/rebrand_inventory.py --summary`.

- Total occurrences: **1,480 in 376 tracked text files**.
- `StoryForge` paths: **0**.
- Active rename categories: **0** in every category
  (`rename-dotnet-build`, `rename-ui-mobile`, `rename-python-runtime`,
  `rename-workflows-integrations`, `rename-release-deploy`,
  `rename-docs-active`).
- Remaining categories: **254 historical-retain**, **1,129
  compatibility-retain**, **97 compatibility-alias**.
- Retained compatibility identifiers: **152**; aliased config/env identifiers:
  **41**.

## 2. Local verification results

| Area | Command or check | Result |
| --- | --- | --- |
| Rebrand inventory | `python scripts/rebrand_inventory.py --summary` | Passed; 0 active rename categories and 0 `StoryForge` paths. |
| .NET build | `dotnet build dotnet/src/CronusFlow.App/CronusFlow.App.csproj -c Release` | Passed; 0 warnings, 0 errors. |
| .NET client and contract tests | `dotnet test dotnet/CronusFlow.sln -c Release` | Client 69, stub 6, contract 7 and live-client 1 passed. |
| .NET host tests | `dotnet test dotnet/CronusFlow.sln -c Release` | **1,604 passed, 56 skipped, 11 failed** while E2E and Python suites ran at the same time. See §2.1. |
| Python tests | `python -m pytest -q` | **1,567 passed, 13 skipped**. |
| Python lint | `python -m ruff check src tests scripts` | All checks passed. |
| OpenAPI drift | `python scripts/export_openapi.py` then `git diff --exit-code -- openapi.json` | Passed; no drift. |
| UI install and build | `cd ui && npm ci --no-audit --no-fund && npm run build` | Passed. |
| UI unit tests | `npm test` | **99 files, 648 tests passed**. |
| UI connect shell | `npm run build:shell` | Passed. |
| E2E typecheck | `npm run typecheck:e2e` | Passed. |
| Browser E2E | `npm run test:e2e` | **25 passed** (7.0 minutes). |
| Package smoke | `powershell -File scripts/smoke-package.ps1 -PythonRuntime <runtime> -Port 5299` | Passed: diagnostics, bundled Python, PDF self-test, host, UI asset and MCP gateway acceptance. |
| Upgrade and rollback | `powershell -File scripts/upgrade-rollback.ps1 -PythonRuntime <runtime> -Port 5209` | Passed: install A, seed 19 state fields, upgrade B, failed-upgrade safety, rollback A, contract-mismatch degradation. |
| Documentation links and tests | `python scripts/check_docs_links.py`; focused docs/CI/install tests | Links exit 0; focused tests **30 passed, 2 skipped**. |

### 2.1 .NET host timing failures and isolated reruns

The full Windows host run ran at the same time as the 7-minute browser E2E
suite and the 10-minute Python suite. It reported 11 failures, all in
timing-sensitive host API tests: gateway/runtime timeouts, a 300 ms calendar
provider timeout, a SQLite file lock, a 500 ms latency target and one outbox
retry race.

The failed tests were rerun without the other suites:

- A class-group rerun covered 72 tests from the affected classes except
  `QaApiTests`: the other 8 previously failed tests in those classes passed,
  while two `CalendarEntriesApiTests` tests failed again under that class
  group.
- The two `CalendarEntriesApiTests` tests passed in an isolated 2-test rerun.
- The `QaApiTests` class rerun passed 7 of 7 tests, including its previously
  failed test.

The changes in this pass touch only documentation and the Windows smoke
script; no product/runtime code changed. Remote CI workflows remain manually
disabled. This is recorded as a load-sensitive Windows timing issue, not as a
clean full-suite pass or a remote CI pass.

## 3. Packaging script fix

`scripts/smoke-package.ps1` failed under Windows PowerShell 5.1 at its first
inference health probe because `$ErrorActionPreference = 'Stop'` turned the
expected `curl.exe` connection error into a terminating error. The probe now
uses a small `Test-LoopbackUrl` helper with `.NET` `WebRequest`/`WebException`
handling. It treats any HTTP response as "server is listening" for the first
wait (the runtime health endpoint returns 503 until a provider is verified)
and requires a 2xx/3xx response for the post-verification healthy wait and the
stub readiness check. Windows package smoke and the install/upgrade/rollback flow then passed as
shown in §2.

The package was built as `unsigned-local-build`; no production signing key or
trusted update metadata was used.

## 4. Remaining owner and external items

| Item | Status |
| --- | --- |
| #1388 repository identity and external accounts | **Closed by owner decision on 1 January 2027.** The GitHub repository is `schbubba/CronusFlow`, old `schbubba/StoryForge` URLs redirect to it, and description/topics are set. Active links and clone examples use the new slug; dated historical report links stay on the old URL. External OAuth/update-channel/registry and legal actions remain recorded owner follow-ups. |
| #1390 visual mark and refreshed UI evidence | **Closed by owner decision on 1 January 2027, placeholder retained.** Functional UI checks pass (648 unit tests, 25 E2E tests, build and connect shell). The owner chose to close the issue with the placeholder emblem/hammer artwork kept for now; no approved final mark or refreshed icon/screenshot baseline is claimed. |
| #1393 packaging acceptance | **Closed.** Local Windows package smoke and install/upgrade/rollback checks pass. Clean-machine, signed-release and physical-device checks remain external. |
| #1387 tracking and closeout | **Closed by owner decision on 1 January 2027.** Repository-level rebrand work is complete; #1388 and #1390 are closed with their remaining external items recorded as follow-ups. |
| Remote CI | **Intentionally disabled by owner.** Remote CI is not an acceptance criterion for rebrand closeout. No current `Python tests`, `OpenAPI drift`, `C# client` or `Browse E2E` remote result exists; local equivalents above are the available evidence. |
| External acceptance and legal | Production signing, clean-environment walkthrough, live provider/email/calendar/webhook hosts, physical mobile devices, independent security testing and legal/licence confirmation remain outside this record. |

## 5. What is ready for Phase 2

The repository-level rebrand work is complete and locally verified: active
product surfaces, code/build identities, runtime text, packaging/deployment
examples, CI paths and active documentation use CronusFlow; compatibility
aliases and retained identifiers are tested; the UI unit/build/shell/E2E
checks pass; and Windows package smoke plus install/upgrade/rollback pass.

The rebrand tracker #1387 and focused issues #1388 and #1390 are closed by owner
decision. Phase 2 hosted identity work can proceed in code. Do not claim an
approved final visual mark, refreshed icon/screenshot baselines, or external
OAuth/signing/registry/legal acceptance complete while those follow-ups remain
open.
