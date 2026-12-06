/*
 * File: StackOrBorrowEngineTests.cs
 * Purpose: Comprehensive unit tests for StackOrBorrowEngine covering match setup, maneuvers, validation, tie-breakers, and invariants.
 * Structure:
 *   - Match setup tests: Standard 3-player deal, 2-player duel rules, and EscapePod60 player count limits
 *   - Maneuver & variant tests: Harvest hits/misses, Space Piracy hits/misses, 1v1 Duel Chain Piracy extra turns, and Hardcore Telemetry suit calls
 *   - Victory & validation tests: Vault threshold wins, deck-depletion tie-breakers/draws, out-of-turn/edge-case rejections, and 105-card conservation in full bot simulations
 */
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;
using Xunit;

namespace StackOrBorrow.Core.Tests;

public sealed class StackOrBorrowEngineTests
{
    private readonly StackOrBorrowEngine _engine = new();

    private static TelemetryCard MakeCard(string id, StellarSuit front, StellarSuit s2, StellarSuit s3) =>
        new(id, front, new SensorPing(front, s2, s3));

    [Fact]
    public void CreateNewGame_Standard3Players_Deals4SectorCardsEachAndSets10VaultTarget()
    {
        var state = _engine.CreateNewGame(
            "mission-1",
            [("p1", "Nova", false), ("p2", "Orion", false), ("p3", "Vega", false)],
            new CosmicRuleOptions(DeckEdition.Standard105),
            shuffleSeed: 42);

        Assert.Equal(TurnPhase.AwaitingManeuver, state.Phase);
        Assert.Equal(3, state.Commanders.Count);
        Assert.All(state.Commanders, c => Assert.Equal(4, c.SectorBayCardCount));
        Assert.All(state.Commanders, c => Assert.Equal(0, c.WarpVaultCount));
        Assert.Equal(105 - 12, state.DeepSpaceDeck.Count);
        Assert.Equal(10, state.WinningVaultTarget);
        Assert.False(state.DuelChainPiracyActive);
    }

    [Fact]
    public void CreateNewGame_2PlayerDuel_AutoEnables15VaultTargetAndChainPiracy()
    {
        var state = _engine.CreateNewGame(
            "duel-1",
            [("p1", "Nova", false), ("p2", "Orion", false)],
            shuffleSeed: 7);

        Assert.Equal(15, state.WinningVaultTarget);
        Assert.True(state.DuelChainPiracyActive);
        Assert.Equal(105 - 8, state.DeepSpaceDeck.Count);
    }

    [Fact]
    public void CreateNewGame_EscapePod60_RejectsMoreThan4Players()
    {
        var fivePlayers = Enumerable.Range(1, 5).Select(i => ($"p{i}", $"Cmdr{i}", false)).ToList();

        Assert.Throws<ArgumentException>(() =>
            _engine.CreateNewGame("too-many", fivePlayers, new CosmicRuleOptions(DeckEdition.EscapePod60)));
    }

