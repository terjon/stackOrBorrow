/*
 * File: AdminUiComponentTests.cs
 * Purpose: bUnit component and client-service tests verifying the Stack Or Borrow Admin Blazor UI pages, layout, API client, and hub service.
 * Structure:
 *   - Component rendering and interaction tests for NavMenu, Dashboard, Rooms, Moderation, Broadcasts, Logs, and AdminLayout
 *   - Unit tests for AdminApiClient endpoints/token handling and AdminHubConnectionService lifecycle, backed by StubHttpMessageHandler
 */
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackOrBorrow.Contracts.Admin;
using StackOrBorrow.Contracts.Auth;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Core.Serialization;
using StackOrBorrow.Server.Admin.Components.Layout;
using StackOrBorrow.Server.Admin.Components.Pages;
using StackOrBorrow.Server.Admin.Services;
using Xunit;

namespace StackOrBorrow.Server.Tests;

public sealed class AdminUiComponentTests : TestContext
{
    private AdminApiClient RegisterAdminServices(
        Func<HttpRequestMessage, HttpResponseMessage> responder,
        string? adminToken = "test-admin-jwt",
        string baseUrl = "http://127.0.0.1:1")
    {
        var handler = new StubHttpMessageHandler(responder);
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:5000/")
        };

        var configValues = new Dictionary<string, string?>
        {
            ["ServerApi:BaseUrl"] = baseUrl
        };
        if (adminToken is not null)
        {
            configValues["ServerApi:AdminToken"] = adminToken;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configValues)
            .Build();

        var apiClient = new AdminApiClient(httpClient, configuration);
        var hubService = new AdminHubConnectionService(configuration, apiClient);

        Services.AddSingleton<IConfiguration>(configuration);
        Services.AddSingleton(apiClient);
        Services.AddSingleton(hubService);

