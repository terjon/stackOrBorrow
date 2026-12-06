using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.Engine;

/// <summary>
/// Pure, deterministic game engine for Stack Or Borrow.
/// Runs authoritatively on the server and locally on the client for legal-move previews.
/// </summary>
public sealed class StackOrBorrowEngine : IStackOrBorrowEngine
{
    public TableState CreateNewGame(
        string gameId,
        IReadOnlyList<(string PlayerId, string DisplayName, bool IsBot)> players,
        GameRuleOptions? options = null,
        int? shuffleSeed = null)
    {
        var rules = options ?? new GameRuleOptions();
        if (players.Count < rules.MinPlayers || players.Count > rules.MaxPlayers)
        {
            throw new ArgumentException($"Player count must be between {rules.MinPlayers} and {rules.MaxPlayers}.", nameof(players));
        }

        var deck = DrawDeck.Shuffle(DrawDeck.CreateStandardDeck(), shuffleSeed);
        var seats = new List<PlayerSeat>(players.Count);

        foreach (var (playerId, displayName, isBot) in players)
        {
            var hand = deck.Take(rules.InitialHandSize).ToList();
            deck.RemoveRange(0, rules.InitialHandSize);
            seats.Add(new PlayerSeat(playerId, displayName, hand, Array.Empty<MatchedStack>(), Score: 0, IsConnected: true, IsBot: isBot));
        }

        var discardPile = new List<Card>();
        if (deck.Count > 0)
        {
            discardPile.Add(deck[0]);
            deck.RemoveAt(0);
        }

        return new TableState(
            GameId: gameId,
            Players: seats,
            CurrentPlayerIndex: 0,
            Phase: TurnPhase.DrawPhase,
            DrawPile: deck,
            DiscardPile: discardPile,
            TurnNumber: 1,
            Rules: rules);
    }

    public MoveValidationResult ValidateAction(TableState state, GameAction action)
    {
        if (state.Phase == TurnPhase.GameOver)
        {
            return MoveValidationResult.Invalid("GAME_OVER", "The game has already ended.");
        }

        var activePlayer = state.CurrentPlayer;
        if (!string.Equals(activePlayer.PlayerId, action.PlayerId, StringComparison.Ordinal))
        {
            return MoveValidationResult.Invalid("NOT_YOUR_TURN", "It is not your turn.");
        }

        return action switch
        {
            DrawCardAction draw => ValidateDraw(state, draw),
            CreateStackAction create => ValidateCreateStack(state, activePlayer, create),
            AddToStackAction add => ValidateAddToStack(state, activePlayer, add),
            BorrowCardAction borrow => ValidateBorrow(state, activePlayer, borrow),
            DiscardCardAction discard => ValidateDiscard(state, activePlayer, discard),
            _ => MoveValidationResult.Invalid("UNKNOWN_ACTION", "Unsupported game action.")
        };
    }

    public TurnExecutionResult ApplyAction(TableState state, GameAction action)
    {
        var validation = ValidateAction(state, action);
        if (!validation.IsValid)
        {
            return TurnExecutionResult.Failed(state, validation);
        }

        var now = DateTimeOffset.UtcNow;
        var events = new List<GameEvent>();

        var nextState = action switch
        {
            DrawCardAction draw => ApplyDraw(state, draw, now, events),
            CreateStackAction create => ApplyCreateStack(state, create, now, events),
            AddToStackAction add => ApplyAddToStack(state, add, now, events),
            BorrowCardAction borrow => ApplyBorrow(state, borrow, now, events),
            DiscardCardAction discard => ApplyDiscard(state, discard, now, events),
            _ => state
        };

        nextState = EvaluateWinCondition(nextState, now, events);
        return new TurnExecutionResult(true, validation, nextState, events);
    }

