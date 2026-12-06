using StackOrBorrow.Contracts.Admin;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Notifications;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Models;

namespace StackOrBorrow.Contracts.Hubs;

public interface ILobbyHubServer
{
    Task<IReadOnlyList<RoomSummaryDto>> GetPublicRoomsAsync();
    Task<RoomDetailDto> CreateRoomAsync(CreateRoomRequest request);
}

public interface ILobbyHubClient
{
    Task RoomCreatedAsync(RoomSummaryDto room);
    Task RoomUpdatedAsync(RoomSummaryDto room);
    Task RoomClosedAsync(string roomId);
    Task ReceiveNotificationAsync(NotificationPayload notification);
}

public interface IGameRoomHubServer
{
    Task<RoomDetailDto> JoinRoomAsync(JoinRoomRequest request);
    Task LeaveRoomAsync(string roomId);
    Task SetReadyAsync(string roomId, bool isReady);
    Task StartMatchAsync(string roomId);
    Task<ActionResultDto> SubmitActionAsync(SubmitActionRequest request);
    Task SendChatMessageAsync(string roomId, string message);
}

public interface IGameRoomHubClient
{
    Task RoomStateUpdatedAsync(RoomDetailDto room);
    Task TableStateUpdatedAsync(TableState state, ActionResultDto lastAction);
    Task ChatMessageReceivedAsync(ChatMessageDto message);
    Task PlayerConnectionChangedAsync(string playerId, bool isConnected);
    Task ReceiveNotificationAsync(NotificationPayload notification);
    Task RoomForceClosedAsync(string roomId, string reason);
}

public interface IAdminHubClient
{
    Task MetricsUpdatedAsync(ServerMetricsDto metrics);
    Task RoomListChangedAsync(IReadOnlyList<RoomSummaryDto> rooms);
}
