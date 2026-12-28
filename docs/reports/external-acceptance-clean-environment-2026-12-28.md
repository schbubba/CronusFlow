# Clean-environment walkthrough acceptance evidence (template)

Status: not run. This dated template was created on 2026-12-28 and contains
placeholders only. Fill it during a real clean-environment walkthrough. Do not
claim final guide acceptance until every required check passes or a written
limit is recorded. The 2026-12-24 partial record in
[deployment-guide.md](../deployment-guide.md#acceptance-record-2026-12-24-partial)
does not satisfy this item.

Item and register: #985, role-based guide final acceptance. Related documents:
[deployment guide](../deployment-guide.md), [getting started](../getting-started.md),
[administrator guide](../admin-guide.md), [operator guide](../operator-guide.md),
[external-dependency backlog](../backlog/README.md).

## Evidence rules

- Record the date (UTC), commit, machine, OS and package version.
- Record `Pass`, `Fail` or `Skipped` for each check, with command output or a
  short note. Sanitize all output.
- Do not include passwords, tokens, keys, private addresses or customer data.
- For the provider step, use a local model server or a free tier and record
  which one. A stub or skipped step must be marked as such.
- Update this report, the deployment guide and `docs/backlog/README.md` together
  after review.

## Run record

| Field | Value |
| --- | --- |
| Walkthrough date (UTC) | `<YYYY-MM-DD>` |
| Commit | `<git rev-parse HEAD>` |
| Machine type | `<fresh physical machine or VM>` |
| OS and version | `<OS, version, architecture>` |
| Package version and signing status | `<version, SIGNING.txt status>` |
| Host LAN address and port | `<address:port>` |
| Runtime provider mode | `<local model server / free tier / stub>` |
| Operator / reviewer | `<name or role>` |

## Clean-environment checklist

Source: [deployment guide: clean-environment walkthrough](../deployment-guide.md#clean-environment-walkthrough).

- [ ] Build or copy the package and install it with `--no-start` / `-NoStart`;
      the package includes the host, UI, workflows and Python runtime.
      Evidence: `<install output, version link>` — result: `<Pass/Fail>`
- [ ] Install the pinned Python dependencies and the matching
      `python_inference` wheel into the bundled runtime.
      Evidence: `<version, install result>` — result: `<Pass/Fail>`
- [ ] Start the runtime under its service manager and confirm `/v1/health`
      reports contract `1.0.0`, a catalog hash and step contract `1.1.0` or a
      compatible `1.x`.
      Evidence: `<health fields>` — result: `<Pass/Fail>`
- [ ] Complete first-run local setup, then switch the host to Network mode
      with a certificate and an explicit LAN address.
      Evidence: `<host mode, certificate fingerprint prefix>` — result: `<Pass/Fail>`
- [ ] Run `scripts/preflight.py` with the data directory, certificate, runtime
      URL and audit URL; resolve every `FAIL`.
      Evidence: `<passed/warned/failed counts>` — result: `<Pass/Fail>`
- [ ] Open the UI over HTTPS in a browser that trusts the test certificate,
      sign in, create a project, validate a package, run one step or draft
      test, and open the run record.
      Evidence: `<project id, run id, result>` — result: `<Pass/Fail>`
- [ ] Run one workflow with the declared provider mode and record the result.
      Evidence: `<provider or local model, run id, status>` — result: `<Pass/Fail/Skipped>`
- [ ] Pair a test device, revoke it, rotate the host certificate, and confirm
      re-pairing is required.
      Evidence: `<old/new fingerprint prefixes, revoke status>` — result: `<Pass/Fail>`
- [ ] Back up host and runtime state, stop the host, restore in a clean path,
      restart and verify data, audit integrity and one run.
      Evidence: `<backup id, archive size, restored files, audit result, run id>` — result: `<Pass/Fail>`
- [ ] Run the deployment acceptance script from the repository and record the
      output.
      Evidence: `<python scripts/deployment_acceptance.py result>` — result: `<Pass/Fail>`
- [ ] Optional package smoke on a machine with the built UI and runtime Python.
      Evidence: `<--package-smoke result>` — result: `<Pass/Fail/Skipped>`

## Guide sign-off checklist

Source: [getting started](../getting-started.md),
[administrator guide](../admin-guide.md) and
[operator guide](../operator-guide.md).

- [ ] Getting-started steps match the observed behavior: `<notes>` — result: `<Pass/Fail>`
- [ ] Administrator-guide steps match the observed behavior: `<notes>` — result: `<Pass/Fail>`
- [ ] Operator-guide steps match the observed behavior: `<notes>` — result: `<Pass/Fail>`
- [ ] Known limits recorded below: `<notes>` — result: `<Pass/Fail>`

## Sanitized evidence check

- [ ] Evidence contains no passwords, tokens, keys, private addresses or
      customer data: `<confirmation>` — result: `<Pass/Fail>`
- [ ] Links in this report resolve: `<confirmation>` — result: `<Pass/Fail>`

## Result and remaining limits

- Overall result: `<Pass/Fail/Partial>`
- Known limits: `<loopback vs LAN, physical device, provider mode, OS coverage or none>`
- Paid inputs still needed outside this report: `<cloud VM, public hosting or
  provider credentials if not already available; otherwise none>`
- Next review date: `<YYYY-MM-DD>`
