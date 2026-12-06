using Microsoft.AspNetCore.SignalR.Client;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Contracts.Notifications;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Core.Serialization;

namespace StackOrBorrow.Client.App.Services;

public sealed class GameHubClientService : IAsyncDisposable
{
    private readonly ClientSettingsService _settingsService;
    private readonly ILogger<GameHubClientService> _logger;

    private HubConnection? _lobbyConnection;
    private HubConnection? _gameRoomConnection;

    public HubConnectionState LobbyState => _lobbyConnection?.State ?? HubConnectionState.Disconnected;
    public HubConnectionState GameRoomState => _gameRoomConnection?.State ?? HubConnectionState.Disconnected;
    public bool IsConnected => LobbyState == HubConnectionState.Connected && GameRoomState == HubConnectionState.Connected;

    // Lobby events
    public event Action<RoomSummaryDto>? RoomCreated;
    public event Action<RoomSummaryDto>? RoomUpdated;
    public event Action<string>? RoomClosed;

    // Game room events
    public event Action<RoomDetailDto>? RoomStateUpdated;
    public event Action<TableState, ActionResultDto>? TableStateUpdated;
    public event Action<ChatMessageDto>? ChatMessageReceived;
    public event Action<string, bool>? PlayerConnectionChanged;
    public event Action<string, string>? RoomForceClosed;

    // Shared events
    public event Action<NotificationPayload>? NotificationReceived;
    public event Action<HubConnectionState>? ConnectionStateChanged;

    public GameHubClientService(ClientSettingsService settingsService, ILogger<GameHubClientService> logger)
    {
        _settingsService = settingsService;
        _logger = logger;
    }

    public async Task ConnectAsync(string? accessToken = null, CancellationToken cancellationToken = default)
    {
        await DisconnectAsync(cancellationToken);

        var baseUrl = _settingsService.Current.ServerUrl.TrimEnd('/');
        var retryPolicy = new ExponentialBackoffRetryPolicy();

        _lobbyConnection = BuildConnection($"{baseUrl}/hubs/lobby", accessToken, retryPolicy);
        _gameRoomConnection = BuildConnection($"{baseUrl}/hubs/gameroom", accessToken, retryPolicy);

        RegisterLobbyHandlers(_lobbyConnection);
        RegisterGameRoomHandlers(_gameRoomConnection);
        RegisterLifecycleHandlers(_lobbyConnection, "LobbyHub");
        RegisterLifecycleHandlers(_gameRoomConnection, "GameRoomHub");

        await Task.WhenAll(
            _lobbyConnection.StartAsync(cancellationToken),
            _gameRoomConnection.StartAsync(cancellationToken));

        ConnectionStateChanged?.Invoke(HubConnectionState.Connected);
        _logger.LogInformation("Connected to Stack Or Borrow hubs at {BaseUrl}", baseUrl);
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (_lobbyConnection is not null)
        {
            await _lobbyConnection.DisposeAsync();
            _lobbyConnection = null;
        }

        if (_gameRoomConnection is not null)
        {
            await _gameRoomConnection.DisposeAsync();
            _gameRoomConnection = null;
        }

        ConnectionStateChanged?.Invoke(HubConnectionState.Disconnected);
    }

