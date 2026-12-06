/*
 * File: StackOrBorrowEngine.cs
 * Purpose: Implements the pure, deterministic Stellar Mantis game engine used authoritatively on the server and for previews on clients.
 * Structure:
 *   - CreateNewGame & GetLegalActions: Match initialization, initial sector dealing, and legal maneuver enumeration
 *   - ValidateAction & ValidateSpacePiracy: Turn, phase, deck, target, and Hardcore Telemetry suit validation
 *   - ApplyAction, ApplyHarvest, ApplySpacePiracy: Immutable state transitions, vaulting, piracy, and 1v1 duel chain extra turns
 *   - FinalizeTurn & SectorBay helpers: Victory threshold checks, deck-depletion tie-breakers, and suit stack grouping
 */
using System.Diagnostics;
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Core.Observability;

namespace StackOrBorrow.Core.Engine;

/// <summary>
/// Pure, deterministic Stellar Mantis: Cosmic Edition game engine.
/// Runs authoritatively on the server and locally on the client for legal-move/probability previews.
/// </summary>
public sealed class StackOrBorrowEngine : IStackOrBorrowEngine
{
    public TableState CreateNewGame(
        string gameId,
        IReadOnlyList<(string PlayerId, string DisplayName, bool IsBot)> players,
        CosmicRuleOptions? options = null,
        int? shuffleSeed = null)
    {
        using var activity = GameTelemetry.EngineActivitySource.StartActivity("CreateNewGame");
        var rules = options ?? new CosmicRuleOptions();
        var maxPlayers = rules.EffectiveMaxPlayers;

        if (players.Count < rules.MinPlayers || players.Count > maxPlayers)
        {
            throw new ArgumentException(
                $"Player count must be between {rules.MinPlayers} and {maxPlayers} for {rules.Edition}.",
                nameof(players));
        }

        activity?.SetTag("game.id", gameId);
        activity?.SetTag("game.edition", rules.Edition.ToString());
        activity?.SetTag("game.player_count", players.Count);

        var deck = DeepSpaceDeckBuilder.Shuffle(DeepSpaceDeckBuilder.CreateDeck(rules.Edition), shuffleSeed);
        var commanders = new List<CommanderSeat>(players.Count);

        foreach (var (playerId, displayName, isBot) in players)
        {
            var initialCards = deck.Take(rules.InitialSectorCards).ToList();
            deck.RemoveRange(0, rules.InitialSectorCards);

            var sectorBay = GroupIntoSectorBay(initialCards);
            commanders.Add(new CommanderSeat(
                PlayerId: playerId,
                DisplayName: displayName,
                SectorBay: sectorBay,
                WarpVault: Array.Empty<TelemetryCard>(),
                IsConnected: true,
                IsBot: isBot));
        }

        return new TableState(
            GameId: gameId,
            Commanders: commanders,
            CurrentCommanderIndex: 0,
            Phase: TurnPhase.AwaitingManeuver,
            DeepSpaceDeck: deck,
            TurnNumber: 1,
            Rules: rules);
    }

    public MoveValidationResult ValidateAction(TableState state, GameAction action)
    {
        if (state.Phase == TurnPhase.GameOver)
        {
            return MoveValidationResult.Invalid("GAME_OVER", "The mission has already concluded.");
        }

        if (state.Phase != TurnPhase.AwaitingManeuver)
        {
            return MoveValidationResult.Invalid("INVALID_PHASE", "Game is not accepting maneuvers right now.");
        }

        if (state.DeepSpaceDeck.Count == 0)
        {
            return MoveValidationResult.Invalid("EMPTY_DECK", "The Deep Space Deck is depleted.");
        }

        var active = state.CurrentCommander;
        if (!string.Equals(active.PlayerId, action.PlayerId, StringComparison.Ordinal))
        {
            return MoveValidationResult.Invalid("NOT_YOUR_TURN", "It is not your turn.");
        }

        return action switch
        {
            HarvestAction => MoveValidationResult.Valid(),
            SpacePiracyAction piracy => ValidateSpacePiracy(state, active, piracy),
            _ => MoveValidationResult.Invalid("UNKNOWN_ACTION", "Unsupported maneuver.")
        };
    }

