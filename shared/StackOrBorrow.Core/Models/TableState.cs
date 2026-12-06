namespace StackOrBorrow.Core.Models;

/// <summary>
/// Authoritative, serializable snapshot of a Stack Or Borrow table.
/// </summary>
public sealed record TableState(
    string GameId,
    IReadOnlyList<PlayerSeat> Players,
    int CurrentPlayerIndex,
    TurnPhase Phase,
    IReadOnlyList<Card> DrawPile,
    IReadOnlyList<Card> DiscardPile,
    int TurnNumber,
    GameRuleOptions Rules,
    string? WinnerPlayerId = null)
{
    public PlayerSeat CurrentPlayer => Players[CurrentPlayerIndex];
    public Card? TopDiscard => DiscardPile.Count > 0 ? DiscardPile[^1] : null;
}
