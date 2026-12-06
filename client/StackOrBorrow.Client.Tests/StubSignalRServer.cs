/*
 * File: StubSignalRServer.cs
 * Purpose: Lightweight in-process ASP.NET Core test server hosting stub guest authentication, LobbyHub, and GameRoomHub endpoints for client SignalR integration and bUnit tests.
 * Structure:
 *   - StubHubState mutable state and fault-injection flags shared across stub endpoints
 *   - StubLobbyHub and StubGameRoomHub SignalR hub implementations recording client RPC calls
 *   - StubSignalRServer lifecycle host (StartAsync/DisposeAsync) with server-to-client broadcast helper methods
 */
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackOrBorrow.Contracts.Auth;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Contracts.Notifications;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Core.Serialization;

namespace StackOrBorrow.Client.Tests;

internal sealed class StubHubState
{
    public string UserId { get; set; } = "user-stub-1";
    public List<RoomSummaryDto> PublicRooms { get; } = [];
    public ConcurrentDictionary<string, RoomDetailDto> Rooms { get; } = new(StringComparer.Ordinal);
    public ConcurrentQueue<string> RecordedCalls { get; } = new();

    public bool FailGuestAuth { get; set; }
    public bool ThrowOnGetPublicRooms { get; set; }
    public bool ThrowOnCreateRoom { get; set; }
    public bool ThrowOnJoinRoom { get; set; }
    public bool ThrowOnLeaveRoom { get; set; }
    public bool ThrowOnSetReady { get; set; }
    public bool ThrowOnStartMatch { get; set; }
    public bool ThrowOnSubmitAction { get; set; }
    public bool ThrowOnSendChat { get; set; }

    public Func<SubmitActionRequest, ActionResultDto>? SubmitActionHandler { get; set; }
    public Func<string, RoomDetailDto?>? StartMatchRoomFactory { get; set; }
}

internal sealed class StubLobbyHub(StubHubState state) : Hub<ILobbyHubClient>, ILobbyHubServer
{
    public Task<IReadOnlyList<RoomSummaryDto>> GetPublicRoomsAsync()
    {
        state.RecordedCalls.Enqueue(nameof(GetPublicRoomsAsync));
        if (state.ThrowOnGetPublicRooms)
        {
            throw new HubException("Simulated GetPublicRooms failure.");
        }

        return Task.FromResult<IReadOnlyList<RoomSummaryDto>>(state.PublicRooms.ToList());
    }

    public Task<RoomDetailDto> CreateRoomAsync(CreateRoomRequest request)
    {
        state.RecordedCalls.Enqueue($"CreateRoom:{request.RoomName}");
        if (state.ThrowOnCreateRoom)
        {
            throw new HubException("Simulated CreateRoom failure.");
        }

        var roomId = $"room-{Guid.NewGuid():N}"[..12];
        var options = request.RuleOptions ?? new CosmicRuleOptions();
        var now = DateTimeOffset.UtcNow;
        var detail = new RoomDetailDto(
            RoomId: roomId,
            RoomName: request.RoomName,
            InviteCode: "INV777",
            Visibility: request.Visibility,
            Status: RoomStatus.Lobby,
            RuleOptions: options,
            Participants:
            [
                new PlayerPresenceDto(state.UserId, "Commander", IsReady: false, IsConnected: true, IsSpectator: false, IsHost: true)
            ],
            CurrentTableView: null,
            CreatedAtUtc: now,
            LastActivityUtc: now);

        state.Rooms[roomId] = detail;
        state.PublicRooms.Add(new RoomSummaryDto(
            RoomId: roomId,
            RoomName: request.RoomName,
            Visibility: request.Visibility,
            Status: RoomStatus.Lobby,
            Edition: options.Edition,
            HardcoreTelemetry: options.HardcoreTelemetry,
            PlayerCount: 1,
            MaxPlayers: options.MaxPlayers,
            SpectatorCount: 0,
            HostDisplayName: "Commander",
            CreatedAtUtc: now));

        return Task.FromResult(detail);
    }
}