    public async Task<IReadOnlyList<RoomSummaryDto>> GetPublicRoomsAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected(_lobbyConnection, "LobbyHub");
        return await _lobbyConnection!.InvokeAsync<IReadOnlyList<RoomSummaryDto>>(
            nameof(ILobbyHubServer.GetPublicRoomsAsync),
            cancellationToken);
    }

    public async Task<RoomDetailDto> CreateRoomAsync(CreateRoomRequest request, CancellationToken cancellationToken = default)
    {
        EnsureConnected(_lobbyConnection, "LobbyHub");
        return await _lobbyConnection!.InvokeAsync<RoomDetailDto>(
            nameof(ILobbyHubServer.CreateRoomAsync),
            request,
            cancellationToken);
    }

    public async Task<RoomDetailDto> JoinRoomAsync(JoinRoomRequest request, CancellationToken cancellationToken = default)
    {
        EnsureConnected(_gameRoomConnection, "GameRoomHub");
        return await _gameRoomConnection!.InvokeAsync<RoomDetailDto>(
            nameof(IGameRoomHubServer.JoinRoomAsync),
            request,
            cancellationToken);
    }

    public async Task LeaveRoomAsync(string roomId, CancellationToken cancellationToken = default)
    {
        EnsureConnected(_gameRoomConnection, "GameRoomHub");
        await _gameRoomConnection!.InvokeAsync(
            nameof(IGameRoomHubServer.LeaveRoomAsync),
            roomId,
            cancellationToken);
    }

    public async Task SetReadyAsync(string roomId, bool isReady, CancellationToken cancellationToken = default)
    {
        EnsureConnected(_gameRoomConnection, "GameRoomHub");
        await _gameRoomConnection!.InvokeAsync(
            nameof(IGameRoomHubServer.SetReadyAsync),
            roomId,
            isReady,
            cancellationToken);
    }

    public async Task StartMatchAsync(string roomId, CancellationToken cancellationToken = default)
    {
        EnsureConnected(_gameRoomConnection, "GameRoomHub");
        await _gameRoomConnection!.InvokeAsync(
            nameof(IGameRoomHubServer.StartMatchAsync),
            roomId,
            cancellationToken);
    }

    public async Task<ActionResultDto> SubmitActionAsync(SubmitActionRequest request, CancellationToken cancellationToken = default)
    {
        EnsureConnected(_gameRoomConnection, "GameRoomHub");
        return await _gameRoomConnection!.InvokeAsync<ActionResultDto>(
            nameof(IGameRoomHubServer.SubmitActionAsync),
            request,
            cancellationToken);
    }

    public async Task SendChatMessageAsync(string roomId, string message, CancellationToken cancellationToken = default)
    {
        EnsureConnected(_gameRoomConnection, "GameRoomHub");
        await _gameRoomConnection!.InvokeAsync(
            nameof(IGameRoomHubServer.SendChatMessageAsync),
            roomId,
            message,
            cancellationToken);
    }

    private static HubConnection BuildConnection(string url, string? accessToken, IRetryPolicy retryPolicy)
    {
        return new HubConnectionBuilder()
            .WithUrl(url, options =>
            {
                if (!string.IsNullOrWhiteSpace(accessToken))
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(accessToken);
                }
            })
            .AddJsonProtocol(protocol =>
            {
                protocol.PayloadSerializerOptions = GameJsonSerializer.DefaultOptions;
            })
            .WithAutomaticReconnect(retryPolicy)
            .Build();
    }

    private void RegisterLobbyHandlers(HubConnection connection)
    {
        connection.On<RoomSummaryDto>(nameof(ILobbyHubClient.RoomCreatedAsync), room => RoomCreated?.Invoke(room));
        connection.On<RoomSummaryDto>(nameof(ILobbyHubClient.RoomUpdatedAsync), room => RoomUpdated?.Invoke(room));
        connection.On<string>(nameof(ILobbyHubClient.RoomClosedAsync), roomId => RoomClosed?.Invoke(roomId));
        connection.On<NotificationPayload>(nameof(ILobbyHubClient.ReceiveNotificationAsync), payload => NotificationReceived?.Invoke(payload));
    }

    private void RegisterGameRoomHandlers(HubConnection connection)
    {
        connection.On<RoomDetailDto>(nameof(IGameRoomHubClient.RoomStateUpdatedAsync), room => RoomStateUpdated?.Invoke(room));
        connection.On<TableState, ActionResultDto>(nameof(IGameRoomHubClient.TableStateUpdatedAsync), (state, lastAction) => TableStateUpdated?.Invoke(state, lastAction));
        connection.On<ChatMessageDto>(nameof(IGameRoomHubClient.ChatMessageReceivedAsync), msg => ChatMessageReceived?.Invoke(msg));
        connection.On<string, bool>(nameof(IGameRoomHubClient.PlayerConnectionChangedAsync), (playerId, isConnected) => PlayerConnectionChanged?.Invoke(playerId, isConnected));
        connection.On<NotificationPayload>(nameof(IGameRoomHubClient.ReceiveNotificationAsync), payload => NotificationReceived?.Invoke(payload));
        connection.On<string, string>(nameof(IGameRoomHubClient.RoomForceClosedAsync), (roomId, reason) => RoomForceClosed?.Invoke(roomId, reason));
    }

    private void RegisterLifecycleHandlers(HubConnection connection, string hubName)
    {
        connection.Reconnecting += error =>
        {
            _logger.LogWarning(error, "{HubName} reconnecting...", hubName);
            ConnectionStateChanged?.Invoke(HubConnectionState.Reconnecting);
            return Task.CompletedTask;
        };

        connection.Reconnected += connectionId =>
        {
            _logger.LogInformation("{HubName} reconnected with ID {ConnectionId}", hubName, connectionId);
            ConnectionStateChanged?.Invoke(HubConnectionState.Connected);
            return Task.CompletedTask;
        };

        connection.Closed += error =>
        {
            _logger.LogWarning(error, "{HubName} connection closed", hubName);
            ConnectionStateChanged?.Invoke(HubConnectionState.Disconnected);
            return Task.CompletedTask;
        };
    }

    private static void EnsureConnected(HubConnection? connection, string hubName)
    {
        if (connection is null || connection.State != HubConnectionState.Connected)
        {
            throw new InvalidOperationException($"{hubName} is not currently connected.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
    }

    private sealed class ExponentialBackoffRetryPolicy : IRetryPolicy
    {
        private static readonly TimeSpan[] BaseDelays =
        [
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(4),
            TimeSpan.FromSeconds(8),
            TimeSpan.FromSeconds(16),
            TimeSpan.FromSeconds(30)
        ];

        public TimeSpan? NextRetryDelay(RetryContext retryContext)
        {
            var index = Math.Min((int)retryContext.PreviousRetryCount, BaseDelays.Length - 1);
            var jitterMs = Random.Shared.Next(0, 500);
            return BaseDelays[index] + TimeSpan.FromMilliseconds(jitterMs);
        }
    }
}
