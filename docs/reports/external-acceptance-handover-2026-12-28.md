# Handover names and support-readiness acceptance evidence (template)

Status: not run. This dated template was created on 2026-12-28 and contains
placeholders only. Fill it during a real handover review. Keep
[docs/handover.md](../handover.md) in draft until every required name and
confirmation is recorded. No handover acceptance is claimed.

Issue and register: #986, external-dependency backlog item "Handover and
support-readiness package". Related documents:
[maintainer handover](../handover.md), [support model](../support.md),
[external-dependency backlog](../backlog/README.md).

## Evidence rules

- Record the date (UTC), commit and the people or roles who took part.
- Record only sanitized evidence. Do not include passwords, tokens, keys,
  recovery codes, private contact details or customer data.
- For the external account/key inventory, record the account name, purpose,
  custodian role and recovery path only. Never record secret values.
- Use `Pass`, `Fail` or `Not done` for each check. Fill `<...>` placeholders.
- Update this report, `docs/handover.md` and `docs/backlog/README.md` together
  after review.

## Run record

| Field | Value |
| --- | --- |
| Review date (UTC) | `<YYYY-MM-DD>` |
| Commit | `<git rev-parse HEAD>` |
| Repository owner / reviewer | `<name or role>` |
| Review scope | `<roles named, confirmations, inventory, walkthrough>` |

## Named roles checklist

Source: [subsystem ownership map](../handover.md#subsystem-ownership-map) and
[support model](../support.md).

- [ ] Repository owner named: `<name or account>` — result: `<Pass/Fail/Not done>`
- [ ] Release manager named: `<name or role>` — result: `<Pass/Fail/Not done>`
- [ ] Host/.NET maintainer named: `<name>` — result: `<Pass/Fail/Not done>`
- [ ] Python runtime maintainer named: `<name>` — result: `<Pass/Fail/Not done>`
- [ ] UI maintainer named: `<name>` — result: `<Pass/Fail/Not done>`
- [ ] Operations maintainer named: `<name>` — result: `<Pass/Fail/Not done>`
- [ ] Reporting maintainer named: `<name>` — result: `<Pass/Fail/Not done>`
- [ ] Calendar maintainer named: `<name>` — result: `<Pass/Fail/Not done>`
- [ ] Security contact / escalation named: `<name>` — result: `<Pass/Fail/Not done>`
- [ ] Support triage named: `<name>` — result: `<Pass/Fail/Not done>`
- [ ] Backup maintainer for each role named: `<role: name>` — result: `<Pass/Fail/Not done>`
- [ ] Alternate repository administrator named: `<name>` — result: `<Pass/Fail/Not done>`
- [ ] Second reviewer named: `<name>` — result: `<Pass/Fail/Not done>`

## Owner confirmations checklist

- [ ] Owner confirms the recorded roles and backups: `<date and note>` — result: `<Pass/Fail/Not done>`
- [ ] Owner confirms support, severity and escalation expectations in [support.md](../support.md): `<date and note>` — result: `<Pass/Fail/Not done>`
- [ ] Owner confirms release ownership and the checklist in [handover.md](../handover.md#release-ownership-checklist): `<date and note>` — result: `<Pass/Fail/Not done>`
- [ ] Owner confirms remaining external blockers remain open: `<date and note>` — result: `<Pass/Fail/Not done>`

## External account/key inventory checklist

List each external account or key by name and purpose only. Never record a
secret value.

| Account or key (name only) | Purpose | Custodian role | Recovery or rotation path | Last reviewed |
| --- | --- | --- | --- | --- |
| `<name>` | `<purpose>` | `<role>` | `<documented path>` | `<YYYY-MM-DD>` |

Add one row for each external account or key. Keep this table name-only.

- [ ] Inventory covers repository/admin accounts, provider accounts, DNS/domain
      and signing/update keys: `<count>` entries — result: `<Pass/Fail/Not done>`
- [ ] Inventory records no secret values: `<spot-check note>` — result: `<Pass/Fail/Not done>`

## Second-reviewer walkthrough checklist

- [ ] Walkthrough date and participants recorded: `<date, roles>` — result: `<Pass/Fail/Not done>`
- [ ] Architecture tour and ownership map reviewed: `<notes>` — result: `<Pass/Fail/Not done>`
- [ ] Backup, restore and upgrade path reviewed: `<notes>` — result: `<Pass/Fail/Not done>`
- [ ] Incident and security escalation reviewed: `<notes>` — result: `<Pass/Fail/Not done>`
- [ ] Known risks and key-person risks reviewed: `<notes>` — result: `<Pass/Fail/Not done>`
- [ ] Findings recorded: `<finding id: summary, owner, due date>` — result: `<Pass/Fail/Not done>`
- [ ] Follow-up items opened in the tracker or backlog: `<links>` — result: `<Pass/Fail/Not done>`

## Related external items checklist

Record the current status of each related external item and its evidence link.
This item closes only when the named roles, confirmations, inventory and
second-reviewer walkthrough are complete and the related items are either
closed with evidence or explicitly recorded as open with an owner.

- [ ] #971 penetration test: `<status, link or open with owner>` — result: `<Pass/Fail/Not done>`
- [ ] #975 live provider and media acceptance: `<status, link or open with owner>` — result: `<Pass/Fail/Not done>`
- [ ] #979 production signed releases: `<status, link or open with owner>` — result: `<Pass/Fail/Not done>`
- [ ] #980 physical mobile verification: `<status, link or open with owner>` — result: `<Pass/Fail/Not done>`
- [ ] #985 clean-environment walkthrough: `<status, link or open with owner>` — result: `<Pass/Fail/Not done>`
- [ ] #997 owner/legal confirmations: `<status, link or open with owner>` — result: `<Pass/Fail/Not done>`
- [ ] C7–C10 live calendar acceptance: `<status, link or open with owner>` — result: `<Pass/Fail/Not done>`
- [ ] #1157–#1159 live email acceptance: `<status, link or open with owner>` — result: `<Pass/Fail/Not done>`
- [ ] Live webhook delivery: `<status, link or open with owner>` — result: `<Pass/Fail/Not done>`

## Sanitized evidence check

- [ ] Evidence contains no passwords, tokens, keys, recovery codes or private
      contact details: `<confirmation>` — result: `<Pass/Fail/Not done>`
- [ ] Links in this report resolve: `<confirmation>` — result: `<Pass/Fail/Not done>`

## Result and remaining limits

- Overall result: `<Pass/Fail/Partial>`
- Remaining open items: `<legal review, trademark clearance, second-reviewer
  gaps or none>`
- Paid inputs still needed outside this report: `<formal legal review and
  trademark clearance, or none>`
- Next review date: `<YYYY-MM-DD>`
