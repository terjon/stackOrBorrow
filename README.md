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
* **Offline Practice, Multiplayer & Multi-Session Web Hosting:**
  * Play online over SignalR (guest JWT sessions or registered accounts) or practice offline against the probability-aware `StellarMantisBot` (1v1 Duel or 4-Player Cosmic Skirmish).
  * **Container / Browser Multi-Session Ready:** When hosted in a browser or container (`!HybridSupport.IsElectronActive`), `StackOrBorrow.Client.App` scopes `GameHubClientService`, `ClientSettingsService` (in-memory with unique `Commander-XXX` defaults), and `DesktopNotificationService` per Blazor Server circuit — so **one** client instance/container serves many concurrent players across separate browsers or tabs. In Electron desktop mode, settings persist to disk per user.
* **SQLite Observability & Admin Console:**
  * Non-blocking batched SQLite logging (`ObservabilityLogs` table) via `SqliteObservabilitySink` + `SqliteLoggerProvider` with `Activity.Current?.Id` correlation IDs.
  * Blazor Admin Web App with live metrics, active room inspector, moderation, global announcements, and filterable **SQLite Observability Logs** (`/logs`).

---

## Repository Structure

```text
stackOrBorrow/
├── docs/
│   └── stellar-mantis-implementation-plan.md
├── scripts/
│   ├── setup-dev.sh                     # macOS & Linux prerequisite validator/installer
│   └── setup-dev.ps1                    # Windows (PowerShell) prerequisite validator/installer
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

## Prerequisites & Automated Dev Setup

The repository includes idempotent dev setup scripts under `scripts/` that validate your local environment, install any missing prerequisites, and restore NuGet packages for both solutions.

### What the Setup Scripts Check & Install

| Prerequisite | Purpose | macOS / Linux (`setup-dev.sh`) | Windows (`setup-dev.ps1`) |
| :--- | :--- | :--- | :--- |
| **Git** | Source control | Checks presence (warns if missing) | Checks presence (warns if missing) |
| **.NET 10 SDK** | Build/test Server, Admin, Core & Client | Official `dotnet-install.sh --channel 10.0` → `~/.dotnet` | `winget` (`Microsoft.DotNet.SDK.10`) with fallback to `dotnet-install.ps1` |
| **Node.js 22+** | Electron.NET desktop packaging | Homebrew (`node@22`) on macOS, or user-local `nvm` on Linux/macOS | `winget` (`OpenJS.NodeJS.LTS`) |
| **ElectronNET.CLI** | `electronize` desktop packager | `dotnet tool install --global ElectronNET.CLI` | `dotnet tool install --global ElectronNET.CLI` |
| **Solution Restore** | Restores Server & Client NuGet packages | `dotnet restore` on both `.sln` files | `dotnet restore` on both `.sln` files |

### Usage

#### macOS & Linux
```bash
# Validate, install any missing prerequisites, and restore both solutions
./scripts/setup-dev.sh

# Validate prerequisites only (exits non-zero if anything is missing; makes no changes)
./scripts/setup-dev.sh --check-only

# Install missing prerequisites without running dotnet restore
./scripts/setup-dev.sh --skip-restore
```

#### Windows (PowerShell)
```powershell
# Validate, install any missing prerequisites, and restore both solutions
.\scripts\setup-dev.ps1

# Validate prerequisites only (exits non-zero if anything is missing; makes no changes)
.\scripts\setup-dev.ps1 -CheckOnly

# Install missing prerequisites without running dotnet restore
.\scripts\setup-dev.ps1 -SkipRestore
```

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

## Running Locally (Server + Admin + Multi-Session Client)

Run each process in its own terminal. You only need **one** Game Client instance — open multiple browser tabs to `http://localhost:5001` and each tab automatically gets its own isolated session (`Commander-XXX` identity, guest JWT, and SignalR connection):

```bash
# 1. Server API (Development mode seeds admin account: admin / AdminPassword123!)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project server/StackOrBorrow.Server.Api --urls http://localhost:5000

# 2. Admin Web UI (http://localhost:5003 — includes /logs SQLite observability viewer)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project server/StackOrBorrow.Server.Admin --urls http://localhost:5003

# 3. Game Client (http://localhost:5001 — open 2+ browser tabs for local multiplayer)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project client/StackOrBorrow.Client.App --urls http://localhost:5001 --GameClient:DefaultServerUrl=http://localhost:5000
```
