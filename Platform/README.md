# LEAN Platform

This directory contains the platform layer alongside the LEAN engine.

## Milestone 01: read-only operations dashboard (complete)

- `Lean.Platform.Api` is an ASP.NET Core .NET 10 application.
- `/api/health` reports API process health.
- `/api/platform/overview` reports explicit engine, data-provider, and brokerage integration state.
- The dashboard is served from `wwwroot/index.html`.
- `Lean.Platform.Tests` verifies safe startup defaults.

The dashboard deliberately reports integrations as not-connected / not-configured and trading as disabled. It does not fabricate account balances, positions, P&L, backtest results, or brokerage connectivity.

## Milestone 02: authentication, authorization, workspace management (complete)

- **Identity**: user registration (`/api/auth/register`), login (`/api/auth/login`), current user (`/api/auth/me`).
- **Passwords**: hashed with PBKDF2-SHA256 (200k iterations, per-password random salt), never stored plaintext.
- **Tokens**: short-lived (15 min) JWT access tokens signed with HMAC-SHA256; claims include user id, email, role, and workspace.
- **Authorization**: role-based policies (`Viewer`, `User`, `Admin`) via `[Authorize]`; trading disabled by default.
- **Workspaces**: each registered user gets an isolated workspace boundary.
- **API keys**: create, list, revoke, and record usage (`/api/apikeys`); key values encrypted at rest with AES-256-GCM (`CredentialVault`), never returned in plaintext after creation.
- **API key auth**: `X-Api-Key` header middleware authenticates service-to-service calls against stored keys.
- **Data layer**: EF Core `AppDbContext` (Npgsql PostgreSQL provider) with `User`, `Workspace`, and `ApiKey` entities.

### Configuration

| Setting | Description | Required |
|---|---|---|
| `ConnectionStrings:PlatformDb` | PostgreSQL connection string | M04+ |
| `Jwt:SigningKey` | Base64-encoded JWT signing key (>= 32 bytes) | yes |
| `Jwt:Issuer` | JWT issuer (default `lean-platform`) | no |
| `Jwt:Audience` | JWT audience (default `lean-platform`) | no |
| `CredentialVault:KeyBase64` | Base64-encoded 32-byte AES-256 key | dev fallback generates a random key |

## Milestone 03: LEAN job adapter + backtest lifecycle (in progress)

## Milestone 04: persistence - run metadata & result references (planned)

## Milestone 05: portfolio & orders, risk controls, paper/live separation (planned)

## Run locally

From the repository root:

    dotnet run --project Platform/Lean.Platform.Api

Open the local URL printed by ASP.NET Core. API endpoints: `/api/health`, `/api/platform/overview`, `/api/auth/*`, `/api/apikeys`.

## Test

    dotnet test Platform/Lean.Platform.Tests/Lean.Platform.Tests.csproj

## Security boundary

This platform layer is intended for local development. Authentication and secret management are implemented; brokerage adapters and order execution are not yet live-trading capable. Trading remains disabled by default. Never put brokerage credentials, API tokens, or JWT signing keys in source control. Use user secrets or environment variables for all secrets.
