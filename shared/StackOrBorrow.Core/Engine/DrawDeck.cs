using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.Engine;

public static class DrawDeck
{
    public static List<Card> CreateStandardDeck()
    {
        var cards = new List<Card>(52);
        foreach (var suit in Enum.GetValues<CardSuit>())
        {
            foreach (var rank in Enum.GetValues<CardRank>())
            {
                cards.Add(new Card($"{suit}-{rank}", suit, rank));
            }
        }

        return cards;
    }

    public static List<Card> Shuffle(IEnumerable<Card> cards, int? seed = null)
    {
        var list = cards.ToList();
        var rng = seed.HasValue ? new Random(seed.Value) : Random.Shared;

        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }
}
