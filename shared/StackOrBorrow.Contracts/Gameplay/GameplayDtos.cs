using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Contracts.Gameplay;

public sealed record SubmitActionRequest(string RoomId, GameAction Action);

public sealed record ActionResultDto(
    bool Success,
    string? ErrorCode,
    string? ErrorMessage,
    TableState? UpdatedState,
    IReadOnlyList<GameEvent> Events);

public sealed record ChatMessageDto(
    string MessageId,
    string RoomId,
    string SenderPlayerId,
    string SenderDisplayName,
    string Content,
    DateTimeOffset SentAtUtc);
