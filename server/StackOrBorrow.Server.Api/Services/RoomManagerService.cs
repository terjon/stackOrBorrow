/*
 * File: RoomManagerService.cs
 * Purpose: Thread-safe singleton implementation of IRoomManagerService managing all active Stack Or Borrow rooms, match execution, presence, and observability events.
 * Structure:
 *   - Concurrent room/invite-code/user-connection registries with per-room SemaphoreSlim locking
 *   - Room lifecycle operations (CreateRoomAsync, JoinRoomAsync, LeaveRoomAsync, SetReadyAsync, StartMatchAsync, ForceCloseRoomAsync, KickPlayerAsync)
 *   - Gameplay action validation/execution via IStackOrBorrowEngine with redacted TableViewProjector output and SQLite observability logging
 *   - Presence tracking, idle room pruning, server metrics computation, invite code generation, and SHA-256 room password hashing
 */
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StackOrBorrow.Contracts.Admin;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Core.Serialization;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Observability;

namespace StackOrBorrow.Server.Api.Services;

public sealed class RoomManagerService : IRoomManagerService
{
    private const string LogCategory = "StackOrBorrow.Server.Api.Services.RoomManagerService";

    private readonly IStackOrBorrowEngine _engine;
    private readonly ISqliteObservabilitySink? _observabilitySink;
    private readonly ConcurrentDictionary<string, GameRoomInstance> _rooms = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _inviteCodeIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _userConnections = new(StringComparer.Ordinal);
    private readonly DateTimeOffset _startedAtUtc = DateTimeOffset.UtcNow;

    public RoomManagerService(
        IStackOrBorrowEngine engine,
        ISqliteObservabilitySink? observabilitySink = null)
    {
        _engine = engine;
        _observabilitySink = observabilitySink;
    }

    public IReadOnlyList<RoomSummaryDto> GetPublicRooms()
    {
        return _rooms.Values
            .Where(r => r.Visibility == RoomVisibility.Public && r.Status != RoomStatus.Closed)
            .OrderByDescending(r => r.CreatedAtUtc)
            .Select(r => r.ToSummaryDto())
            .ToList();
    }

    public IReadOnlyList<RoomSummaryDto> GetAllRooms()
    {
        return _rooms.Values
            .Where(r => r.Status != RoomStatus.Closed)
            .OrderByDescending(r => r.CreatedAtUtc)
            .Select(r => r.ToSummaryDto())
            .ToList();
    }

    public RoomDetailDto? GetRoomDetail(string roomId)
    {
        return _rooms.TryGetValue(roomId, out var room) ? room.ToDetailDto() : null;
    }

    public TableState? GetFullTableState(string roomId)
    {
        return _rooms.TryGetValue(roomId, out var room) ? room.CurrentTableState : null;
    }

