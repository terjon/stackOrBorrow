/*
 * File: ControllersTests.cs
 * Purpose: Unit tests for RoomsController, AdminController, and AuthController backed by in-memory SQLite and recording SignalR hub stubs.
 * Structure:
 *   - RoomsController tests for public listing, detail lookup, and authenticated room creation
 *   - AdminController tests for metrics, room force-close, player search, moderation actions, broadcasts, and observability log filtering
 *   - AuthController tests covering guest sessions, registration, login validation, and banned account rejection
 */
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackOrBorrow.Contracts.Admin;
using StackOrBorrow.Contracts.Auth;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Hubs;
using StackOrBorrow.Contracts.Notifications;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Models;
using StackOrBorrow.Server.Api.Controllers;
using StackOrBorrow.Server.Api.Data;
using StackOrBorrow.Server.Api.Data.Entities;
using StackOrBorrow.Server.Api.Hubs;
using StackOrBorrow.Server.Api.Services;
using Xunit;

namespace StackOrBorrow.Server.Tests;

public sealed class ControllersTests
{
    private static async Task<(SqliteConnection Connection, StackOrBorrowDbContext Db)> CreateSqliteDbAsync()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<StackOrBorrowDbContext>()
            .UseSqlite(connection)
            .Options;

        var db = new StackOrBorrowDbContext(options);
        await db.Database.EnsureCreatedAsync();
        return (connection, db);
    }

    [Fact]
    public async Task RoomsController_GetPublicRooms_ReturnsOnlyPublicRooms()
    {
        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var publicRoom = await roomManager.CreateRoomAsync("host-1", "Nova", new CreateRoomRequest("Public Sector", RoomVisibility.Public));
        await roomManager.CreateRoomAsync("host-2", "Orion", new CreateRoomRequest("Private Vault", RoomVisibility.Private));

        var controller = new RoomsController(
            roomManager,
            new StubHubContext<LobbyHub, ILobbyHubClient>(new RecordingLobbyHubClient()),
            new StubHubContext<AdminHub, IAdminHubClient>(new RecordingAdminHubClient()));

        var result = controller.GetPublicRooms();

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var rooms = Assert.IsAssignableFrom<IReadOnlyList<RoomSummaryDto>>(ok.Value);
        var only = Assert.Single(rooms);
        Assert.Equal(publicRoom.RoomId, only.RoomId);
        Assert.Equal("Public Sector", only.RoomName);
    }

    [Fact]
    public async Task RoomsController_GetRoom_Returns200WhenFound_And404WhenMissing()
    {
        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var created = await roomManager.CreateRoomAsync("host-1", "Nova", new CreateRoomRequest("Bridge Alpha"));

        var controller = new RoomsController(
            roomManager,
            new StubHubContext<LobbyHub, ILobbyHubClient>(new RecordingLobbyHubClient()),
            new StubHubContext<AdminHub, IAdminHubClient>(new RecordingAdminHubClient()));

        var foundResult = controller.GetRoom(created.RoomId);
        var ok = Assert.IsType<OkObjectResult>(foundResult.Result);
        var detail = Assert.IsType<RoomDetailDto>(ok.Value);
        Assert.Equal(created.RoomId, detail.RoomId);

        var missingResult = controller.GetRoom("nonexistent-room");
        Assert.IsType<NotFoundResult>(missingResult.Result);
    }

    [Fact]
    public async Task AdminController_GetMetricsAndGetAllRooms_ReturnLiveRoomManagerState()
    {
        var (connection, db) = await CreateSqliteDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        roomManager.TrackConnection("host-1", "conn-1");
        roomManager.TrackConnection("p2", "conn-2");

        var pub = await roomManager.CreateRoomAsync("host-1", "Nova", new CreateRoomRequest("Public Bridge", RoomVisibility.Public));
        var priv = await roomManager.CreateRoomAsync("p2", "Vega", new CreateRoomRequest("Secret Bridge", RoomVisibility.Private));

        var controller = new AdminController(
            roomManager,
            db,
            new StubHubContext<LobbyHub, ILobbyHubClient>(new RecordingLobbyHubClient()),
            new StubHubContext<GameRoomHub, IGameRoomHubClient>(new RecordingGameRoomHubClient()),
            new StubHubContext<AdminHub, IAdminHubClient>(new RecordingAdminHubClient()));

        var metricsResult = controller.GetMetrics();
        var metricsOk = Assert.IsType<OkObjectResult>(metricsResult.Result);
        var metrics = Assert.IsType<ServerMetricsDto>(metricsOk.Value);
        Assert.Equal(2, metrics.ActiveRoomCount);
        Assert.Equal(2, metrics.ConnectedPlayerCount);
        Assert.Equal(0, metrics.ActiveMatchCount);

        var roomsResult = controller.GetAllRooms();
        var roomsOk = Assert.IsType<OkObjectResult>(roomsResult.Result);
        var rooms = Assert.IsAssignableFrom<IReadOnlyList<RoomSummaryDto>>(roomsOk.Value);
        Assert.Equal(2, rooms.Count);
        Assert.Contains(rooms, r => r.RoomId == pub.RoomId);
        Assert.Contains(rooms, r => r.RoomId == priv.RoomId);
    }

    [Fact]
    public async Task AdminController_ForceCloseRoom_ReturnsNoContentAndNotifiesHubs_OrNotFoundWhenMissing()
    {
        var (connection, db) = await CreateSqliteDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var room = await roomManager.CreateRoomAsync("host-1", "Nova", new CreateRoomRequest("Doomed Sector"));

        var lobbyClient = new RecordingLobbyHubClient();
        var gameRoomClient = new RecordingGameRoomHubClient();
        var adminClient = new RecordingAdminHubClient();

        var controller = new AdminController(
            roomManager,
            db,
            new StubHubContext<LobbyHub, ILobbyHubClient>(lobbyClient),
            new StubHubContext<GameRoomHub, IGameRoomHubClient>(gameRoomClient),
            new StubHubContext<AdminHub, IAdminHubClient>(adminClient));

        var missing = await controller.ForceCloseRoom("does-not-exist", "Cleanup");
        Assert.IsType<NotFoundResult>(missing);

        var closed = await controller.ForceCloseRoom(room.RoomId, "  Maintenance window  ");
        Assert.IsType<NoContentResult>(closed);

        Assert.Null(roomManager.GetRoomDetail(room.RoomId));
        Assert.Single(gameRoomClient.ForceClosedEvents, e => e.RoomId == room.RoomId && e.Reason == "Maintenance window");
        Assert.Contains(room.RoomId, lobbyClient.ClosedRoomIds);
        Assert.Equal(1, adminClient.RoomListChangedCalls);
        Assert.Equal(1, adminClient.MetricsUpdatedCalls);
    }

    [Fact]
    public async Task AdminController_GetObservabilityLogs_FiltersOrdersAndLimitsRows()
    {
        var (connection, db) = await CreateSqliteDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var t0 = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
        db.ObservabilityLogs.AddRange(
            new ObservabilityLogEntry
            {
                TimestampUtc = t0.AddSeconds(1),
                Level = "Information",
                Category = "StackOrBorrow.Server.Api.Services.RoomManagerService",
                CorrelationId = "corr-1",
                RoomId = "room-a",
                PlayerId = "p1",
                EventName = "RoomCreated",
                Message = "Oldest log"
            },
            new ObservabilityLogEntry
            {
                TimestampUtc = t0.AddSeconds(2),
                Level = "Warning",
                Category = "StackOrBorrow.Server.Api.Services.RoomManagerService",
                CorrelationId = "corr-2",
                RoomId = "room-a",
                PlayerId = "p2",
                EventName = "ActionValidationFailed",
                Message = "Middle warning log",
                PayloadJson = "{\"errorCode\":\"NOT_YOUR_TURN\"}"
            },
            new ObservabilityLogEntry
            {
                TimestampUtc = t0.AddSeconds(3),
                Level = "Error",
                Category = "StackOrBorrow.Server.Api.Hubs.GameRoomHub",
                CorrelationId = "corr-3",
                RoomId = "room-b",
                PlayerId = "p2",
                EventName = "HubFault",
                Message = "Newest error log",
                ExceptionDetails = "System.InvalidOperationException: Warp failure"
            },
            new ObservabilityLogEntry
            {
                TimestampUtc = t0.AddSeconds(3),
                Level = "Error",
                Category = "StackOrBorrow.Server.Api.Hubs.GameRoomHub",
                CorrelationId = "corr-3",
                RoomId = "room-b",
                PlayerId = "p3",
                EventName = "HubFaultFollowup",
                Message = "Same timestamp higher id"
            });
        await db.SaveChangesAsync();

        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var controller = new AdminController(
            roomManager,
            db,
            new StubHubContext<LobbyHub, ILobbyHubClient>(new RecordingLobbyHubClient()),
            new StubHubContext<GameRoomHub, IGameRoomHubClient>(new RecordingGameRoomHubClient()),
            new StubHubContext<AdminHub, IAdminHubClient>(new RecordingAdminHubClient()));

        // Default ordering: TimestampUtc DESC, then Id DESC
        var allResult = await controller.GetObservabilityLogs();
        var allOk = Assert.IsType<OkObjectResult>(allResult.Result);
        var allLogs = Assert.IsAssignableFrom<IReadOnlyList<ObservabilityLogDto>>(allOk.Value);
        Assert.Equal(4, allLogs.Count);
        Assert.Equal("HubFaultFollowup", allLogs[0].EventName);
        Assert.Equal("HubFault", allLogs[1].EventName);
        Assert.Equal("ActionValidationFailed", allLogs[2].EventName);
        Assert.Equal("RoomCreated", allLogs[3].EventName);

        // Filter by level
        var warningResult = await controller.GetObservabilityLogs(level: " Warning ");
        var warningLogs = Assert.IsAssignableFrom<IReadOnlyList<ObservabilityLogDto>>(
            Assert.IsType<OkObjectResult>(warningResult.Result).Value);
        var singleWarning = Assert.Single(warningLogs);
        Assert.Equal("corr-2", singleWarning.CorrelationId);
        Assert.Equal("{\"errorCode\":\"NOT_YOUR_TURN\"}", singleWarning.PayloadJson);

        // Filter by roomId + playerId
        var roomPlayerResult = await controller.GetObservabilityLogs(roomId: "room-b", playerId: "p2");
        var roomPlayerLogs = Assert.IsAssignableFrom<IReadOnlyList<ObservabilityLogDto>>(
            Assert.IsType<OkObjectResult>(roomPlayerResult.Result).Value);
        var singleMatch = Assert.Single(roomPlayerLogs);
        Assert.Equal("HubFault", singleMatch.EventName);
        Assert.Contains("Warp failure", singleMatch.ExceptionDetails);

        // Filter by correlationId
        var corrResult = await controller.GetObservabilityLogs(correlationId: "corr-3");
        var corrLogs = Assert.IsAssignableFrom<IReadOnlyList<ObservabilityLogDto>>(
            Assert.IsType<OkObjectResult>(corrResult.Result).Value);
        Assert.Equal(2, corrLogs.Count);

        // Row limit (take)
        var limitedResult = await controller.GetObservabilityLogs(take: 2);
        var limitedLogs = Assert.IsAssignableFrom<IReadOnlyList<ObservabilityLogDto>>(
            Assert.IsType<OkObjectResult>(limitedResult.Result).Value);
        Assert.Equal(2, limitedLogs.Count);
        Assert.Equal("HubFaultFollowup", limitedLogs[0].EventName);
        Assert.Equal("HubFault", limitedLogs[1].EventName);
    }

    [Fact]
    public async Task RoomsController_CreateRoom_Returns401WhenUnauthenticated_And201WhenAuthenticated()
    {
        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var lobbyClient = new RecordingLobbyHubClient();
        var adminClient = new RecordingAdminHubClient();

        var controller = new RoomsController(
            roomManager,
            new StubHubContext<LobbyHub, ILobbyHubClient>(lobbyClient),
            new StubHubContext<AdminHub, IAdminHubClient>(adminClient));

        // Unauthenticated -> 401
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
        };

        var unauth = await controller.CreateRoom(new CreateRoomRequest("No Auth"), CancellationToken.None);
        Assert.IsType<UnauthorizedResult>(unauth.Result);

        // Authenticated -> 201 CreatedAtAction (Public)
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "user-42"),
            new Claim("display_name", "Captain Orion")
        };
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")) }
        };

        var pubResult = await controller.CreateRoom(new CreateRoomRequest("Public Hangar", RoomVisibility.Public), CancellationToken.None);
        var created = Assert.IsType<CreatedAtActionResult>(pubResult.Result);
        var pubDetail = Assert.IsType<RoomDetailDto>(created.Value);
        Assert.Equal("Public Hangar", pubDetail.RoomName);
        Assert.Single(lobbyClient.CreatedRooms);
        Assert.Equal(1, adminClient.RoomListChangedCalls);
        Assert.Equal(1, adminClient.MetricsUpdatedCalls);

        // Private room -> 201 CreatedAtAction, does not broadcast to lobby
        var privResult = await controller.CreateRoom(new CreateRoomRequest("Secret Hangar", RoomVisibility.Private), CancellationToken.None);
        Assert.IsType<CreatedAtActionResult>(privResult.Result);
        Assert.Single(lobbyClient.CreatedRooms);
        Assert.Equal(2, adminClient.RoomListChangedCalls);
    }

    [Fact]
    public async Task AdminController_GetRoomDetail_Returns200Or404()
    {
        var (connection, db) = await CreateSqliteDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var created = await roomManager.CreateRoomAsync("host-1", "Nova", new CreateRoomRequest("Bridge"));

        var controller = new AdminController(
            roomManager,
            db,
            new StubHubContext<LobbyHub, ILobbyHubClient>(new RecordingLobbyHubClient()),
            new StubHubContext<GameRoomHub, IGameRoomHubClient>(new RecordingGameRoomHubClient()),
            new StubHubContext<AdminHub, IAdminHubClient>(new RecordingAdminHubClient()));

        Assert.IsType<NotFoundResult>(controller.GetRoomDetail("missing").Result);
        var found = Assert.IsType<OkObjectResult>(controller.GetRoomDetail(created.RoomId).Result);
        Assert.Equal(created.RoomId, Assert.IsType<RoomDetailDto>(found.Value).RoomId);
    }

    [Fact]
    public async Task AdminController_SearchPlayers_FiltersAndReportsOnlineMutedBannedFlags()
    {
        var (connection, db) = await CreateSqliteDbAsync();
        await using var _ = connection;
        await using var __ = db;

        db.Users.AddRange(
            new PlayerAccount
            {
                Id = "u-nova",
                UserName = "nova_cmdr",
                DisplayName = "Commander Nova",
                IsMuted = true,
                MutedUntilUtc = DateTimeOffset.UtcNow.AddHours(1),
                LastSeenUtc = DateTimeOffset.UtcNow
            },
            new PlayerAccount
            {
                Id = "u-vega",
                UserName = "vega_pilot",
                DisplayName = "Captain Vega",
                IsBanned = true,
                BannedUntilUtc = null,
                LastSeenUtc = DateTimeOffset.UtcNow.AddMinutes(-5)
            });
        await db.SaveChangesAsync();

        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        roomManager.TrackConnection("u-nova", "conn-1");

        var controller = new AdminController(
            roomManager,
            db,
            new StubHubContext<LobbyHub, ILobbyHubClient>(new RecordingLobbyHubClient()),
            new StubHubContext<GameRoomHub, IGameRoomHubClient>(new RecordingGameRoomHubClient()),
            new StubHubContext<AdminHub, IAdminHubClient>(new RecordingAdminHubClient()));

        var all = Assert.IsAssignableFrom<IReadOnlyList<PlayerModerationSummaryDto>>(
            Assert.IsType<OkObjectResult>((await controller.SearchPlayers()).Result).Value);
        Assert.Equal(2, all.Count);
        var nova = all.Single(p => p.UserId == "u-nova");
        Assert.True(nova.IsOnline);
        Assert.True(nova.IsMuted);
        Assert.False(nova.IsBanned);

        var filtered = Assert.IsAssignableFrom<IReadOnlyList<PlayerModerationSummaryDto>>(
            Assert.IsType<OkObjectResult>((await controller.SearchPlayers("vega")).Result).Value);
        var vega = Assert.Single(filtered);
        Assert.Equal("u-vega", vega.UserId);
        Assert.False(vega.IsOnline);
        Assert.True(vega.IsBanned);
    }

    [Fact]
    public async Task AdminController_ApplyModerationAction_HandlesWarnMuteKickBanUnbanAndUnknownUser()
    {
        var (connection, db) = await CreateSqliteDbAsync();
        await using var _ = connection;
        await using var __ = db;

        db.Users.Add(new PlayerAccount
        {
            Id = "target-1",
            UserName = "troublemaker",
            DisplayName = "Pirate Pete"
        });
        await db.SaveChangesAsync();

        var roomManager = new RoomManagerService(new StackOrBorrowEngine());
        var room1 = await roomManager.CreateRoomAsync("host-1", "Nova", new CreateRoomRequest("Room 1"));
        await roomManager.JoinRoomAsync("target-1", "Pirate Pete", new JoinRoomRequest(RoomId: room1.RoomId));

        var soloRoom = await roomManager.CreateRoomAsync("target-1", "Pirate Pete", new CreateRoomRequest("Solo Room"));

        var lobbyClient = new RecordingLobbyHubClient();
        var gameClient = new RecordingGameRoomHubClient();
        var adminClient = new RecordingAdminHubClient();

        var controller = new AdminController(
            roomManager,
            db,
            new StubHubContext<LobbyHub, ILobbyHubClient>(lobbyClient),
            new StubHubContext<GameRoomHub, IGameRoomHubClient>(gameClient),
            new StubHubContext<AdminHub, IAdminHubClient>(adminClient))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin-1")], "Test"))
                }
            }
        };

        // Warn
        Assert.IsType<NoContentResult>(await controller.ApplyModerationAction(
            new ModerationActionRequest("target-1", ModerationActionType.Warn, "Be nice")));
        Assert.Single(lobbyClient.Notifications);
        Assert.Single(gameClient.Notifications);

        // Mute with duration
        Assert.IsType<NoContentResult>(await controller.ApplyModerationAction(
            new ModerationActionRequest("target-1", ModerationActionType.Mute, "Spamming", Duration: TimeSpan.FromMinutes(30))));
        var account = await db.Users.FindAsync("target-1");
        Assert.True(account!.IsMuted);
        Assert.NotNull(account.MutedUntilUtc);

        // Kick from multi-player room -> RoomStateUpdatedAsync
        Assert.IsType<NoContentResult>(await controller.ApplyModerationAction(
            new ModerationActionRequest("target-1", ModerationActionType.Kick, "Disruptive", RoomId: room1.RoomId)));
        Assert.Single(gameClient.RoomStateUpdates);

        // Kick from solo room -> RoomClosedAsync
        Assert.IsType<NoContentResult>(await controller.ApplyModerationAction(
            new ModerationActionRequest("target-1", ModerationActionType.Kick, "Closing solo", RoomId: soloRoom.RoomId)));
        Assert.Contains(soloRoom.RoomId, lobbyClient.ClosedRoomIds);

        // Ban (re-join room1 first so Ban also kicks from room1)
        await roomManager.JoinRoomAsync("target-1", "Pirate Pete", new JoinRoomRequest(RoomId: room1.RoomId));
        Assert.IsType<NoContentResult>(await controller.ApplyModerationAction(
            new ModerationActionRequest("target-1", ModerationActionType.Ban, "Cheating", RoomId: room1.RoomId)));
        account = await db.Users.FindAsync("target-1");
        Assert.True(account!.IsBanned);
        Assert.Equal("Cheating", account.BanReason);

        // Unban
        Assert.IsType<NoContentResult>(await controller.ApplyModerationAction(
            new ModerationActionRequest("target-1", ModerationActionType.Unban, "Appeal approved")));
        account = await db.Users.FindAsync("target-1");
        Assert.False(account!.IsBanned);
        Assert.False(account.IsMuted);
        Assert.Null(account.BanReason);

        // Unknown user still logs moderation record without crashing
        Assert.IsType<NoContentResult>(await controller.ApplyModerationAction(
            new ModerationActionRequest("unknown-user", ModerationActionType.Ban, "Ghost ban")));

        Assert.Equal(7, await db.ModerationRecords.CountAsync());
    }

    [Fact]
    public async Task AdminController_SendBroadcast_ValidatesInputAndNotifiesBothHubs()
    {
        var (connection, db) = await CreateSqliteDbAsync();
        await using var _ = connection;
        await using var __ = db;

        var lobbyClient = new RecordingLobbyHubClient();
        var gameClient = new RecordingGameRoomHubClient();
        var controller = new AdminController(
            new RoomManagerService(new StackOrBorrowEngine()),
            db,
            new StubHubContext<LobbyHub, ILobbyHubClient>(lobbyClient),
            new StubHubContext<GameRoomHub, IGameRoomHubClient>(gameClient),
            new StubHubContext<AdminHub, IAdminHubClient>(new RecordingAdminHubClient()));

        var bad = await controller.SendBroadcast(new AdminAnnouncementRequest("  ", "Body"));
        Assert.IsType<BadRequestObjectResult>(bad);

        var ok = await controller.SendBroadcast(new AdminAnnouncementRequest("  Alert  ", "  Reboot in 5m  "));
        Assert.IsType<NoContentResult>(ok);

        var lobbyNotif = Assert.Single(lobbyClient.Notifications);
        var gameNotif = Assert.Single(gameClient.Notifications);
        Assert.Equal("Alert", lobbyNotif.Title);
        Assert.Equal("Reboot in 5m", gameNotif.Message);
    }

    [Fact]
    public async Task AuthController_GuestRegisterAndLogin_CoverSuccessValidationAndBannedPaths()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var _ = connection;

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "TestIssuer",
                ["Jwt:Audience"] = "TestAudience",
                ["Jwt:SigningKey"] = "SuperSecretTestSigningKeyForStackOrBorrowTests123456!",
                ["Jwt:TokenLifetimeMinutes"] = "60"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(config);
        services.AddDbContext<StackOrBorrowDbContext>(o => o.UseSqlite(connection));
        services.AddIdentityCore<PlayerAccount>(o =>
            {
                o.Password.RequireDigit = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequiredLength = 6;
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<StackOrBorrowDbContext>();
        services.AddSingleton<TokenService>();

        var provider = services.BuildServiceProvider();
        await using var __ = provider;

        using (var initScope = provider.CreateScope())
        {
            var db = initScope.ServiceProvider.GetRequiredService<StackOrBorrowDbContext>();
            await db.Database.EnsureCreatedAsync();
            var roleManager = initScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            await roleManager.CreateAsync(new IdentityRole("Player"));
        }

        using var scope = provider.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<PlayerAccount>>();
        var tokenService = scope.ServiceProvider.GetRequiredService<TokenService>();
        var controller = new AuthController(userManager, tokenService);

        // Guest session: empty -> 400, valid -> 200
        Assert.IsType<BadRequestObjectResult>(controller.CreateGuestSession(new GuestSessionRequest("   ")).Result);
        var guestOk = Assert.IsType<OkObjectResult>(controller.CreateGuestSession(new GuestSessionRequest("GuestPilot")).Result);
        var guestAuth = Assert.IsType<AuthResponse>(guestOk.Value);
        Assert.True(guestAuth.IsGuest);
        Assert.Equal("GuestPilot", guestAuth.DisplayName);

        // Register: missing fields -> 400
        Assert.IsType<BadRequestObjectResult>((await controller.Register(new RegisterRequest("", "a@b.com", "secret12", "Nova"))).Result);

        // Register: valid (blank DisplayName falls back to Username)
        var regOk = Assert.IsType<OkObjectResult>((await controller.Register(new RegisterRequest("pilot1", "pilot1@space.io", "secret12", ""))).Result);
        var regAuth = Assert.IsType<AuthResponse>(regOk.Value);
        Assert.False(regAuth.IsGuest);
        Assert.Equal("pilot1", regAuth.DisplayName);
        Assert.Contains("Player", regAuth.Roles);

        // Register: duplicate username -> 400
        Assert.IsType<BadRequestObjectResult>((await controller.Register(new RegisterRequest("pilot1", "dup@space.io", "secret12", "Dup"))).Result);

        // Login: wrong password -> 401
        Assert.IsType<UnauthorizedObjectResult>((await controller.Login(new LoginRequest("pilot1", "wrongpass"))).Result);

        // Login: unknown user -> 401
        Assert.IsType<UnauthorizedObjectResult>((await controller.Login(new LoginRequest("nobody", "secret12"))).Result);

        // Login: valid -> 200
        var loginOk = Assert.IsType<OkObjectResult>((await controller.Login(new LoginRequest("pilot1", "secret12"))).Result);
        var loginAuth = Assert.IsType<AuthResponse>(loginOk.Value);
        Assert.Equal(regAuth.UserId, loginAuth.UserId);

        // Login: banned user -> 403 ForbidResult
        var account = await userManager.FindByNameAsync("pilot1");
        account!.IsBanned = true;
        account.BannedUntilUtc = DateTimeOffset.UtcNow.AddDays(1);
        await userManager.UpdateAsync(account);

        Assert.IsType<ForbidResult>((await controller.Login(new LoginRequest("pilot1", "secret12"))).Result);
    }

    private sealed class StubHubContext<THub, TClient> : IHubContext<THub, TClient>
        where THub : Hub<TClient>
        where TClient : class
    {
        public StubHubContext(TClient client)
        {
            Clients = new StubHubClients<TClient>(client);
            Groups = new StubGroupManager();
        }

        public IHubClients<TClient> Clients { get; }
        public IGroupManager Groups { get; }
    }

    private sealed class StubHubClients<TClient> : IHubClients<TClient>
        where TClient : class
    {
        private readonly TClient _client;

        public StubHubClients(TClient client) => _client = client;

        public TClient All => _client;
        public TClient AllExcept(IReadOnlyList<string> excludedConnectionIds) => _client;
        public TClient Client(string connectionId) => _client;
        public TClient Clients(IReadOnlyList<string> connectionIds) => _client;
        public TClient Group(string groupName) => _client;
        public TClient GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => _client;
        public TClient Groups(IReadOnlyList<string> groupNames) => _client;
        public TClient User(string userId) => _client;
        public TClient Users(IReadOnlyList<string> userIds) => _client;
    }

    private sealed class StubGroupManager : IGroupManager
    {
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class RecordingLobbyHubClient : ILobbyHubClient
    {
        public List<RoomSummaryDto> CreatedRooms { get; } = [];
        public List<string> ClosedRoomIds { get; } = [];
        public List<NotificationPayload> Notifications { get; } = [];
        public Task RoomCreatedAsync(RoomSummaryDto room) { CreatedRooms.Add(room); return Task.CompletedTask; }
        public Task RoomUpdatedAsync(RoomSummaryDto room) => Task.CompletedTask;
        public Task RoomClosedAsync(string roomId) { ClosedRoomIds.Add(roomId); return Task.CompletedTask; }
        public Task ReceiveNotificationAsync(NotificationPayload notification) { Notifications.Add(notification); return Task.CompletedTask; }
    }

    private sealed class RecordingGameRoomHubClient : IGameRoomHubClient
    {
        public List<RoomDetailDto> RoomStateUpdates { get; } = [];
        public List<NotificationPayload> Notifications { get; } = [];
        public List<(string RoomId, string Reason)> ForceClosedEvents { get; } = [];
        public Task RoomStateUpdatedAsync(RoomDetailDto room) { RoomStateUpdates.Add(room); return Task.CompletedTask; }
        public Task TableStateUpdatedAsync(ClientTableView tableView, ActionResultDto lastAction) => Task.CompletedTask;
        public Task ChatMessageReceivedAsync(ChatMessageDto message) => Task.CompletedTask;
        public Task PlayerConnectionChangedAsync(string playerId, bool isConnected) => Task.CompletedTask;
        public Task ReceiveNotificationAsync(NotificationPayload notification) { Notifications.Add(notification); return Task.CompletedTask; }
        public Task RoomForceClosedAsync(string roomId, string reason) { ForceClosedEvents.Add((roomId, reason)); return Task.CompletedTask; }
    }

    private sealed class RecordingAdminHubClient : IAdminHubClient
    {
        public int MetricsUpdatedCalls { get; private set; }
        public int RoomListChangedCalls { get; private set; }
        public Task MetricsUpdatedAsync(ServerMetricsDto metrics) { MetricsUpdatedCalls++; return Task.CompletedTask; }
        public Task RoomListChangedAsync(IReadOnlyList<RoomSummaryDto> rooms) { RoomListChangedCalls++; return Task.CompletedTask; }
    }
}
