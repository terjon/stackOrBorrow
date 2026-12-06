using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Server.Api.Services;

public sealed class RoomParticipant
{
    public required string PlayerId { get; init; }
    public required string DisplayName { get; set; }
    public bool IsReady { get; set; }
    public bool IsConnected { get; set; } = true;
    public bool IsSpectator { get; set; }
    public bool IsHost { get; set; }

    public PlayerPresenceDto ToDto() => new(
        PlayerId,
        DisplayName,
        IsReady,
        IsConnected,
        IsSpectator,
        IsHost);
}

public sealed class GameRoomInstance : IDisposable
{
    public string RoomId { get; }
    public string RoomName { get; }
    public string InviteCode { get; }
    public RoomVisibility Visibility { get; }
    public string? PasswordHash { get; }
    public GameRuleOptions RuleOptions { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset LastActivityUtc { get; private set; }
    public RoomStatus Status { get; set; } = RoomStatus.Lobby;
    public string HostPlayerId { get; set; }
    public TableState? CurrentTableState { get; set; }
    public string? ActiveMatchId { get; set; }

    public SemaphoreSlim Lock { get; } = new(1, 1);
    public Dictionary<string, RoomParticipant> Participants { get; } = new(StringComparer.Ordinal);

    public GameRoomInstance(
        string roomId,
        string roomName,
        string inviteCode,
        RoomVisibility visibility,
        string? passwordHash,
        GameRuleOptions ruleOptions,
        string hostPlayerId,
        string hostDisplayName)
    {
        RoomId = roomId;
        RoomName = roomName;
        InviteCode = inviteCode;
        Visibility = visibility;
        PasswordHash = passwordHash;
        RuleOptions = ruleOptions;
        HostPlayerId = hostPlayerId;
        CreatedAtUtc = DateTimeOffset.UtcNow;
        LastActivityUtc = CreatedAtUtc;

        Participants[hostPlayerId] = new RoomParticipant
        {
            PlayerId = hostPlayerId,
            DisplayName = hostDisplayName,
            IsHost = true,
            IsReady = false,
            IsConnected = true,
            IsSpectator = false
        };
    }

    public void Touch() => LastActivityUtc = DateTimeOffset.UtcNow;

    public int ActivePlayerCount => Participants.Values.Count(p => !p.IsSpectator);
    public int SpectatorCount => Participants.Values.Count(p => p.IsSpectator);

    public RoomSummaryDto ToSummaryDto()
    {
        var hostName = Participants.TryGetValue(HostPlayerId, out var host)
            ? host.DisplayName
            : Participants.Values.FirstOrDefault()?.DisplayName ?? "Unknown";

        return new RoomSummaryDto(
            RoomId,
            RoomName,
            Visibility,
            Status,
            ActivePlayerCount,
            RuleOptions.MaxPlayers,
            SpectatorCount,
            hostName,
            CreatedAtUtc);
    }

    public RoomDetailDto ToDetailDto() => new(
        RoomId,
        RoomName,
        InviteCode,
        Visibility,
        Status,
        RuleOptions,
        Participants.Values.Select(p => p.ToDto()).ToList(),
        CurrentTableState,
        CreatedAtUtc,
        LastActivityUtc);

    public void Dispose()
    {
        Lock.Dispose();
    }
}
