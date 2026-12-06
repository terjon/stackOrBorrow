/*
 * File: GameHubClientService.cs
 * Purpose: Manages authenticated SignalR client connections to the Stellar Mantis LobbyHub and GameRoomHub, exposing strongly-typed commands and real-time events.
 * Structure:
 *   - GameHubClientService class managing connection state, guest JWT acquisition, and Lobby/GameRoom/shared events
 *   - Hub RPC methods (GetPublicRoomsAsync, CreateRoomAsync, JoinRoomAsync, LeaveRoomAsync, SetReadyAsync, StartMatchAsync, SubmitActionAsync, SendChatMessageAsync)
 *   - Connection builder, hub message/lifecycle handler registration, and nested ExponentialBackoffRetryPolicy
 */
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR.Client;
using StackOrBorrow.Contracts.Auth;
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
    public string? CurrentUserId { get; private set; }
    public string? CurrentDisplayName { get; private set; }
    public RoomDetailDto? CurrentRoom { get; private set; }

    // Lobby events
    public event Action<RoomSummaryDto>? RoomCreated;
    public event Action<RoomSummaryDto>? RoomUpdated;
    public event Action<string>? RoomClosed;

    // Game room events
    public event Action<RoomDetailDto>? RoomStateUpdated;
    public event Action<ClientTableView, ActionResultDto>? TableStateUpdated;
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

        if (string.IsNullOrWhiteSpace(accessToken))
        {
            var displayName = string.IsNullOrWhiteSpace(_settingsService.Current.PlayerDisplayName)
                ? "Commander"
                : _settingsService.Current.PlayerDisplayName;

            using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };
            var authResponse = await http.PostAsJsonAsync(
                "/api/auth/guest",
                new GuestSessionRequest(displayName),
                GameJsonSerializer.DefaultOptions,
                cancellationToken);
            authResponse.EnsureSuccessStatusCode();

            var auth = await authResponse.Content.ReadFromJsonAsync<AuthResponse>(
                GameJsonSerializer.DefaultOptions,
                cancellationToken)
                ?? throw new InvalidOperationException("Server returned an empty guest auth response.");

            accessToken = auth.AccessToken;
            CurrentUserId = auth.UserId;
            CurrentDisplayName = auth.DisplayName;
            _logger.LogInformation("Acquired guest session for {DisplayName} (UserId={UserId})", auth.DisplayName, auth.UserId);
        }

        _logger.LogInformation("Connecting to Stellar Mantis SignalR hubs at {BaseUrl}", baseUrl);

        _lobbyConnection = BuildConnection($"{baseUrl}/hubs/lobby", accessToken, retryPolicy);
        _gameRoomConnection = BuildConnection($"{baseUrl}/hubs/gameroom", accessToken, retryPolicy);

        RegisterLobbyHandlers(_lobbyConnection);
        RegisterGameRoomHandlers(_gameRoomConnection);
        RegisterLifecycleHandlers(_lobbyConnection, "LobbyHub");
        RegisterLifecycleHandlers(_gameRoomConnection, "GameRoomHub");

        try
        {
            await Task.WhenAll(
                _lobbyConnection.StartAsync(cancellationToken),
                _gameRoomConnection.StartAsync(cancellationToken));

            ConnectionStateChanged?.Invoke(HubConnectionState.Connected);
            _logger.LogInformation(
                "Connected to Stellar Mantis hubs at {BaseUrl} (LobbyId={LobbyConnectionId}, GameRoomId={GameRoomConnectionId})",
                baseUrl,
                _lobbyConnection.ConnectionId,
                _gameRoomConnection.ConnectionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to connect to Stellar Mantis hubs at {BaseUrl}", baseUrl);
            ConnectionStateChanged?.Invoke(HubConnectionState.Disconnected);
            throw;
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (_lobbyConnection is not null)
        {
            _logger.LogInformation("Disconnecting LobbyHub (ConnectionId={ConnectionId})", _lobbyConnection.ConnectionId);
            await _lobbyConnection.DisposeAsync();
            _lobbyConnection = null;
        }

        if (_gameRoomConnection is not null)
        {
            _logger.LogInformation("Disconnecting GameRoomHub (ConnectionId={ConnectionId})", _gameRoomConnection.ConnectionId);
            await _gameRoomConnection.DisposeAsync();
            _gameRoomConnection = null;
        }

        ConnectionStateChanged?.Invoke(HubConnectionState.Disconnected);
    }

    public async Task<IReadOnlyList<RoomSummaryDto>> GetPublicRoomsAsync(CancellationToken cancellationToken = default)
    {
        EnsureConnected(_lobbyConnection, "LobbyHub");
        try
        {
            var rooms = await _lobbyConnection!.InvokeAsync<IReadOnlyList<RoomSummaryDto>>(
                nameof(ILobbyHubServer.GetPublicRoomsAsync),
                cancellationToken);
            _logger.LogDebug("Fetched {RoomCount} public rooms from LobbyHub", rooms.Count);
            return rooms;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch public rooms from LobbyHub");
            throw;
        }
    }

    public async Task<RoomDetailDto> CreateRoomAsync(CreateRoomRequest request, CancellationToken cancellationToken = default)
    {
        EnsureConnected(_lobbyConnection, "LobbyHub");
        try
        {
            _logger.LogInformation(
                "Creating room {RoomName} (Visibility={Visibility}, Edition={Edition}, Hardcore={Hardcore})",
                request.RoomName,
                request.Visibility,
                request.RuleOptions?.Edition ?? DeckEdition.Standard105,
                request.RuleOptions?.HardcoreTelemetry ?? false);

            var detail = await _lobbyConnection!.InvokeAsync<RoomDetailDto>(
                nameof(ILobbyHubServer.CreateRoomAsync),
                request,
                cancellationToken);

            _logger.LogInformation("Created room {RoomId} ({RoomName})", detail.RoomId, detail.RoomName);
            CurrentRoom = detail;
            // Also subscribe this client's GameRoomHub connection to the room's SignalR group
            try
            {
                CurrentRoom = await JoinRoomAsync(new JoinRoomRequest(RoomId: detail.RoomId, Password: request.Password), cancellationToken);
            }
            catch (Exception joinEx)
            {
                _logger.LogWarning(joinEx, "Auto-join to GameRoomHub group after CreateRoom failed for {RoomId}", detail.RoomId);
            }

            return CurrentRoom;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create room {RoomName}", request.RoomName);
            throw;
        }
    }

    public async Task<RoomDetailDto> JoinRoomAsync(JoinRoomRequest request, CancellationToken cancellationToken = default)
    {
        EnsureConnected(_gameRoomConnection, "GameRoomHub");
        try
        {
            _logger.LogInformation(
                "Joining room (RoomId={RoomId}, InviteCode={HasInviteCode}, AsSpectator={AsSpectator})",
                request.RoomId ?? "(by-code)",
                !string.IsNullOrWhiteSpace(request.InviteCode),
                request.AsSpectator);

            var detail = await _gameRoomConnection!.InvokeAsync<RoomDetailDto>(
                nameof(IGameRoomHubServer.JoinRoomAsync),
                request,
                cancellationToken);

            CurrentRoom = detail;

            _logger.LogInformation(
                "Joined room {RoomId} ({RoomName}) with {ParticipantCount} participant(s)",
                detail.RoomId,
                detail.RoomName,
                detail.Participants.Count);
            return detail;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to join room {RoomId}", request.RoomId ?? request.InviteCode);
            throw;
        }
    }

    public async Task LeaveRoomAsync(string roomId, CancellationToken cancellationToken = default)
    {
        EnsureConnected(_gameRoomConnection, "GameRoomHub");
        try
        {
            _logger.LogInformation("Leaving room {RoomId}", roomId);
            await _gameRoomConnection!.InvokeAsync(
                nameof(IGameRoomHubServer.LeaveRoomAsync),
                roomId,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error leaving room {RoomId}", roomId);
            throw;
        }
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
        _logger.LogInformation("Requesting match start in room {RoomId}", roomId);
        await _gameRoomConnection!.InvokeAsync(
            nameof(IGameRoomHubServer.StartMatchAsync),
            roomId,
            cancellationToken);
    }

    public async Task<ActionResultDto> SubmitActionAsync(SubmitActionRequest request, CancellationToken cancellationToken = default)
    {
        EnsureConnected(_gameRoomConnection, "GameRoomHub");
        var actionType = request.Action.GetType().Name;
        try
        {
            _logger.LogInformation(
                "Submitting {ActionType} in room {RoomId} for player {PlayerId}",
                actionType,
                request.RoomId,
                request.Action.PlayerId);

            var result = await _gameRoomConnection!.InvokeAsync<ActionResultDto>(
                nameof(IGameRoomHubServer.SubmitActionAsync),
                request,
                cancellationToken);

            if (result.Success)
            {
                _logger.LogInformation(
                    "Action {ActionType} accepted in room {RoomId} (CorrelationId={CorrelationId}, EventCount={EventCount})",
                    actionType,
                    request.RoomId,
                    result.CorrelationId ?? "none",
                    result.Events.Count);
            }
            else
            {
                _logger.LogWarning(
                    "Action {ActionType} rejected in room {RoomId} (CorrelationId={CorrelationId}, ErrorCode={ErrorCode}, ErrorMessage={ErrorMessage})",
                    actionType,
                    request.RoomId,
                    result.CorrelationId ?? "none",
                    result.ErrorCode ?? "unknown",
                    result.ErrorMessage ?? "none");
            }

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception submitting {ActionType} in room {RoomId}", actionType, request.RoomId);
            throw;
        }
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
        connection.On<RoomDetailDto>(nameof(IGameRoomHubClient.RoomStateUpdatedAsync), room =>
        {
            CurrentRoom = room;
            RoomStateUpdated?.Invoke(room);
        });
        connection.On<ClientTableView, ActionResultDto>(
            nameof(IGameRoomHubClient.TableStateUpdatedAsync),
            (tableView, lastAction) =>
            {
                _logger.LogDebug(
                    "TableStateUpdated received for game {GameId} turn {TurnNumber} (CorrelationId={CorrelationId})",
                    tableView.GameId,
                    tableView.TurnNumber,
                    lastAction.CorrelationId ?? "none");
                TableStateUpdated?.Invoke(tableView, lastAction);
            });
        connection.On<ChatMessageDto>(nameof(IGameRoomHubClient.ChatMessageReceivedAsync), msg => ChatMessageReceived?.Invoke(msg));
        connection.On<string, bool>(nameof(IGameRoomHubClient.PlayerConnectionChangedAsync), (playerId, isConnected) => PlayerConnectionChanged?.Invoke(playerId, isConnected));
        connection.On<NotificationPayload>(nameof(IGameRoomHubClient.ReceiveNotificationAsync), payload => NotificationReceived?.Invoke(payload));
        connection.On<string, string>(nameof(IGameRoomHubClient.RoomForceClosedAsync), (roomId, reason) =>
        {
            _logger.LogWarning("Room {RoomId} force-closed: {Reason}", roomId, reason);
            RoomForceClosed?.Invoke(roomId, reason);
        });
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