internal sealed class StubGameRoomHub(StubHubState state) : Hub<IGameRoomHubClient>, IGameRoomHubServer
{
    public Task<RoomDetailDto> JoinRoomAsync(JoinRoomRequest request)
    {
        state.RecordedCalls.Enqueue($"JoinRoom:{request.RoomId ?? request.InviteCode}:spec={request.AsSpectator}");
        if (state.ThrowOnJoinRoom)
        {
            throw new HubException("Simulated JoinRoom failure.");
        }

        var roomId = request.RoomId ?? state.Rooms.Values.FirstOrDefault(r =>
            string.Equals(r.InviteCode, request.InviteCode, StringComparison.OrdinalIgnoreCase))?.RoomId
            ?? "room-by-invite";

        if (!state.Rooms.TryGetValue(roomId, out var detail))
        {
            var now = DateTimeOffset.UtcNow;
            detail = new RoomDetailDto(
                RoomId: roomId,
                RoomName: $"Sector {roomId}",
                InviteCode: request.InviteCode ?? "CODE99",
                Visibility: RoomVisibility.Public,
                Status: RoomStatus.Lobby,
                RuleOptions: new CosmicRuleOptions(),
                Participants:
                [
                    new PlayerPresenceDto(state.UserId, "Commander", IsReady: false, IsConnected: true, IsSpectator: request.AsSpectator, IsHost: true)
                ],
                CurrentTableView: null,
                CreatedAtUtc: now,
                LastActivityUtc: now);
            state.Rooms[roomId] = detail;
        }

        return Task.FromResult(detail);
    }

    public Task LeaveRoomAsync(string roomId)
    {
        state.RecordedCalls.Enqueue($"LeaveRoom:{roomId}");
        if (state.ThrowOnLeaveRoom)
        {
            throw new HubException("Simulated LeaveRoom failure.");
        }

        return Task.CompletedTask;
    }

    public async Task SetReadyAsync(string roomId, bool isReady)
    {
        state.RecordedCalls.Enqueue($"SetReady:{roomId}:{isReady}");
        if (state.ThrowOnSetReady)
        {
            throw new HubException("Simulated SetReady failure.");
        }

        if (state.Rooms.TryGetValue(roomId, out var existing))
        {
            var updatedParticipants = existing.Participants
                .Select(p => string.Equals(p.PlayerId, state.UserId, StringComparison.Ordinal)
                    ? p with { IsReady = isReady }
                    : p)
                .ToList();
            var updated = existing with { Participants = updatedParticipants, LastActivityUtc = DateTimeOffset.UtcNow };
            state.Rooms[roomId] = updated;
            await Clients.All.RoomStateUpdatedAsync(updated);
        }
    }

    public async Task StartMatchAsync(string roomId)
    {
        state.RecordedCalls.Enqueue($"StartMatch:{roomId}");
        if (state.ThrowOnStartMatch)
        {
            throw new HubException("Simulated StartMatch failure.");
        }

        var updated = state.StartMatchRoomFactory?.Invoke(roomId);
        if (updated is not null)
        {
            state.Rooms[roomId] = updated;
            await Clients.All.RoomStateUpdatedAsync(updated);
        }
    }

    public Task<ActionResultDto> SubmitActionAsync(SubmitActionRequest request)
    {
        state.RecordedCalls.Enqueue($"SubmitAction:{request.RoomId}:{request.Action.GetType().Name}");
        if (state.ThrowOnSubmitAction)
        {
            throw new HubException("Simulated SubmitAction failure.");
        }

        var result = state.SubmitActionHandler?.Invoke(request)
            ?? new ActionResultDto(true, null, null, null, [], "corr-stub-1");
        return Task.FromResult(result);
    }

    public async Task SendChatMessageAsync(string roomId, string message)
    {
        state.RecordedCalls.Enqueue($"SendChat:{roomId}:{message}");
        if (state.ThrowOnSendChat)
        {
            throw new HubException("Simulated SendChat failure.");
        }

        var dto = new ChatMessageDto(
            MessageId: Guid.NewGuid().ToString("N")[..8],
            RoomId: roomId,
            SenderPlayerId: state.UserId,
            SenderDisplayName: "Commander",
            Content: message,
            SentAtUtc: DateTimeOffset.UtcNow);
        await Clients.All.ChatMessageReceivedAsync(dto);
    }
}

