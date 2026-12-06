/*
 * File: DeepSpaceDeckBuilderTests.cs
 * Purpose: Unit tests verifying exact combinatorial distributions and deterministic shuffling for Stellar Mantis decks.
 * Structure:
 *   - Standard105Deck_HasExactCombinatorialDistribution: Checks 105 cards, 7 suits x 15, and 35 unique 3-suit Sensor Pings
 *   - EscapePod60Deck_HasExactCombinatorialDistribution: Checks 60 cards, 6 suits x 10 (excluding Pulsar), and 20 Sensor Pings
 *   - Shuffle_WithSameSeed_ProducesIdenticalOrder: Verifies deterministic Fisher-Yates shuffling with identical seeds
 */
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Models;
using Xunit;

namespace StackOrBorrow.Core.Tests;

public sealed class DeepSpaceDeckBuilderTests
{
    [Fact]
    public void Standard105Deck_HasExactCombinatorialDistribution()
    {
        var deck = DeepSpaceDeckBuilder.CreateDeck(DeckEdition.Standard105);

        Assert.Equal(105, deck.Count);
        Assert.Equal(105, deck.Select(c => c.CardId).Distinct().Count());
        Assert.All(deck, card => Assert.True(card.IsConsistent));

        // 7 stellar suits, exactly 15 cards per suit
        var bySuit = deck.GroupBy(c => c.FrontSuit).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(7, bySuit.Count);
        Assert.All(bySuit.Values, count => Assert.Equal(15, count));

        // C(7,3) = 35 unique 3-suit Sensor Pings, each appearing exactly 3 times (once per suit on front)
        var byPing = deck.GroupBy(c => c.BackPing).ToList();
        Assert.Equal(35, byPing.Count);
        foreach (var group in byPing)
        {
            Assert.Equal(3, group.Count());
            var frontSuits = group.Select(c => c.FrontSuit).OrderBy(s => s).ToList();
            var pingSuits = group.Key.Suits.OrderBy(s => s).ToList();
            Assert.Equal(pingSuits, frontSuits);
        }
    }

    [Fact]
    public void EscapePod60Deck_HasExactCombinatorialDistribution()
    {
        var deck = DeepSpaceDeckBuilder.CreateDeck(DeckEdition.EscapePod60);

        Assert.Equal(60, deck.Count);
        Assert.All(deck, card => Assert.True(card.IsConsistent));

        // 6 stellar suits, exactly 10 cards per suit
        var bySuit = deck.GroupBy(c => c.FrontSuit).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(6, bySuit.Count);
        Assert.False(bySuit.ContainsKey(StellarSuit.Pulsar));
        Assert.All(bySuit.Values, count => Assert.Equal(10, count));

        // C(6,3) = 20 unique 3-suit Sensor Pings, each appearing 3 times
        var byPing = deck.GroupBy(c => c.BackPing).ToList();
        Assert.Equal(20, byPing.Count);
        Assert.All(byPing, g => Assert.Equal(3, g.Count()));
    }

    [Fact]
    public void Shuffle_WithSameSeed_ProducesIdenticalOrder()
    {
        var deck = DeepSpaceDeckBuilder.CreateDeck(DeckEdition.Standard105);
        var shuffle1 = DeepSpaceDeckBuilder.Shuffle(deck, seed: 12345);
        var shuffle2 = DeepSpaceDeckBuilder.Shuffle(deck, seed: 12345);

        Assert.Equal(shuffle1.Select(c => c.CardId), shuffle2.Select(c => c.CardId));
    }
}
