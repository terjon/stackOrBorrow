/*
 * File: LocalMovePreviewServiceTests.cs
 * Purpose: Unit tests verifying Sensor Ping hit probabilities, Harvest/Piracy haul ranges, frontrunner danger detection, and Hardcore Telemetry odds in LocalMovePreviewService.
 * Structure:
 *   - LocalMovePreviewServiceTests xUnit test class with MakeStack and BuildView test fixture builders
 *   - Test cases for 0/3 through 3/3 Sensor Ping matches, frontrunner danger threshold, Hardcore probability capping, and inactive/game-over empty previews
 */
using StackOrBorrow.Client.App.Services;
using StackOrBorrow.Core.Models;
using Xunit;

namespace StackOrBorrow.Client.Tests;

public sealed class LocalMovePreviewServiceTests
{
    private readonly LocalMovePreviewService _previewService = new();

    private static SectorStack MakeStack(StellarSuit suit, int count)
    {
        var ping = new SensorPing(suit, StellarSuit.RedGiant, StellarSuit.Quasar);
        var cards = Enumerable.Range(1, count)
            .Select(i => new TelemetryCard($"{suit}-{i}", suit, ping))
            .ToList();
        return new SectorStack(suit, cards);
    }

    private static ClientTableView BuildView(
        SensorPing? ping,
        IReadOnlyList<SectorStack> myStacks,
        IReadOnlyList<SectorStack> rivalStacks,
        int myVault = 0,
        int rivalVault = 0,
        int currentCommanderIndex = 0,
        TurnPhase phase = TurnPhase.AwaitingManeuver,
        int winningVaultTarget = 10,
        bool hardcoreTelemetry = false,
        int deckCount = 40)
    {
        var commanders = new List<CommanderPublicView>
        {
            new("p1", "Commander Alpha", myStacks, myVault, IsConnected: true, IsBot: false),
            new("p2", "Mantis-01", rivalStacks, rivalVault, IsConnected: true, IsBot: true)
        };

        return new ClientTableView(
            GameId: "test-game",
            Commanders: commanders,
            CurrentCommanderIndex: currentCommanderIndex,
            Phase: phase,
            TopCardSensorPing: ping,
            DeepSpaceDeckCount: deckCount,
            TurnNumber: 5,
            Rules: new CosmicRuleOptions(HardcoreTelemetry: hardcoreTelemetry),
            WinningVaultTarget: winningVaultTarget,
            DuelChainPiracyActive: winningVaultTarget == 15);
    }

    [Fact]
    public void ComputePreview_ZeroOfThreeMatches_ReturnsZeroPercentAndZeroHaul()
    {
        var ping = new SensorPing(StellarSuit.RedGiant, StellarSuit.SolarFlare, StellarSuit.MainSequenceStar);
        var view = BuildView(
            ping,
            myStacks: [MakeStack(StellarSuit.Quasar, 2)],
            rivalStacks: [MakeStack(StellarSuit.Pulsar, 3)]);

        var preview = _previewService.ComputePreview(view, "p1");

        Assert.True(preview.IsMyTurn);
        Assert.Equal(0, preview.Harvest.MatchingSuitCount);
        Assert.Equal(0.0, preview.Harvest.HitProbability, precision: 6);
        Assert.Equal(0, preview.Harvest.MinVaultHaul);
        Assert.Equal(0, preview.Harvest.MaxVaultHaul);
        Assert.Empty(preview.Harvest.MatchingSuits);

        var raid = preview.RivalRaids["p2"];
        Assert.Equal(0, raid.MatchingSuitCount);
        Assert.Equal(0.0, raid.HitProbability, precision: 6);
        Assert.Equal(0, raid.MaxStealHaul);
        Assert.False(raid.IsFrontrunnerDanger);
    }

    [Fact]
    public void ComputePreview_OneOfThreeMatches_ReturnsOneThirdProbabilityAndExactHaul()
    {
        var ping = new SensorPing(StellarSuit.RedGiant, StellarSuit.SolarFlare, StellarSuit.MainSequenceStar);
        var view = BuildView(
            ping,
            myStacks: [MakeStack(StellarSuit.RedGiant, 2)],
            rivalStacks: [MakeStack(StellarSuit.SolarFlare, 4)]);

        var preview = _previewService.ComputePreview(view, "p1");

        Assert.Equal(1, preview.Harvest.MatchingSuitCount);
        Assert.Equal(1.0 / 3.0, preview.Harvest.HitProbability, precision: 6);
        Assert.Equal(3, preview.Harvest.MinVaultHaul);
        Assert.Equal(3, preview.Harvest.MaxVaultHaul);
        Assert.Contains(StellarSuit.RedGiant, preview.Harvest.MatchingSuits);

        var raid = preview.RivalRaids["p2"];
        Assert.Equal(1, raid.MatchingSuitCount);
        Assert.Equal(1.0 / 3.0, raid.HitProbability, precision: 6);
        Assert.Equal(5, raid.MaxStealHaul);
        Assert.Contains(StellarSuit.SolarFlare, raid.MatchingSuits);
    }

