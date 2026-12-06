using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Contracts.Notifications;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Serialization;
using StackOrBorrow.Server.Api.Data;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Services;

namespace StackOrBorrow.Server.Api.Hubs;

[Authorize]
public sealed class GameRoomHub : Hub<IGameRoomHubClient>, IGameRoomHubServer
{
    private readonly IRoomManagerService _roomManager;
    private readonly IHubContext<LobbyHub, ILobbyHubClient> _lobbyHub;
    private readonly IHubContext<AdminHub, IAdminHubClient> _adminHub;
    private readonly IServiceScopeFactory _scopeFactory;

    public GameRoomHub(
        IRoomManagerService roomManager,
        IHubContext<LobbyHub, ILobbyHubClient> lobbyHub,
        IHubContext<AdminHub, IAdminHubClient> adminHub,
        IServiceScopeFactory scopeFactory)
    {
        _roomManager = roomManager;
        _lobbyHub = lobbyHub;
        _adminHub = adminHub;
        _scopeFactory = scopeFactory;
    }

    public static string RoomGroup(string roomId) => $"room:{roomId}";

    public override async Task OnConnectedAsync()
    {
        var userId = GetUserId();
        if (!string.IsNullOrEmpty(userId))
        {
            _roomManager.TrackConnection(userId, Context.ConnectionId);
            var updatedRooms = await _roomManager.SetPlayerConnectionAsync(userId, true);
            foreach (var room in updatedRooms)
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, RoomGroup(room.RoomId));
                await Clients.Group(RoomGroup(room.RoomId)).PlayerConnectionChangedAsync(userId, true);
                await Clients.Group(RoomGroup(room.RoomId)).RoomStateUpdatedAsync(room);
            }

            await _adminHub.Clients.All.MetricsUpdatedAsync(_roomManager.GetMetrics());
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = GetUserId();
        if (!string.IsNullOrEmpty(userId))
        {
            _roomManager.UntrackConnection(userId, Context.ConnectionId);
            if (!_roomManager.IsUserOnline(userId))
            {
                var updatedRooms = await _roomManager.SetPlayerConnectionAsync(userId, false);
                foreach (var room in updatedRooms)
                {
                    await Clients.Group(RoomGroup(room.RoomId)).PlayerConnectionChangedAsync(userId, false);
                    await Clients.Group(RoomGroup(room.RoomId)).RoomStateUpdatedAsync(room);
                }
            }

            await _adminHub.Clients.All.MetricsUpdatedAsync(_roomManager.GetMetrics());
        }

