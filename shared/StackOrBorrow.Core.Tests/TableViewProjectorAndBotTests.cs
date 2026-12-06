/*
 * File: TableViewProjectorAndBotTests.cs
 * Purpose: Unit tests for anti-cheat state projection, polymorphic JSON serialization, and StellarMantisBot decision heuristics.
 * Structure:
 *   - TableViewProjector & serialization tests: Verifies hidden deck/vault redaction and GameAction/GameEvent JSON round-trips
 *   - StellarMantisBot strategy tests: Covers winning harvests, 3-of-3 piracy, Hardcore Telemetry suit calls, frontrunner avoidance, and idle guards
 *   - EscapePod60 simulation test: Confirms 60-card conservation and clean termination under Hardcore Telemetry
 */
using System.Text.Json;
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.AI;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Core.Serialization;
using Xunit;

namespace StackOrBorrow.Core.Tests;

public sealed class TableViewProjectorAndBotTests
{
    private readonly StackOrBorrowEngine _engine = new();

    [Fact]
    public void TableViewProjector_RedactsDeckFrontSuitsAndWarpVaultContents()
    {
        var state = _engine.CreateNewGame(
            "redact-1",
            [("p1", "Nova", false), ("p2", "Orion", false)],
            shuffleSeed: 77);

        var view = TableViewProjector.Project(state);

        Assert.Equal(state.TopDeckCard!.BackPing, view.TopCardSensorPing);
        Assert.Equal(state.DeepSpaceDeck.Count, view.DeepSpaceDeckCount);
        Assert.Equal(state.Commanders.Count, view.Commanders.Count);

        // Serialize ClientTableView and verify no Deck card IDs leak
        var json = JsonSerializer.Serialize(view, GameJsonSerializer.DefaultOptions);
        foreach (var deckCard in state.DeepSpaceDeck)
        {
            Assert.DoesNotContain(deckCard.CardId, json);
        }
    }