    public TurnExecutionResult ApplyAction(TableState state, GameAction action)
    {
        using var activity = GameTelemetry.EngineActivitySource.StartActivity("ApplyAction");
        activity?.SetTag("game.id", state.GameId);
        activity?.SetTag("turn.number", state.TurnNumber);
        activity?.SetTag("player.id", action.PlayerId);
        activity?.SetTag("action.type", action.GetType().Name);

        var validation = ValidateAction(state, action);
        if (!validation.IsValid)
        {
            activity?.SetTag("validation.failed", validation.ErrorCode);
            return TurnExecutionResult.Failed(state, validation);
        }

        var now = DateTimeOffset.UtcNow;
        var events = new List<GameEvent>();

        var nextState = action switch
        {
            HarvestAction harvest => ApplyHarvest(state, harvest, now, events, activity),
            SpacePiracyAction piracy => ApplySpacePiracy(state, piracy, now, events, activity),
            _ => state
        };

        return new TurnExecutionResult(true, validation, nextState, events);
    }

    public IReadOnlyList<GameAction> GetLegalActions(ClientTableView view, string playerId)
    {
        if (view.Phase != TurnPhase.AwaitingManeuver
            || view.DeepSpaceDeckCount == 0
            || view.TopCardSensorPing is null
            || !string.Equals(view.CurrentCommander.PlayerId, playerId, StringComparison.Ordinal))
        {
            return Array.Empty<GameAction>();
        }

        var actions = new List<GameAction> { new HarvestAction(playerId) };

        foreach (var rival in view.Commanders.Where(c => !string.Equals(c.PlayerId, playerId, StringComparison.Ordinal)))
        {
            if (view.Rules.HardcoreTelemetry)
            {
                foreach (var suit in view.TopCardSensorPing.Suits)
                {
                    actions.Add(new SpacePiracyAction(playerId, rival.PlayerId, suit));
                }
            }
            else
            {
                actions.Add(new SpacePiracyAction(playerId, rival.PlayerId));
            }
        }

        return actions;
    }

    private static MoveValidationResult ValidateSpacePiracy(
        TableState state,
        CommanderSeat active,
        SpacePiracyAction piracy)
    {
        if (string.Equals(piracy.TargetPlayerId, active.PlayerId, StringComparison.Ordinal))
        {
            return MoveValidationResult.Invalid("SELF_PIRACY", "You cannot launch Space Piracy against your own Sector Bay.");
        }

        var targetExists = state.Commanders.Any(c => string.Equals(c.PlayerId, piracy.TargetPlayerId, StringComparison.Ordinal));
        if (!targetExists)
        {
            return MoveValidationResult.Invalid("TARGET_NOT_FOUND", "Target rival commander not found.");
        }

        if (state.Rules.HardcoreTelemetry)
        {
            if (piracy.CalledSuit is null)
            {
                return MoveValidationResult.Invalid(
                    "CALLED_SUIT_REQUIRED",
                    "Hardcore Telemetry mode requires locking onto one of the 3 Sensor Ping suits.");
            }

            var topPing = state.TopDeckCard!.BackPing;
            if (!topPing.Contains(piracy.CalledSuit.Value))
            {
                return MoveValidationResult.Invalid(
                    "INVALID_CALLED_SUIT",
                    "Called suit must be one of the 3 suits shown on the top card's Sensor Ping.");
            }
        }

        return MoveValidationResult.Valid();
    }

