/*
 * File: IStackOrBorrowEngine.cs
 * Purpose: Defines the core deterministic game engine contract for creating matches, validating moves, applying actions, and listing legal maneuvers.
 * Structure:
 *   - IStackOrBorrowEngine: Interface exposing CreateNewGame, ValidateAction, ApplyAction, and GetLegalActions
 */
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.Engine;

public interface IStackOrBorrowEngine
{
    TableState CreateNewGame(
        string gameId,
        IReadOnlyList<(string PlayerId, string DisplayName, bool IsBot)> players,
        CosmicRuleOptions? options = null,
        int? shuffleSeed = null);

    MoveValidationResult ValidateAction(TableState state, GameAction action);

    TurnExecutionResult ApplyAction(TableState state, GameAction action);

    IReadOnlyList<GameAction> GetLegalActions(ClientTableView view, string playerId);
}
