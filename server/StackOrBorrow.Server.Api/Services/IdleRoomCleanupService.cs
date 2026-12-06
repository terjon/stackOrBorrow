/*
 * File: IdleRoomCleanupService.cs
 * Purpose: Background hosted service that periodically prunes inactive game rooms and notifies connected clients and admins.
 * Structure:
 *   - Configurable PeriodicTimer loop invoking IRoomManagerService.CleanupIdleRoomsAsync
 *   - SignalR notifications to GameRoomHub, LobbyHub, and AdminHub whenever idle rooms are closed
 */
using Microsoft.AspNetCore.SignalR;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Server.Api.Hubs;

namespace StackOrBorrow.Server.Api.Services;

public sealed class IdleRoomCleanupService : BackgroundService
{
    private readonly IRoomManagerService _roomManager;
    private readonly IHubContext<LobbyHub, ILobbyHubClient> _lobbyHub;
    private readonly IHubContext<GameRoomHub, IGameRoomHubClient> _gameRoomHub;
    private readonly IHubContext<AdminHub, IAdminHubClient> _adminHub;
    private readonly IConfiguration _configuration;
    private readonly ILogger<IdleRoomCleanupService> _logger;

    public IdleRoomCleanupService(
        IRoomManagerService roomManager,
        IHubContext<LobbyHub, ILobbyHubClient> lobbyHub,
        IHubContext<GameRoomHub, IGameRoomHubClient> gameRoomHub,
        IHubContext<AdminHub, IAdminHubClient> adminHub,
        IConfiguration configuration,
        ILogger<IdleRoomCleanupService> logger)
    {
        _roomManager = roomManager;
        _lobbyHub = lobbyHub;
        _gameRoomHub = gameRoomHub;
        _adminHub = adminHub;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalSeconds = _configuration.GetValue<int?>("Rooms:CleanupIntervalSeconds") ?? 60;
        var idleTimeoutMinutes = _configuration.GetValue<int?>("Rooms:IdleTimeoutMinutes") ?? 30;
        var interval = TimeSpan.FromSeconds(Math.Max(5, intervalSeconds));
        var idleTimeout = TimeSpan.FromMinutes(Math.Max(1, idleTimeoutMinutes));

        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var closedRooms = await _roomManager.CleanupIdleRoomsAsync(idleTimeout, stoppingToken);
                if (closedRooms.Count == 0)
                {
                    continue;
                }

                _logger.LogInformation("Pruned {Count} idle room(s).", closedRooms.Count);

                foreach (var roomId in closedRooms)
                {
                    await _gameRoomHub.Clients.Group(GameRoomHub.RoomGroup(roomId))
                        .RoomForceClosedAsync(roomId, "Room closed due to inactivity.");
                    await _lobbyHub.Clients.All.RoomClosedAsync(roomId);
                }

                await _adminHub.Clients.All.RoomListChangedAsync(_roomManager.GetAllRooms());
                await _adminHub.Clients.All.MetricsUpdatedAsync(_roomManager.GetMetrics());
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while cleaning up idle rooms.");
            }
        }
    }
}
