using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using StackOrBorrow.Contracts.Admin;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Server.Api.Services;

public sealed class RoomManagerService : IRoomManagerService
{
    private readonly IStackOrBorrowEngine _engine;
    private readonly ConcurrentDictionary<string, GameRoomInstance> _rooms = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _inviteCodeIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _userConnections = new(StringComparer.Ordinal);
    private readonly DateTimeOffset _startedAtUtc = DateTimeOffset.UtcNow;

    public RoomManagerService(IStackOrBorrowEngine engine)
    {
        _engine = engine;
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
        var ruleOptions = request.RuleOptions ?? new GameRuleOptions();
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
                return room.ToDetailDto();
            }

            var joinAsSpectator = request.AsSpectator || room.Status != RoomStatus.Lobby;
            if (!joinAsSpectator && room.ActivePlayerCount >= room.RuleOptions.MaxPlayers)
            {
                throw new InvalidOperationException("Room is full.");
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
            if (!room.Participants.Remove(playerId))
            {
                return (room.ToDetailDto(), false);
            }

            if (room.Participants.Count == 0)
            {
                room.Status = RoomStatus.Closed;
                _rooms.TryRemove(roomId, out _);
                _inviteCodeIndex.TryRemove(room.InviteCode, out _);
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
        if (!_rooms.TryGetValue(roomId, out var room))
        {
            return new ActionResultDto(false, "ROOM_NOT_FOUND", "Room does not exist.", null, Array.Empty<GameEvent>());
        }

        await room.Lock.WaitAsync(cancellationToken);
        try
        {
            if (room.Status != RoomStatus.InProgress || room.CurrentTableState is null)
            {
                return new ActionResultDto(false, "MATCH_NOT_ACTIVE", "Match is not currently in progress.", room.CurrentTableState, Array.Empty<GameEvent>());
            }

            if (!string.Equals(action.PlayerId, playerId, StringComparison.Ordinal))
            {
                return new ActionResultDto(false, "PLAYER_MISMATCH", "Action player does not match authenticated user.", room.CurrentTableState, Array.Empty<GameEvent>());
            }

            if (!room.Participants.TryGetValue(playerId, out var participant) || participant.IsSpectator)
            {
                return new ActionResultDto(false, "NOT_A_PLAYER", "Only seated players can submit game actions.", room.CurrentTableState, Array.Empty<GameEvent>());
            }

            var execution = _engine.ApplyAction(room.CurrentTableState, action);
            if (!execution.Success)
            {
                return new ActionResultDto(
                    false,
                    execution.Validation.ErrorCode,
                    execution.Validation.ErrorMessage,
                    room.CurrentTableState,
                    Array.Empty<GameEvent>());
            }

            room.CurrentTableState = execution.State;
            if (execution.State.Phase == TurnPhase.GameOver)
            {
                room.Status = RoomStatus.Completed;
            }

            room.Touch();

            return new ActionResultDto(
                true,
                null,
                null,
                execution.State,
                execution.Events);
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
            room.Participants.Clear();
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
