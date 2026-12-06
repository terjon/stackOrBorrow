namespace StackOrBorrow.Core.Models;

public sealed record PlayerSeat(
    string PlayerId,
    string DisplayName,
    IReadOnlyList<Card> Hand,
    IReadOnlyList<MatchedStack> TableStacks,
    int Score,
    bool IsConnected = true,
    bool IsBot = false);

public enum TurnPhase
{
    WaitingForPlayers = 0,
    DrawPhase = 1,
    ActionPhase = 2,
    TurnEnd = 3,
    GameOver = 4
}

public sealed record GameRuleOptions(
    int MinPlayers = 2,
    int MaxPlayers = 4,
    int InitialHandSize = 7,
    int MinStackSize = 2,
    int LockStackSize = 4,
    bool AllowBorrowFromTopOnly = true,
    int WinningScore = 25);