    private static TableState ApplyHarvest(
        TableState state,
        HarvestAction harvest,
        DateTimeOffset now,
        List<GameEvent> events,
        Activity? activity)
    {
        var remainingDeck = state.DeepSpaceDeck.Skip(1).ToList();
        var drawnCard = state.DeepSpaceDeck[0];

        var commanders = state.Commanders.ToList();
        var activeIndex = state.CurrentCommanderIndex;
        var active = commanders[activeIndex];

        events.Add(new CardRevealedEvent(active.PlayerId, active.PlayerId, drawnCard, now));

        var existingStack = active.GetStack(drawnCard.FrontSuit);
        if (existingStack is not null && existingStack.Count > 0)
        {
            var vaultedCards = existingStack.Cards.Append(drawnCard).ToList();
            var updatedSectorBay = active.SectorBay
                .Where(s => s.Suit != drawnCard.FrontSuit)
                .ToList();
            var updatedVault = active.WarpVault.Concat(vaultedCards).ToList();

            commanders[activeIndex] = active with
            {
                SectorBay = updatedSectorBay,
                WarpVault = updatedVault
            };

            events.Add(new CardsVaultedEvent(active.PlayerId, drawnCard.FrontSuit, vaultedCards.Count, updatedVault.Count, now));
            activity?.SetTag("maneuver.outcome", "harvest_hit");
            activity?.SetTag("maneuver.vaulted_count", vaultedCards.Count);
        }
        else
        {
            var updatedSectorBay = AddCardsToSectorBay(active.SectorBay, [drawnCard]);
            commanders[activeIndex] = active with { SectorBay = updatedSectorBay };

            events.Add(new HarvestMissedEvent(active.PlayerId, drawnCard, now));
            activity?.SetTag("maneuver.outcome", "harvest_miss");
        }

        var updatedState = state with
        {
            Commanders = commanders,
            DeepSpaceDeck = remainingDeck,
            LastRevealedCard = drawnCard
        };

        return FinalizeTurn(updatedState, grantExtraTurn: false, now, events);
    }

    private static TableState ApplySpacePiracy(
        TableState state,
        SpacePiracyAction piracy,
        DateTimeOffset now,
        List<GameEvent> events,
        Activity? activity)
    {
        var remainingDeck = state.DeepSpaceDeck.Skip(1).ToList();
        var drawnCard = state.DeepSpaceDeck[0];

        var commanders = state.Commanders.ToList();
        var raiderIndex = state.CurrentCommanderIndex;
        var targetIndex = commanders.FindIndex(c => string.Equals(c.PlayerId, piracy.TargetPlayerId, StringComparison.Ordinal));

        var raider = commanders[raiderIndex];
        var target = commanders[targetIndex];

        events.Add(new CardRevealedEvent(raider.PlayerId, target.PlayerId, drawnCard, now));

        var targetStack = target.GetStack(drawnCard.FrontSuit);
        var suitMatchedTarget = targetStack is not null && targetStack.Count > 0;
        var hardcoreCallMatched = !state.Rules.HardcoreTelemetry || piracy.CalledSuit == drawnCard.FrontSuit;

        var grantExtraTurn = false;

        if (suitMatchedTarget && hardcoreCallMatched)
        {
            var stolenCards = targetStack!.Cards.Append(drawnCard).ToList();
            var updatedTargetBay = target.SectorBay
                .Where(s => s.Suit != drawnCard.FrontSuit)
                .ToList();
            var updatedRaiderBay = AddCardsToSectorBay(raider.SectorBay, stolenCards);

            commanders[targetIndex] = target with { SectorBay = updatedTargetBay };
            commanders[raiderIndex] = raider with { SectorBay = updatedRaiderBay };

            events.Add(new CardsPiratedEvent(raider.PlayerId, target.PlayerId, drawnCard.FrontSuit, stolenCards.Count, now));
            activity?.SetTag("maneuver.outcome", "piracy_hit");
            activity?.SetTag("maneuver.stolen_count", stolenCards.Count);

            if (state.DuelChainPiracyActive && remainingDeck.Count > 0)
            {
                grantExtraTurn = true;
                events.Add(new ExtraTurnGrantedEvent(raider.PlayerId, "1v1 Duel Chain Piracy", now));
            }
        }
        else
        {
            var updatedTargetBay = AddCardsToSectorBay(target.SectorBay, [drawnCard]);
            commanders[targetIndex] = target with { SectorBay = updatedTargetBay };

            events.Add(new RaidFailedEvent(raider.PlayerId, target.PlayerId, drawnCard, piracy.CalledSuit, now));
            activity?.SetTag("maneuver.outcome", "piracy_miss");
        }

        var updatedState = state with
        {
            Commanders = commanders,
            DeepSpaceDeck = remainingDeck,
            LastRevealedCard = drawnCard
        };

        return FinalizeTurn(updatedState, grantExtraTurn, now, events);
    }

