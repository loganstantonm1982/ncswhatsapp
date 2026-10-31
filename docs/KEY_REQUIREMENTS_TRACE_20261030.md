# Activation keys v1 — requirements and evidence

Current scope only. Local test completion is separate from Windows/UI acceptance.

| ID | Requirement / finish condition | Implementation | Evidence / status |
| --- | --- | --- | --- |
| KEY-01 | Only trusted NCS admin issues/lists/revokes | ActivationKeyRoutes + require_platform_admin RPC | SQL/HTTP role denials and positive controls pass; Windows new UI pending |
| KEY-02 | Random key; no plaintext in server table/read metadata | ActivationKeyCode, normalized_activation_key, activation_keys.key_hash | 256-bit generator and SHA-256 table/metadata checks pass |
| KEY-03 | Terms, deadline and optional customer binding | IssueActivationKey and issue RPC | Bounds, target, server time, check-only and replay tests pass |
| KEY-04 | Activate only for JWT owner, one key one grant | redeem RPC + existing private grant helper | Bound/unbound, repeat/new request IDs, renewal/expiry tests pass; concurrent stress pending |
| KEY-05 | Cannot bypass suspended subscription | shared grant helper + receipt ledger | Reject, resume and explicit fresh-attempt tests pass |
| KEY-06 | Preserve irreversible request decisions on outage | protected draft, receipt/status/cancel RPC | Lost response/manual replay/cancellation/terminal rejection checks pass |
| KEY-07 | Revoke only unused keys with actor/reason/time | revoke RPC and admin metadata | Idempotent revocation/used-key denial and audit checks pass |
| KEY-08 | Persist protected local draft before any write | KeyOperationJournal + WindowsAdminJournalProtection | Cross-platform encrypted fixture/file tests pass; native new-key DPAPI two checks await Windows |
| KEY-09 | Customer has usable activation dialog | SubscriptionWindow, RedeemActivationKeyWindow | Source wired; syntax/resources pass; Not Windows-Verified |
| KEY-10 | Admin has issuance, copy/recover and list/revoke UI | AdministrationWindow, ActivationKeysWindow | Source wired; syntax/resources pass; Not Windows-Verified |
| KEY-11 | Existing auth/isolation/subscriptions/queue survive | No DesktopClient/initial migration/credential setting changes | Regression reports in validation/activation-keys-20261030 |
| KEY-12 | Installable source patch, recovery and handoff | Install.cmd, manifest, docs, PROJECT_STATE | ZIP payload/hash/path checks; actual CMD installer awaits user49 |

Not implemented: payments, invoices, dealer batches, cross-device secret recovery or approved price catalog. Do not mark the overall commercial product completed.