        await base.OnDisconnectedAsync(exception);
    }

    public async Task<RoomDetailDto> JoinRoomAsync(JoinRoomRequest request)
    {
        var userId = GetRequiredUserId();
        var displayName = GetDisplayName();

        var detail = await _roomManager.JoinRoomAsync(userId, displayName, request);
        await Groups.AddToGroupAsync(Context.ConnectionId, RoomGroup(detail.RoomId));
        await Clients.Group(RoomGroup(detail.RoomId)).RoomStateUpdatedAsync(detail);

        await BroadcastRoomSummaryUpdateAsync(detail);
        return detail;
    }

    public async Task LeaveRoomAsync(string roomId)
    {
        var userId = GetRequiredUserId();
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, RoomGroup(roomId));

        var (updatedRoom, roomClosed) = await _roomManager.LeaveRoomAsync(roomId, userId);

        if (roomClosed)
        {
            await _lobbyHub.Clients.All.RoomClosedAsync(roomId);
        }
        else if (updatedRoom is not null)
        {
            await Clients.Group(RoomGroup(roomId)).RoomStateUpdatedAsync(updatedRoom);
            await BroadcastRoomSummaryUpdateAsync(updatedRoom);
        }

        await _adminHub.Clients.All.RoomListChangedAsync(_roomManager.GetAllRooms());
        await _adminHub.Clients.All.MetricsUpdatedAsync(_roomManager.GetMetrics());
    }

    public async Task SetReadyAsync(string roomId, bool isReady)
    {
        var userId = GetRequiredUserId();
        var detail = await _roomManager.SetReadyAsync(roomId, userId, isReady);
        await Clients.Group(RoomGroup(roomId)).RoomStateUpdatedAsync(detail);
    }

    public async Task StartMatchAsync(string roomId)
    {
        var userId = GetRequiredUserId();
        var detail = await _roomManager.StartMatchAsync(roomId, userId);

        await Clients.Group(RoomGroup(roomId)).RoomStateUpdatedAsync(detail);

        if (detail.CurrentTableState is not null)
        {
            var initialResult = new ActionResultDto(true, null, null, detail.CurrentTableState, Array.Empty<GameEvent>());
            await Clients.Group(RoomGroup(roomId)).TableStateUpdatedAsync(detail.CurrentTableState, initialResult);

            await PersistMatchStartedAsync(detail);

            var firstPlayer = detail.CurrentTableState.CurrentPlayer;
            await Clients.User(firstPlayer.PlayerId).ReceiveNotificationAsync(new NotificationPayload(
                NotificationType.TurnStarted,
                "Your Turn!",
                $"Match started in '{detail.RoomName}'. It is your turn to draw.",
                detail.RoomId,
                DateTimeOffset.UtcNow));
        }

        await BroadcastRoomSummaryUpdateAsync(detail);
    }

    public async Task<ActionResultDto> SubmitActionAsync(SubmitActionRequest request)
    {
        var userId = GetRequiredUserId();
        var result = await _roomManager.SubmitActionAsync(request.RoomId, userId, request.Action);

        if (!result.Success || result.UpdatedState is null)
        {
            return result;
        }

        var groupName = RoomGroup(request.RoomId);
        await Clients.Group(groupName).TableStateUpdatedAsync(result.UpdatedState, result);

        await PersistMoveAndMatchCompletionAsync(request, result);

        foreach (var gameEvent in result.Events)
        {
            switch (gameEvent)
            {
                case CardBorrowedEvent borrowed:
                {
                    var borrowerName = result.UpdatedState.Players
                        .FirstOrDefault(p => p.PlayerId == borrowed.BorrowerPlayerId)?.DisplayName ?? "An opponent";

                    await Clients.User(borrowed.VictimPlayerId).ReceiveNotificationAsync(new NotificationPayload(
                        NotificationType.StackBorrowed,
                        "Stack Borrowed!",
                        $"{borrowerName} borrowed {borrowed.BorrowedCard.DisplayLabel} from your stack.",
                        request.RoomId,
                        borrowed.OccurredAtUtc));
                    break;
                }
                case TurnAdvancedEvent turnAdvanced:
                {
                    await Clients.User(turnAdvanced.NextPlayerId).ReceiveNotificationAsync(new NotificationPayload(
                        NotificationType.TurnStarted,
                        "Your Turn!",
                        $"Turn {turnAdvanced.TurnNumber} has begun. Make your move!",
                        request.RoomId,
                        turnAdvanced.OccurredAtUtc));
                    break;
                }
                case GameWonEvent won:
                {
                    var winnerName = result.UpdatedState.Players
                        .FirstOrDefault(p => p.PlayerId == won.WinnerPlayerId)?.DisplayName ?? "A player";

                    await Clients.Group(groupName).ReceiveNotificationAsync(new NotificationPayload(
                        NotificationType.MatchCompleted,
                        "Match Completed",
                        $"{winnerName} won the match with {won.WinningScore} points!",
                        request.RoomId,
                        won.OccurredAtUtc));

                    var detail = _roomManager.GetRoomDetail(request.RoomId);
                    if (detail is not null)
                    {
                        await Clients.Group(groupName).RoomStateUpdatedAsync(detail);
                        await BroadcastRoomSummaryUpdateAsync(detail);
                    }
                    break;
                }
            }
        }

        return result;
    }

    public async Task SendChatMessageAsync(string roomId, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var userId = GetRequiredUserId();
        var displayName = GetDisplayName();

        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
            var account = await db.Users.FindAsync(userId);
            if (account is not null && account.IsMuted && (account.MutedUntilUtc is null || account.MutedUntilUtc > DateTimeOffset.UtcNow))
            {
                throw new HubException("You are currently muted and cannot send chat messages.");
            }
        }

        var chat = new ChatMessageDto(
            Guid.NewGuid().ToString("N"),
            roomId,
            userId,
            displayName,
            message.Trim(),
            DateTimeOffset.UtcNow);

        await Clients.Group(RoomGroup(roomId)).ChatMessageReceivedAsync(chat);
    }

    private async Task BroadcastRoomSummaryUpdateAsync(RoomDetailDto detail)
    {
        if (detail.Visibility == RoomVisibility.Public)
        {
            var summary = _roomManager.GetPublicRooms().FirstOrDefault(r => r.RoomId == detail.RoomId);
            if (summary is not null)
            {
                await _lobbyHub.Clients.All.RoomUpdatedAsync(summary);
            }
        }

        await _adminHub.Clients.All.RoomListChangedAsync(_roomManager.GetAllRooms());
        await _adminHub.Clients.All.MetricsUpdatedAsync(_roomManager.GetMetrics());
    }

    private async Task PersistMatchStartedAsync(RoomDetailDto detail)
    {
        if (detail.CurrentTableState is null)
        {
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();

        var record = new MatchRecord
        {
            MatchId = detail.CurrentTableState.GameId,
            RoomId = detail.RoomId,
            RoomName = detail.RoomName,
            StartedAtUtc = DateTimeOffset.UtcNow,
            ParticipantsJson = JsonSerializer.Serialize(detail.Participants, GameJsonSerializer.DefaultOptions)
        };

        db.Matches.Add(record);
        await db.SaveChangesAsync();
    }

    private async Task PersistMoveAndMatchCompletionAsync(SubmitActionRequest request, ActionResultDto result)
    {
        if (result.UpdatedState is null)
        {
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();

        var match = await db.Matches.FindAsync(result.UpdatedState.GameId);
        if (match is null)
        {
            return;
        }

        db.MoveLogs.Add(new MoveLogEntry
        {
            MatchId = match.MatchId,
            TurnNumber = result.UpdatedState.TurnNumber,
            PlayerId = request.Action.PlayerId,
            ActionType = request.Action.GetType().Name,
            ActionPayloadJson = JsonSerializer.Serialize(request.Action, GameJsonSerializer.DefaultOptions),
            EventsPayloadJson = JsonSerializer.Serialize(result.Events, GameJsonSerializer.DefaultOptions),
            OccurredAtUtc = DateTimeOffset.UtcNow
        });

        match.TotalTurns = result.UpdatedState.TurnNumber;
        if (result.UpdatedState.WinnerPlayerId is not null)
        {
            match.WinnerPlayerId = result.UpdatedState.WinnerPlayerId;
            match.CompletedAtUtc = DateTimeOffset.UtcNow;
            match.FinalStateJson = JsonSerializer.Serialize(result.UpdatedState, GameJsonSerializer.DefaultOptions);
        }

        await db.SaveChangesAsync();
    }

    private string? GetUserId() =>
        Context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? Context.User?.FindFirstValue("sub");

    private string GetRequiredUserId() =>
        GetUserId() ?? throw new HubException("User identity is missing.");

    private string GetDisplayName() =>
        Context.User?.FindFirstValue("display_name")
        ?? Context.User?.Identity?.Name
        ?? "Player";
}