    public IReadOnlyList<GameAction> GetLegalActions(TableState state, string playerId)
    {
        if (state.Phase == TurnPhase.GameOver || !string.Equals(state.CurrentPlayer.PlayerId, playerId, StringComparison.Ordinal))
        {
            return Array.Empty<GameAction>();
        }

        var actions = new List<GameAction>();
        var player = state.CurrentPlayer;

        if (state.Phase == TurnPhase.DrawPhase)
        {
            if (state.DrawPile.Count > 0 || state.DiscardPile.Count > 1)
            {
                actions.Add(new DrawCardAction(playerId, DrawSource.DrawPile));
            }

            if (state.DiscardPile.Count > 0)
            {
                actions.Add(new DrawCardAction(playerId, DrawSource.DiscardPile));
            }

            return actions;
        }

        if (state.Phase == TurnPhase.ActionPhase)
        {
            // Legal new stacks from hand
            foreach (var rankGroup in player.Hand.GroupBy(c => c.Rank).Where(g => g.Count() >= state.Rules.MinStackSize))
            {
                actions.Add(new CreateStackAction(playerId, rankGroup.Select(c => c.CardId).ToList()));
            }

            // Legal extensions onto own unlocked stacks
            foreach (var stack in player.TableStacks.Where(s => !s.IsLocked))
            {
                var matchingHandCards = player.Hand.Where(c => c.Rank == stack.MatchedRank).Select(c => c.CardId).ToList();
                if (matchingHandCards.Count > 0)
                {
                    actions.Add(new AddToStackAction(playerId, stack.StackId, matchingHandCards));
                }
            }

            // Legal borrows from opponents' unlocked stacks
            foreach (var opponent in state.Players.Where(p => p.PlayerId != playerId))
            {
                foreach (var oppStack in opponent.TableStacks.Where(s => !s.IsLocked && s.Count > 0))
                {
                    var matchingOwnStack = player.TableStacks.FirstOrDefault(s => !s.IsLocked && s.MatchedRank == oppStack.MatchedRank);
                    if (matchingOwnStack is not null)
                    {
                        actions.Add(new BorrowCardAction(playerId, opponent.PlayerId, oppStack.StackId, DestinationStackId: matchingOwnStack.StackId));
                    }

                    var matchingHandCard = player.Hand.FirstOrDefault(c => c.Rank == oppStack.MatchedRank);
                    if (matchingHandCard is not null)
                    {
                        actions.Add(new BorrowCardAction(playerId, opponent.PlayerId, oppStack.StackId, HandCardId: matchingHandCard.CardId));
                    }
                }
            }

            // Legal discards to end turn
            foreach (var card in player.Hand)
            {
                actions.Add(new DiscardCardAction(playerId, card.CardId));
            }
        }

        return actions;
    }

    private static MoveValidationResult ValidateDraw(TableState state, DrawCardAction draw)
    {
        if (state.Phase != TurnPhase.DrawPhase)
        {
            return MoveValidationResult.Invalid("INVALID_PHASE", "You can only draw during the Draw phase.");
        }

        if (draw.Source == DrawSource.DiscardPile && state.DiscardPile.Count == 0)
        {
            return MoveValidationResult.Invalid("EMPTY_DISCARD", "The discard pile is empty.");
        }

        if (draw.Source == DrawSource.DrawPile && state.DrawPile.Count == 0 && state.DiscardPile.Count <= 1)
        {
            return MoveValidationResult.Invalid("EMPTY_DECK", "No cards remain to draw.");
        }

        return MoveValidationResult.Valid();
    }

    private static MoveValidationResult ValidateCreateStack(TableState state, PlayerSeat player, CreateStackAction create)
    {
        if (state.Phase != TurnPhase.ActionPhase)
        {
            return MoveValidationResult.Invalid("INVALID_PHASE", "Stacks can only be created during the Action phase.");
        }

        if (create.CardIds.Count < state.Rules.MinStackSize)
        {
            return MoveValidationResult.Invalid("STACK_TOO_SMALL", $"A new stack requires at least {state.Rules.MinStackSize} matching cards.");
        }

        var cards = ResolveCardsInHand(player, create.CardIds);
        if (cards is null)
        {
            return MoveValidationResult.Invalid("CARD_NOT_IN_HAND", "One or more specified cards are not in your hand.");
        }

        var targetRank = cards[0].Rank;
        if (cards.Any(c => c.Rank != targetRank))
        {
            return MoveValidationResult.Invalid("RANK_MISMATCH", "All cards in a stack must share the same rank.");
        }

        return MoveValidationResult.Valid();
    }

