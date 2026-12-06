using StackOrBorrow.Contracts.Admin;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Actions;

namespace StackOrBorrow.Server.Api.Services;

public interface IRoomManagerService
{
    IReadOnlyList<RoomSummaryDto> GetPublicRooms();
    IReadOnlyList<RoomSummaryDto> GetAllRooms();
    RoomDetailDto? GetRoomDetail(string roomId);

    Task<RoomDetailDto> CreateRoomAsync(
        string hostPlayerId,
        string hostDisplayName,
        CreateRoomRequest request,
        CancellationToken cancellationToken = default);

    Task<RoomDetailDto> JoinRoomAsync(
        string playerId,
        string displayName,
        JoinRoomRequest request,
        CancellationToken cancellationToken = default);

    Task<(RoomDetailDto? UpdatedRoom, bool RoomClosed)> LeaveRoomAsync(
        string roomId,
        string playerId,
        CancellationToken cancellationToken = default);

    Task<RoomDetailDto> SetReadyAsync(
        string roomId,
        string playerId,
        bool isReady,
        CancellationToken cancellationToken = default);

    Task<RoomDetailDto> StartMatchAsync(
        string roomId,
        string requestingPlayerId,
        CancellationToken cancellationToken = default);

    Task<ActionResultDto> SubmitActionAsync(
        string roomId,
        string playerId,
        GameAction action,
        CancellationToken cancellationToken = default);

    Task<bool> ForceCloseRoomAsync(
        string roomId,
        string reason,
        CancellationToken cancellationToken = default);

    Task<RoomDetailDto?> KickPlayerAsync(
        string roomId,
        string targetPlayerId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RoomDetailDto>> SetPlayerConnectionAsync(
        string playerId,
        bool isConnected,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> CleanupIdleRoomsAsync(
        TimeSpan idleTimeout,
        CancellationToken cancellationToken = default);

    ServerMetricsDto GetMetrics();

    void TrackConnection(string userId, string connectionId);
    void UntrackConnection(string userId, string connectionId);
    bool IsUserOnline(string userId);
    IReadOnlyCollection<string> GetConnectedUserIds();
}
