namespace StackOrBorrow.Core.Models;

/// <summary>
/// A table stack of rank-matched cards owned by a player.
/// Unlocked stacks can be borrowed from by opponents; locked stacks are safe and score bonus points.
/// </summary>
public sealed record MatchedStack(
    string StackId,
    string OwnerPlayerId,
    CardRank MatchedRank,
    IReadOnlyList<Card> Cards,
    bool IsLocked)
{
    public int Count => Cards.Count;
    public Card? TopCard => Cards.Count > 0 ? Cards[^1] : null;
}
