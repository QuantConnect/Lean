# LEAN Platform Implementation Plan

Current state: M01–M03 implemented. M04 PostgreSQL persistence implementation is on `feature/lean-platform-mvp` and awaits CI/build/migration-script verification.

Target branch: `feature/lean-platform-mvp` (never `master`).

## Guiding principles

- Preserve LEAN Engine architecture; do not replace the core.
- No mock data presented as real trading data.
- Trading disabled by default; live trading requires explicit user authorization.
- Never commit API keys, brokerage credentials, database passwords, or signing keys.
- Every milestone: build + tests + validation before declaring complete.

## Milestones

### M01 — Read-only operations dashboard (complete)

- ASP.NET Core .NET 10 API and dashboard.
- `/api/health`, `/api/platform/overview`.
- Safe defaults: trading disabled; integrations not connected/configured.

### M02 — Authentication, authorization, and workspaces (implemented)

- EF Core `AppDbContext` with users, workspaces, API keys, jobs, and logs.
- PBKDF2-SHA256 password hashing, short-lived HMAC-SHA256 JWTs.
- AES-256-GCM encrypted API-key material.
- JWT authentication, API-key middleware, role and trading authorization policies.
- User/workspace-scoped API boundaries.

### M03 — LEAN job adapter and backtest lifecycle (implemented)

- Job submission, status lifecycle, cancellation, logs, and user-scoped retrieval.
- Process-based LEAN engine runner configured by `Lean:EnginePath`.
- Typed backtest result model; no synthetic results presented as real.

### M04 — PostgreSQL persistence (implementation added; verification pending)

- Initial EF Core migration for users, workspaces, API keys, LEAN jobs, and job logs.
- Explicit PostgreSQL table/column mappings, foreign keys, and query indexes.
- Backtest result payload persisted as JSONB.
- Design-time DbContext factory and pinned local `dotnet-ef` tool manifest.
- Model metadata tests that do not require a running PostgreSQL service.
- SQL script generation in CI; applying migrations to a real database remains an environment-level verification step.

### M05 — Portfolio, orders, risk controls, and paper/live separation (planned)

- Portfolio, orders, and risk APIs backed by authorized account/brokerage sources.
- Max daily loss, max drawdown, max position size, max order value, and exposure limits.
- Emergency halt and strict separation between paper and live environments.
- Live brokerage adapters remain disconnected unless explicitly enabled and authorized.
- No fabricated balances, positions, fills, or P&L.

### M06+ — Platform UX and operations (planned)

- Dashboard, strategy editor, backtest analytics, data management, audit trail, and operational observability.
- Integrate with LEAN through supported adapters; do not fork or replace core engine behavior.

## Dependencies and compatibility

- .NET 10.
- PostgreSQL via Npgsql; SQLite is not used for production parity.
- The original LEAN Engine, brokerage, data, and algorithm projects remain authoritative.
- Python algorithm support and sandbox hardening require separate security milestones.

## Verification

- `dotnet build` (Release) — zero warnings/errors.
- `dotnet test` — all platform tests pass.
- `dotnet ef migrations list` and idempotent SQL script generation.
- Database apply/rollback tested against a disposable PostgreSQL instance before production use.
- Security: secrets never committed; trading disabled by default.

## Git workflow

- All work on `feature/lean-platform-mvp`.
- Conventional commits: `feat(platform): ...`.
- Draft PR only; never merge to `master` without explicit approval.
