# LEAN Platform Implementation Plan

Current state: Milestone 01 complete (read-only dashboard API + CI + tests, all passing).

Target branch: `feature/lean-platform-mvp` (never `master`).

## Guiding principles
- Preserve LEAN Engine architecture; do not replace the core.
- No mock data presented as real trading data.
- Trading disabled by default; live trading requires explicit user authorization.
- Never commit API keys, brokerage credentials, or secrets.
- Every milestone: build + tests + validation before declaring complete.

## Milestones

### M01 (done) Read-only operations dashboard
- `/api/health`, `/api/platform/overview`
- `wwwroot/index.html` dark terminal dashboard
- `Lean.Platform.Tests` (3 tests passing)
- CI workflow `lean-platform-ci.yml`

### M02 Authentication, authorization, workspace management
Goal: secure identity foundation with RBAC and encrypted credential storage.

New projects/files:
- `Platform/Lean.Platform.Api/Data/AppDbContext.cs` — EF Core DbContext
- `Platform/Lean.Platform.Api/Models/User.cs` — application user (id, email, role, created)
- `Platform/Lean.Platform.Api/Models/Workspace.cs` — user workspace boundary
- `Platform/Lean.Platform.Api/Models/ApiKey.cs` — encrypted stored API key (name, encrypted value, last used, expires)
- `Platform/Lean.Platform.Api/Services/IPasswordHasher.cs`, `PasswordHasher.cs`
- `Platform/Lean.Platform.Api/Services/IJwtTokenService.cs`, `JwtTokenService.cs` — JWT issue/validate
- `Platform/Lean.Platform.Api/Services/ICredentialVault.cs`, `CredentialVault.cs` — AES-256-GCM encryption at rest
- `Platform/Lean.Platform.Api/Controllers/AuthController.cs` — register/login/me
- `Platform/Lean.Platform.Api/Controllers/ApiKeysController.cs` — list/create/revoke API keys
- `Platform/Lean.Platform.Api/Middleware/ApiKeyAuthMiddleware.cs` — API key authentication
- `Platform/Lean.Platform.Api/Policy/` — authorization policies (RequireTradingEnabled, RequireAdmin, etc.)
- `Platform/Lean.Platform.Tests/` — auth, vault, policy tests
- Migrations: `Platform/Lean.Platform.Api/Migrations/`

Dependencies:
- `Microsoft.EntityFrameworkCore`, `Npgsql.EntityFrameworkCore.PostgreSQL`
- `Microsoft.AspNetCore.Authentication.JwtBearer`
- `System.IdentityModel.Tokens.Jwt` (or manual JWT via `System.Security.Cryptography`)

Security:
- Passwords hashed (BCrypt), never stored plaintext
- API keys encrypted at rest (AES-256-GCM), key derived from config secret
- JWT short-lived access tokens; refresh tokens optional later
- Role claims: `Admin`, `User`, `Viewer`
- Trading disabled by default; `RequireTradingEnabled` policy gates execution

### M03 LEAN job adapter boundary + backtest lifecycle
Goal: controlled submission, monitoring, and result retrieval of LEAN backtests without exposing engine internals.

New projects/files:
- `Platform/Lean.Platform.Api/Jobs/ILeanJobService.cs` — submit/cancel/get status
- `Platform/Lean.Platform.Api/Jobs/LeanJobService.cs` — orchestrates LEAN engine process
- `Platform/Lean.Platform.Api/Jobs/LeanJob.cs` — job entity (id, status, type, algorithm, parameters, dates, capital)
- `Platform/Lean.Platform.Api/Jobs/JobStatus.cs` — Queued/Running/Completed/Failed/Cancelled
- `Platform/Lean.Platform.Api/Jobs/JobLog.cs` — structured log entries
- `Platform/Lean.Platform.Api/Controllers/JobsController.cs` — submit, list, get, cancel, logs
- `Platform/Lean.Platform.Api/Jobs/BacktestResult.cs` — parsed backtest metrics (returns, Sharpe, drawdown, trades)
- Sandboxing: process isolation, resource limits, no network/file escape (documented boundary)

Behavior:
- Jobs run in paper mode only; live execution gated by M05
- Results never fabricated; metrics come from LEAN report output
- Log stream via polling endpoint (SignalR optional later)

### M04 Persistence: run metadata & result references
Goal: durable storage of jobs, results, portfolios.

- EF Core migrations for Users, Workspaces, ApiKeys, Jobs, JobLogs, BacktestResults, Positions, Orders
- `AppDbContext` configured with Npgsql PostgreSQL provider
- Connection string via user secrets / env var; never committed
- Local dev: docker-compose or documented PostgreSQL requirement

### M05 Portfolio, orders, risk controls, paper/live separation
Goal: real portfolio/order views + risk gates before any live trading.

- `PortfolioController`, `OrdersController`, `RiskController`
- Risk models: MaxDailyLoss, MaxDrawdown, MaxPositionSize, MaxOrderValue, Exposure limits
- `EmergencyHalt` flag
- Paper brokerage adapter (QuantConnect paper trading) — real paper fills, not simulated
- Live brokerage adapters remain disconnected unless explicitly enabled + authorized
- `RequireLiveTradingAuthorization` policy

## Dependencies & compatibility risks
- .NET 10 target (existing). Local runtime must be installed for tests.
- PostgreSQL required for M04+; SQLite not used (production parity).
- QuantConnect.LEAN engine referenced via existing `Engine/` project; add project reference where needed.
- Python algorithm support deferred to later milestone (PythonNet sandboxing complexity).

## Verification per milestone
- `dotnet build` (Release) — 0 warnings, 0 errors
- `dotnet test` — all tests pass
- API endpoints validated (status codes, authz, error shapes)
- Migrations validated (`ef migrations list` / script)
- Security: credentials never in source; trading disabled by default

## Git workflow
- All work on `feature/lean-platform-mvp`
- Conventional commits: `feat(platform): ...`, `fix(platform): ...`
- Draft PR created; never merged without explicit approval