    private static TableState FinalizeTurn(
        TableState state,
        bool grantExtraTurn,
        DateTimeOffset now,
        List<GameEvent> events)
    {
        // 1. Check immediate Warp Vault threshold victory
        var thresholdWinner = state.Commanders.FirstOrDefault(c => c.WarpVaultCount >= state.WinningVaultTarget);
        if (thresholdWinner is not null)
        {
            events.Add(new GameWonEvent(thresholdWinner.PlayerId, thresholdWinner.WarpVaultCount, IsDraw: false, now));
            return state with
            {
                Phase = TurnPhase.GameOver,
                WinnerPlayerId = thresholdWinner.PlayerId,
                IsDraw = false
            };
        }

        // 2. Check Deep Space Deck depletion tie-breaker
        if (state.DeepSpaceDeck.Count == 0)
        {
            var maxVault = state.Commanders.Max(c => c.WarpVaultCount);
            var vaultLeaders = state.Commanders.Where(c => c.WarpVaultCount == maxVault).ToList();

            if (vaultLeaders.Count == 1)
            {
                var winner = vaultLeaders[0];
                events.Add(new DeckDepletedEvent(winner.PlayerId, IsDraw: false, now));
                events.Add(new GameWonEvent(winner.PlayerId, winner.WarpVaultCount, IsDraw: false, now));
                return state with
                {
                    Phase = TurnPhase.GameOver,
                    WinnerPlayerId = winner.PlayerId,
                    IsDraw = false
                };
            }

            // Tie-breaker: most cards remaining in Sector Bay
            var maxSector = vaultLeaders.Max(c => c.SectorBayCardCount);
            var sectorLeaders = vaultLeaders.Where(c => c.SectorBayCardCount == maxSector).ToList();

            if (sectorLeaders.Count == 1)
            {
                var winner = sectorLeaders[0];
                events.Add(new DeckDepletedEvent(winner.PlayerId, IsDraw: false, now));
                events.Add(new GameWonEvent(winner.PlayerId, winner.WarpVaultCount, IsDraw: false, now));
                return state with
                {
                    Phase = TurnPhase.GameOver,
                    WinnerPlayerId = winner.PlayerId,
                    IsDraw = false
                };
            }

            events.Add(new DeckDepletedEvent(WinnerPlayerId: null, IsDraw: true, now));
            events.Add(new GameWonEvent(WinnerPlayerId: null, maxVault, IsDraw: true, now));
            return state with
            {
                Phase = TurnPhase.GameOver,
                WinnerPlayerId = null,
                IsDraw = true
            };
        }

        // 3. Continue play (either extra turn in 1v1 Duel Chain Piracy or clockwise turn advance)
        var nextIndex = grantExtraTurn
            ? state.CurrentCommanderIndex
            : (state.CurrentCommanderIndex + 1) % state.Commanders.Count;
        var nextTurnNumber = state.TurnNumber + 1;

        if (!grantExtraTurn)
        {
            events.Add(new TurnAdvancedEvent(state.Commanders[nextIndex].PlayerId, nextTurnNumber, now));
        }

        return state with
        {
            CurrentCommanderIndex = nextIndex,
            TurnNumber = nextTurnNumber,
            Phase = TurnPhase.AwaitingManeuver
        };
    }

    private static List<SectorStack> GroupIntoSectorBay(IEnumerable<TelemetryCard> cards) =>
        cards
            .GroupBy(c => c.FrontSuit)
            .OrderBy(g => g.Key)
            .Select(g => new SectorStack(g.Key, g.ToList()))
            .ToList();

    private static List<SectorStack> AddCardsToSectorBay(
        IReadOnlyList<SectorStack> existingBay,
        IReadOnlyList<TelemetryCard> addedCards)
    {
        var allCards = existingBay.SelectMany(s => s.Cards).Concat(addedCards);
        return GroupIntoSectorBay(allCards);
    }
}