    [Fact]
    public void StellarMantisBot_PrioritizesGuaranteedWinningHarvest()
    {
        var bot = new StellarMantisBot();
        var ping = new SensorPing(StellarSuit.Quasar, StellarSuit.RedGiant, StellarSuit.Pulsar);
        var bayCards = new[]
        {
            new TelemetryCard("c1", StellarSuit.Quasar, ping),
            new TelemetryCard("c2", StellarSuit.Quasar, ping)
        };

        var view = new ClientTableView(
            GameId: "bot-win",
            Commanders:
            [
                new CommanderPublicView("bot", "Bot", [new SectorStack(StellarSuit.Quasar, bayCards)], WarpVaultCount: 8, IsConnected: true, IsBot: true),
                new CommanderPublicView("p1", "Nova", [new SectorStack(StellarSuit.RedGiant, [new TelemetryCard("r1", StellarSuit.RedGiant, ping)])], WarpVaultCount: 4, IsConnected: true, IsBot: false)
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            TopCardSensorPing: ping,
            DeepSpaceDeckCount: 30,
            TurnNumber: 12,
            Rules: new CosmicRuleOptions(WinningVaultCountOverride: 10),
            WinningVaultTarget: 10,
            DuelChainPiracyActive: false);

        var action = bot.ChooseNextAction(view, "bot");

        Assert.IsType<HarvestAction>(action);
    }

    [Fact]
    public void StellarMantisBot_ChoosesGuaranteed3Of3PiracyOver0Of3Harvest()
    {
        var bot = new StellarMantisBot();
        var ping = new SensorPing(StellarSuit.Quasar, StellarSuit.RedGiant, StellarSuit.Pulsar);

        var view = new ClientTableView(
            GameId: "bot-pirate",
            Commanders:
            [
                new CommanderPublicView("bot", "Bot", [], WarpVaultCount: 2, IsConnected: true, IsBot: true),
                new CommanderPublicView("p1", "Nova",
                    [
                        new SectorStack(StellarSuit.Quasar, [new TelemetryCard("r1", StellarSuit.Quasar, ping)]),
                        new SectorStack(StellarSuit.RedGiant, [new TelemetryCard("r2", StellarSuit.RedGiant, ping)]),
                        new SectorStack(StellarSuit.Pulsar, [new TelemetryCard("r3", StellarSuit.Pulsar, ping)])
                    ], WarpVaultCount: 2, IsConnected: true, IsBot: false)
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            TopCardSensorPing: ping,
            DeepSpaceDeckCount: 40,
            TurnNumber: 5,
            Rules: new CosmicRuleOptions(),
            WinningVaultTarget: 15,
            DuelChainPiracyActive: true);

        var action = bot.ChooseNextAction(view, "bot");

        var piracy = Assert.IsType<SpacePiracyAction>(action);
        Assert.Equal("p1", piracy.TargetPlayerId);
    }

    [Fact]
    public void PolymorphicSerialization_RoundTripsActionsAndEvents()
    {
        GameAction action = new SpacePiracyAction("p1", "p2", StellarSuit.Quasar);
        var actionJson = JsonSerializer.Serialize(action, GameJsonSerializer.DefaultOptions);
        var roundTrippedAction = JsonSerializer.Deserialize<GameAction>(actionJson, GameJsonSerializer.DefaultOptions);

        var piracy = Assert.IsType<SpacePiracyAction>(roundTrippedAction);
        Assert.Equal("p1", piracy.PlayerId);
        Assert.Equal("p2", piracy.TargetPlayerId);
        Assert.Equal(StellarSuit.Quasar, piracy.CalledSuit);

        GameEvent evt = new CardsPiratedEvent("p1", "p2", StellarSuit.Quasar, 3, DateTimeOffset.UtcNow);
        var evtJson = JsonSerializer.Serialize(evt, GameJsonSerializer.DefaultOptions);
        var roundTrippedEvt = JsonSerializer.Deserialize<GameEvent>(evtJson, GameJsonSerializer.DefaultOptions);

        var pirated = Assert.IsType<CardsPiratedEvent>(roundTrippedEvt);
        Assert.Equal(3, pirated.StolenCardCount);
    }

    [Fact]
    public void StellarMantisBot_HardcoreTelemetry_CallsBestMatchingRivalSuit()
    {
        var bot = new StellarMantisBot();
        var ping = new SensorPing(StellarSuit.Quasar, StellarSuit.RedGiant, StellarSuit.Pulsar);

        var view = new ClientTableView(
            GameId: "bot-hardcore",
            Commanders:
            [
                new CommanderPublicView("bot", "Bot", [], WarpVaultCount: 0, IsConnected: true, IsBot: true),
                new CommanderPublicView("p1", "Nova",
                    [
                        new SectorStack(StellarSuit.Quasar,
                        [
                            new TelemetryCard("q1", StellarSuit.Quasar, ping),
                            new TelemetryCard("q2", StellarSuit.Quasar, ping),
                            new TelemetryCard("q3", StellarSuit.Quasar, ping)
                        ]),
                        new SectorStack(StellarSuit.RedGiant,
                        [
                            new TelemetryCard("r1", StellarSuit.RedGiant, ping)
                        ])
                    ], WarpVaultCount: 2, IsConnected: true, IsBot: false)
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            TopCardSensorPing: ping,
            DeepSpaceDeckCount: 40,
            TurnNumber: 5,
            Rules: new CosmicRuleOptions(HardcoreTelemetry: true),
            WinningVaultTarget: 15,
            DuelChainPiracyActive: true);

        var action = bot.ChooseNextAction(view, "bot");

        var piracy = Assert.IsType<SpacePiracyAction>(action);
        Assert.Equal("p1", piracy.TargetPlayerId);
        Assert.Equal(StellarSuit.Quasar, piracy.CalledSuit);
    }

    [Fact]
    public void StellarMantisBot_ReturnsNullWhenNotItsTurnOrGameOver()
    {
        var bot = new StellarMantisBot();
        var state = _engine.CreateNewGame("bot-idle", [("p1", "Nova", false), ("bot", "Bot", true)], shuffleSeed: 11);
        var view = TableViewProjector.Project(state);

        Assert.Null(bot.ChooseNextAction(view, "bot"));

        var gameOverView = view with { Phase = TurnPhase.GameOver };
        Assert.Null(bot.ChooseNextAction(gameOverView, "p1"));
    }

    [Fact]
    public void EscapePod60_FullSimulatedBotMatch_ConservesAll60Cards()
    {
        var bot = new StellarMantisBot();
        var state = _engine.CreateNewGame(
            "sim-escapepod",
            [("b1", "Bot-1", true), ("b2", "Bot-2", true), ("b3", "Bot-3", true)],
            new CosmicRuleOptions(DeckEdition.EscapePod60, HardcoreTelemetry: true),
            shuffleSeed: 404);

        var guard = 0;
        while (state.Phase == TurnPhase.AwaitingManeuver && guard++ < 150)
        {
            var view = TableViewProjector.Project(state);
            var legal = _engine.GetLegalActions(view, view.CurrentCommander.PlayerId);
            Assert.NotEmpty(legal);

            var action = bot.ChooseNextAction(view, view.CurrentCommander.PlayerId);
            Assert.NotNull(action);

            var result = _engine.ApplyAction(state, action!);
            Assert.True(result.Success, result.Validation.ErrorMessage);
            state = result.State;

            var totalCards = state.DeepSpaceDeck.Count
                + state.Commanders.Sum(c => c.SectorBayCardCount + c.WarpVaultCount);
            Assert.Equal(60, totalCards);
        }

        Assert.Equal(TurnPhase.GameOver, state.Phase);
    }

    [Fact]
    public void StellarMantisBot_AvoidsLowOddsRaidAgainstFrontrunnerAndFallsBackToHarvest()
    {
        var bot = new StellarMantisBot();
        var ping = new SensorPing(StellarSuit.Quasar, StellarSuit.RedGiant, StellarSuit.Pulsar);

        // Frontrunner is at 9/10 vaulted cards with only 1 matching suit (33% hit, 67% gift salvage!)
        var view = new ClientTableView(
            GameId: "bot-frontrunner",
            Commanders:
            [
                new CommanderPublicView("bot", "Bot", [new SectorStack(StellarSuit.RedGiant, [new TelemetryCard("b1", StellarSuit.RedGiant, ping)])], WarpVaultCount: 4, IsConnected: true, IsBot: true),
                new CommanderPublicView("p1", "Frontrunner", [new SectorStack(StellarSuit.Quasar, [new TelemetryCard("r1", StellarSuit.Quasar, ping)])], WarpVaultCount: 9, IsConnected: true, IsBot: false)
            ],
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            TopCardSensorPing: ping,
            DeepSpaceDeckCount: 25,
            TurnNumber: 15,
            Rules: new CosmicRuleOptions(WinningVaultCountOverride: 10),
            WinningVaultTarget: 10,
            DuelChainPiracyActive: false);

        var action = bot.ChooseNextAction(view, "bot");
        Assert.IsType<HarvestAction>(action);
    }
}
