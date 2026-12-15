# LEAN Platform

The platform layer runs alongside the original LEAN engine. It provides a web API and dashboard without replacing LEAN's algorithm, data, brokerage, or execution architecture.

## Milestone status

- **M01 — Read-only operations dashboard:** complete.
- **M02 — Authentication, authorization, and workspaces:** complete.
- **M03 — LEAN job adapter and backtest lifecycle:** complete.
- **M04 — PostgreSQL persistence:** implemented; validate with the commands below and CI before treating it as verified.
- **M05 — Portfolio, orders, and risk controls:** planned.

## M04: PostgreSQL persistence

EF Core uses Npgsql and the initial migration creates:

- `users`, `workspaces`, and `api_keys`
- `lean_jobs` and `job_logs`
- Unique email/workspace-slug/API-key-name indexes and tenant/job-log query indexes
- Foreign keys for workspace ownership, API-key ownership, job ownership/workspace, and job logs
- Backtest results stored as PostgreSQL `jsonb` in `lean_jobs.result_json`

The API model exposes `LeanJob.Result` as a typed object while persisting its JSON representation in `ResultJson`. This avoids EF treating the nested backtest result graph as a separate set of relational entities.

### Configure a local database

Provide a PostgreSQL database and set the connection string through an environment variable or .NET user-secrets. Do not commit credentials.

macOS/Linux:

    export ConnectionStrings__PlatformDb='Host=localhost;Port=5432;Database=lean_platform;Username=postgres;Password=YOUR_LOCAL_PASSWORD'

PowerShell:

    $env:ConnectionStrings__PlatformDb = 'Host=localhost;Port=5432;Database=lean_platform;Username=postgres;Password=YOUR_LOCAL_PASSWORD'

### Apply migrations locally

From the repository root:

    dotnet tool restore
    dotnet restore Platform/Lean.Platform.Api/Lean.Platform.Api.csproj
    dotnet ef migrations list --project Platform/Lean.Platform.Api --startup-project Platform/Lean.Platform.Api
    dotnet ef database update --project Platform/Lean.Platform.Api --startup-project Platform/Lean.Platform.Api

The design-time factory supports EF tooling and reads `ConnectionStrings__PlatformDb`. Its local fallback is only for generating migration scripts; use a real, explicitly configured connection string before applying migrations.

To generate a reviewable SQL script without applying it:

    dotnet ef migrations script --idempotent --project Platform/Lean.Platform.Api --startup-project Platform/Lean.Platform.Api --output ./artifacts/lean-platform-migrations.sql

Do not automatically run migrations at API startup in production. Back up the database, review the generated SQL, and apply schema changes through a controlled deployment step.

### Run the API and tests

    dotnet run --project Platform/Lean.Platform.Api
    dotnet test Platform/Lean.Platform.Tests/Lean.Platform.Tests.csproj -c Release

The persistence model tests validate relational metadata without requiring a running PostgreSQL server. Applying migrations requires PostgreSQL.

## Existing API

- `GET /api/health`
- `GET /api/platform/overview`
- `POST /api/auth/register`, `POST /api/auth/login`, `GET /api/auth/me`
- `/api/apikeys`
- `/api/jobs`

## Security boundary

Passwords are hashed, API-key material is encrypted at rest, and JWT access tokens are short-lived. Trading remains disabled by default. Live trading requires explicit authorization and is not enabled by this persistence milestone. Never put brokerage credentials, API tokens, JWT signing keys, or database passwords in source control.

LEAN Engine remains the execution authority. Backtest results must come from actual LEAN output; the platform must not fabricate account balances, positions, fills, or performance metrics.
