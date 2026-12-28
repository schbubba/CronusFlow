# Live calendar acceptance evidence (template)

Status: not run. This dated template was created on 2026-12-28 and contains
placeholders only. Fill it during a real live calendar check. Do not mark the
item complete until real Google and subscriber evidence is recorded. Automated
tests use a deterministic fake provider and do not satisfy this item.

Item and register: C7–C10 live Google Calendar and subscriber acceptance
(former #1110–#1113). Related documents:
[platform calendar design](../design/platform-calendar.md),
[interoperability verification](platform-calendar-interoperability-verification.md),
[external-dependency backlog](../backlog/README.md).

## Evidence rules

- Record the date (UTC), commit, host configuration flags and account type.
- Mask account addresses. Do not include tokens, client secrets, authorization
  codes, vault references, event notes, attendee details or private URLs.
- Record `Pass`, `Fail` or `Skipped` for each check. A skipped check needs a
  reason.
- Keep live two-way sync gated off unless live C9 outbound sync passed and
  explicit approval is recorded here.
- Update this report, the interoperability report and
  `docs/backlog/README.md` together after review.

## Run record

| Field | Value |
| --- | --- |
| Run date (UTC) | `<YYYY-MM-DD>` |
| Commit | `<git rev-parse HEAD>` |
| Host and OS | `<machine, OS, version>` |
| Google Cloud project label | `<label>` |
| Approved redirect URI | `<uri>` |
| Granted scopes | `<calendar.app.created>` |
| Two-way sync state | `<disabled / enabled with approval reference>` |
| Feed public base URL reachability | `<existing host / free tunnel / not reachable>` |
| Operator / reviewer | `<name or role>` |

## Feed and subscriber checklist (C7)

Source: [platform calendar interoperability verification: live and manual evidence status](platform-calendar-interoperability-verification.md#live-and-manual-evidence-status).

- [ ] Create a public subscription feed and record the one-time URL handling.
      Evidence: `<feed id, rotation note>` — result: `<Pass/Fail>`
- [ ] Confirm field selection excludes private events, attendee details, notes
      and meeting URLs. Evidence: `<field check>` — result: `<Pass/Fail>`
- [ ] Import the live feed URL into an external calendar client (Outlook,
      Apple or Google). Evidence: `<client, import result>` — result: `<Pass/Fail>`
- [ ] Confirm the external client refreshes or can re-read the feed and shows
      cancellations as tombstones. Evidence: `<refresh result>` — result: `<Pass/Fail>`
- [ ] Rotate the feed token and confirm the old URL is rejected.
      Evidence: `<old URL status>` — result: `<Pass/Fail>`
- [ ] Revoke the feed and confirm the old URL returns the generic not-found
      response. Evidence: `<revoked URL status>` — result: `<Pass/Fail>`

## Google OAuth and connection checklist (C8)

- [ ] Google Cloud project, OAuth consent screen and web client created with
      the approved redirect URI. Evidence: `<project label, client id prefix>` — result: `<Pass/Fail>`
- [ ] OAuth consent and callback complete with PKCE and state validation.
      Evidence: `<connection status>` — result: `<Pass/Fail>`
- [ ] Only `calendar.app.created` is requested and granted.
      Evidence: `<granted scopes>` — result: `<Pass/Fail>`
- [ ] Connection stores only a `vault://calendar/...` reference; responses,
      logs and audit show no token or vault reference.
      Evidence: `<spot-check note>` — result: `<Pass/Fail>`

## Outbound and optional two-way sync checklist (C9–C10)

- [ ] Bind an app-created secondary calendar and record its calendar id prefix.
      Evidence: `<calendar id prefix>` — result: `<Pass/Fail>`
- [ ] Run a one-way outbound sync for a single event and an all-day event.
      Evidence: `<sync id, event ids, status>` — result: `<Pass/Fail>`
- [ ] Confirm recurring and attendee events are skipped visibly in sync
      status. Evidence: `<skipped count, note>` — result: `<Pass/Fail>`
- [ ] Confirm external copies remain after disconnect or disable.
      Evidence: `<disconnect result>` — result: `<Pass/Fail>`
- [ ] Optional: enable two-way sync only after live C9 outbound sync passed
      and explicit approval is recorded. Name the approver role, then test
      inbound sync and one conflict resolution.
      Evidence: `<C9 pass result, approver role and approval reference, conflict result>` — result: `<Pass/Fail/Skipped>`

## Sanitized evidence check

- [ ] Evidence contains no tokens, secrets, vault references, private URLs,
      event notes or attendee details: `<confirmation>` — result: `<Pass/Fail>`
- [ ] Links in this report resolve: `<confirmation>` — result: `<Pass/Fail>`

## Result and remaining limits

- Overall result: `<Pass/Fail/Partial>`
- Checks skipped and why: `<list>`
- Paid inputs still needed outside this report: `<public HTTPS hosting/tunnel
  if no reachable endpoint exists; otherwise none>`
- Next review date: `<YYYY-MM-DD>`
