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
}
