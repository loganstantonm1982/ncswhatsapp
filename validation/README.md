# Local validation evidence — 27 October 2026

| Check | Result | Scope |
|---|---|---|
| `dotnet build NCS.Connect.sln -c Release` | 0 warnings / 0 errors | Linux SDK 10.0.403, including WPF cross-compilation |
| Core console harness | 25 pass / 0 fail | Real .NET crypto/parsing/rules and deterministic fake HTTP |
| SQL harness | 22 pass / 0 fail | Actual PostgreSQL/PGlite 0.3.14, single session, fixture Auth helpers |
| HTTP smoke | 8 pass / 0 fail | Local real ASP.NET process, unauthenticated boundaries, fake settings, worker disabled |
| Template syntax | Passed | Bash syntax, Python compilation and Compose YAML parse only |

Machine-readable JSON accompanies the source. Logs are local evidence and not a substitute for a hosted acceptance report. No live access tokens, server passwords or real conversation contents are in these tests.

**Not verified:** Windows UI/runtime/install, actual Windows 10 edition compatibility, hosted Supabase/JWKS/RLS, Meta permissions and Webhooks, real message send/receive/media, Docker build/runtime, Ubuntu hardware, concurrency/fault recovery under multiple workers, load for thousands of users, commercial licensing/billing, production backup/restore and deployment.

The public `/health/live` route checks process liveness, not DB/Meta readiness. Do not present any row above as proof of production operation.
