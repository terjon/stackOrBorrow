using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.Engine;

public interface IStackOrBorrowEngine
{
    TableState CreateNewGame(
        string gameId,
        IReadOnlyList<(string PlayerId, string DisplayName, bool IsBot)> players,
        GameRuleOptions? options = null,
        int? shuffleSeed = null);

    MoveValidationResult ValidateAction(TableState state, GameAction action);

    TurnExecutionResult ApplyAction(TableState state, GameAction action);

    IReadOnlyList<GameAction> GetLegalActions(TableState state, string playerId);
}
