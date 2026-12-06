/*
 * File: AdminApiClient.cs
 * Purpose: Typed HTTP client wrapper used by the Admin UI to authenticate and call Stack Or Borrow Server API endpoints.
 * Structure:
 *   - Bearer token management (SetAccessToken, LoginAsync)
 *   - Admin API queries and mutations for metrics, rooms, force-close, player search, moderation, broadcasts, and observability logs
 */
using System.Net.Http.Headers;
using System.Net.Http.Json;
using StackOrBorrow.Contracts.Admin;
using StackOrBorrow.Contracts.Auth;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Serialization;

namespace StackOrBorrow.Server.Admin.Services;

public sealed class AdminApiClient
{
    private readonly HttpClient _http;
    private string? _accessToken;

    public AdminApiClient(HttpClient http, IConfiguration configuration)
    {
        _http = http;
        var configuredToken = configuration["ServerApi:AdminToken"];
        if (!string.IsNullOrWhiteSpace(configuredToken))
        {
            SetAccessToken(configuredToken);
        }
    }

    public string? AccessToken => _accessToken;
    public bool HasToken => !string.IsNullOrWhiteSpace(_accessToken);

    public void SetAccessToken(string? token)
    {
        _accessToken = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        _http.DefaultRequestHeaders.Authorization = _accessToken is null
            ? null
            : new AuthenticationHeaderValue("Bearer", _accessToken);
    }

    public async Task<AuthResponse?> LoginAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync(
            "api/auth/login",
            new LoginRequest(username, password),
            GameJsonSerializer.DefaultOptions,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(GameJsonSerializer.DefaultOptions, cancellationToken);
        if (auth is not null)
        {
            SetAccessToken(auth.AccessToken);
        }

        return auth;
    }

    public async Task<ServerMetricsDto?> GetMetricsAsync(CancellationToken cancellationToken = default)
    {
        return await _http.GetFromJsonAsync<ServerMetricsDto>(
            "api/admin/metrics",
            GameJsonSerializer.DefaultOptions,
            cancellationToken);
    }

    public async Task<IReadOnlyList<RoomSummaryDto>> GetAllRoomsAsync(CancellationToken cancellationToken = default)
    {
        return await _http.GetFromJsonAsync<IReadOnlyList<RoomSummaryDto>>(
            "api/admin/rooms",
            GameJsonSerializer.DefaultOptions,
            cancellationToken) ?? [];
    }

    public async Task<RoomDetailDto?> GetRoomDetailAsync(string roomId, CancellationToken cancellationToken = default)
    {
        return await _http.GetFromJsonAsync<RoomDetailDto>(
            $"api/admin/rooms/{Uri.EscapeDataString(roomId)}",
            GameJsonSerializer.DefaultOptions,
            cancellationToken);
    }

    public async Task<bool> ForceCloseRoomAsync(string roomId, string reason, CancellationToken cancellationToken = default)
    {
        var url = $"api/admin/rooms/{Uri.EscapeDataString(roomId)}/force-close?reason={Uri.EscapeDataString(reason)}";
        var response = await _http.PostAsync(url, null, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task<IReadOnlyList<PlayerModerationSummaryDto>> SearchPlayersAsync(
        string? query = null,
        CancellationToken cancellationToken = default)
    {
        var url = string.IsNullOrWhiteSpace(query)
            ? "api/admin/players"
            : $"api/admin/players?query={Uri.EscapeDataString(query)}";

        return await _http.GetFromJsonAsync<IReadOnlyList<PlayerModerationSummaryDto>>(
            url,
            GameJsonSerializer.DefaultOptions,
            cancellationToken) ?? [];
    }

    public async Task<bool> ApplyModerationAsync(
        ModerationActionRequest request,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync(
            "api/admin/moderation",
            request,
            GameJsonSerializer.DefaultOptions,
            cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task<bool> SendBroadcastAsync(
        AdminAnnouncementRequest request,
        CancellationToken cancellationToken = default)
    {
        var response = await _http.PostAsJsonAsync(
            "api/admin/broadcast",
            request,
            GameJsonSerializer.DefaultOptions,
            cancellationToken);
        return response.IsSuccessStatusCode;
    }

    public async Task<IReadOnlyList<ObservabilityLogDto>> GetObservabilityLogsAsync(
        string? level = null,
        string? roomId = null,
        string? playerId = null,
        string? correlationId = null,
        int take = 100,
        CancellationToken cancellationToken = default)
    {
        var queryParams = new List<string> { $"take={Math.Clamp(take, 1, 500)}" };
        if (!string.IsNullOrWhiteSpace(level))
        {
            queryParams.Add($"level={Uri.EscapeDataString(level.Trim())}");
        }

        if (!string.IsNullOrWhiteSpace(roomId))
        {
            queryParams.Add($"roomId={Uri.EscapeDataString(roomId.Trim())}");
        }

        if (!string.IsNullOrWhiteSpace(playerId))
        {
            queryParams.Add($"playerId={Uri.EscapeDataString(playerId.Trim())}");
        }

        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            queryParams.Add($"correlationId={Uri.EscapeDataString(correlationId.Trim())}");
        }

        var url = $"api/admin/logs?{string.Join("&", queryParams)}";
        return await _http.GetFromJsonAsync<IReadOnlyList<ObservabilityLogDto>>(
            url,
            GameJsonSerializer.DefaultOptions,
            cancellationToken) ?? [];
    }
}
