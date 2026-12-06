/*
 * File: GameplayDtos.cs
 * Purpose: Defines shared gameplay transport contracts for submitting turn actions, returning state updates, and room chat.
 * Structure:
 *   - SubmitActionRequest: Envelope pairing a room ID with a GameAction
 *   - ActionResultDto: Action outcome with validation errors, projected ClientTableView, events, and correlation ID
 *   - ChatMessageDto: In-room chat message payload with sender metadata and timestamp
 */
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Contracts.Gameplay;

public sealed record SubmitActionRequest(string RoomId, GameAction Action);

public sealed record ActionResultDto(
    bool Success,
    string? ErrorCode,
    string? ErrorMessage,
    ClientTableView? UpdatedTableView,
    IReadOnlyList<GameEvent> Events,
    string? CorrelationId = null);

public sealed record ChatMessageDto(
    string MessageId,
    string RoomId,
    string SenderPlayerId,
    string SenderDisplayName,
    string Content,
    DateTimeOffset SentAtUtc);