    [Fact]
    public void ComputePreview_TwoOfThreeMatches_ReturnsTwoThirdsProbabilityAndMinMaxHaul()
    {
        var ping = new SensorPing(StellarSuit.RedGiant, StellarSuit.EmeraldNebula, StellarSuit.Quasar);
        var view = BuildView(
            ping,
            myStacks:
            [
                MakeStack(StellarSuit.RedGiant, 1),
                MakeStack(StellarSuit.Quasar, 4)
            ],
            rivalStacks:
            [
                MakeStack(StellarSuit.EmeraldNebula, 2),
                MakeStack(StellarSuit.Quasar, 3)
            ]);

        var preview = _previewService.ComputePreview(view, "p1");

        Assert.Equal(2, preview.Harvest.MatchingSuitCount);
        Assert.Equal(2.0 / 3.0, preview.Harvest.HitProbability, precision: 6);
        Assert.Equal(2, preview.Harvest.MinVaultHaul);
        Assert.Equal(5, preview.Harvest.MaxVaultHaul);

        var raid = preview.RivalRaids["p2"];
        Assert.Equal(2, raid.MatchingSuitCount);
        Assert.Equal(2.0 / 3.0, raid.HitProbability, precision: 6);
        Assert.Equal(4, raid.MaxStealHaul);
    }

    [Fact]
    public void ComputePreview_ThreeOfThreeMatches_ReturnsHundredPercentProbability()
    {
        var ping = new SensorPing(StellarSuit.BlueSupergiant, StellarSuit.Quasar, StellarSuit.Pulsar);
        var view = BuildView(
            ping,
            myStacks:
            [
                MakeStack(StellarSuit.BlueSupergiant, 1),
                MakeStack(StellarSuit.Quasar, 2),
                MakeStack(StellarSuit.Pulsar, 5)
            ],
            rivalStacks:
            [
                MakeStack(StellarSuit.BlueSupergiant, 2),
                MakeStack(StellarSuit.Quasar, 1),
                MakeStack(StellarSuit.Pulsar, 3)
            ]);

        var preview = _previewService.ComputePreview(view, "p1");

        Assert.Equal(3, preview.Harvest.MatchingSuitCount);
        Assert.Equal(1.0, preview.Harvest.HitProbability, precision: 6);
        Assert.Equal(2, preview.Harvest.MinVaultHaul);
        Assert.Equal(6, preview.Harvest.MaxVaultHaul);

        var raid = preview.RivalRaids["p2"];
        Assert.Equal(3, raid.MatchingSuitCount);
        Assert.Equal(1.0, raid.HitProbability, precision: 6);
        Assert.Equal(4, raid.MaxStealHaul);
    }

    [Fact]
    public void ComputePreview_DetectsFrontrunnerDangerWhenRivalWithinTwoOfWinning()
    {
        var ping = new SensorPing(StellarSuit.RedGiant, StellarSuit.SolarFlare, StellarSuit.Quasar);
        var view = BuildView(
            ping,
            myStacks: [],
            rivalStacks: [MakeStack(StellarSuit.RedGiant, 2)],
            rivalVault: 8,
            winningVaultTarget: 10);

        var preview = _previewService.ComputePreview(view, "p1");

        Assert.True(preview.RivalRaids["p2"].IsFrontrunnerDanger);
    }

    [Fact]
    public void ComputePreview_HardcoreTelemetry_CapsRaidHitProbabilityAtOneThirdPerCalledSuit()
    {
        var ping = new SensorPing(StellarSuit.RedGiant, StellarSuit.SolarFlare, StellarSuit.Quasar);
        var view = BuildView(
            ping,
            myStacks: [],
            rivalStacks:
            [
                MakeStack(StellarSuit.RedGiant, 2),
                MakeStack(StellarSuit.SolarFlare, 3)
            ],
            hardcoreTelemetry: true);

        var preview = _previewService.ComputePreview(view, "p1");
        var raid = preview.RivalRaids["p2"];

        Assert.Equal(2, raid.MatchingSuitCount);
        Assert.Equal(1.0 / 3.0, raid.HitProbability, precision: 6);
        Assert.Equal(4, raid.MaxStealHaul);
    }

    [Fact]
    public void ComputePreview_InactiveTurnOrGameOver_ReturnsEmptyPreview()
    {
        var ping = new SensorPing(StellarSuit.RedGiant, StellarSuit.SolarFlare, StellarSuit.Quasar);
        var notMyTurnView = BuildView(
            ping,
            myStacks: [MakeStack(StellarSuit.RedGiant, 2)],
            rivalStacks: [MakeStack(StellarSuit.SolarFlare, 2)],
            currentCommanderIndex: 1);

        var waitingPreview = _previewService.ComputePreview(notMyTurnView, "p1");
        Assert.False(waitingPreview.IsMyTurn);
        Assert.Equal(0, waitingPreview.Harvest.MatchingSuitCount);
        Assert.Empty(waitingPreview.RivalRaids);

        var gameOverView = BuildView(
            ping,
            myStacks: [MakeStack(StellarSuit.RedGiant, 2)],
            rivalStacks: [MakeStack(StellarSuit.SolarFlare, 2)],
            currentCommanderIndex: 0,
            phase: TurnPhase.GameOver);

        var gameOverPreview = _previewService.ComputePreview(gameOverView, "p1");
        Assert.False(gameOverPreview.IsMyTurn);
        Assert.Equal(TurnPhase.GameOver, gameOverPreview.Phase);
        Assert.Empty(gameOverPreview.RivalRaids);
    }
}