        return apiClient;
    }

    private static HttpResponseMessage JsonResponse<T>(T value, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        return new HttpResponseMessage(statusCode)
        {
            Content = JsonContent.Create(value, options: GameJsonSerializer.DefaultOptions)
        };
    }

    [Fact]
    public void NavMenu_RendersAllExpectedAdminNavigationLinks()
    {
        var cut = RenderComponent<NavMenu>();

        var links = cut.FindAll("a.nav-link");
        Assert.Equal(5, links.Count);

        var hrefs = links.Select(a => a.GetAttribute("href")).ToList();
        Assert.Contains("", hrefs);
        Assert.Contains("rooms", hrefs);
        Assert.Contains("moderation", hrefs);
        Assert.Contains("broadcasts", hrefs);
        Assert.Contains("logs", hrefs);

        Assert.Contains("Dashboard", cut.Markup);
        Assert.Contains("Active Rooms", cut.Markup);
        Assert.Contains("Moderation", cut.Markup);
        Assert.Contains("Broadcasts", cut.Markup);
        Assert.Contains("Observability Logs", cut.Markup);
    }

    [Fact]
    public void LogsPage_RendersObservabilityRowsWithBadgesAndInspectsPayloadAndException()
    {
        var sampleLogs = new List<ObservabilityLogDto>
        {
            new(
                Id: 42,
                TimestampUtc: new DateTimeOffset(2026, 12, 6, 18, 30, 0, TimeSpan.Zero),
                Level: "Error",
                Category: "StackOrBorrow.Server.Api.Hubs.GameRoomHub",
                CorrelationId: "corr-err-99",
                RoomId: "room-alpha",
                PlayerId: "player-nova",
                EventName: "WarpCoreFault",
                Message: "Unhandled hub fault occurred",
                PayloadJson: "{\"action\":\"DrawCard\",\"turn\":7}",
                ExceptionDetails: "System.InvalidOperationException: Warp containment breach"),
            new(
                Id: 41,
                TimestampUtc: new DateTimeOffset(2026, 12, 6, 18, 29, 0, TimeSpan.Zero),
                Level: "Warning",
                Category: "StackOrBorrow.Server.Api.Services.RoomManagerService",
                CorrelationId: "corr-warn-11",
                RoomId: "room-beta",
                PlayerId: "player-vega",
                EventName: "ActionValidationFailed",
                Message: "Out of turn action",
                PayloadJson: null,
                ExceptionDetails: null)
        };

        RegisterAdminServices(req =>
        {
            if (req.RequestUri!.PathAndQuery.StartsWith("/api/admin/logs", StringComparison.Ordinal))
            {
                return JsonResponse(sampleLogs);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var cut = RenderComponent<Logs>();

        Assert.Contains("corr-err-99", cut.Markup);
        Assert.Contains("room-alpha", cut.Markup);
        Assert.Contains("player-nova", cut.Markup);
        Assert.Contains("badge-danger", cut.Markup);
        Assert.Contains("badge-warn", cut.Markup);

        // Click the first Inspect button to expand PayloadJson and ExceptionDetails
        var inspectButtons = cut.FindAll("button").Where(b => b.TextContent.Trim() == "Inspect").ToList();
        Assert.Equal(2, inspectButtons.Count);
        inspectButtons[0].Click();

        Assert.Contains("Log Entry #42 (Error)", cut.Markup);
        Assert.Contains("Payload JSON", cut.Markup);
        Assert.Contains("{\"action\":\"DrawCard\",\"turn\":7}", cut.Markup);
        Assert.Contains("Exception Details", cut.Markup);
        Assert.Contains("Warp containment breach", cut.Markup);
    }

    [Fact]
    public void RoomsPage_RendersEditionTelemetryDeckVaultCountsAndInvokesForceClose()
    {
        var forceCloseRequests = new List<string>();
        var currentRooms = new List<RoomSummaryDto>
        {
            new(
                RoomId: "room-900",
                RoomName: "Nebula Clash",
                Visibility: RoomVisibility.Public,
                Status: RoomStatus.InProgress,
                Edition: DeckEdition.EscapePod60,
                HardcoreTelemetry: true,
                PlayerCount: 2,
                MaxPlayers: 4,
                SpectatorCount: 1,
                HostDisplayName: "Commander Nova",
                CreatedAtUtc: DateTimeOffset.UtcNow)
        };

        var ruleOptions = new CosmicRuleOptions(
            Edition: DeckEdition.EscapePod60,
            MaxPlayers: 4,
            HardcoreTelemetry: true);

        var detail = new RoomDetailDto(
            RoomId: "room-900",
            RoomName: "Nebula Clash",
            InviteCode: "ABC123",
            Visibility: RoomVisibility.Public,
            Status: RoomStatus.InProgress,
            RuleOptions: ruleOptions,
            Participants:
            [
                new PlayerPresenceDto("p1", "Commander Nova", true, true, false, true),
                new PlayerPresenceDto("p2", "Captain Vega", true, true, false, false)
            ],
            CurrentTableView: new ClientTableView(
                GameId: "match-1",
                Commanders:
                [
                    new CommanderPublicView("p1", "Commander Nova", [], 3, true, false),
                    new CommanderPublicView("p2", "Captain Vega", [], 2, true, false)
                ],
                CurrentCommanderIndex: 0,
                Phase: TurnPhase.AwaitingManeuver,
                TopCardSensorPing: new SensorPing(StellarSuit.RedGiant, StellarSuit.SolarFlare, StellarSuit.Quasar),
                DeepSpaceDeckCount: 48,
                TurnNumber: 4,
                Rules: ruleOptions,
                WinningVaultTarget: 15,
                DuelChainPiracyActive: true),
            CreatedAtUtc: DateTimeOffset.UtcNow,
            LastActivityUtc: DateTimeOffset.UtcNow);

        RegisterAdminServices(req =>
        {
            var path = req.RequestUri!.PathAndQuery;
            if (req.Method == HttpMethod.Get && path == "/api/admin/rooms")
            {
                return JsonResponse(currentRooms);
            }

            if (req.Method == HttpMethod.Get && path == "/api/admin/rooms/room-900")
            {
                return JsonResponse(detail);
            }

            if (req.Method == HttpMethod.Post && path.StartsWith("/api/admin/rooms/room-900/force-close", StringComparison.Ordinal))
            {
                forceCloseRequests.Add(path);
                currentRooms.Clear();
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var cut = RenderComponent<Rooms>();

        Assert.Contains("Nebula Clash", cut.Markup);
        Assert.Contains("EscapePod60", cut.Markup);
        Assert.Contains("Hardcore", cut.Markup);

        // Inspect room to verify Deep Space Deck and Warp Vault counts render
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Inspect").Click();
        Assert.Contains("48 cards", cut.Markup);
        Assert.Contains("Warp Vault: 3 / 15", cut.Markup);
        Assert.Contains("Warp Vault: 2 / 15", cut.Markup);

        // Click Force Close and verify API call
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Force Close").Click();
        Assert.Single(forceCloseRequests);
        Assert.Contains("No active rooms.", cut.Markup);
    }

    [Fact]
    public async Task BroadcastsPage_SubmitsAnnouncementRequestAndShowsConfirmation()
    {
        AdminAnnouncementRequest? capturedRequest = null;

        RegisterAdminServices(req =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.PathAndQuery == "/api/admin/broadcast")
            {
                var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                capturedRequest = JsonSerializer.Deserialize<AdminAnnouncementRequest>(body, GameJsonSerializer.DefaultOptions);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var cut = RenderComponent<Broadcasts>();

        cut.Find("input.input").Change("Scheduled Maintenance");
        cut.Find("textarea.textarea").Change("Servers restarting in 10 minutes.");
        await cut.InvokeAsync(() => cut.Find("button.btn").Click());

        Assert.NotNull(capturedRequest);
        Assert.Equal("Scheduled Maintenance", capturedRequest.Title);
        Assert.Equal("Servers restarting in 10 minutes.", capturedRequest.Message);
        Assert.True(capturedRequest.FlashClientAttention);
        Assert.Contains("Announcement broadcast to all connected clients.", cut.Markup);

        // Empty inputs show validation error
        await cut.InvokeAsync(() => cut.Find("button.btn").Click());
        Assert.Contains("Please enter both a title and a message.", cut.Markup);
    }

    [Fact]
    public async Task DashboardPage_UnauthenticatedAuthenticatedRefreshAndLiveHubUpdates()
    {
        // Unauthenticated: does not fetch metrics, renders default placeholders
        RegisterAdminServices(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized), adminToken: null);
        var unauthCut = RenderComponent<Dashboard>();
        Assert.Contains("--:--:--", unauthCut.Markup);
        Assert.Contains("Never", unauthCut.Markup);
        unauthCut.Instance.Dispose();

        // Authenticated: loads metrics, formats uptime (<1d and >=1d), handles Refresh and live event
        var callCount = 0;
        var m1 = new ServerMetricsDto(4, 11, 2, new TimeSpan(0, 3, 25, 9), DateTimeOffset.UtcNow);
        var m2 = new ServerMetricsDto(6, 19, 3, new TimeSpan(2, 5, 14, 0), DateTimeOffset.UtcNow);

        using var authCtx = new TestContext();
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.PathAndQuery == "/api/admin/metrics")
            {
                callCount++;
                return callCount == 1 ? JsonResponse(m1) : JsonResponse(m2);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ServerApi:BaseUrl"] = "http://127.0.0.1:1",
                ["ServerApi:AdminToken"] = "jwt-token"
            })
            .Build();
        var apiClient = new AdminApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5000/") }, config);
        var hubService = new AdminHubConnectionService(config, apiClient);
        authCtx.Services.AddSingleton<IConfiguration>(config);
        authCtx.Services.AddSingleton(apiClient);
        authCtx.Services.AddSingleton(hubService);

        var cut = authCtx.RenderComponent<Dashboard>();
        Assert.Contains("03:25:09", cut.Markup);
        Assert.Contains(">4<", cut.Markup);
        Assert.Contains(">11<", cut.Markup);
        Assert.Contains(">2<", cut.Markup);

        // Refresh loads m2 with multi-day uptime format
        await cut.InvokeAsync(() => cut.Find("button.btn-secondary").Click());
        Assert.Contains("2d 05h 14m", cut.Markup);
        Assert.Contains(">6<", cut.Markup);

        // Simulate live OnMetricsUpdated event from AdminHubConnectionService
        var liveMetrics = new ServerMetricsDto(9, 27, 5, new TimeSpan(0, 1, 2, 3), DateTimeOffset.UtcNow);
        var eventField = typeof(AdminHubConnectionService).GetField("OnMetricsUpdated", BindingFlags.Instance | BindingFlags.NonPublic);
        var handlerDelegate = (Action<ServerMetricsDto>?)eventField?.GetValue(hubService);
        Assert.NotNull(handlerDelegate);
        await cut.InvokeAsync(() => handlerDelegate!(liveMetrics));
        Assert.Contains("01:02:03", cut.Markup);
        Assert.Contains(">27<", cut.Markup);
    }

    [Fact]
    public async Task ModerationPage_LoadsPlayersSearchesAndTriggersWarnMuteKickBanUnban()
    {
        var capturedModeration = new List<ModerationActionRequest>();
        var capturedQueries = new List<string>();

        var players = new List<PlayerModerationSummaryDto>
        {
            new("u1", "Commander Nova", IsOnline: true, IsMuted: true, IsBanned: false, LastSeenUtc: DateTimeOffset.UtcNow),
            new("u2", "Pirate Pete", IsOnline: false, IsMuted: false, IsBanned: true, LastSeenUtc: null)
        };

        RegisterAdminServices(req =>
        {
            var path = req.RequestUri!.PathAndQuery;
            if (req.Method == HttpMethod.Get && path.StartsWith("/api/admin/players", StringComparison.Ordinal))
            {
                capturedQueries.Add(path);
                return JsonResponse(players);
            }

            if (req.Method == HttpMethod.Post && path == "/api/admin/moderation")
            {
                var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                capturedModeration.Add(JsonSerializer.Deserialize<ModerationActionRequest>(body, GameJsonSerializer.DefaultOptions)!);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var cut = RenderComponent<Moderation>();

        Assert.Contains("Commander Nova", cut.Markup);
        Assert.Contains("Pirate Pete", cut.Markup);
        Assert.Contains("Online", cut.Markup);
        Assert.Contains("Offline", cut.Markup);
        Assert.Contains("Muted", cut.Markup);
        Assert.Contains("Banned", cut.Markup);
        Assert.Contains("Never", cut.Markup);

        // Search by query (re-query inputs after each Change to avoid stale bUnit event handler IDs)
        cut.FindAll("input.input")[0].Change("nova");
        cut.FindAll("input.input")[1].Change("Rule breach");
        cut.FindAll("input.input")[2].Change("room-7");
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Search Players").Click());
        Assert.Contains("/api/admin/players?query=nova", capturedQueries);

        // Trigger Warn, Mute, Kick, Ban (on u1) and Unban (on u2)
        await cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == "Warn").Click());
        await cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == "Mute").Click());
        await cut.InvokeAsync(() => cut.FindAll("button").First(b => b.TextContent.Trim() == "Kick").Click());
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Ban").Click());
        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Unban").Click());

        Assert.Equal(5, capturedModeration.Count);
        Assert.Equal(ModerationActionType.Warn, capturedModeration[0].ActionType);
        Assert.Equal(ModerationActionType.Mute, capturedModeration[1].ActionType);
        Assert.Equal(ModerationActionType.Kick, capturedModeration[2].ActionType);
        Assert.Equal("room-7", capturedModeration[2].RoomId);
        Assert.Equal(ModerationActionType.Ban, capturedModeration[3].ActionType);
        Assert.Equal("u1", capturedModeration[3].TargetUserId);
        Assert.Equal(ModerationActionType.Unban, capturedModeration[4].ActionType);
        Assert.Equal("u2", capturedModeration[4].TargetUserId);
        // Each moderation action refreshes the player list via SearchAsync
        Assert.True(capturedQueries.Count >= 7);
    }

    [Fact]
    public async Task AdminLayout_RendersNavMenuBodyAndSignInForm_AndHandlesLogin()
    {
        var allowLogin = false;
        var apiClient = RegisterAdminServices(req =>
        {
            if (req.Method == HttpMethod.Post && req.RequestUri!.PathAndQuery == "/api/auth/login")
            {
                if (!allowLogin)
                {
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                }

                return JsonResponse(new AuthResponse(
                    "admin-1",
                    "Admin",
                    "fresh-admin-jwt",
                    DateTimeOffset.UtcNow.AddHours(1),
                    false,
                    ["Admin"]));
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }, adminToken: null);

        var cut = RenderComponent<AdminLayout>(parameters =>
            parameters.Add(p => p.Body, (RenderFragment)(builder =>
            {
                builder.OpenElement(0, "p");
                builder.AddContent(1, "Body Content Here");
                builder.CloseElement();
            })));

        Assert.Contains("Stack Or Borrow Admin", cut.Markup);
        Assert.Contains("Body Content Here", cut.Markup);
        Assert.Contains("Admin Sign In", cut.Markup);
        Assert.Contains("Disconnected", cut.Markup);
        Assert.Equal(5, cut.FindAll("a.nav-link").Count);

        // Failed sign in shows invalid credentials error
        cut.FindAll("input.input")[0].Change("admin");
        cut.FindAll("input.input")[1].Change("wrong");
        await cut.InvokeAsync(() => cut.Find("button.btn").Click());
        Assert.Contains("Invalid credentials or server unavailable.", cut.Markup);
        Assert.False(apiClient.HasToken);

        // Successful sign in sets token (hub connect to 127.0.0.1:1 fails and is caught cleanly)
        allowLogin = true;
        cut.FindAll("input.input")[1].Change("correct-pass");
        await cut.InvokeAsync(() => cut.Find("button.btn").Click());
        Assert.True(apiClient.HasToken);
        Assert.Equal("fresh-admin-jwt", apiClient.AccessToken);
    }

    [Fact]
    public async Task AdminApiClient_CoversAllEndpointsAndTokenManagement()
    {
        var requestedUrls = new List<string>();
        var handler = new StubHttpMessageHandler(req =>
        {
            var path = req.RequestUri!.PathAndQuery;
            requestedUrls.Add($"{req.Method} {path}");

            return path switch
            {
                "/api/auth/login" when req.Content!.ReadAsStringAsync().GetAwaiter().GetResult().Contains("good") =>
                    JsonResponse(new AuthResponse("a1", "Admin", "jwt-123", DateTimeOffset.UtcNow.AddHours(1), false, ["Admin"])),
                "/api/auth/login" => new HttpResponseMessage(HttpStatusCode.Unauthorized),
                "/api/admin/metrics" => JsonResponse(new ServerMetricsDto(1, 2, 1, TimeSpan.FromMinutes(5), DateTimeOffset.UtcNow)),
                "/api/admin/rooms" => JsonResponse(new List<RoomSummaryDto>()),
                "/api/admin/rooms/r1" => JsonResponse(new RoomDetailDto("r1", "Bridge", "INV123", RoomVisibility.Public, RoomStatus.Lobby, new CosmicRuleOptions(), [], null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)),
                "/api/admin/rooms/r1/force-close?reason=done" => new HttpResponseMessage(HttpStatusCode.NoContent),
                "/api/admin/rooms/missing/force-close?reason=done" => new HttpResponseMessage(HttpStatusCode.NotFound),
                "/api/admin/players" => JsonResponse(new List<PlayerModerationSummaryDto>()),
                "/api/admin/players?query=nova" => JsonResponse(new List<PlayerModerationSummaryDto>()),
                "/api/admin/moderation" => new HttpResponseMessage(HttpStatusCode.NoContent),
                "/api/admin/broadcast" => new HttpResponseMessage(HttpStatusCode.NoContent),
                _ when path.StartsWith("/api/admin/logs?", StringComparison.Ordinal) => JsonResponse(new List<ObservabilityLogDto>()),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var client = new AdminApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5000/") }, config);

        Assert.False(client.HasToken);
        Assert.Null(client.AccessToken);

        Assert.Null(await client.LoginAsync("admin", "bad"));
        var auth = await client.LoginAsync("admin", "good");
        Assert.NotNull(auth);
        Assert.True(client.HasToken);
        Assert.Equal("jwt-123", client.AccessToken);

        Assert.NotNull(await client.GetMetricsAsync());
        Assert.Empty(await client.GetAllRoomsAsync());
        Assert.Equal("r1", (await client.GetRoomDetailAsync("r1"))!.RoomId);
        Assert.True(await client.ForceCloseRoomAsync("r1", "done"));
        Assert.False(await client.ForceCloseRoomAsync("missing", "done"));
        Assert.Empty(await client.SearchPlayersAsync());
        Assert.Empty(await client.SearchPlayersAsync("nova"));
        Assert.True(await client.ApplyModerationAsync(new ModerationActionRequest("u1", ModerationActionType.Warn, "test")));
        Assert.True(await client.SendBroadcastAsync(new AdminAnnouncementRequest("Hi", "World")));
        Assert.Empty(await client.GetObservabilityLogsAsync("Error", "r1", "u1", "corr-1", 999));

        Assert.Contains("GET /api/admin/logs?take=500&level=Error&roomId=r1&playerId=u1&correlationId=corr-1", requestedUrls);

        // Clear token
        client.SetAccessToken(null);
        Assert.False(client.HasToken);
        Assert.Null(client.AccessToken);
    }

    [Fact]
    public async Task AdminHubConnectionService_InitialStateConnectAttemptDisconnectAndDispose()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ServerApi:BaseUrl"] = "http://127.0.0.1:1",
                ["ServerApi:AdminToken"] = "jwt-token"
            })
            .Build();
        var apiClient = new AdminApiClient(new HttpClient(), config);
        var hubService = new AdminHubConnectionService(config, apiClient);

        Assert.False(hubService.IsConnected);
        Assert.Null(hubService.LatestMetrics);
        Assert.Empty(hubService.LatestRooms);

        // Disconnect when never connected is a safe no-op
        await hubService.DisconnectAsync();

        // ConnectAsync builds HubConnection, registers handlers, and fails to reach closed port
        await Assert.ThrowsAnyAsync<Exception>(() => hubService.ConnectAsync());
        Assert.False(hubService.IsConnected);

        // Disconnect and Dispose clean up the built HubConnection
        var stateEvents = new List<bool>();
        hubService.OnConnectionStateChanged += s => stateEvents.Add(s);
        await hubService.DisconnectAsync();
        Assert.Contains(false, stateEvents);

        await hubService.DisposeAsync();
    }

    [Fact]
    public async Task LogsPage_FilterAndClearButtons_ExerciseQueryAndReset()
    {
        var requestedUrls = new List<string>();
        RegisterAdminServices(req =>
        {
            if (req.RequestUri!.PathAndQuery.StartsWith("/api/admin/logs", StringComparison.Ordinal))
            {
                requestedUrls.Add(req.RequestUri.PathAndQuery);
                return JsonResponse(new List<ObservabilityLogDto>());
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var cut = RenderComponent<Logs>();
        Assert.Contains("No observability logs match the current filter.", cut.Markup);

        cut.FindAll("select.select")[0].Change("Error");
        cut.FindAll("select.select")[1].Change("50");
        cut.FindAll("input.input")[0].Change("r-1");
        cut.FindAll("input.input")[1].Change("p-1");
        cut.FindAll("input.input")[2].Change("c-1");

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Filter").Click());
        Assert.Contains("/api/admin/logs?take=50&level=Error&roomId=r-1&playerId=p-1&correlationId=c-1", requestedUrls);

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent.Trim() == "Clear").Click());
        Assert.EndsWith("/api/admin/logs?take=100", requestedUrls.Last());
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(_responder(request));
        }
    }
}
