# Live email provider and inbox acceptance evidence (template)

Status: not run. This dated template was created on 2026-12-28 and contains
placeholders only. Fill it during a real live email check. Do not mark the
item complete until real provider and mailbox evidence is recorded. Automated
tests use deterministic fakes and local servers and do not satisfy this item.

Item and register: #1157–#1159, live email provider and inbox acceptance.
Related documents: [email workflow](../email-workflow.md),
[operator guide](../operator-guide.md), [external-dependency backlog](../backlog/README.md).

## Evidence rules

- Record the date (UTC), commit, host configuration flags and account type.
- Mask mailbox addresses. Do not include tokens, client secrets, authorization
  codes, passwords, message bodies, subjects, attachment bytes or raw headers.
- Record `Pass`, `Fail` or `Skipped` for each check. A skipped check needs a
  reason. Do not claim Microsoft or Gmail inbound acceptance when skipped.
- Record DNS authentication results as reduced values only (for example
  `spf=pass dkim=pass dmarc=pass`) and trusted relay `authserv-id` values.
- Update this report, [email-workflow.md](../email-workflow.md) and
  `docs/backlog/README.md` together after review.

## Run record

| Field | Value |
| --- | --- |
| Run date (UTC) | `<YYYY-MM-DD>` |
| Commit | `<git rev-parse HEAD>` |
| Host and OS | `<machine, OS, version>` |
| Host provider flags | `<Gmail enabled, Microsoft enabled, local hosts, inbound gates>` |
| Approved redirect URI | `<uri>` |
| Trusted relay authserv ids | `<configured ids>` |
| Mailbox addresses (masked) | `<masked sender, masked receiver>` |
| Evidence source | `<real provider and mailbox, not a fake provider; local SMTP/IMAP server where named>` |
| Operator / reviewer | `<name or role>` |

Confirm that each recorded check used the named real provider, mailbox or
local server. A fake provider result is not live evidence.

## Local SMTP/IMAP checklist

Source: [email workflow: local SMTP/IMAP adapter](../email-workflow.md#local-smtpimap-adapter-1156).

- [ ] Configure `CronusFlow:Email:LocalHosts` and a vault credential bundle;
      verify the connection. Evidence: `<verify status>` — result: `<Pass/Fail>`
- [ ] Draft, submit, approve with a different active human, and send through
      the outbox to a real local mailbox. Evidence: `<draft id, send id, provider message id>` — result: `<Pass/Fail>`
- [ ] Confirm the received message and `X-StoryForge-Sent-Marker` loop
      suppression. Evidence: `<receipt or marker check>` — result: `<Pass/Fail>`
- [ ] Poll inbound mail with a binding and allowlist; confirm receipt and
      duplicate handling. Evidence: `<receipt id, duplicate result>` — result: `<Pass/Fail>`
- [ ] Confirm sender authentication fails closed without trusted relay headers
      and produces quarantine. Evidence: `<quarantine id, reason code>` — result: `<Pass/Fail>`
- [ ] Release a quarantined message with a note and confirm one workflow
      trigger. Evidence: `<trigger id, run id>` — result: `<Pass/Fail>`

## Gmail provider checklist

Source: [email workflow: optional Gmail API provider](../email-workflow.md#optional-gmail-api-provider-1157).

- [ ] Google Cloud project, OAuth consent screen and web client created with
      the approved redirect URI. Evidence: `<project label, client id prefix>` — result: `<Pass/Fail>`
- [ ] Exact scope set for send only: `https://www.googleapis.com/auth/gmail.send`.
      Evidence: `<granted scopes>` — result: `<Pass/Fail>`
- [ ] OAuth consent and callback complete; connection verify passes.
      Evidence: `<connection status>` — result: `<Pass/Fail>`
- [ ] Approved send reaches the real receiver mailbox and records provider and
      RFC message IDs. Evidence: `<send id, provider id prefix>` — result: `<Pass/Fail>`
- [ ] Optional inbound read with `gmail.readonly` and inbound gates enabled.
      Evidence: `<receipt id, poll result>` — result: `<Pass/Fail/Skipped>`
      Note: if skipped because restricted-scope or CASA review is required,
      record that paid input is still needed.

## Microsoft Graph checklist

Source: [email workflow: optional Microsoft Graph/Outlook provider](../email-workflow.md#optional-microsoft-graphoutlook-provider-1158).

- [ ] Entra app registration with delegated `Mail.Send` and approved redirect
      URI; tenant admin consent complete. Evidence: `<tenant label, consent result>` — result: `<Pass/Fail/Skipped>`
- [ ] Exact scope set and mailbox identity verify pass. Evidence: `<connection status>` — result: `<Pass/Fail/Skipped>`
- [ ] Approved send reaches the real receiver mailbox and records provider and
      RFC message IDs. Evidence: `<send id, provider id prefix>` — result: `<Pass/Fail/Skipped>`
- [ ] Optional inbound read with delegated `Mail.Read`. Evidence: `<receipt id, poll result>` — result: `<Pass/Fail/Skipped>`
      Note: if skipped because no eligible free developer tenant or mailbox
      license is available, record that paid input is still needed.

## Inbound ingestion checklist

Source: [email workflow: inbound email ingestion and workflow triggers](../email-workflow.md#inbound-email-ingestion-and-workflow-triggers-1159).

- [ ] Create a binding on an active verified connection with an active
      project inbound grant and sent-marker loop suppression.
      Evidence: `<binding id, allowlist result>` — result: `<Pass/Fail>`
- [ ] Confirm duplicate replay creates a duplicate receipt and no second
      trigger; confirm a different-content replay is rejected.
      Evidence: `<receipt ids, conflict code>` — result: `<Pass/Fail>`
- [ ] Release a quarantined message with a note and confirm one trigger and
      one run. Evidence: `<trigger id, run id>` — result: `<Pass/Fail>`
- [ ] Reject a quarantined message and confirm no trigger is created.
      Evidence: `<receipt id, trigger count>` — result: `<Pass/Fail>`

## Deliverability and authentication checklist

- [ ] Real received headers show SPF/DKIM/DMARC results.
      Evidence: `<spf=...; dkim=...; dmarc=...>` — result: `<Pass/Fail>`
- [ ] Topmost `Received` and `Authentication-Results` authserv-id match the
      configured trusted relay list. Evidence: `<authserv id>` — result: `<Pass/Fail>`
- [ ] From-domain alignment check passes. Evidence: `<aligned domain>` — result: `<Pass/Fail>`

## Sanitized evidence check

- [ ] Evidence contains no tokens, secrets, addresses, subjects, bodies,
      attachments or raw headers: `<confirmation>` — result: `<Pass/Fail>`
- [ ] Audit and API errors show safe codes only: `<spot-check note>` — result: `<Pass/Fail>`
- [ ] Links in this report resolve: `<confirmation>` — result: `<Pass/Fail>`

## Result and remaining limits

- Overall result: `<Pass/Fail/Partial>`
- Checks skipped and why: `<list>`
- Paid inputs still needed outside this report: `<Microsoft 365 license or
  tenant consent, Google restricted-scope/CASA review or Workspace costs, or none>`
- Next review date: `<YYYY-MM-DD>`
