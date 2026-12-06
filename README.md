# Stack Or Borrow — Stellar Mantis: Cosmic Edition

A multiplayer interstellar card board game built with **.NET 10**, **ASP.NET Core + SignalR**, **SQLite + EF Core**, **Blazor**, and **Electron.NET**.

Rival fleet commanders scan 3-ring **Sensor Pings** on the Deep Space Deck and choose between **Harvest** (vaulting matching celestial phenomena for points) and **Space Piracy** (raiding rival Sector Bays to build massive stacks).

---

## Game Features

* **Two Official Deck Editions:**
  * **Standard Cosmic Edition (`105` cards, 2–6 players):** 7 stellar suits × 15 cards each ($\binom{7}{3} = 35$ unique 3-suit Sensor Pings × 3).
  * **Escape Pod Edition (`60` cards, 2–4 players):** 6 stellar suits × 10 cards each ($\binom{6}{3} = 20$ unique 3-suit Sensor Pings × 3).
* **Variants & Rules:**
  * **1v1 Duel Variant (automatic for 2 players):** 15-card Warp Vault target + **Chain Piracy** (successful Space Piracy grants an immediate extra turn).
  * **Hardcore Telemetry (optional):** Space Piracy requires calling the exact suit of the top card from its 3 Sensor Ping rings.
  * **Anti-Cheat State Redaction:** Clients receive a projected `ClientTableView` exposing only the top card's 3-ring `SensorPing` and encrypted `WarpVaultCount` — never upcoming deck front suits or vaulted card identities.
* **Pure-SVG Vector Card Art (~7 KB, zero raster images):**
  * All 7 celestial suits (**Red Giant**, **Solar Flare**, **Main Sequence Star**, **Emerald Nebula**, **Blue Supergiant**, **Quasar**, **Pulsar**) use colorblind-accessible geometric silhouettes and short-codes in an inlined `<StellarAtlasSprite />` for minimal download size and razor-sharp scaling.
  * 3-stage turn choreography (Deck flip → Target Sector Bay arrival → Vault/Piracy transfer) and optional live **Sensor Ping Probability HUD** (`33%` / `67%` / `100%`).
* **Offline Practice & Multiplayer:**
  * Play online over SignalR (guest JWT sessions or registered accounts) or practice offline against the probability-aware `StellarMantisBot` (1v1 Duel or 4-Player Cosmic Skirmish).
* **SQLite Observability & Admin Console:**
  * Non-blocking batched SQLite logging (`ObservabilityLogs` table) via `SqliteObservabilitySink` + `SqliteLoggerProvider` with `Activity.Current?.Id` correlation IDs.
  * Blazor Admin Web App with live metrics, active room inspector, moderation, global announcements, and filterable **SQLite Observability Logs** (`/logs`).

---

## Repository Structure

```text
stackOrBorrow/
├── docs/
│   └── stellar-mantis-implementation-plan.md
│
├── shared/
│   ├── StackOrBorrow.Core/              # Pure .NET 10 engine, combinatorial deck, redaction projector, StellarMantisBot
│   ├── StackOrBorrow.Core.Tests/        # xUnit tests for deck math, rules, edge cases, card conservation & bot
│   └── StackOrBorrow.Contracts/         # Shared DTOs & strongly typed SignalR hub interfaces
│
├── server/
│   ├── StackOrBorrow.Server.sln
│   ├── StackOrBorrow.Server.Api/        # ASP.NET Core .NET 10: Room Manager, REST API, SignalR Hubs, SQLite Observability
│   ├── StackOrBorrow.Server.Admin/      # Blazor Web App (.NET 10): Admin Dashboard, Rooms, Moderation, /logs viewer
│   └── StackOrBorrow.Server.Tests/      # xUnit integration tests for rooms, concurrency, redaction & SQLite logging
│
└── client/
    ├── StackOrBorrow.Client.sln
    ├── StackOrBorrow.Client.App/        # Blazor + ElectronNET.Core.AspNet (.NET 10) desktop app with pure-SVG art
    └── StackOrBorrow.Client.Tests/      # bUnit SVG component tests, probability HUD & settings persistence tests
```

---

## Prerequisites

* **.NET 10 SDK**
* **Node.js 22+** *(for Electron.NET desktop packaging)*

---

## Build & Test

```bash
# Server Manager + Shared Core tests
dotnet build server/StackOrBorrow.Server.sln
dotnet test server/StackOrBorrow.Server.sln

# Electron Client + Shared Core + bUnit tests
dotnet build client/StackOrBorrow.Client.sln
dotnet test client/StackOrBorrow.Client.sln
```

---

## Running Locally (Server + Admin + 2 Clients)

Run each process in its own terminal:

```bash
# 1. Server API (Development mode seeds admin account: admin / AdminPassword123!)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project server/StackOrBorrow.Server.Api --urls http://localhost:5000

# 2. Admin Web UI (http://localhost:5003 — includes /logs SQLite observability viewer)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project server/StackOrBorrow.Server.Admin --urls http://localhost:5003

# 3. Game Client 1 (http://localhost:5001)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project client/StackOrBorrow.Client.App --urls http://localhost:5001 --GameClient:DefaultServerUrl=http://localhost:5000

# 4. Game Client 2 (http://localhost:5002)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project client/StackOrBorrow.Client.App --urls http://localhost:5002 --GameClient:DefaultServerUrl=http://localhost:5000
```
