# LEAN Platform

This directory contains the first independently deployable platform layer alongside the LEAN engine.

## Milestone 01: read-only operations dashboard

- Lean.Platform.Api is an ASP.NET Core .NET 10 application.
- /api/health reports API process health.
- /api/platform/overview reports explicit engine, data-provider, and brokerage integration state.
- The dashboard is served from wwwroot/index.html.
- Lean.Platform.Tests verifies safe startup defaults.

The dashboard deliberately reports integrations as not-connected / not-configured and trading as disabled. It does not fabricate account balances, positions, P&L, backtest results, or brokerage connectivity.

## Run locally

From the repository root:

    dotnet run --project Platform/Lean.Platform.Api

Open the local URL printed by ASP.NET Core. API endpoints: /api/health and /api/platform/overview.

## Test

    dotnet test Platform/Lean.Platform.Tests/Lean.Platform.Tests.csproj

## Security boundary

This milestone is read-only and intended for local development. Do not expose the service to a public network. Authentication, authorization, secret management, brokerage adapters, and order execution are not implemented yet. Never put brokerage credentials or API tokens in source control.

## Next milestones

1. Add authenticated user and workspace management.
2. Add a controlled adapter boundary for LEAN jobs and backtest lifecycle.
3. Persist run metadata and result references.
4. Add portfolio and order views backed by real, authorized data.
5. Add paper brokerage integration and explicit risk controls before any live-trading capability.
