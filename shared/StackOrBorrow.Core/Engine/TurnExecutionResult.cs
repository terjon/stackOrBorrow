/*
 * File: TurnExecutionResult.cs
 * Purpose: Defines result records returned by the game engine for move validation and turn execution.
 * Structure:
 *   - MoveValidationResult: Validity flag with optional error code and message plus Valid/Invalid factories
 *   - TurnExecutionResult: Outcome pairing validation, resulting TableState, and emitted GameEvents
 */
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Core.Engine;

public sealed record MoveValidationResult(bool IsValid, string? ErrorCode = null, string? ErrorMessage = null)
{
    public static MoveValidationResult Valid() => new(true);
    public static MoveValidationResult Invalid(string errorCode, string errorMessage) => new(false, errorCode, errorMessage);
}

public sealed record TurnExecutionResult(
    bool Success,
    MoveValidationResult Validation,
    TableState State,
    IReadOnlyList<GameEvent> Events)
{
    public static TurnExecutionResult Failed(TableState unchangedState, MoveValidationResult validation) =>
        new(false, validation, unchangedState, Array.Empty<GameEvent>());
}
