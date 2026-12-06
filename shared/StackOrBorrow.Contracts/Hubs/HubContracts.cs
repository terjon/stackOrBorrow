/*
 * File: HubContracts.cs
 * Purpose: Defines strongly typed SignalR hub client and server interfaces for lobbies, game rooms, and admin monitoring.
 * Structure:
 *   - ILobbyHubServer & ILobbyHubClient: Public room discovery, creation, and lifecycle broadcast contracts
 *   - IGameRoomHubServer & IGameRoomHubClient: Room membership, readiness, turn submission, chat, and table update contracts
 *   - IAdminHubClient: Real-time server metrics and room list push notifications for administrators
 */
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
    Task TableStateUpdatedAsync(ClientTableView tableView, ActionResultDto lastAction);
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
