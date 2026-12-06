namespace StackOrBorrow.Core.Models;

public enum CardSuit
{
    Hearts = 0,
    Diamonds = 1,
    Clubs = 2,
    Spades = 3
}

public enum CardRank
{
    Ace = 1,
    Two = 2,
    Three = 3,
    Four = 4,
    Five = 5,
    Six = 6,
    Seven = 7,
    Eight = 8,
    Nine = 9,
    Ten = 10,
    Jack = 11,
    Queen = 12,
    King = 13
}

public sealed record Card(string CardId, CardSuit Suit, CardRank Rank)
{
    public string DisplayLabel => $"{Rank} of {Suit}";
}
