/*
 * File: AdminHubConnectionService.cs
 * Purpose: Manages the SignalR client connection to /hubs/admin so the Admin UI receives live server metrics and room list updates.
 * Structure:
 *   - HubConnection lifecycle management (ConnectAsync, DisconnectAsync, DisposeAsync) with bearer auth and GameJsonSerializer protocol
 *   - Cached LatestMetrics/LatestRooms state and change notification events for Blazor components
 */
using Microsoft.AspNetCore.SignalR.Client;
using StackOrBorrow.Contracts.Admin;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Serialization;

namespace StackOrBorrow.Server.Admin.Services;

public sealed class AdminHubConnectionService : IAsyncDisposable
{
    private readonly string _hubUrl;
    private readonly AdminApiClient _apiClient;
    private HubConnection? _connection;

    public AdminHubConnectionService(IConfiguration configuration, AdminApiClient apiClient)
    {
        var baseUrl = (configuration["ServerApi:BaseUrl"] ?? "http://localhost:5000").TrimEnd('/');
        _hubUrl = $"{baseUrl}/hubs/admin";
        _apiClient = apiClient;
    }

    public bool IsConnected => _connection?.State == HubConnectionState.Connected;
    public ServerMetricsDto? LatestMetrics { get; private set; }
    public IReadOnlyList<RoomSummaryDto> LatestRooms { get; private set; } = [];

    public event Action<ServerMetricsDto>? OnMetricsUpdated;
    public event Action<IReadOnlyList<RoomSummaryDto>>? OnRoomListChanged;
    public event Action<bool>? OnConnectionStateChanged;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (_connection is not null && _connection.State != HubConnectionState.Disconnected)
        {
            return;
        }

        _connection = new HubConnectionBuilder()
            .WithUrl(_hubUrl, options =>
            {
                options.AccessTokenProvider = () => Task.FromResult(_apiClient.AccessToken);
            })
            .AddJsonProtocol(options =>
            {
                options.PayloadSerializerOptions.PropertyNamingPolicy = GameJsonSerializer.DefaultOptions.PropertyNamingPolicy;
                options.PayloadSerializerOptions.PropertyNameCaseInsensitive = GameJsonSerializer.DefaultOptions.PropertyNameCaseInsensitive;
                foreach (var converter in GameJsonSerializer.DefaultOptions.Converters)
                {
                    options.PayloadSerializerOptions.Converters.Add(converter);
                }
            })
            .WithAutomaticReconnect()
            .Build();

        _connection.On<ServerMetricsDto>(nameof(IAdminHubClient.MetricsUpdatedAsync), metrics =>
        {
            LatestMetrics = metrics;
            OnMetricsUpdated?.Invoke(metrics);
        });

        _connection.On<IReadOnlyList<RoomSummaryDto>>(nameof(IAdminHubClient.RoomListChangedAsync), rooms =>
        {
            LatestRooms = rooms;
            OnRoomListChanged?.Invoke(rooms);
        });

        _connection.Reconnected += _ =>
        {
            OnConnectionStateChanged?.Invoke(true);
            return Task.CompletedTask;
        };

        _connection.Closed += _ =>
        {
            OnConnectionStateChanged?.Invoke(false);
            return Task.CompletedTask;
        };

        await _connection.StartAsync(cancellationToken);
        OnConnectionStateChanged?.Invoke(true);
    }

    public async Task DisconnectAsync()
    {
        if (_connection is not null)
        {
            await _connection.StopAsync();
            await _connection.DisposeAsync();
            _connection = null;
            OnConnectionStateChanged?.Invoke(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
    }
}