    private static MoveValidationResult ValidateAddToStack(TableState state, PlayerSeat player, AddToStackAction add)
    {
        if (state.Phase != TurnPhase.ActionPhase)
        {
            return MoveValidationResult.Invalid("INVALID_PHASE", "You can only extend stacks during the Action phase.");
        }

        var stack = player.TableStacks.FirstOrDefault(s => s.StackId == add.TargetStackId);
        if (stack is null)
        {
            return MoveValidationResult.Invalid("STACK_NOT_FOUND", "Target stack not found.");
        }

        if (stack.IsLocked)
        {
            return MoveValidationResult.Invalid("STACK_LOCKED", "Cannot add cards to a locked stack.");
        }

        var cards = ResolveCardsInHand(player, add.CardIds);
        if (cards is null || cards.Count == 0)
        {
            return MoveValidationResult.Invalid("CARD_NOT_IN_HAND", "One or more specified cards are not in your hand.");
        }

        if (cards.Any(c => c.Rank != stack.MatchedRank))
        {
            return MoveValidationResult.Invalid("RANK_MISMATCH", $"All added cards must match rank {stack.MatchedRank}.");
        }

        return MoveValidationResult.Valid();
    }

    private static MoveValidationResult ValidateBorrow(TableState state, PlayerSeat player, BorrowCardAction borrow)
    {
        if (state.Phase != TurnPhase.ActionPhase)
        {
            return MoveValidationResult.Invalid("INVALID_PHASE", "You can only borrow cards during the Action phase.");
        }

        if (borrow.SourcePlayerId == player.PlayerId)
        {
            return MoveValidationResult.Invalid("SELF_BORROW", "You cannot borrow from your own stack.");
        }

        var opponent = state.Players.FirstOrDefault(p => p.PlayerId == borrow.SourcePlayerId);
        var sourceStack = opponent?.TableStacks.FirstOrDefault(s => s.StackId == borrow.SourceStackId);
        if (sourceStack is null || sourceStack.Count == 0)
        {
            return MoveValidationResult.Invalid("STACK_NOT_FOUND", "Opponent stack not found.");
        }

        if (sourceStack.IsLocked)
        {
            return MoveValidationResult.Invalid("STACK_LOCKED", "Locked stacks cannot be borrowed from.");
        }

        if (!string.IsNullOrWhiteSpace(borrow.DestinationStackId))
        {
            var destStack = player.TableStacks.FirstOrDefault(s => s.StackId == borrow.DestinationStackId);
            if (destStack is null || destStack.IsLocked || destStack.MatchedRank != sourceStack.MatchedRank)
            {
                return MoveValidationResult.Invalid("INVALID_DEST_STACK", "Destination stack must be an unlocked stack of the same rank.");
            }

            return MoveValidationResult.Valid();
        }

        if (!string.IsNullOrWhiteSpace(borrow.HandCardId))
        {
            var handCard = player.Hand.FirstOrDefault(c => c.CardId == borrow.HandCardId);
            if (handCard is null || handCard.Rank != sourceStack.MatchedRank)
            {
                return MoveValidationResult.Invalid("INVALID_PAIR_CARD", "You must pair a borrowed card with a matching rank card from your hand.");
            }

            return MoveValidationResult.Valid();
        }

        return MoveValidationResult.Invalid("BORROW_TARGET_REQUIRED", "Specify either a matching hand card or destination stack to receive the borrowed card.");
    }

    private static MoveValidationResult ValidateDiscard(TableState state, PlayerSeat player, DiscardCardAction discard)
    {
        if (state.Phase != TurnPhase.ActionPhase)
        {
            return MoveValidationResult.Invalid("INVALID_PHASE", "You can only discard during the Action phase.");
        }

        if (player.Hand.All(c => c.CardId != discard.CardId))
        {
            return MoveValidationResult.Invalid("CARD_NOT_IN_HAND", "Card to discard is not in your hand.");
        }

        return MoveValidationResult.Valid();
    }

    private static TableState ApplyDraw(TableState state, DrawCardAction draw, DateTimeOffset now, List<GameEvent> events)
    {
        var drawPile = state.DrawPile.ToList();
        var discardPile = state.DiscardPile.ToList();

        Card drawnCard;
        if (draw.Source == DrawSource.DiscardPile)
        {
            drawnCard = discardPile[^1];
            discardPile.RemoveAt(discardPile.Count - 1);
        }
        else
        {
            if (drawPile.Count == 0)
            {
                var topDiscard = discardPile[^1];
                var reshuffled = DrawDeck.Shuffle(discardPile.Take(discardPile.Count - 1));
                drawPile.AddRange(reshuffled);
                discardPile = [topDiscard];
            }

            drawnCard = drawPile[0];
            drawPile.RemoveAt(0);
        }

        var players = state.Players.ToList();
        var current = players[state.CurrentPlayerIndex];
        var updatedHand = current.Hand.Append(drawnCard).ToList();
        players[state.CurrentPlayerIndex] = current with { Hand = updatedHand };

        events.Add(new CardDrawnEvent(current.PlayerId, drawnCard, now));

        return state with
        {
            Players = players,
            DrawPile = drawPile,
            DiscardPile = discardPile,
            Phase = TurnPhase.ActionPhase
        };
    }

