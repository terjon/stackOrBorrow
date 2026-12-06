using Bunit;
using StackOrBorrow.Client.App.Components.Shared;
using StackOrBorrow.Core.Models;
using Xunit;

namespace StackOrBorrow.Client.Tests;

public sealed class CardViewTests : TestContext
{
    [Fact]
    public void CardView_RendersRankSuitHighlightAndHandlesClick()
    {
        var card = new Card("c-ah", CardSuit.Hearts, CardRank.Ace);
        Card? clickedCard = null;

        var cut = RenderComponent<CardView>(parameters => parameters
            .Add(p => p.Card, card)
            .Add(p => p.IsHighlighted, true)
            .Add(p => p.IsSelected, true)
            .Add(p => p.OnCardClick, c => clickedCard = c));

        var button = cut.Find("button.playing-card");
        Assert.Contains("suit-red", button.ClassName);
        Assert.Contains("card-highlighted", button.ClassName);
        Assert.Contains("card-selected", button.ClassName);
        Assert.Contains("A", cut.Markup);
        Assert.Contains("♥", cut.Markup);

        button.Click();
        Assert.Equal(card, clickedCard);
    }

    [Fact]
    public void CardView_FaceDown_RendersCardBackWithoutRevealingRank()
    {
        var card = new Card("c-ks", CardSuit.Spades, CardRank.King);

        var cut = RenderComponent<CardView>(parameters => parameters
            .Add(p => p.Card, card)
            .Add(p => p.IsFaceDown, true));

        var button = cut.Find("button.playing-card");
        Assert.Contains("card-back", button.ClassName);
        Assert.NotNull(cut.Find(".card-back-pattern"));
        Assert.DoesNotContain("♠", cut.Markup);
    }

    [Fact]
    public void StackPileView_RendersBorrowableBadgeAndHandlesClick()
    {
        var stack = new MatchedStack(
            StackId: "stk-1",
            OwnerPlayerId: "p2",
            MatchedRank: CardRank.Ten,
            Cards:
            [
                new Card("c-10h", CardSuit.Hearts, CardRank.Ten),
                new Card("c-10s", CardSuit.Spades, CardRank.Ten)
            ],
            IsLocked: false);

        MatchedStack? clickedStack = null;

        var cut = RenderComponent<StackPileView>(parameters => parameters
            .Add(p => p.Stack, stack)
            .Add(p => p.IsBorrowable, true)
            .Add(p => p.OnStackClick, s => clickedStack = s));

        var container = cut.Find("div.stack-pile");
        Assert.Contains("stack-unlocked", container.ClassName);
        Assert.Contains("stack-borrowable", container.ClassName);
        Assert.Contains("Borrowable", cut.Markup);
        Assert.Equal(2, cut.FindAll(".stack-card-slot").Count);

        container.Click();
        Assert.Equal(stack, clickedStack);
    }

    [Fact]
    public void StackPileView_LockedStack_RendersLockedIndicator()
    {
        var stack = new MatchedStack(
            StackId: "stk-lock",
            OwnerPlayerId: "p1",
            MatchedRank: CardRank.King,
            Cards:
            [
                new Card("c-kh", CardSuit.Hearts, CardRank.King),
                new Card("c-kd", CardSuit.Diamonds, CardRank.King),
                new Card("c-kc", CardSuit.Clubs, CardRank.King),
                new Card("c-ks", CardSuit.Spades, CardRank.King)
            ],
            IsLocked: true);

        var cut = RenderComponent<StackPileView>(parameters => parameters
            .Add(p => p.Stack, stack)
            .Add(p => p.IsBorrowable, false));

        var container = cut.Find("div.stack-pile");
        Assert.Contains("stack-locked", container.ClassName);
        Assert.Contains("Locked", cut.Markup);
        Assert.Equal(4, cut.FindAll(".stack-card-slot").Count);
    }
}
