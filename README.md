# NCS Connect 0.1.0 — development source

WPF English/简体中文 inbox, ASP.NET Core backend and Supabase/PostgreSQL. This is an initial implementation for pilot verification, **not a commercial release**. The desktop has been cross-built on Linux; it is **Not Windows-Verified**. No application has been installed on the user's Ubuntu server.

Start with [the Vietnamese commercial guide](docs/COMMERCIAL_GUIDE.vi.md), [setup instructions](docs/SETUP.vi.md) and [current project state](PROJECT_STATE.md).

## Implemented in source

- Email/password login against Supabase Auth, asymmetric JWT validation at the API; sessions kept in desktop memory.
- Connect customer-owned Meta Apps and phone numbers after a read-only API probe. Credentials are encrypted by the server; the desktop does not receive the server encryption key or Supabase secret key.
- Owner-isolated connections, conversations and message history; database RLS and restricted RPCs.
- Signed, durable, deduplicated Webhook receipts; background processing and persisted outbox.
- Text replies to existing inbound conversations within the 24-hour window. A send with an ambiguous result becomes `uncertain`; it is not automatically resent.
- Paginated WPF inbox, realtime notifications, refresh, drafts, disconnect preserving saved history, Webhook setup information.

These describe implemented code paths, not a successful live integration. Live Supabase/Auth/Meta, actual Webhook delivery and Windows UI still require end-to-end tests.

## Not implemented

Paid subscription/license enforcement, customer admin, billing, self-registration/reset-password UI, media upload/download, full CRM, templates/campaigns, rules, translation, AI, reports, production backups, signed updates, Embedded Signup and scale validation. See [requirements status](docs/REQUIREMENTS.md). Do not charge customers on the assumption these exist.

## Build on Windows

Install the .NET 10 SDK and a Visual Studio edition that supports .NET 10/WPF, with the **.NET desktop development** workload. Open `NCS.Connect.sln`. Verify Windows edition/runtime support separately: the customer's Windows 10 installation has not been tested.

From a terminal opened in this source folder:

```powershell
dotnet restore NCS.Connect.sln
dotnet build NCS.Connect.sln -c Release
dotnet run --project tests/Ncs.Connect.Tests -c Release -- .
dotnet run --project src/Ncs.Connect.Desktop -c Release
```

The first screen asks for the backend HTTPS URL, email and password. The URL is the **NCS backend**, not the Supabase URL. Do not put a database secret into the desktop.

To publish a self-contained Windows x64 **test build**:

```powershell
dotnet publish src/Ncs.Connect.Desktop -c Release -r win-x64 --self-contained true -o artifacts/Portable
```

This does not automatically verify the UI, sign the executable or make the product production-ready. Re-run publish after editing source; an existing published folder does not update itself. Runtime servicing is the publisher's responsibility for self-contained builds. No Windows portable binary is included in this source checkpoint.

## Run the backend

1. Create a development Supabase project and configure asymmetric JWT signing.
2. Review and apply `supabase/migrations/202610270001_initial.sql` once in that project.
3. Configure server-only settings from `deploy/.env.example` without committing secrets.
4. Provide a public HTTPS hostname and configure the backend/reverse proxy. Read `docs/SETUP.vi.md` before changing any existing Webhook.
5. Create a pilot Auth user and sign in from WPF.
6. Connect an App/WABA/phone you control; only then review the suggested callback and verify token. The code does not overwrite existing Meta subscriptions.

`deploy/compose.yaml` is a deployment template, not a remotely executed installation. Review it on a test server. A read-only inspection helper is provided as `deploy/inspect-server.sh`.

## Verification

```bash
dotnet build NCS.Connect.sln -c Release
dotnet run --project tests/Ncs.Connect.Tests -c Release -- .
```

SQL regression tests execute actual PostgreSQL via PGlite. Supabase auth helpers are simulated in the fixture; this is not hosted Supabase testing or a concurrency benchmark.

```bash
cd tests/sql
npm install --ignore-scripts --no-audit --no-fund
node test.mjs ../..
```

Local API smoke tests, after a Release build:

```bash
python3 tests/http-smoke.py . /absolute/path/to/dotnet
```

Smoke tests use invented configuration and disable the worker only in Development. They never send a WhatsApp message. `validation/*.json` records the scope of each result. The test program is a console harness: run it with `dotnet run`, not `dotnet test`.

## Data and trust boundary

One Auth user owns one isolated customer dataset for this MVP. No employee/team-management feature is included. In this BYO-App mode, a customer-controlled Meta App may be registered to **one NCS owner only**. It cannot act as a shared signing authority for other customers. Many Apps and phone numbers for the same owner are supported without a product count cap.

A centrally owned NCS Meta App with approved Embedded Signup is a different onboarding mode and remains future work. Do not distribute an NCS platform App Secret to customers to work around the BYO-App rule.

See `PROJECT_STATE.md` for limitations, source layout and the next acceptance gates.