    private static TableState ApplyCreateStack(TableState state, CreateStackAction create, DateTimeOffset now, List<GameEvent> events)
    {
        var players = state.Players.ToList();
        var current = players[state.CurrentPlayerIndex];
        var cardIdSet = create.CardIds.ToHashSet(StringComparer.Ordinal);
        var stackCards = current.Hand.Where(c => cardIdSet.Contains(c.CardId)).ToList();
        var remainingHand = current.Hand.Where(c => !cardIdSet.Contains(c.CardId)).ToList();

        var isLocked = stackCards.Count >= state.Rules.LockStackSize;
        var newStack = new MatchedStack(
            StackId: Guid.NewGuid().ToString("N")[..8],
            OwnerPlayerId: current.PlayerId,
            MatchedRank: stackCards[0].Rank,
            Cards: stackCards,
            IsLocked: isLocked);

        var updatedStacks = current.TableStacks.Append(newStack).ToList();
        players[state.CurrentPlayerIndex] = current with
        {
            Hand = remainingHand,
            TableStacks = updatedStacks,
            Score = CalculateScore(updatedStacks)
        };

        events.Add(new StackCreatedEvent(current.PlayerId, newStack, now));
        if (isLocked)
        {
            events.Add(new StackLockedEvent(current.PlayerId, newStack.StackId, newStack.MatchedRank, now));
        }

        return state with { Players = players };
    }

    private static TableState ApplyAddToStack(TableState state, AddToStackAction add, DateTimeOffset now, List<GameEvent> events)
    {
        var players = state.Players.ToList();
        var current = players[state.CurrentPlayerIndex];
        var cardIdSet = add.CardIds.ToHashSet(StringComparer.Ordinal);
        var addedCards = current.Hand.Where(c => cardIdSet.Contains(c.CardId)).ToList();
        var remainingHand = current.Hand.Where(c => !cardIdSet.Contains(c.CardId)).ToList();

        var updatedStacks = new List<MatchedStack>(current.TableStacks.Count);
        foreach (var stack in current.TableStacks)
        {
            if (stack.StackId != add.TargetStackId)
            {
                updatedStacks.Add(stack);
                continue;
            }

            var combined = stack.Cards.Concat(addedCards).ToList();
            var isLocked = combined.Count >= state.Rules.LockStackSize;
            var updatedStack = stack with { Cards = combined, IsLocked = isLocked };
            updatedStacks.Add(updatedStack);

            events.Add(new StackExtendedEvent(current.PlayerId, stack.StackId, addedCards, now));
            if (isLocked && !stack.IsLocked)
            {
                events.Add(new StackLockedEvent(current.PlayerId, stack.StackId, stack.MatchedRank, now));
            }
        }

        players[state.CurrentPlayerIndex] = current with
        {
            Hand = remainingHand,
            TableStacks = updatedStacks,
            Score = CalculateScore(updatedStacks)
        };

        return state with { Players = players };
    }

