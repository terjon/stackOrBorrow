/*
 * File: LocalMovePreviewService.cs
 * Purpose: Calculates real-time Sensor Ping hit probabilities, haul estimates, and frontrunner danger indicators from the redacted ClientTableView.
 * Structure:
 *   - HarvestPreview, RivalRaidPreview, and TacticalSensorPreview immutable result records
 *   - LocalMovePreviewService computing Harvest and Space Piracy odds (including Hardcore Telemetry rules) and formatting percentage labels
 */
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Client.App.Services;

public sealed record HarvestPreview(
    int MatchingSuitCount,
    double HitProbability,
    int MinVaultHaul,
    int MaxVaultHaul,
    IReadOnlySet<StellarSuit> MatchingSuits)
{
    public static HarvestPreview Empty { get; } = new(
        MatchingSuitCount: 0,
        HitProbability: 0.0,
        MinVaultHaul: 0,
        MaxVaultHaul: 0,
        MatchingSuits: new HashSet<StellarSuit>());
}

public sealed record RivalRaidPreview(
    string RivalPlayerId,
    int MatchingSuitCount,
    double HitProbability,
    int MaxStealHaul,
    IReadOnlySet<StellarSuit> MatchingSuits,
    bool IsFrontrunnerDanger);

public sealed record TacticalSensorPreview(
    bool IsMyTurn,
    TurnPhase Phase,
    SensorPing? ActiveSensorPing,
    HarvestPreview Harvest,
    IReadOnlyDictionary<string, RivalRaidPreview> RivalRaids)
{
    public static TacticalSensorPreview Empty(TurnPhase phase = TurnPhase.WaitingForPlayers) =>
        new(
            IsMyTurn: false,
            Phase: phase,
            ActiveSensorPing: null,
            Harvest: HarvestPreview.Empty,
            RivalRaids: new Dictionary<string, RivalRaidPreview>(StringComparer.Ordinal));
}

/// <summary>
/// Computes real-time Sensor Ping probability and haul projections from the redacted ClientTableView
/// without ever accessing hidden deck or Warp Vault information.
/// </summary>
public sealed class LocalMovePreviewService
{
    public TacticalSensorPreview ComputePreview(ClientTableView? view, string playerId)
    {
        if (view is null || string.IsNullOrWhiteSpace(playerId))
        {
            return TacticalSensorPreview.Empty();
        }

        var isMyTurn = view.Phase == TurnPhase.AwaitingManeuver
            && view.TopCardSensorPing is not null
            && view.DeepSpaceDeckCount > 0
            && string.Equals(view.CurrentCommander.PlayerId, playerId, StringComparison.Ordinal);

        if (!isMyTurn)
        {
            return TacticalSensorPreview.Empty(view.Phase);
        }

        var ping = view.TopCardSensorPing!;
        var me = view.CurrentCommander;
        var distinctPingSuits = ping.Suits.Distinct().ToList();

        // 1. Harvest preview for the active commander
        var myMatchingStacks = distinctPingSuits
            .Select(suit => me.GetStack(suit))
            .Where(stack => stack is not null && stack.Count > 0)
            .Select(stack => stack!)
            .ToList();

        var myMatchingSuits = myMatchingStacks.Select(s => s.Suit).ToHashSet();
        var harvestMatchCount = myMatchingSuits.Count;
        var harvestPreview = new HarvestPreview(
            MatchingSuitCount: harvestMatchCount,
            HitProbability: harvestMatchCount / 3.0,
            MinVaultHaul: harvestMatchCount > 0 ? myMatchingStacks.Min(s => s.Count + 1) : 0,
            MaxVaultHaul: harvestMatchCount > 0 ? myMatchingStacks.Max(s => s.Count + 1) : 0,
            MatchingSuits: myMatchingSuits);

        // 2. Space Piracy preview per rival commander
        var rivalRaids = new Dictionary<string, RivalRaidPreview>(StringComparer.Ordinal);
        foreach (var rival in view.Commanders)
        {
            if (string.Equals(rival.PlayerId, playerId, StringComparison.Ordinal))
            {
                continue;
            }

            var rivalMatchingStacks = distinctPingSuits
                .Select(suit => rival.GetStack(suit))
                .Where(stack => stack is not null && stack.Count > 0)
                .Select(stack => stack!)
                .ToList();

            var rivalMatchingSuits = rivalMatchingStacks.Select(s => s.Suit).ToHashSet();
            var matchCount = rivalMatchingSuits.Count;
            var hitProb = view.Rules.HardcoreTelemetry
                ? (matchCount > 0 ? 1.0 / 3.0 : 0.0)
                : matchCount / 3.0;
            var maxStealHaul = matchCount > 0 ? rivalMatchingStacks.Max(s => s.Count + 1) : 0;
            var isFrontrunnerDanger = rival.WarpVaultCount >= view.WinningVaultTarget - 2;

            rivalRaids[rival.PlayerId] = new RivalRaidPreview(
                RivalPlayerId: rival.PlayerId,
                MatchingSuitCount: matchCount,
                HitProbability: hitProb,
                MaxStealHaul: maxStealHaul,
                MatchingSuits: rivalMatchingSuits,
                IsFrontrunnerDanger: isFrontrunnerDanger);
        }

        return new TacticalSensorPreview(
            IsMyTurn: true,
            Phase: view.Phase,
            ActiveSensorPing: ping,
            Harvest: harvestPreview,
            RivalRaids: rivalRaids);
    }

    public static string FormatProbabilityPercent(double probability) =>
        $"{Math.Round(probability * 100.0)}%";
}
