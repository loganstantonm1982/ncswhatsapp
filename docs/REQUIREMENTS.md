# Requirement status — 27 October 2026

`Local` means implemented and covered by the listed local evidence. It does not mean live integration, Windows acceptance or commercial completion. No `Not Started`/`Partial` item counts as delivered functionality.

| ID | Requirement | Status | Source / evidence | Acceptance still needed |
|---|---|---|---|---|
| NC-01 | WPF, English/Chinese, Windows x64 | Implemented, Not Windows-Verified | Desktop XAML/Locale; solution cross-build | Launch, resizing, language, input, reconnect and installation on target Windows edition |
| NC-02 | Auth login/logout | Local; live blocked on setup | Core/DesktopClient, API/Identity and Program; core/HTTP tests | Hosted Supabase user/JWKS/expiry integration |
| NC-03 | Customer registration/recovery | Not Started UI | Supabase Auth service selected | User signup, verification, password recovery and email configuration |
| NC-04 | Connect multiple owned WhatsApp Apps/phones, no product count cap | Local; live unverified | MetaGraphClient; API connections; SQL owner tests | Real token/resource grants, many-channel paging, reconnection |
| NC-05 | Incoming text/history | Local; live unverified | WebhookReader, InboxWorker, SQL apply; core/SQL tests | Real signed callback to public HTTPS, reopened WPF |
| NC-06 | Reply text / delivery state | Local; live unverified | Outbox, MetaGraphClient, SQL state tests | Consent-based real recipient send and receipts |
| NC-07 | Media send/receive/render | Partial metadata only | Non-text placeholder in WebhookReader | Bytes/storage/download/upload/render, ownership and retention |
| NC-08 | History search | Not Started | History pagination exists, search does not | Search UI/query indexes and owner filtering |
| NC-09 | Owner data isolation | Local; hosted/concurrency unverified | RLS, scoped RPC, composite FKs; SQL tests | Hosted DB/API/realtime cross-owner tests |
| NC-10 | Credential protection | Local | AES-GCM, AAD, private schema, redaction; core tests | Server secret configuration, rotation/recovery, Windows memory/log review |
| NC-11 | Durable processing / dedup / uncertain sends | Local | Worker + migration; core/SQL tests | Multi-worker fault injection and actual network failure tests |
| NC-12 | Customer/PlatformAdmin management | Not Started | Design in commercial guide | Admin identity, audit and UI/API |
| NC-13 | Subscription/license/key redemption | Not Started | Proposed design only | Atomic redemption, expiry enforcement API/RPC/worker and tests |
| NC-14 | Payments/renewal/refunds | Not Started | Manual reconciliation proposed first | Orders, verified payment records, idempotent grants, controls |
| NC-15 | Contact CRM/notes/labels | Not Started | Existing conversation identity is not full CRM | Editable owned contacts, notes and labels |
| NC-16 | Quick replies | Not Started | — | Saved snippets, ownership and compose insertion |
| NC-17 | Notifications/unread/follow-up filters | Partial | Realtime refresh only | Unread model, notification preferences, filters |
| NC-18 | Rule-based automation | Not Started | — | Rule editor, safe dispatch, opt-out and tests |
| NC-19 | Translation | Not Started | — | Provider, billing, privacy and UI |
| NC-20 | AI assistant | Not Started | — | Provider, retrieval/privacy, review and budget controls |
| NC-21 | Templates/list notifications/scheduling | Not Started | Free-form window guard only | Approved templates, opt-in, scheduling, per-recipient results |
| NC-22 | Employee assignment/multiple staff | Outside current MVP per user's clarification | Do not add team tables/screens by assumption | Scope change only if requested |
| NC-23 | Activity reports | Not Started | Per-message states only | Aggregations, business metrics and exports |
| NC-24 | Data import/export | Not Started | — | Formats, validation, access controls |
| NC-25 | Backup/restore | Not Started operationally | Key/DB/media boundaries documented | Automated jobs and successful restore drill |
| NC-26 | GitHub private repo / handover | Instructions delivered; remote repo not created | README, SETUP, PROJECT_STATE | User publishes private repo and grants desired access |
| NC-27 | Supabase deployment | Schema source delivered; hosted unconfigured | Migration + local PostgreSQL tests | New dev project, migration review, users and keys |
| NC-28 | Ubuntu hosting / HTTPS | Templates delivered, not deployed | deploy scripts; SETUP | Connectivity, OS/CPU, DNS, Docker/proxy and TLS verification |
| NC-29 | 5,000–10,000 registered users | Unverified target | Pagination and queue foundation only | Measured traffic model, load/failover test and capacity budget |
| NC-30 | Signed Windows release / updates | Not Started | Publish command documented only | Windows acceptance, signing, updater verification/rollback |
| NC-31 | Commercial Meta onboarding | Not Started | BYO-App pilot boundary documented | App rights, review/partner flow/Embedded Signup as applicable |
| NC-32 | Support/audit/monitoring | Partial low-level logs only | Safe error references and durable states | Tickets, admin audit, alerts, readiness/runbook |

The source is a foundation for the next pilot gate. It does not fulfill the complete feature list, nor does passing local tests authorize opening the service commercially.