internal sealed class StubSignalRServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    public StubHubState State { get; }
    public string BaseUrl { get; }

    private StubSignalRServer(WebApplication app, StubHubState state, string baseUrl)
    {
        _app = app;
        State = state;
        BaseUrl = baseUrl;
    }

    public static async Task<StubSignalRServer> StartAsync()
    {
        var state = new StubHubState();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        builder.Services.AddSingleton(state);
        builder.Services.AddSignalR().AddJsonProtocol(options =>
        {
            options.PayloadSerializerOptions = GameJsonSerializer.DefaultOptions;
        });

        var app = builder.Build();

        app.MapPost("/api/auth/guest", async (HttpContext ctx, StubHubState hubState) =>
        {
            if (hubState.FailGuestAuth)
            {
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }

            var req = await ctx.Request.ReadFromJsonAsync<GuestSessionRequest>(GameJsonSerializer.DefaultOptions);
            var displayName = string.IsNullOrWhiteSpace(req?.DisplayName) ? "Commander" : req.DisplayName;
            var response = new AuthResponse(
                UserId: hubState.UserId,
                DisplayName: displayName,
                AccessToken: "stub-access-token",
                ExpiresAtUtc: DateTimeOffset.UtcNow.AddHours(2),
                IsGuest: true,
                Roles: ["Player"]);
            return Results.Json(response, GameJsonSerializer.DefaultOptions);
        });

        app.MapHub<StubLobbyHub>("/hubs/lobby");
        app.MapHub<StubGameRoomHub>("/hubs/gameroom");

        await app.StartAsync();

        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>();
        var baseUrl = addresses!.Addresses.First();

        return new StubSignalRServer(app, state, baseUrl);
    }

    public Task BroadcastRoomCreatedAsync(RoomSummaryDto room) =>
        _app.Services.GetRequiredService<IHubContext<StubLobbyHub, ILobbyHubClient>>().Clients.All.RoomCreatedAsync(room);

    public Task BroadcastRoomUpdatedAsync(RoomSummaryDto room) =>
        _app.Services.GetRequiredService<IHubContext<StubLobbyHub, ILobbyHubClient>>().Clients.All.RoomUpdatedAsync(room);

    public Task BroadcastRoomClosedAsync(string roomId) =>
        _app.Services.GetRequiredService<IHubContext<StubLobbyHub, ILobbyHubClient>>().Clients.All.RoomClosedAsync(roomId);

    public Task BroadcastLobbyNotificationAsync(NotificationPayload payload) =>
        _app.Services.GetRequiredService<IHubContext<StubLobbyHub, ILobbyHubClient>>().Clients.All.ReceiveNotificationAsync(payload);

    public Task BroadcastRoomStateUpdatedAsync(RoomDetailDto room) =>
        _app.Services.GetRequiredService<IHubContext<StubGameRoomHub, IGameRoomHubClient>>().Clients.All.RoomStateUpdatedAsync(room);

    public Task BroadcastTableStateUpdatedAsync(ClientTableView tableView, ActionResultDto actionResult) =>
        _app.Services.GetRequiredService<IHubContext<StubGameRoomHub, IGameRoomHubClient>>().Clients.All.TableStateUpdatedAsync(tableView, actionResult);

    public Task BroadcastChatMessageAsync(ChatMessageDto message) =>
        _app.Services.GetRequiredService<IHubContext<StubGameRoomHub, IGameRoomHubClient>>().Clients.All.ChatMessageReceivedAsync(message);

    public Task BroadcastPlayerConnectionChangedAsync(string playerId, bool isConnected) =>
        _app.Services.GetRequiredService<IHubContext<StubGameRoomHub, IGameRoomHubClient>>().Clients.All.PlayerConnectionChangedAsync(playerId, isConnected);

    public Task BroadcastGameRoomNotificationAsync(NotificationPayload payload) =>
        _app.Services.GetRequiredService<IHubContext<StubGameRoomHub, IGameRoomHubClient>>().Clients.All.ReceiveNotificationAsync(payload);

    public Task BroadcastRoomForceClosedAsync(string roomId, string reason) =>
        _app.Services.GetRequiredService<IHubContext<StubGameRoomHub, IGameRoomHubClient>>().Clients.All.RoomForceClosedAsync(roomId, reason);

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
