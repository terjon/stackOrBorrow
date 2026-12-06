using StackOrBorrow.Client.App.Services;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Models;
using Xunit;

namespace StackOrBorrow.Client.Tests;

public sealed class LocalMovePreviewServiceTests
{
    private readonly StackOrBorrowEngine _engine = new();
    private readonly LocalMovePreviewService _previewService;

    public LocalMovePreviewServiceTests()
    {
        _previewService = new LocalMovePreviewService(_engine);
    }

    [Fact]
    public void ComputePreview_DuringDrawPhase_EnablesDrawDeckAndDiscardOnly()
    {
        var state = _engine.CreateNewGame(
            gameId: "preview-draw",
            players: [("p1", "Alice", false), ("p2", "Bob", false)],
            shuffleSeed: 42);

        var preview = _previewService.ComputePreview(state, "p1");

        Assert.True(preview.IsMyTurn);
        Assert.Equal(TurnPhase.DrawPhase, preview.Phase);
        Assert.True(preview.CanDrawFromDeck);
        Assert.True(preview.CanDrawFromDiscard);
        Assert.Empty(preview.LegalNewStacks);
        Assert.Empty(preview.LegalBorrows);
        Assert.Empty(preview.HighlightedHandCardIds);
    }

    [Fact]
    public void ComputePreview_ForNonActivePlayer_ReturnsEmptyPreview()
    {
        var state = _engine.CreateNewGame(
            gameId: "preview-wait",
            players: [("p1", "Alice", false), ("p2", "Bob", false)],
            shuffleSeed: 7);

        var preview = _previewService.ComputePreview(state, "p2");

        Assert.False(preview.IsMyTurn);
        Assert.False(preview.CanDrawFromDeck);
        Assert.Empty(preview.HighlightedHandCardIds);
        Assert.Empty(preview.BorrowableOpponentStackIds);
    }

    [Fact]
    public void ComputePreview_HighlightsMatchingHandCardsForNewStacksAndExtensions()
    {
        var p1Hand = new List<Card>
        {
            new("c-7h", CardSuit.Hearts, CardRank.Seven),
            new("c-7s", CardSuit.Spades, CardRank.Seven),
            new("c-9d", CardSuit.Diamonds, CardRank.Nine),
            new("c-2c", CardSuit.Clubs, CardRank.Two)
        };

        var p1OwnStack = new MatchedStack(
            StackId: "own-9s",
            OwnerPlayerId: "p1",
            MatchedRank: CardRank.Nine,
            Cards:
            [
                new Card("c-9h", CardSuit.Hearts, CardRank.Nine),
                new Card("c-9s", CardSuit.Spades, CardRank.Nine)
            ],
            IsLocked: false);

        var state = new TableState(
            GameId: "preview-stack",
            Players:
            [
                new PlayerSeat("p1", "Alice", p1Hand, [p1OwnStack], Score: 4),
                new PlayerSeat("p2", "Bob", [new Card("c-kc", CardSuit.Clubs, CardRank.King)], Array.Empty<MatchedStack>(), Score: 0)
            ],
            CurrentPlayerIndex: 0,
            Phase: TurnPhase.ActionPhase,
            DrawPile: [new Card("c-ac", CardSuit.Clubs, CardRank.Ace)],
            DiscardPile: [new Card("c-3h", CardSuit.Hearts, CardRank.Three)],
            TurnNumber: 3,
            Rules: new GameRuleOptions());

        var preview = _previewService.ComputePreview(state, "p1");

        Assert.Single(preview.LegalNewStacks);
        Assert.Single(preview.LegalStackExtensions);
        Assert.True(_previewService.IsCardHighlighted(preview, "c-7h"));
        Assert.True(_previewService.IsCardHighlighted(preview, "c-7s"));
        Assert.True(_previewService.IsCardHighlighted(preview, "c-9d"));
        Assert.False(_previewService.IsCardHighlighted(preview, "c-2c"));
        Assert.True(_previewService.IsStackExtendable(preview, "own-9s"));
    }

    [Fact]
    public void ComputePreview_HighlightsUnlockedOpponentBorrowableStack_AndIgnoresLockedStack()
    {
        var p1Hand = new List<Card>
        {
            new("c-qh", CardSuit.Hearts, CardRank.Queen),
            new("c-4c", CardSuit.Clubs, CardRank.Four)
        };

        var unlockedOppStack = new MatchedStack(
            StackId: "opp-queens",
            OwnerPlayerId: "p2",
            MatchedRank: CardRank.Queen,
            Cards:
            [
                new Card("c-qd", CardSuit.Diamonds, CardRank.Queen),
                new Card("c-qs", CardSuit.Spades, CardRank.Queen)
            ],
            IsLocked: false);

        var lockedOppStack = new MatchedStack(
            StackId: "opp-fours",
            OwnerPlayerId: "p2",
            MatchedRank: CardRank.Four,
            Cards:
            [
                new Card("c-4h", CardSuit.Hearts, CardRank.Four),
                new Card("c-4d", CardSuit.Diamonds, CardRank.Four),
                new Card("c-4s", CardSuit.Spades, CardRank.Four),
                new Card("c-4x", CardSuit.Clubs, CardRank.Four)
            ],
            IsLocked: true);

        var state = new TableState(
            GameId: "preview-borrow",
            Players:
            [
                new PlayerSeat("p1", "Alice", p1Hand, Array.Empty<MatchedStack>(), Score: 0),
                new PlayerSeat("p2", "Bob", [new Card("c-jc", CardSuit.Clubs, CardRank.Jack)], [unlockedOppStack, lockedOppStack], Score: 16)
            ],
            CurrentPlayerIndex: 0,
            Phase: TurnPhase.ActionPhase,
            DrawPile: [new Card("c-5h", CardSuit.Hearts, CardRank.Five)],
            DiscardPile: [new Card("c-6h", CardSuit.Hearts, CardRank.Six)],
            TurnNumber: 4,
            Rules: new GameRuleOptions());

        var preview = _previewService.ComputePreview(state, "p1");

        Assert.True(_previewService.IsStackBorrowable(preview, "opp-queens"));
        Assert.False(_previewService.IsStackBorrowable(preview, "opp-fours"));
        Assert.True(_previewService.IsCardHighlighted(preview, "c-qh"));
        Assert.False(_previewService.IsCardHighlighted(preview, "c-4c"));
        Assert.Single(_previewService.GetBorrowsForStack(preview, "opp-queens"));
    }
}