    [Fact]
    public void Harvest_WhenCardMatchesSectorBay_TransfersDrawnAndMatchingStackToWarpVault()
    {
        var c1 = MakeCard("c1", StellarSuit.Quasar, StellarSuit.RedGiant, StellarSuit.Pulsar);
        var c2 = MakeCard("c2", StellarSuit.Quasar, StellarSuit.BlueSupergiant, StellarSuit.SolarFlare);
        var topDeck = MakeCard("top", StellarSuit.Quasar, StellarSuit.EmeraldNebula, StellarSuit.RedGiant);
        var nextDeck = MakeCard("next", StellarSuit.RedGiant, StellarSuit.SolarFlare, StellarSuit.Pulsar);

        var state = new TableState(
            "harvest-hit",
            [
                new CommanderSeat("p1", "Nova", [new SectorStack(StellarSuit.Quasar, [c1, c2])], []),
                new CommanderSeat("p2", "Orion", [], []),
                new CommanderSeat("p3", "Vega", [], [])
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: [topDeck, nextDeck],
            TurnNumber: 1,
            Rules: new CosmicRuleOptions());

        var result = _engine.ApplyAction(state, new HarvestAction("p1"));

        Assert.True(result.Success);
        Assert.Equal(3, result.State.Commanders[0].WarpVaultCount);
        Assert.Equal(0, result.State.Commanders[0].SectorBayCardCount);
        Assert.Equal("p2", result.State.CurrentCommander.PlayerId);
        Assert.Contains(result.Events, e => e is CardsVaultedEvent { VaultedCardCount: 3, NewTotalVaultCount: 3 });
        Assert.Contains(result.Events, e => e is TurnAdvancedEvent { NextPlayerId: "p2" });
    }

    [Fact]
    public void Harvest_WhenCardDoesNotMatch_LeavesCardInOwnSectorBayAndAdvancesTurn()
    {
        var c1 = MakeCard("c1", StellarSuit.Quasar, StellarSuit.RedGiant, StellarSuit.Pulsar);
        var topDeck = MakeCard("top", StellarSuit.EmeraldNebula, StellarSuit.RedGiant, StellarSuit.SolarFlare);
        var nextDeck = MakeCard("next", StellarSuit.RedGiant, StellarSuit.SolarFlare, StellarSuit.Pulsar);

        var state = new TableState(
            "harvest-miss",
            [
                new CommanderSeat("p1", "Nova", [new SectorStack(StellarSuit.Quasar, [c1])], []),
                new CommanderSeat("p2", "Orion", [], []),
                new CommanderSeat("p3", "Vega", [], [])
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: [topDeck, nextDeck],
            TurnNumber: 1,
            Rules: new CosmicRuleOptions());

        var result = _engine.ApplyAction(state, new HarvestAction("p1"));

        Assert.True(result.Success);
        Assert.Equal(0, result.State.Commanders[0].WarpVaultCount);
        Assert.Equal(2, result.State.Commanders[0].SectorBayCardCount);
        Assert.True(result.State.Commanders[0].HasSuitInSectorBay(StellarSuit.EmeraldNebula));
        Assert.Equal("p2", result.State.CurrentCommander.PlayerId);
        Assert.Contains(result.Events, e => e is HarvestMissedEvent);
    }

    [Fact]
    public void SpacePiracy_WhenCardMatchesRivalBay_TransfersCardsToRaiderSectorBayNotVault()
    {
        var rivalCard1 = MakeCard("r1", StellarSuit.BlueSupergiant, StellarSuit.Quasar, StellarSuit.Pulsar);
        var rivalCard2 = MakeCard("r2", StellarSuit.BlueSupergiant, StellarSuit.RedGiant, StellarSuit.SolarFlare);
        var topDeck = MakeCard("top", StellarSuit.BlueSupergiant, StellarSuit.EmeraldNebula, StellarSuit.Quasar);
        var nextDeck = MakeCard("next", StellarSuit.RedGiant, StellarSuit.SolarFlare, StellarSuit.Pulsar);

        var state = new TableState(
            "piracy-hit",
            [
                new CommanderSeat("p1", "Nova", [], []),
                new CommanderSeat("p2", "Orion", [new SectorStack(StellarSuit.BlueSupergiant, [rivalCard1, rivalCard2])], []),
                new CommanderSeat("p3", "Vega", [], [])
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: [topDeck, nextDeck],
            TurnNumber: 1,
            Rules: new CosmicRuleOptions());

        var result = _engine.ApplyAction(state, new SpacePiracyAction("p1", "p2"));

        Assert.True(result.Success);
        Assert.Equal(0, result.State.Commanders[0].WarpVaultCount);
        Assert.Equal(3, result.State.Commanders[0].GetStack(StellarSuit.BlueSupergiant)?.Count);
        Assert.Equal(0, result.State.Commanders[1].SectorBayCardCount);
        Assert.Equal("p2", result.State.CurrentCommander.PlayerId);
        Assert.Contains(result.Events, e => e is CardsPiratedEvent { RaiderPlayerId: "p1", VictimPlayerId: "p2", StolenCardCount: 3 });
    }

    [Fact]
    public void SpacePiracy_WhenMiss_LeavesCardAsSalvageInRivalSectorBay()
    {
        var rivalCard = MakeCard("r1", StellarSuit.RedGiant, StellarSuit.Quasar, StellarSuit.Pulsar);
        var topDeck = MakeCard("top", StellarSuit.Pulsar, StellarSuit.RedGiant, StellarSuit.Quasar);
        var nextDeck = MakeCard("next", StellarSuit.SolarFlare, StellarSuit.RedGiant, StellarSuit.Quasar);

        var state = new TableState(
            "piracy-miss",
            [
                new CommanderSeat("p1", "Nova", [], []),
                new CommanderSeat("p2", "Orion", [new SectorStack(StellarSuit.RedGiant, [rivalCard])], []),
                new CommanderSeat("p3", "Vega", [], [])
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: [topDeck, nextDeck],
            TurnNumber: 1,
            Rules: new CosmicRuleOptions());

        var result = _engine.ApplyAction(state, new SpacePiracyAction("p1", "p2"));

        Assert.True(result.Success);
        Assert.Equal(0, result.State.Commanders[0].SectorBayCardCount);
        Assert.Equal(2, result.State.Commanders[1].SectorBayCardCount);
        Assert.True(result.State.Commanders[1].HasSuitInSectorBay(StellarSuit.Pulsar));
        Assert.Contains(result.Events, e => e is RaidFailedEvent);
    }

    [Fact]
    public void DuelVariant_SuccessfulSpacePiracy_GrantsImmediateExtraTurn()
    {
        var rivalCard = MakeCard("r1", StellarSuit.SolarFlare, StellarSuit.RedGiant, StellarSuit.Quasar);
        var topDeck = MakeCard("top", StellarSuit.SolarFlare, StellarSuit.RedGiant, StellarSuit.Quasar);
        var nextDeck = MakeCard("next", StellarSuit.Pulsar, StellarSuit.RedGiant, StellarSuit.Quasar);

        var state = new TableState(
            "duel-chain",
            [
                new CommanderSeat("p1", "Nova", [], []),
                new CommanderSeat("p2", "Orion", [new SectorStack(StellarSuit.SolarFlare, [rivalCard])], [])
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: [topDeck, nextDeck],
            TurnNumber: 1,
            Rules: new CosmicRuleOptions());

        var result = _engine.ApplyAction(state, new SpacePiracyAction("p1", "p2"));

        Assert.True(result.Success);
        Assert.Equal("p1", result.State.CurrentCommander.PlayerId);
        Assert.Contains(result.Events, e => e is ExtraTurnGrantedEvent { PlayerId: "p1" });
    }

    [Fact]
    public void HardcoreTelemetry_RequiresExactSuitCall_AndFailsRaidOnWrongSuitCall()
    {
        var rivalSolar = MakeCard("r1", StellarSuit.SolarFlare, StellarSuit.RedGiant, StellarSuit.Quasar);
        var rivalQuasar = MakeCard("r2", StellarSuit.Quasar, StellarSuit.RedGiant, StellarSuit.SolarFlare);
        var topDeck = MakeCard("top", StellarSuit.SolarFlare, StellarSuit.Quasar, StellarSuit.RedGiant);
        var nextDeck = MakeCard("next", StellarSuit.Pulsar, StellarSuit.RedGiant, StellarSuit.Quasar);

        var state = new TableState(
            "hardcore",
            [
                new CommanderSeat("p1", "Nova", [], []),
                new CommanderSeat("p2", "Orion",
                    [
                        new SectorStack(StellarSuit.SolarFlare, [rivalSolar]),
                        new SectorStack(StellarSuit.Quasar, [rivalQuasar])
                    ], []),
                new CommanderSeat("p3", "Vega", [], [])
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: [topDeck, nextDeck],
            TurnNumber: 1,
            Rules: new CosmicRuleOptions(HardcoreTelemetry: true));

        // Missing called suit is invalid
        var missingCall = _engine.ApplyAction(state, new SpacePiracyAction("p1", "p2"));
        Assert.False(missingCall.Success);
        Assert.Equal("CALLED_SUIT_REQUIRED", missingCall.Validation.ErrorCode);

        // Suit not on sensor ping is invalid
        var invalidCall = _engine.ApplyAction(state, new SpacePiracyAction("p1", "p2", StellarSuit.Pulsar));
        Assert.False(invalidCall.Success);
        Assert.Equal("INVALID_CALLED_SUIT", invalidCall.Validation.ErrorCode);

        // Wrong suit call (Quasar instead of SolarFlare) fails even though rival holds SolarFlare!
        var wrongCall = _engine.ApplyAction(state, new SpacePiracyAction("p1", "p2", StellarSuit.Quasar));
        Assert.True(wrongCall.Success);
        Assert.Contains(wrongCall.Events, e => e is RaidFailedEvent { CalledSuit: StellarSuit.Quasar });
        Assert.Equal(3, wrongCall.State.Commanders[1].SectorBayCardCount);

        // Exact suit call succeeds
        var exactCall = _engine.ApplyAction(state, new SpacePiracyAction("p1", "p2", StellarSuit.SolarFlare));
        Assert.True(exactCall.Success);
        Assert.Contains(exactCall.Events, e => e is CardsPiratedEvent { Suit: StellarSuit.SolarFlare, StolenCardCount: 2 });
    }

    [Fact]
    public void Harvest_ReachingWinningVaultTarget_EndsGameImmediately()
    {
        var existingVault = Enumerable.Range(1, 8)
            .Select(i => MakeCard($"v{i}", StellarSuit.RedGiant, StellarSuit.SolarFlare, StellarSuit.Quasar))
            .ToList();
        var bayCard = MakeCard("b1", StellarSuit.Pulsar, StellarSuit.RedGiant, StellarSuit.Quasar);
        var topDeck = MakeCard("top", StellarSuit.Pulsar, StellarSuit.RedGiant, StellarSuit.Quasar);
        var nextDeck = MakeCard("next", StellarSuit.RedGiant, StellarSuit.SolarFlare, StellarSuit.Quasar);

        var state = new TableState(
            "win-vault",
            [
                new CommanderSeat("p1", "Nova", [new SectorStack(StellarSuit.Pulsar, [bayCard])], existingVault),
                new CommanderSeat("p2", "Orion", [], []),
                new CommanderSeat("p3", "Vega", [], [])
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: [topDeck, nextDeck],
            TurnNumber: 10,
            Rules: new CosmicRuleOptions());

        var result = _engine.ApplyAction(state, new HarvestAction("p1"));

        Assert.True(result.Success);
        Assert.Equal(TurnPhase.GameOver, result.State.Phase);
        Assert.Equal("p1", result.State.WinnerPlayerId);
        Assert.False(result.State.IsDraw);
        Assert.Equal(10, result.State.Commanders[0].WarpVaultCount);
        Assert.Contains(result.Events, e => e is GameWonEvent { WinnerPlayerId: "p1", WinningVaultCount: 10 });
    }

    [Fact]
    public void DeckDepletion_BreaksVaultTieUsingSectorBayCardCount()
    {
        var v1 = Enumerable.Range(1, 5).Select(i => MakeCard($"v1-{i}", StellarSuit.RedGiant, StellarSuit.Quasar, StellarSuit.Pulsar)).ToList();
        var v2 = Enumerable.Range(1, 5).Select(i => MakeCard($"v2-{i}", StellarSuit.RedGiant, StellarSuit.Quasar, StellarSuit.Pulsar)).ToList();
        var p2Bay1 = MakeCard("b2-1", StellarSuit.Quasar, StellarSuit.RedGiant, StellarSuit.Pulsar);
        var p2Bay2 = MakeCard("b2-2", StellarSuit.SolarFlare, StellarSuit.RedGiant, StellarSuit.Pulsar);
        var lastCard = MakeCard("last", StellarSuit.EmeraldNebula, StellarSuit.RedGiant, StellarSuit.Pulsar);

        var state = new TableState(
            "deplete-tiebreak",
            [
                new CommanderSeat("p1", "Nova", [], v1),
                new CommanderSeat("p2", "Orion",
                    [
                        new SectorStack(StellarSuit.Quasar, [p2Bay1]),
                        new SectorStack(StellarSuit.SolarFlare, [p2Bay2])
                    ], v2),
                new CommanderSeat("p3", "Vega", [], [])
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: [lastCard],
            TurnNumber: 40,
            Rules: new CosmicRuleOptions());

        // p1 misses harvest -> p1 has 5 vault, 1 sector; p2 has 5 vault, 2 sector -> p2 wins tie-breaker!
        var result = _engine.ApplyAction(state, new HarvestAction("p1"));

        Assert.True(result.Success);
        Assert.Equal(TurnPhase.GameOver, result.State.Phase);
        Assert.Equal("p2", result.State.WinnerPlayerId);
        Assert.False(result.State.IsDraw);
        Assert.Contains(result.Events, e => e is DeckDepletedEvent { WinnerPlayerId: "p2", IsDraw: false });
    }

    [Fact]
    public void Validation_RejectsOutOfTurnAndSelfPiracy()
    {
        var state = _engine.CreateNewGame(
            "val-test",
            [("p1", "Nova", false), ("p2", "Orion", false)],
            shuffleSeed: 5);

        var outOfTurn = _engine.ValidateAction(state, new HarvestAction("p2"));
        Assert.False(outOfTurn.IsValid);
        Assert.Equal("NOT_YOUR_TURN", outOfTurn.ErrorCode);

        var selfPiracy = _engine.ValidateAction(state, new SpacePiracyAction("p1", "p1"));
        Assert.False(selfPiracy.IsValid);
        Assert.Equal("SELF_PIRACY", selfPiracy.ErrorCode);
    }

    [Fact]
    public void GetLegalActions_ReturnsHarvestAndRivalTargets()
    {
        var state = _engine.CreateNewGame(
            "legal-test",
            [("p1", "Nova", false), ("p2", "Orion", false), ("p3", "Vega", false)],
            shuffleSeed: 12);
        var view = TableViewProjector.Project(state);

        var legal = _engine.GetLegalActions(view, "p1");
        Assert.Equal(3, legal.Count);
        Assert.Single(legal.OfType<HarvestAction>());
        Assert.Equal(2, legal.OfType<SpacePiracyAction>().Count());

        Assert.Empty(_engine.GetLegalActions(view, "p2"));
    }

    [Fact]
    public void EmptySectorBay_CommanderCanStillHarvestAndLaunchSpacePiracy()
    {
        var rivalCard = MakeCard("r1", StellarSuit.Quasar, StellarSuit.RedGiant, StellarSuit.Pulsar);
        var topDeck = MakeCard("top", StellarSuit.Quasar, StellarSuit.RedGiant, StellarSuit.Pulsar);
        var nextDeck = MakeCard("next", StellarSuit.SolarFlare, StellarSuit.RedGiant, StellarSuit.Pulsar);

        var state = new TableState(
            "empty-bay",
            [
                new CommanderSeat("p1", "Nova", [], []),
                new CommanderSeat("p2", "Orion", [new SectorStack(StellarSuit.Quasar, [rivalCard])], []),
                new CommanderSeat("p3", "Vega", [], [])
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: [topDeck, nextDeck],
            TurnNumber: 4,
            Rules: new CosmicRuleOptions());

        var piracyResult = _engine.ApplyAction(state, new SpacePiracyAction("p1", "p2"));
        Assert.True(piracyResult.Success);
        Assert.Equal(2, piracyResult.State.Commanders[0].GetStack(StellarSuit.Quasar)?.Count);

        var harvestResult = _engine.ApplyAction(state, new HarvestAction("p1"));
        Assert.True(harvestResult.Success);
        Assert.Equal(1, harvestResult.State.Commanders[0].SectorBayCardCount);
    }

    [Fact]
    public void DeckDepletion_ExactTieInVaultAndSectorBay_EndsInDraw()
    {
        var v1 = Enumerable.Range(1, 4).Select(i => MakeCard($"v1-{i}", StellarSuit.RedGiant, StellarSuit.Quasar, StellarSuit.Pulsar)).ToList();
        var v2 = Enumerable.Range(1, 4).Select(i => MakeCard($"v2-{i}", StellarSuit.RedGiant, StellarSuit.Quasar, StellarSuit.Pulsar)).ToList();
        var p2Bay = MakeCard("b2", StellarSuit.SolarFlare, StellarSuit.RedGiant, StellarSuit.Pulsar);
        var lastCard = MakeCard("last", StellarSuit.EmeraldNebula, StellarSuit.RedGiant, StellarSuit.Pulsar);

        var state = new TableState(
            "deplete-draw",
            [
                new CommanderSeat("p1", "Nova", [], v1),
                new CommanderSeat("p2", "Orion", [new SectorStack(StellarSuit.SolarFlare, [p2Bay])], v2),
                new CommanderSeat("p3", "Vega", [], [])
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: [lastCard],
            TurnNumber: 50,
            Rules: new CosmicRuleOptions());

        // p1 misses harvest -> both p1 and p2 have 4 vault and 1 sector bay card -> exact draw!
        var result = _engine.ApplyAction(state, new HarvestAction("p1"));

        Assert.True(result.Success);
        Assert.Equal(TurnPhase.GameOver, result.State.Phase);
        Assert.True(result.State.IsDraw);
        Assert.Null(result.State.WinnerPlayerId);
        Assert.Contains(result.Events, e => e is DeckDepletedEvent { IsDraw: true, WinnerPlayerId: null });
    }

    [Fact]
    public void GameOver_RejectsFurtherActions()
    {
        var state = _engine.CreateNewGame(
            "gameover-reject",
            [("p1", "Nova", false), ("p2", "Orion", false)],
            shuffleSeed: 3) with
        {
            Phase = TurnPhase.GameOver,
            WinnerPlayerId = "p1"
        };

        var result = _engine.ApplyAction(state, new HarvestAction("p1"));
        Assert.False(result.Success);
        Assert.Equal("GAME_OVER", result.Validation.ErrorCode);
    }

    [Fact]
    public void FullSimulatedBotMatch_ConservesAll105CardsAndTerminatesCleanly()
    {
        var bot = new StackOrBorrow.Core.AI.StellarMantisBot();
        var state = _engine.CreateNewGame(
            "sim-4p",
            [
                ("b1", "Bot-1", true),
                ("b2", "Bot-2", true),
                ("b3", "Bot-3", true),
                ("b4", "Bot-4", true)
            ],
            new CosmicRuleOptions(DeckEdition.Standard105),
            shuffleSeed: 2026);

        var guard = 0;
        while (state.Phase == TurnPhase.AwaitingManeuver && guard++ < 200)
        {
            var view = TableViewProjector.Project(state);
            var activeId = view.CurrentCommander.PlayerId;
            var action = bot.ChooseNextAction(view, activeId);
            Assert.NotNull(action);

            var result = _engine.ApplyAction(state, action!);
            Assert.True(result.Success, result.Validation.ErrorMessage);
            state = result.State;

            // Strict card conservation invariant: Deck + all Sector Bays + all Warp Vaults == 105
            var totalCards = state.DeepSpaceDeck.Count
                + state.Commanders.Sum(c => c.SectorBayCardCount + c.WarpVaultCount);
            Assert.Equal(105, totalCards);
        }

        Assert.Equal(TurnPhase.GameOver, state.Phase);
        Assert.True(state.WinnerPlayerId is not null || state.IsDraw);
    }

    private sealed record UnknownTestAction(string PlayerId) : GameAction(PlayerId);

    [Fact]
    public void Validation_CoversWaitingPhaseEmptyDeckUnknownTargetAndUnknownAction()
    {
        var baseState = _engine.CreateNewGame("val-edge", [("p1", "Nova", false), ("p2", "Orion", false)], shuffleSeed: 19);

        var waiting = _engine.ValidateAction(baseState with { Phase = TurnPhase.WaitingForPlayers }, new HarvestAction("p1"));
        Assert.False(waiting.IsValid);
        Assert.Equal("INVALID_PHASE", waiting.ErrorCode);

        var emptyDeck = _engine.ValidateAction(baseState with { DeepSpaceDeck = [] }, new HarvestAction("p1"));
        Assert.False(emptyDeck.IsValid);
        Assert.Equal("EMPTY_DECK", emptyDeck.ErrorCode);

        var badTarget = _engine.ValidateAction(baseState, new SpacePiracyAction("p1", "nonexistent"));
        Assert.False(badTarget.IsValid);
        Assert.Equal("TARGET_NOT_FOUND", badTarget.ErrorCode);

        var unknown = _engine.ValidateAction(baseState, new UnknownTestAction("p1"));
        Assert.False(unknown.IsValid);
        Assert.Equal("UNKNOWN_ACTION", unknown.ErrorCode);

        var emptyView = TableViewProjector.Project(baseState with { DeepSpaceDeck = [] });
        Assert.Empty(_engine.GetLegalActions(emptyView, "p1"));
    }

    [Fact]
    public void DeckDepletion_SingleVaultLeaderWinsWithoutTieBreaker()
    {
        var v1 = Enumerable.Range(1, 6).Select(i => MakeCard($"v1-{i}", StellarSuit.RedGiant, StellarSuit.Quasar, StellarSuit.Pulsar)).ToList();
        var v2 = Enumerable.Range(1, 3).Select(i => MakeCard($"v2-{i}", StellarSuit.RedGiant, StellarSuit.Quasar, StellarSuit.Pulsar)).ToList();
        var lastCard = MakeCard("last", StellarSuit.EmeraldNebula, StellarSuit.RedGiant, StellarSuit.Pulsar);

        var state = new TableState(
            "deplete-clear-win",
            [
                new CommanderSeat("p1", "Nova", [], v1),
                new CommanderSeat("p2", "Orion", [], v2),
                new CommanderSeat("p3", "Vega", [], [])
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: [lastCard],
            TurnNumber: 45,
            Rules: new CosmicRuleOptions());

        var result = _engine.ApplyAction(state, new HarvestAction("p1"));

        Assert.True(result.Success);
        Assert.Equal(TurnPhase.GameOver, result.State.Phase);
        Assert.Equal("p1", result.State.WinnerPlayerId);
        Assert.False(result.State.IsDraw);
    }

    [Fact]
    public void DeepSpaceDeckBuilder_InvalidEdition_ThrowsArgumentOutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DeepSpaceDeckBuilder.GetSuitsForEdition((DeckEdition)99));
    }
}
