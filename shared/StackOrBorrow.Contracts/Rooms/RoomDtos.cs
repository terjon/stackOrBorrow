/*
 * File: RoomDtos.cs
 * Purpose: Defines shared room lifecycle enums, participant presence models, room snapshots, and create/join request DTOs.
 * Structure:
 *   - RoomVisibility & RoomStatus: Access control and lifecycle state enums
 *   - PlayerPresenceDto: Per-participant readiness, connection, spectator, and host flags
 *   - RoomSummaryDto & RoomDetailDto: Lobby listing summary and full room state with rules and current table view
 *   - CreateRoomRequest & JoinRoomRequest: Contracts for creating and joining rooms by ID or invite code
 */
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
    DeckEdition Edition,
    bool HardcoreTelemetry,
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
    CosmicRuleOptions RuleOptions,
    IReadOnlyList<PlayerPresenceDto> Participants,
    ClientTableView? CurrentTableView,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastActivityUtc);

public sealed record CreateRoomRequest(
    string RoomName,
    RoomVisibility Visibility = RoomVisibility.Public,
    string? Password = null,
    CosmicRuleOptions? RuleOptions = null);

public sealed record JoinRoomRequest(
    string? RoomId = null,
    string? InviteCode = null,
    string? Password = null,
    bool AsSpectator = false);
