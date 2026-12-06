using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;
using Xunit;

namespace StackOrBorrow.Core.Tests;

public sealed class StackOrBorrowEngineTests
{
    private readonly StackOrBorrowEngine _engine = new();

    [Fact]
    public void CreateNewGame_DealsInitialHandsAndStartsInDrawPhase()
    {
        var state = _engine.CreateNewGame(
            gameId: "game-1",
            players:
            [
                ("p1", "Alice", false),
                ("p2", "Bob", false)
            ],
            shuffleSeed: 42);

        Assert.Equal(TurnPhase.DrawPhase, state.Phase);
        Assert.Equal(2, state.Players.Count);
        Assert.All(state.Players, p => Assert.Equal(state.Rules.InitialHandSize, p.Hand.Count));
        Assert.Single(state.DiscardPile);
    }

    [Fact]
    public void DrawAndDiscard_AdvancesTurnToNextPlayer()
    {
        var state = _engine.CreateNewGame(
            gameId: "game-2",
            players:
            [
                ("p1", "Alice", false),
                ("p2", "Bob", false)
            ],
            shuffleSeed: 99);

        var drawResult = _engine.ApplyAction(state, new DrawCardAction("p1", DrawSource.DrawPile));
        Assert.True(drawResult.Success);
        Assert.Equal(TurnPhase.ActionPhase, drawResult.State.Phase);
        Assert.Contains(drawResult.Events, e => e is CardDrawnEvent);

        var cardToDiscard = drawResult.State.CurrentPlayer.Hand[0].CardId;
        var discardResult = _engine.ApplyAction(drawResult.State, new DiscardCardAction("p1", cardToDiscard));

        Assert.True(discardResult.Success);
        Assert.Equal("p2", discardResult.State.CurrentPlayer.PlayerId);
        Assert.Equal(TurnPhase.DrawPhase, discardResult.State.Phase);
        Assert.Contains(discardResult.Events, e => e is TurnAdvancedEvent);
    }

    [Fact]
    public void BorrowCard_TakesTopCardFromOpponentUnlockedStack()
    {
        var p1Hand = new List<Card> { new("Hearts-Seven", CardSuit.Hearts, CardRank.Seven) };
        var p2Stack = new MatchedStack(
            StackId: "stk-1",
            OwnerPlayerId: "p2",
            MatchedRank: CardRank.Seven,
            Cards:
            [
                new("Clubs-Seven", CardSuit.Clubs, CardRank.Seven),
                new("Spades-Seven", CardSuit.Spades, CardRank.Seven)
            ],
            IsLocked: false);

        var state = new TableState(
            GameId: "borrow-test",
            Players:
            [
                new PlayerSeat("p1", "Alice", p1Hand, Array.Empty<MatchedStack>(), 0),
                new PlayerSeat("p2", "Bob", [new("Diamonds-Two", CardSuit.Diamonds, CardRank.Two)], [p2Stack], 4)
            ],
            CurrentPlayerIndex: 0,
            Phase: TurnPhase.ActionPhase,
            DrawPile: [new("Hearts-Ace", CardSuit.Hearts, CardRank.Ace)],
            DiscardPile: [new("Clubs-King", CardSuit.Clubs, CardRank.King)],
            TurnNumber: 3,
            Rules: new GameRuleOptions());

        var result = _engine.ApplyAction(
            state,
            new BorrowCardAction("p1", "p2", "stk-1", HandCardId: "Hearts-Seven"));

        Assert.True(result.Success);
        Assert.Contains(result.Events, e => e is CardBorrowedEvent);
        Assert.Single(result.State.Players[0].TableStacks);
        Assert.Equal(2, result.State.Players[0].TableStacks[0].Count);
        Assert.Single(result.State.Players[1].TableStacks[0].Cards);
    }
}
