using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Contracts.Rooms;

public enum RoomVisibility
{
    Public = 0,
    Private = 1
}

public enum RoomStatus
{
    Lobby = 0,
    InProgress = 1,
    Completed = 2,
    Closed = 3
}

public sealed record PlayerPresenceDto(
    string PlayerId,
    string DisplayName,
    bool IsReady,
    bool IsConnected,
    bool IsSpectator,
    bool IsHost);

public sealed record RoomSummaryDto(
    string RoomId,
    string RoomName,
    RoomVisibility Visibility,
    RoomStatus Status,
    int PlayerCount,
    int MaxPlayers,
    int SpectatorCount,
    string HostDisplayName,
    DateTimeOffset CreatedAtUtc);

public sealed record RoomDetailDto(
    string RoomId,
    string RoomName,
    string? InviteCode,
    RoomVisibility Visibility,
    RoomStatus Status,
    GameRuleOptions RuleOptions,
    IReadOnlyList<PlayerPresenceDto> Participants,
    TableState? CurrentTableState,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastActivityUtc);

public sealed record CreateRoomRequest(
    string RoomName,
    RoomVisibility Visibility = RoomVisibility.Public,
    string? Password = null,
    GameRuleOptions? RuleOptions = null);

public sealed record JoinRoomRequest(
    string? RoomId = null,
    string? InviteCode = null,
    string? Password = null,
    bool AsSpectator = false);
