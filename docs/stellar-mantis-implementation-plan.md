# Implementation Plan: Stellar Mantis (Cosmic Edition) in Stack Or Borrow

This plan details how to adapt and build **Stellar Mantis: Cosmic Edition** inside the scaffolded **Stack Or Borrow** solutions (`shared/`, `server/StackOrBorrow.Server.sln`, and `client/StackOrBorrow.Client.sln`), using **pure SVG vector graphics** for all card art and UI iconography to keep the client download size minimal.

---

## 1. Architectural Alignment & Key Changes

The scaffolded platform already provides the multi-room server, SignalR hubs, admin UI, and Electron + Blazor desktop shell. Implementing **Stellar Mantis: Cosmic Edition** requires replacing the placeholder rummy-style `StackOrBorrow.Core` mechanics with the exact Telemetry Card, Sensor-Ping, Harvest, and Space Piracy rules—while introducing **server-side state redaction** to protect hidden information.

> [!IMPORTANT]
> **Anti-Cheat / Hidden Information Security**
> In Stellar Mantis, two pieces of state are strictly hidden from players:
> 1. The **front suit** of every face-down card in the Deep Space Deck (players may only see the **3-ring Sensor Ping** on the top card's back).
> 2. The **suits inside each player's Warp Vault** (players may only know the **total vaulted card count**).
>
> The server will maintain the authoritative full `TableState`, but all SignalR broadcasts to clients will transmit a redacted `ClientTableView` projection so a modified client cannot inspect upcoming cards or vaulted suits.

```mermaid
flowchart LR
    FullState["Authoritative TableState (Server Only)\nFull DrawPile + Full WarpVaults"] --> Projector["TableViewProjector"]
    Projector -->|"Redacted ClientTableView"| Clients["Electron Clients (SignalR)"]
    FullState -->|"Admin-Only Inspection"| Admin["Server.Admin UI"]
```

---

## 2. Phase 1: Shared Core Engine (`shared/StackOrBorrow.Core`)

### 2.1 Domain Models
Replace the placeholder playing-card models with Stellar Mantis cosmic domain types:

| New Type | Replaces | Description |
| :--- | :--- | :--- |
| `StellarSuit` (enum) | `CardSuit` / `CardRank` | 7 suits: `RedGiant`, `SolarFlare`, `MainSequenceStar`, `EmeraldNebula`, `BlueSupergiant`, `Quasar`, `Pulsar`. |
| `SensorPing` (record) | *(new)* | Ordered triple of 3 distinct `StellarSuit`s displayed on a card's back (`Suit1`, `Suit2`, `Suit3`), with helper `Contains(StellarSuit)`. |
| `TelemetryCard` (record) | `Card` | `CardId`, `StellarSuit FrontSuit`, `SensorPing BackPing`. Enforces invariant `BackPing.Contains(FrontSuit)`. |
| `SectorStack` (record) | `MatchedStack` | A commander's face-up stack of matching `TelemetryCard`s for one `StellarSuit` in their Sector Bay. |
| `CommanderSeat` (record) | `PlayerSeat` | `PlayerId`, `DisplayName`, `IReadOnlyList<SectorStack> SectorBay`, `IReadOnlyList<TelemetryCard> WarpVault`, `IsConnected`, `IsBot`. |
| `DeckEdition` (enum) | *(new)* | `Standard105` (7 suits, 15 each, 2–6 players) or `EscapePod60` (6 suits, 10 each, 2–4 players). |
| `CosmicRuleOptions` (record) | `GameRuleOptions` | `DeckEdition`, `MinPlayers` (2), `MaxPlayers` (6 or 4), `InitialSectorCards` (4), `WinningVaultCount` (10 standard / 15 in 1v1), `EnableDuelChainPiracy` (auto-true for 2 players), `HardcoreTelemetry` (bool). |
| `TableState` (record) | `TableState` | Authoritative state: `GameId`, `Commanders`, `CurrentCommanderIndex`, `Phase` (`WaitingForPlayers`, `AwaitingManeuver`, `GameOver`), `DeepSpaceDeck`, `TurnNumber`, `Rules`, `LastRevealedCard`, `WinnerPlayerId`, `IsDraw`. |
| `ClientTableView` & `CommanderPublicView` | *(new)* | Redacted snapshot for clients: `TopCardSensorPing` (3 suits or `null`), `DeepSpaceDeckCount`, `LastRevealedCard`, and each commander's face-up `SectorBay` + `WarpVaultCount` (no vault suits leaked). |

### 2.2 Combinatorial Deck Generator (`DeepSpaceDeckBuilder`)
* **Standard Edition (105 cards):** Generate all $\binom{7}{3} = 35$ unique 3-suit `SensorPing` combinations. For each combination, emit **3 `TelemetryCard`s**—one with each of its 3 suits as `FrontSuit` ($35 \times 3 = 105$, exactly 15 cards per suit).
* **Escape Pod Edition (60 cards):** Use the first 6 suits to generate all $\binom{6}{3} = 20$ unique 3-suit combinations $\times 3 = 60$ cards (exactly 10 cards per suit).
* **Mission Setup:** Deal **4 face-up cards** to each commander's Sector Bay (automatically grouping matching suits into `SectorStack`s); place remaining cards into `DeepSpaceDeck`.

### 2.3 Maneuvers (Actions) & Domain Events
Replace the 5 rummy actions with the 2 single-step Cosmic maneuvers in `GameAction.cs`:
* **`HarvestAction(string PlayerId)`**
  * Flips top card of `DeepSpaceDeck` into active commander's Sector Bay.
  * **Match:** Drawn card + all matching cards in own Sector Bay move to `WarpVault`.
  * **Miss:** Drawn card remains face up in own Sector Bay.
  * Ends turn (unless win condition triggers).
* **`SpacePiracyAction(string PlayerId, string TargetPlayerId, StellarSuit? CalledSuit = null)`**
  * Validates `TargetPlayerId != PlayerId` and (if `HardcoreTelemetry` is enabled) `CalledSuit` is non-null and present in `TopCardSensorPing`.
  * Flips top card of `DeepSpaceDeck` into rival's Sector Bay.
  * **Match** (revealed `FrontSuit` exists in rival's Sector Bay, and matches `CalledSuit` when `HardcoreTelemetry` is on): Tractor-beam drawn card + all matching rival cards into active commander's **Sector Bay**.
    * If `EnableDuelChainPiracy` is active (1v1 Duel Variant): active commander keeps the turn (`ExtraTurnGrantedEvent`).
    * Otherwise: turn advances clockwise.
  * **Miss:** Drawn card stays face up in rival's Sector Bay as uncharted salvage; turn advances.
* **Domain Events (`GameEvent.cs`):** `CardRevealedEvent`, `CardsVaultedEvent`, `HarvestMissedEvent`, `CardsPiratedEvent`, `RaidFailedEvent`, `ExtraTurnGrantedEvent`, `TurnAdvancedEvent`, `DeckDepletedEvent`, `GameWonEvent`.

### 2.4 Win & End-Game Resolution
1. **Vault Threshold Win:** First commander reaching `WarpVault.Count >= Rules.WinningVaultCount` (10 standard, 15 in 1v1 Duel) wins immediately.
2. **Empty Sector Bay:** Allowed; commander may still Harvest or launch Space Piracy normally.
3. **Deep Space Deck Depletion:** When `DeepSpaceDeck.Count == 0` and no one reached the threshold, highest `WarpVault.Count` wins. Tie-breaker: most total cards remaining in `SectorBay`.

### 2.5 Probability-Aware Practice AI (`StellarMantisBot`)
* Replaces `GreedyStackBot` using `ClientTableView` (so the bot plays fairly without peeking at the deck!).
* Evaluates hit probability from `TopCardSensorPing` (0/3, 1/3, 2/3, or 3/3 matching suits in each Sector Bay) and expected card haul:
  * Immediately Harvests if a match can win the game.
  * Prefers high-odds Space Piracy (especially 2/3 or 3/3) to build large stacks before Harvesting.
  * Avoids low-odds raids against frontrunners sitting near `WinningVaultCount - 2`.

### 2.6 Unit Tests (`StackOrBorrow.Core.Tests`)
* Verify exact deck math: 105 cards (35 unique pings $\times$ 3, 15 per suit) and 60 cards (20 unique pings $\times$ 3, 10 per suit).
* Verify `Harvest` match (vaults drawn + stack) and miss (adds to own Sector Bay).
* Verify `SpacePiracy` hit (transfers to raider's Sector Bay, not Warp Vault) and miss (leaves salvage in rival's Sector Bay).
* Verify empty Sector Bay continuation, deck depletion + Sector Bay tie-breaker, 1v1 Duel Variant (15-card goal + chained piracy extra turn), and Hardcore Telemetry exact-suit call validation.
* Verify `TableViewProjector` never leaks `DeepSpaceDeck` front suits or `WarpVault` card lists.

---

## 3. Phase 2: Contracts & Server Solution (`shared/StackOrBorrow.Contracts` & `server/`)

1. **`StackOrBorrow.Contracts` Updates:**
   * Update `RoomDetailDto`, `ActionResultDto`, and `IGameRoomHubClient.TableStateUpdatedAsync` to carry `ClientTableView` instead of raw `TableState`.
   * Update `CreateRoomRequest` to accept `CosmicRuleOptions` (deck edition, 2–6 player cap, Hardcore Telemetry toggle).
   * Rename/extend `NotificationType` to include `SectorPirated` and `ExtraTurnGranted`.
2. **`StackOrBorrow.Server.Api` Updates:**
   * Update `RoomManagerService` to project `ClientTableView` via `TableViewProjector` on every room/move response.
   * Update `GameRoomHub` to push targeted `Clients.User(victimId)` notifications when a commander's Sector Bay is pirated, and `TurnStarted` when the next commander's turn begins.
   * Keep full unredacted `TableState` accessible only to `AdminController` / `AdminHub` for diagnostics and replay logs.
3. **`StackOrBorrow.Server.Admin` & `StackOrBorrow.Server.Tests`:**
   * Update room inspector in `Rooms.razor` to display deck edition, remaining Deep Space Deck count, and commander vault counts.
   * Update `RoomManagerServiceTests` for 2–6 player rooms, Harvest/Piracy authoritative validation, and redacted client view checks.

---

## 4. Phase 3: Pure-SVG Vector Art System (`client/StackOrBorrow.Client.App`)

To keep the standalone Electron bundle minimal and razor-sharp at any DPI/window scale, **all card art, icons, and table motifs will be pure vector SVG + CSS (zero raster assets)**.

### 4.1 Vector Asset Architecture
* **Central SVG Symbol Sprite (`wwwroot/svg/stellar-atlas.svg`):**
  * Single lightweight file (< 20 KB uncompressed) containing `<symbol id="suit-...">` definitions for all 7 celestial phenomena, designed with **distinct geometric silhouettes** so the game is naturally **colorblind-accessible**:
    1. **Red Giant** (`#EF4444` / `#FCA5A5`): pulsing coronal plasma rings + flared perimeter.
    2. **Solar Flare** (`#F97316` / `#FDBA74`): solar core with twin sweeping magnetic prominence loops.
    3. **Main-Sequence Star** (`#EAB308` / `#FEF08A`): symmetric 8-point radiant star.
    4. **Emerald Nebula** (`#10B981` / `#6EE7B7`): layered swirling cosmic cloud curves + micro-star dots.
    5. **Blue Supergiant** (`#3B82F6` / `#93C5FD`): bright core with long 4-axis diffraction spikes.
    6. **Quasar** (`#8B5CF6` / `#C4B5FD`): tilted accretion disk with twin relativistic polar jets.
    7. **Pulsar** (`#EC4899` / `#F9A8D4`): compact neutron core with sweeping lighthouse beam cones.
  * Also includes vector icons for the **Warp Vault** (hexagonal containment lock), **Tractor Beam** (piracy reticle), and **System Tray** icon.
* **Reusable Vector Card Components:**
  * **`TelemetryCardFront.razor`**: Pure SVG `<svg viewBox="0 0 140 200">` scanner readout frame with suit color gradients, corner mini-glyphs, centered `<use href="svg/stellar-atlas.svg#suit-..." />`, and subtle telemetry HUD grid lines.
  * **`SensorPingCardBack.razor`**: Pure SVG `<svg viewBox="0 0 140 200">` rendering **3 concentric/orbital colored rings** dynamically styled from the card's `SensorPing` (`Suit1`, `Suit2`, `Suit3`), with small geometric suit pips along each ring for instant colorblind readability.
  * **3D Flip & Tractor-Beam CSS Animations (`wwwroot/css/app.css`)**: Pure CSS `transform-style: preserve-3d` flip transition when the top card is revealed, plus glowing SVG border pulse on matching stacks.

---

## 5. Phase 4: Client Gameplay UI, Odds HUD & Tests (`client/`)

1. **`LocalMovePreviewService` (Tactical Sensor Odds):**
   * Given `ClientTableView` and `TopCardSensorPing`, computes:
     * **Harvest odds:** how many of the 3 ping suits are in the active commander's Sector Bay (`0/3` = 0%, `1/3` = 33%, `2/3` = 67%, `3/3` = 100%) and the exact number of cards that would be vaulted per suit.
     * **Space Piracy odds per rival:** match count (`0/3`–`3/3`) and potential haul size per rival commander.
   * Respects a new `ShowProbabilityHelper` toggle in `ClientSettings` / `Settings.razor`.
2. **`GameTable.razor` Redesign (Cosmic Command Bridge):**
   * **Top / Sides:** Rival `SectorBayView` panels showing staggered face-up `SectorStack`s + encrypted `WarpVaultView` badge (count only). Clicking a rival triggers **Space Piracy** (or opens a quick 3-suit picker when `HardcoreTelemetry` is enabled).
   * **Center:** **Deep Space Deck** displaying the live `SensorPingCardBack` (3 orbital rings) + deck count, alongside the animated **Last Revealed Card** readout and a primary **Harvest** button.
   * **Bottom:** Active commander's `SectorBayView` and `WarpVaultView` (progress bar toward 10 or 15 vaulted cards), plus compact flight log / chat drawer.
   * **Offline Practice Mode (`/table/practice`):** Supports 1v1 Duel or 4-player Cosmic skirmish against `StellarMantisBot`.
3. **`Lobby.razor` Updates:**
   * Room creation controls for `DeckEdition` (`Standard 105 (2–6p)` vs `Escape Pod 60 (2–4p)`), max players, and `Hardcore Telemetry` variant toggle.
4. **bUnit & Client Tests (`StackOrBorrow.Client.Tests`):**
   * Verify `SensorPingCardBack` renders 3 orbital rings matching the card's `SensorPing`.
   * Verify `TelemetryCardFront` renders the correct `<use>` vector symbol for all 7 `StellarSuit`s.
   * Verify `LocalMovePreviewService` probability calculations (0%, 33.3%, 66.7%, 100%) for Harvest and Space Piracy.

---

## 6. Verification Plan

1. **Core & Server Tests:** Once `.NET 10 SDK` is available, run `dotnet test server/StackOrBorrow.Server.sln` to execute all combinatorial deck, rule-edge-case, redaction, and multi-room concurrency tests.
2. **Client & bUnit Tests:** Run `dotnet test client/StackOrBorrow.Client.sln` to verify SVG card rendering, probability preview math, and client state transitions.
3. **Bundle Size Check:** Confirm `wwwroot/svg/stellar-atlas.svg` and card components use zero raster images and remain under ~25 KB total for all card art.
