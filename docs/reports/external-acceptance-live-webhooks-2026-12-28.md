# Live webhook delivery and inbound acceptance evidence (template)

Status: not run. This dated template was created on 2026-12-28 and contains
placeholders only. Fill it during a real live webhook check. Do not mark live
delivery complete until a real external receiver and sender are recorded.
Repository tests use local servers and deterministic fakes only.

Item: platform webhook live delivery (outbound to a public HTTPS receiver and
inbound from a real external sender). Related documents:
[webhook operations](../webhooks.md),
[platform webhooks design](../design/platform-webhooks.md),
[external-dependency backlog](../backlog/README.md).

## Evidence rules

- Record the date (UTC), commit, host configuration and receiver/sender types.
- Mask hostnames and URLs where needed. Do not include signing secrets,
  tokens, payload bodies, customer data or private keys.
- Record `Pass`, `Fail` or `Skipped` for each check. A skipped check needs a
  reason.
- Update this report and `docs/backlog/README.md` together after review.

## Run record

| Field | Value |
| --- | --- |
| Run date (UTC) | `<YYYY-MM-DD>` |
| Commit | `<git rev-parse HEAD>` |
| Host and OS | `<machine, OS, version>` |
| Public HTTPS receiver | `<existing host / free tunnel / not reachable>` |
| Public HTTPS inbound path | `<reverse proxy / tunnel / not reachable>` |
| External sender type | `<test client / third-party sender>` |
| Operator / reviewer | `<name or role>` |

## Outbound delivery checklist

Source: [webhook operations: external receiver verification and limits](../webhooks.md#external-receiver-verification-and-limits).

- [ ] Create a subscription to the public HTTPS receiver and rotate the
      signing secret once. Evidence: `<subscription id, rotation result>` — result: `<Pass/Fail>`
- [ ] Trigger an approved platform event that produces a delivery.
      Evidence: `<event id, delivery id, status>` — result: `<Pass/Fail>`
- [ ] Real receiver verifies signature, timestamp and delivery headers.
      Evidence: `<header names checked, verification result>` — result: `<Pass/Fail>`
- [ ] Confirm retry behavior after one forced receiver failure (`503`, then
      `2xx`) with the same body, delivery id and idempotency key.
      Evidence: `<attempt count, final status>` — result: `<Pass/Fail>`
- [ ] After secret rotation, confirm the next attempt signs with the new
      secret and fails verification with the old secret.
      Evidence: `<rotation attempt result>` — result: `<Pass/Fail>`
- [ ] Make the receiver return `302` or a `4xx` response and confirm the
      delivery becomes `failed`, then retry it manually after correction.
      Evidence: `<failure status, manual retry result>` — result: `<Pass/Fail>`
- [ ] Confirm an unknown outcome opens one exception and is not replayed
      automatically; resolve the exception with a note.
      Evidence: `<exception id, resolution result>` — result: `<Pass/Fail>`
- [ ] Delete the test subscription and check the operator cleanup procedure.
      Evidence: `<cleanup result>` — result: `<Pass/Fail>`
- [ ] Confirm no secret appears in delivery history, API responses, logs or
      audit. Evidence: `<spot-check note>` — result: `<Pass/Fail>`

## Inbound receiver checklist

Source: [webhook operations: inbound workflow triggers](../webhooks.md#inbound-workflow-triggers).

- [ ] Create an inbound endpoint, publish a workflow binding and record the
      route id only. Evidence: `<endpoint id, binding id>` — result: `<Pass/Fail>`
- [ ] Send a signed event from a real external sender over public HTTPS.
      Evidence: `<receipt id, signature result>` — result: `<Pass/Fail>`
- [ ] Confirm one mapped workflow run starts with typed inputs.
      Evidence: `<trigger id, run id, status>` — result: `<Pass/Fail>`
- [ ] Replay the same event and confirm a duplicate receipt with no second
      trigger. Evidence: `<receipt id, duplicate result>` — result: `<Pass/Fail>`
- [ ] Send an invalid-signature event and confirm rejection with no trigger.
      Evidence: `<status code, audit code>` — result: `<Pass/Fail>`
- [ ] After one failed trigger, fix the target and retry once; confirm the
      trigger succeeds without a duplicate run.
      Evidence: `<trigger id, retry result, run id>` — result: `<Pass/Fail>`
- [ ] Confirm rate limits and bounds behave as documented.
      Evidence: `<observed limit result>` — result: `<Pass/Fail>`
- [ ] Confirm no secret, raw body or untrusted content appears in logs, audit
      or API errors. Evidence: `<spot-check note>` — result: `<Pass/Fail>`

## Sanitized evidence check

- [ ] Evidence contains no signing secrets, tokens, payload bodies, customer
      data or private keys: `<confirmation>` — result: `<Pass/Fail>`
- [ ] Links in this report resolve: `<confirmation>` — result: `<Pass/Fail>`

## Result and remaining limits

- Overall result: `<Pass/Fail/Partial>`
- Checks skipped and why: `<list>`
- Paid inputs still needed outside this report: `<public HTTPS hosting or
  tunnel service if no reachable endpoint exists; otherwise none>`
- Next review date: `<YYYY-MM-DD>`