    private static TableState ApplyBorrow(TableState state, BorrowCardAction borrow, DateTimeOffset now, List<GameEvent> events)
    {
        var players = state.Players.ToList();
        var currentIndex = state.CurrentPlayerIndex;
        var victimIndex = players.FindIndex(p => p.PlayerId == borrow.SourcePlayerId);

        var borrower = players[currentIndex];
        var victim = players[victimIndex];

        var victimStacks = victim.TableStacks.ToList();
        var sourceStackIndex = victimStacks.FindIndex(s => s.StackId == borrow.SourceStackId);
        var sourceStack = victimStacks[sourceStackIndex];

        var borrowedCard = sourceStack.Cards[^1];
        var remainingSourceCards = sourceStack.Cards.Take(sourceStack.Cards.Count - 1).ToList();
        if (remainingSourceCards.Count == 0)
        {
            victimStacks.RemoveAt(sourceStackIndex);
        }
        else
        {
            victimStacks[sourceStackIndex] = sourceStack with { Cards = remainingSourceCards };
        }

        players[victimIndex] = victim with
        {
            TableStacks = victimStacks,
            Score = CalculateScore(victimStacks)
        };

        events.Add(new CardBorrowedEvent(borrower.PlayerId, victim.PlayerId, sourceStack.StackId, borrowedCard, now));

        var borrowerStacks = borrower.TableStacks.ToList();
        var borrowerHand = borrower.Hand.ToList();

        if (!string.IsNullOrWhiteSpace(borrow.DestinationStackId))
        {
            var destIndex = borrowerStacks.FindIndex(s => s.StackId == borrow.DestinationStackId);
            var destStack = borrowerStacks[destIndex];
            var combined = destStack.Cards.Append(borrowedCard).ToList();
            var isLocked = combined.Count >= state.Rules.LockStackSize;
            borrowerStacks[destIndex] = destStack with { Cards = combined, IsLocked = isLocked };

            if (isLocked && !destStack.IsLocked)
            {
                events.Add(new StackLockedEvent(borrower.PlayerId, destStack.StackId, destStack.MatchedRank, now));
            }
        }
        else if (!string.IsNullOrWhiteSpace(borrow.HandCardId))
        {
            var pairCard = borrowerHand.First(c => c.CardId == borrow.HandCardId);
            borrowerHand.Remove(pairCard);

            var newCards = new List<Card> { pairCard, borrowedCard };
            var isLocked = newCards.Count >= state.Rules.LockStackSize;
            var newStack = new MatchedStack(
                StackId: Guid.NewGuid().ToString("N")[..8],
                OwnerPlayerId: borrower.PlayerId,
                MatchedRank: borrowedCard.Rank,
                Cards: newCards,
                IsLocked: isLocked);

            borrowerStacks.Add(newStack);
            events.Add(new StackCreatedEvent(borrower.PlayerId, newStack, now));
        }

        players[currentIndex] = borrower with
        {
            Hand = borrowerHand,
            TableStacks = borrowerStacks,
            Score = CalculateScore(borrowerStacks)
        };

        return state with { Players = players };
    }

    private static TableState ApplyDiscard(TableState state, DiscardCardAction discard, DateTimeOffset now, List<GameEvent> events)
    {
        var players = state.Players.ToList();
        var current = players[state.CurrentPlayerIndex];
        var card = current.Hand.First(c => c.CardId == discard.CardId);
        var remainingHand = current.Hand.Where(c => c.CardId != discard.CardId).ToList();

        players[state.CurrentPlayerIndex] = current with { Hand = remainingHand };
        var discardPile = state.DiscardPile.Append(card).ToList();

        events.Add(new CardDiscardedEvent(current.PlayerId, card, now));

        var nextPlayerIndex = (state.CurrentPlayerIndex + 1) % players.Count;
        var nextTurnNumber = state.TurnNumber + 1;
        events.Add(new TurnAdvancedEvent(players[nextPlayerIndex].PlayerId, nextTurnNumber, now));

        return state with
        {
            Players = players,
            DiscardPile = discardPile,
            CurrentPlayerIndex = nextPlayerIndex,
            TurnNumber = nextTurnNumber,
            Phase = TurnPhase.DrawPhase
        };
    }

    private static TableState EvaluateWinCondition(TableState state, DateTimeOffset now, List<GameEvent> events)
    {
        var winner = state.Players.FirstOrDefault(p => p.Score >= state.Rules.WinningScore || p.Hand.Count == 0);
        if (winner is null)
        {
            return state;
        }

        events.Add(new GameWonEvent(winner.PlayerId, winner.Score, now));
        return state with
        {
            Phase = TurnPhase.GameOver,
            WinnerPlayerId = winner.PlayerId
        };
    }

    private static int CalculateScore(IReadOnlyList<MatchedStack> stacks)
    {
        var score = 0;
        foreach (var stack in stacks)
        {
            score += stack.Count * 2;
            if (stack.IsLocked)
            {
                score += 4; // Bonus points for locking a full stack
            }
        }

        return score;
    }

    private static List<Card>? ResolveCardsInHand(PlayerSeat player, IReadOnlyList<string> cardIds)
    {
        var resolved = new List<Card>(cardIds.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in cardIds)
        {
            if (!seen.Add(id))
            {
                return null;
            }

            var card = player.Hand.FirstOrDefault(c => c.CardId == id);
            if (card is null)
            {
                return null;
            }

            resolved.Add(card);
        }

        return resolved;
    }
}
