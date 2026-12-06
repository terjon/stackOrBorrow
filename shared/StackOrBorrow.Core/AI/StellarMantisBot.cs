/*
 * File: StellarMantisBot.cs
 * Purpose: Implements a fair, probability-aware AI bot that selects maneuvers solely from the redacted ClientTableView.
 * Structure:
 *   - IBotPlayer: Bot decision interface accepting a ClientTableView and bot player ID
 *   - StellarMantisBot: Evaluates 3-ring Sensor Ping match odds, immediate winning harvests, piracy haul EV, Hardcore Telemetry calls, and frontrunner danger
 */
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.AI;

public interface IBotPlayer
{
    GameAction? ChooseNextAction(ClientTableView view, string botPlayerId);
}

/// <summary>
/// Fair, probability-aware Stellar Mantis bot that operates exclusively on redacted ClientTableView.
/// Evaluates 3-ring Sensor Ping match odds, haul sizes, and frontrunner danger.
/// </summary>
public sealed class StellarMantisBot : IBotPlayer
{
    public GameAction? ChooseNextAction(ClientTableView view, string botPlayerId)
    {
        if (view.Phase != TurnPhase.AwaitingManeuver
            || view.TopCardSensorPing is null
            || view.DeepSpaceDeckCount == 0
            || !string.Equals(view.CurrentCommander.PlayerId, botPlayerId, StringComparison.Ordinal))
        {
            return null;
        }

        var ping = view.TopCardSensorPing;
        var me = view.CurrentCommander;
        var rivals = view.Commanders
            .Where(c => !string.Equals(c.PlayerId, botPlayerId, StringComparison.Ordinal))
            .ToList();

        // 1. Evaluate Harvest expected value
        var myMatchingStacks = ping.Suits
            .Select(s => me.GetStack(s))
            .Where(st => st is not null && st.Count > 0)
            .Select(st => st!)
            .ToList();

        // If any matching suit in our bay would immediately win the game and odds >= 2/3 (or 1/3 if big haul)
        var canWinByHarvest = myMatchingStacks.Any(st => me.WarpVaultCount + st.Count + 1 >= view.WinningVaultTarget);
        if (canWinByHarvest && myMatchingStacks.Count >= 1)
        {
            return new HarvestAction(botPlayerId);
        }

        var harvestExpectedVault = myMatchingStacks.Sum(st => st.Count + 1) / 3.0;
        var bestAction = (GameAction)new HarvestAction(botPlayerId);
        var bestScore = harvestExpectedVault * 1.35; // Vaulting scores permanent points

        // 2. Evaluate Space Piracy against each rival
        foreach (var rival in rivals)
        {
            var isFrontrunnerDanger = rival.WarpVaultCount >= view.WinningVaultTarget - 2;

            if (view.Rules.HardcoreTelemetry)
            {
                // Pick the highest-value matching suit in the rival's bay
                foreach (var suit in ping.Suits)
                {
                    var rivalStack = rival.GetStack(suit);
                    if (rivalStack is null || rivalStack.Count == 0)
                    {
                        continue;
                    }

                    // 1/3 chance to hit exact called suit; 2/3 chance to gift salvage
                    var expectedHaul = (rivalStack.Count + 1) / 3.0;
                    var dangerPenalty = isFrontrunnerDanger ? 1.5 : 0.25;
                    var score = expectedHaul - dangerPenalty;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestAction = new SpacePiracyAction(botPlayerId, rival.PlayerId, suit);
                    }
                }
            }
            else
            {
                var rivalMatchingStacks = ping.Suits
                    .Select(s => rival.GetStack(s))
                    .Where(st => st is not null && st.Count > 0)
                    .Select(st => st!)
                    .ToList();

                if (rivalMatchingStacks.Count == 0)
                {
                    continue;
                }

                var hitProbability = rivalMatchingStacks.Count / 3.0;
                var expectedHaul = rivalMatchingStacks.Sum(st => st.Count + 1) / 3.0;
                var missProbability = 1.0 - hitProbability;
                var frontrunnerPenalty = isFrontrunnerDanger ? missProbability * 2.5 : missProbability * 0.3;
                var duelBonus = view.DuelChainPiracyActive ? hitProbability * 1.0 : 0.0;

                var score = expectedHaul + duelBonus - frontrunnerPenalty;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestAction = new SpacePiracyAction(botPlayerId, rival.PlayerId);
                }
            }
        }

        return bestAction;
    }
}