    public Task<RoomDetailDto> CreateRoomAsync(
        string hostPlayerId,
        string hostDisplayName,
        CreateRoomRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.RoomName))
        {
            throw new ArgumentException("Room name is required.", nameof(request));
        }

        var roomId = Guid.NewGuid().ToString("N")[..12];
        var inviteCode = GenerateUniqueInviteCode();
        var ruleOptions = request.RuleOptions ?? new CosmicRuleOptions();
        var passwordHash = string.IsNullOrEmpty(request.Password)
            ? null
            : HashPassword(roomId, request.Password);

        var room = new GameRoomInstance(
            roomId,
            request.RoomName.Trim(),
            inviteCode,
            request.Visibility,
            passwordHash,
            ruleOptions,
            hostPlayerId,
            hostDisplayName);

        if (!_rooms.TryAdd(roomId, room))
        {
            room.Dispose();
            throw new InvalidOperationException("Failed to create room due to ID collision.");
        }

        _inviteCodeIndex[inviteCode] = roomId;

        LogEvent(
            level: "Information",
            eventName: "RoomCreated",
            message: $"Room '{room.RoomName}' created by {hostDisplayName} ({ruleOptions.Edition}, max {ruleOptions.EffectiveMaxPlayers} players).",
            roomId: roomId,
            playerId: hostPlayerId,
            payload: new
            {
                room.RoomName,
                room.Visibility,
                ruleOptions.Edition,
                ruleOptions.EffectiveMaxPlayers,
                ruleOptions.HardcoreTelemetry
            });

        return Task.FromResult(room.ToDetailDto());
    }

    public async Task<RoomDetailDto> JoinRoomAsync(
        string playerId,
        string displayName,
        JoinRoomRequest request,
        CancellationToken cancellationToken = default)
    {
        var room = ResolveRoom(request.RoomId, request.InviteCode)
            ?? throw new KeyNotFoundException("Room not found.");

        await room.Lock.WaitAsync(cancellationToken);
        try
        {
            if (room.Status == RoomStatus.Closed)
            {
                throw new InvalidOperationException("Room has been closed.");
            }

            if (room.PasswordHash is not null)
            {
                if (string.IsNullOrEmpty(request.Password) || !VerifyPassword(room.RoomId, request.Password, room.PasswordHash))
                {
                    throw new UnauthorizedAccessException("Invalid room password.");
                }
            }

            if (room.Participants.TryGetValue(playerId, out var existing))
            {
                existing.DisplayName = displayName;
                existing.IsConnected = true;
                room.Touch();

                LogEvent(
                    level: "Information",
                    eventName: "PlayerRejoined",
                    message: $"Player '{displayName}' rejoined room '{room.RoomName}'.",
                    roomId: room.RoomId,
                    playerId: playerId);

                return room.ToDetailDto();
            }

            var joinAsSpectator = request.AsSpectator || room.Status != RoomStatus.Lobby;
            if (!joinAsSpectator && room.ActivePlayerCount >= room.RuleOptions.EffectiveMaxPlayers)
            {
                throw new InvalidOperationException(
                    $"Room is full (max {room.RuleOptions.EffectiveMaxPlayers} players for {room.RuleOptions.Edition}).");
            }

            room.Participants[playerId] = new RoomParticipant
            {
                PlayerId = playerId,
                DisplayName = displayName,
                IsReady = false,
                IsConnected = true,
                IsSpectator = joinAsSpectator,
                IsHost = false
            };

            room.Touch();

            LogEvent(
                level: "Information",
                eventName: "PlayerJoined",
                message: $"Player '{displayName}' joined room '{room.RoomName}'{(joinAsSpectator ? " as spectator" : string.Empty)}.",
                roomId: room.RoomId,
                playerId: playerId,
                payload: new
                {
                    DisplayName = displayName,
                    IsSpectator = joinAsSpectator,
                    ActivePlayerCount = room.ActivePlayerCount,
                    MaxPlayers = room.RuleOptions.EffectiveMaxPlayers
                });

            return room.ToDetailDto();
        }
        finally
        {
            room.Lock.Release();
        }
    }

    public async Task<(RoomDetailDto? UpdatedRoom, bool RoomClosed)> LeaveRoomAsync(
        string roomId,
        string playerId,
        CancellationToken cancellationToken = default)
    {
        if (!_rooms.TryGetValue(roomId, out var room))
        {
            return (null, false);
        }

        await room.Lock.WaitAsync(cancellationToken);
        try
        {
            if (!room.Participants.Remove(playerId, out var removed))
            {
                return (room.ToDetailDto(), false);
            }

            if (room.Participants.Count == 0)
            {
                room.Status = RoomStatus.Closed;
                _rooms.TryRemove(roomId, out _);
                _inviteCodeIndex.TryRemove(room.InviteCode, out _);

                LogEvent(
                    level: "Information",
                    eventName: "PlayerLeft",
                    message: $"Last participant '{removed.DisplayName}' left room '{room.RoomName}'; room closed.",
                    roomId: roomId,
                    playerId: playerId,
                    payload: new { RoomClosed = true });

                return (null, true);
            }

            if (room.HostPlayerId == playerId)
            {
                var nextHost = room.Participants.Values.FirstOrDefault(p => !p.IsSpectator)
                    ?? room.Participants.Values.First();
                nextHost.IsHost = true;
                room.HostPlayerId = nextHost.PlayerId;
            }

            room.Touch();

            LogEvent(
                level: "Information",
                eventName: "PlayerLeft",
                message: $"Player '{removed.DisplayName}' left room '{room.RoomName}'.",
                roomId: roomId,
                playerId: playerId,
                payload: new
                {
                    RoomClosed = false,
                    RemainingParticipants = room.Participants.Count,
                    NewHostPlayerId = room.HostPlayerId
                });

            return (room.ToDetailDto(), false);
        }
        finally
        {
            room.Lock.Release();
        }
    }

    public async Task<RoomDetailDto> SetReadyAsync(
        string roomId,
        string playerId,
        bool isReady,
        CancellationToken cancellationToken = default)
    {
        var room = GetRoomOrThrow(roomId);

        await room.Lock.WaitAsync(cancellationToken);
        try
        {
            if (room.Status != RoomStatus.Lobby)
            {
                throw new InvalidOperationException("Cannot change ready state outside the lobby.");
            }

            if (!room.Participants.TryGetValue(playerId, out var participant))
            {
                throw new KeyNotFoundException("Player is not in this room.");
            }

            if (participant.IsSpectator)
            {
                throw new InvalidOperationException("Spectators cannot toggle ready state.");
            }

            participant.IsReady = isReady;
            room.Touch();
            return room.ToDetailDto();
        }
        finally
        {
            room.Lock.Release();
        }
    }

    public async Task<RoomDetailDto> StartMatchAsync(
        string roomId,
        string requestingPlayerId,
        CancellationToken cancellationToken = default)
    {
        var room = GetRoomOrThrow(roomId);

        await room.Lock.WaitAsync(cancellationToken);
        try
        {
            if (room.Status != RoomStatus.Lobby)
            {
                throw new InvalidOperationException("Match has already started or room is closed.");
            }

            if (room.HostPlayerId != requestingPlayerId)
            {
                throw new UnauthorizedAccessException("Only the room host can start the match.");
            }

            var activePlayers = room.Participants.Values.Where(p => !p.IsSpectator).ToList();
            if (activePlayers.Count < room.RuleOptions.MinPlayers)
            {
                throw new InvalidOperationException($"At least {room.RuleOptions.MinPlayers} players are required to start.");
            }

            if (activePlayers.Any(p => !p.IsReady))
            {
                throw new InvalidOperationException("All seated players must be ready before starting the match.");
            }

            var matchId = Guid.NewGuid().ToString("N");
            var enginePlayers = activePlayers
                .Select(p => (p.PlayerId, p.DisplayName, IsBot: false))
                .ToList();

            room.CurrentTableState = _engine.CreateNewGame(matchId, enginePlayers, room.RuleOptions);
            room.ActiveMatchId = matchId;
            room.Status = RoomStatus.InProgress;
            room.Touch();

            LogEvent(
                level: "Information",
                eventName: "MatchStarted",
                message: $"Match '{matchId}' started in room '{room.RoomName}' with {activePlayers.Count} commanders ({room.RuleOptions.Edition}).",
                roomId: roomId,
                playerId: requestingPlayerId,
                payload: new
                {
                    MatchId = matchId,
                    PlayerCount = activePlayers.Count,
                    room.RuleOptions.Edition,
                    room.RuleOptions.HardcoreTelemetry,
                    WinningVaultTarget = room.CurrentTableState.WinningVaultTarget,
                    DuelChainPiracyActive = room.CurrentTableState.DuelChainPiracyActive
                });

            return room.ToDetailDto();
        }
        finally
        {
            room.Lock.Release();
        }
    }

    public async Task<ActionResultDto> SubmitActionAsync(
        string roomId,
        string playerId,
        GameAction action,
        CancellationToken cancellationToken = default)
    {
        var correlationId = Activity.Current?.Id ?? Guid.NewGuid().ToString("N")[..12];

        if (!_rooms.TryGetValue(roomId, out var room))
        {
            LogEvent(
                level: "Warning",
                eventName: "ActionValidationFailed",
                message: $"Action rejected: room '{roomId}' does not exist.",
                correlationId: correlationId,
                roomId: roomId,
                playerId: playerId,
                payload: new { ErrorCode = "ROOM_NOT_FOUND", Action = action });

            return new ActionResultDto(
                false,
                "ROOM_NOT_FOUND",
                "Room does not exist.",
                null,
                Array.Empty<GameEvent>(),
                correlationId);
        }

        await room.Lock.WaitAsync(cancellationToken);
        try
        {
            var currentView = room.GetRedactedTableView();

            if (room.Status != RoomStatus.InProgress || room.CurrentTableState is null)
            {
                LogEvent(
                    level: "Warning",
                    eventName: "ActionValidationFailed",
                    message: "Action rejected: match is not currently in progress.",
                    correlationId: correlationId,
                    roomId: roomId,
                    playerId: playerId,
                    payload: new { ErrorCode = "MATCH_NOT_ACTIVE", Action = action });

                return new ActionResultDto(
                    false,
                    "MATCH_NOT_ACTIVE",
                    "Match is not currently in progress.",
                    currentView,
                    Array.Empty<GameEvent>(),
                    correlationId);
            }

            if (!string.Equals(action.PlayerId, playerId, StringComparison.Ordinal))
            {
                LogEvent(
                    level: "Warning",
                    eventName: "ActionValidationFailed",
                    message: "Action rejected: action player does not match authenticated user.",
                    correlationId: correlationId,
                    roomId: roomId,
                    playerId: playerId,
                    payload: new { ErrorCode = "PLAYER_MISMATCH", ActionPlayerId = action.PlayerId });

                return new ActionResultDto(
                    false,
                    "PLAYER_MISMATCH",
                    "Action player does not match authenticated user.",
                    currentView,
                    Array.Empty<GameEvent>(),
                    correlationId);
            }

            if (!room.Participants.TryGetValue(playerId, out var participant) || participant.IsSpectator)
            {
                LogEvent(
                    level: "Warning",
                    eventName: "ActionValidationFailed",
                    message: "Action rejected: only seated players can submit game actions.",
                    correlationId: correlationId,
                    roomId: roomId,
                    playerId: playerId,
                    payload: new { ErrorCode = "NOT_A_PLAYER" });

                return new ActionResultDto(
                    false,
                    "NOT_A_PLAYER",
                    "Only seated players can submit game actions.",
                    currentView,
                    Array.Empty<GameEvent>(),
                    correlationId);
            }

            var execution = _engine.ApplyAction(room.CurrentTableState, action);
            if (!execution.Success)
            {
                LogEvent(
                    level: "Warning",
                    eventName: "ActionValidationFailed",
                    message: $"Action '{action.GetType().Name}' failed validation: {execution.Validation.ErrorCode} - {execution.Validation.ErrorMessage}",
                    correlationId: correlationId,
                    roomId: roomId,
                    playerId: playerId,
                    payload: new
                    {
                        execution.Validation.ErrorCode,
                        execution.Validation.ErrorMessage,
                        Action = action
                    });

                return new ActionResultDto(
                    false,
                    execution.Validation.ErrorCode,
                    execution.Validation.ErrorMessage,
                    currentView,
                    Array.Empty<GameEvent>(),
                    correlationId);
            }

            room.CurrentTableState = execution.State;
            var updatedView = TableViewProjector.Project(execution.State);

            LogEvent(
                level: "Information",
                eventName: "ActionExecuted",
                message: $"Executed '{action.GetType().Name}' by '{participant.DisplayName}' on turn {execution.State.TurnNumber} ({execution.Events.Count} events).",
                correlationId: correlationId,
                roomId: roomId,
                playerId: playerId,
                payload: new
                {
                    ActionType = action.GetType().Name,
                    Action = action,
                    TurnNumber = execution.State.TurnNumber,
                    DeepSpaceDeckCount = execution.State.DeepSpaceDeck.Count,
                    Events = execution.Events
                });

            if (execution.State.Phase == TurnPhase.GameOver)
            {
                room.Status = RoomStatus.Completed;
                LogEvent(
                    level: "Information",
                    eventName: "MatchCompleted",
                    message: execution.State.IsDraw
                        ? $"Match '{execution.State.GameId}' in room '{room.RoomName}' ended in a draw."
                        : $"Match '{execution.State.GameId}' in room '{room.RoomName}' won by '{execution.State.WinnerPlayerId}'.",
                    correlationId: correlationId,
                    roomId: roomId,
                    playerId: execution.State.WinnerPlayerId,
                    payload: new
                    {
                        MatchId = execution.State.GameId,
                        execution.State.WinnerPlayerId,
                        execution.State.IsDraw,
                        execution.State.TurnNumber,
                        execution.State.WinningVaultTarget
                    });
            }

            room.Touch();

            return new ActionResultDto(
                true,
                null,
                null,
                updatedView,
                execution.Events,
                correlationId);
        }
        finally
        {
            room.Lock.Release();
        }
    }

    public async Task<bool> ForceCloseRoomAsync(
        string roomId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (!_rooms.TryRemove(roomId, out var room))
        {
            return false;
        }

        await room.Lock.WaitAsync(cancellationToken);
        try
        {
            room.Status = RoomStatus.Closed;
            _inviteCodeIndex.TryRemove(room.InviteCode, out _);
            var participantCount = room.Participants.Count;
            room.Participants.Clear();

            LogEvent(
                level: "Warning",
                eventName: "RoomForceClosed",
                message: $"Room '{room.RoomName}' force-closed. Reason: {reason}",
                roomId: roomId,
                payload: new
                {
                    room.RoomName,
                    Reason = reason,
                    DisplacedParticipants = participantCount
                });

            return true;
        }
        finally
        {
            room.Lock.Release();
        }
    }

    public async Task<RoomDetailDto?> KickPlayerAsync(
        string roomId,
        string targetPlayerId,
        CancellationToken cancellationToken = default)
    {
        LogEvent(
            level: "Warning",
            eventName: "PlayerKicked",
            message: $"Player '{targetPlayerId}' kicked from room '{roomId}'.",
            roomId: roomId,
            playerId: targetPlayerId);

        var (updatedRoom, _) = await LeaveRoomAsync(roomId, targetPlayerId, cancellationToken);
        return updatedRoom;
    }

    public async Task<IReadOnlyList<RoomDetailDto>> SetPlayerConnectionAsync(
        string playerId,
        bool isConnected,
        CancellationToken cancellationToken = default)
    {
        var updated = new List<RoomDetailDto>();

        foreach (var room in _rooms.Values)
        {
            if (!room.Participants.ContainsKey(playerId))
            {
                continue;
            }

            await room.Lock.WaitAsync(cancellationToken);
            try
            {
                if (room.Participants.TryGetValue(playerId, out var participant))
                {
                    participant.IsConnected = isConnected;
                    room.Touch();
                    updated.Add(room.ToDetailDto());
                }
            }
            finally
            {
                room.Lock.Release();
            }
        }

        return updated;
    }

    public async Task<IReadOnlyList<string>> CleanupIdleRoomsAsync(
        TimeSpan idleTimeout,
        CancellationToken cancellationToken = default)
    {
        var cutoff = DateTimeOffset.UtcNow - idleTimeout;
        var closedRoomIds = new List<string>();

        foreach (var kvp in _rooms)
        {
            var room = kvp.Value;
            if (room.LastActivityUtc > cutoff)
            {
                continue;
            }

            await room.Lock.WaitAsync(cancellationToken);
            try
            {
                if (room.LastActivityUtc <= cutoff && _rooms.TryRemove(room.RoomId, out _))
                {
                    room.Status = RoomStatus.Closed;
                    _inviteCodeIndex.TryRemove(room.InviteCode, out _);
                    closedRoomIds.Add(room.RoomId);
                }
            }
            finally
            {
                room.Lock.Release();
            }
        }

        return closedRoomIds;
    }

    public ServerMetricsDto GetMetrics()
    {
        var activeRooms = _rooms.Values.Where(r => r.Status != RoomStatus.Closed).ToList();
        var activeMatches = activeRooms.Count(r => r.Status == RoomStatus.InProgress);
        var connectedPlayers = _userConnections.Count(kvp => !kvp.Value.IsEmpty);

        return new ServerMetricsDto(
            activeRooms.Count,
            connectedPlayers,
            activeMatches,
            DateTimeOffset.UtcNow - _startedAtUtc,
            DateTimeOffset.UtcNow);
    }

    public void TrackConnection(string userId, string connectionId)
    {
        var connections = _userConnections.GetOrAdd(userId, _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal));
        connections[connectionId] = 0;
    }

    public void UntrackConnection(string userId, string connectionId)
    {
        if (_userConnections.TryGetValue(userId, out var connections))
        {
            connections.TryRemove(connectionId, out _);
            if (connections.IsEmpty)
            {
                _userConnections.TryRemove(userId, out _);
            }
        }
    }

    public bool IsUserOnline(string userId)
    {
        return _userConnections.TryGetValue(userId, out var connections) && !connections.IsEmpty;
    }

    public IReadOnlyCollection<string> GetConnectedUserIds()
    {
        return _userConnections
            .Where(kvp => !kvp.Value.IsEmpty)
            .Select(kvp => kvp.Key)
            .ToList();
    }

    private void LogEvent(
        string level,
        string eventName,
        string message,
        string? correlationId = null,
        string? roomId = null,
        string? playerId = null,
        object? payload = null)
    {
        if (_observabilitySink is null)
        {
            return;
        }

        string? payloadJson = null;
        if (payload is not null)
        {
            payloadJson = JsonSerializer.Serialize(payload, GameJsonSerializer.DefaultOptions);
        }

        _observabilitySink.Enqueue(new ObservabilityLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Level = level,
            Category = LogCategory,
            CorrelationId = correlationId ?? Activity.Current?.Id,
            RoomId = roomId,
            PlayerId = playerId,
            EventName = eventName,
            Message = message,
            PayloadJson = payloadJson
        });
    }

    private GameRoomInstance? ResolveRoom(string? roomId, string? inviteCode)
    {
        if (!string.IsNullOrWhiteSpace(roomId) && _rooms.TryGetValue(roomId, out var byId))
        {
            return byId;
        }

        if (!string.IsNullOrWhiteSpace(inviteCode)
            && _inviteCodeIndex.TryGetValue(inviteCode.Trim(), out var mappedRoomId)
            && _rooms.TryGetValue(mappedRoomId, out var byCode))
        {
            return byCode;
        }

        return null;
    }

    private GameRoomInstance GetRoomOrThrow(string roomId)
    {
        if (!_rooms.TryGetValue(roomId, out var room))
        {
            throw new KeyNotFoundException($"Room '{roomId}' was not found.");
        }

        return room;
    }

    private string GenerateUniqueInviteCode()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        Span<byte> randomBytes = stackalloc byte[6];

        for (var attempt = 0; attempt < 32; attempt++)
        {
            RandomNumberGenerator.Fill(randomBytes);
            var chars = new char[6];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = alphabet[randomBytes[i] % alphabet.Length];
            }

            var code = new string(chars);
            if (!_inviteCodeIndex.ContainsKey(code))
            {
                return code;
            }
        }

        return Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
    }

    private static string HashPassword(string roomId, string password)
    {
        var input = Encoding.UTF8.GetBytes($"{roomId}:{password}");
        var hash = SHA256.HashData(input);
        return Convert.ToBase64String(hash);
    }

    private static bool VerifyPassword(string roomId, string password, string expectedHash)
    {
        var computed = Convert.FromBase64String(HashPassword(roomId, password));
        var expected = Convert.FromBase64String(expectedHash);
        return CryptographicOperations.FixedTimeEquals(computed, expected);
    }
}
