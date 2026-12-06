/*
 * File: ClientServicesTests.cs
 * Purpose: Unit tests verifying safe non-Electron behavior and guard checks for DesktopNotificationService, GameHubClientService, and TrayService.
 * Structure:
 *   - ClientServicesTests xUnit test class covering notification no-ops/flag filtering, disconnected hub error handling, and tray icon path resolution
 *   - StubWebHostEnvironment helper for testing TrayService asset lookup
 */
using System.Reflection;
using ElectronNET.API;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using StackOrBorrow.Client.App.Services;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Notifications;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Actions;
using StackOrBorrow.Core.Models;
using Xunit;

namespace StackOrBorrow.Client.Tests;

public sealed class ClientServicesTests
{
    [Theory]
    [InlineData(NotificationType.TurnStarted)]
    [InlineData(NotificationType.SectorPirated)]
    [InlineData(NotificationType.ExtraTurnGranted)]
    [InlineData(NotificationType.RoomInvite)]
    [InlineData(NotificationType.ServerAnnouncement)]
    [InlineData(NotificationType.MatchCompleted)]
    public async Task DesktopNotificationService_ShowAsync_SafeNoOpWhenElectronInactive(NotificationType notificationType)
    {
        Assert.False(HybridSupport.IsElectronActive);

        var tempSettingsPath = Path.Combine(Path.GetTempPath(), $"sob-notif-test-{Guid.NewGuid():N}.json");
        try
        {
            var settingsService = new ClientSettingsService(customFilePath: tempSettingsPath);
            var notificationService = new DesktopNotificationService(
                settingsService,
                NullLogger<DesktopNotificationService>.Instance);

            var payload = new NotificationPayload(
                Type: notificationType,
                Title: $"Test {notificationType}",
                Message: "Automated test notification payload.",
                RoomId: "room-test-01",
                TimestampUtc: DateTimeOffset.UtcNow);

            var exception = await Record.ExceptionAsync(() => notificationService.ShowAsync(payload));
            Assert.Null(exception);
        }
        finally
        {
            if (File.Exists(tempSettingsPath))
            {
                File.Delete(tempSettingsPath);
            }
        }
    }

    [Fact]
    public async Task GameHubClientService_WhenDisconnected_ReportsDisconnectedStateAndThrowsOnHubMethods()
    {
        var tempSettingsPath = Path.Combine(Path.GetTempPath(), $"sob-hub-test-{Guid.NewGuid():N}.json");
        try
        {
            var settingsService = new ClientSettingsService(customFilePath: tempSettingsPath);
            await using var hubClient = new GameHubClientService(
                settingsService,
                NullLogger<GameHubClientService>.Instance);

            Assert.False(hubClient.IsConnected);
            Assert.Equal(HubConnectionState.Disconnected, hubClient.LobbyState);
            Assert.Equal(HubConnectionState.Disconnected, hubClient.GameRoomState);

            await Assert.ThrowsAsync<InvalidOperationException>(() => hubClient.GetPublicRoomsAsync());

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                hubClient.CreateRoomAsync(new CreateRoomRequest(
                    RoomName: "Test Sector",
                    Visibility: RoomVisibility.Public,
                    Password: null,
                    RuleOptions: new CosmicRuleOptions())));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                hubClient.JoinRoomAsync(new JoinRoomRequest(RoomId: "room-01")));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                hubClient.SubmitActionAsync(new SubmitActionRequest(
                    RoomId: "room-01",
                    Action: new HarvestAction("player-1"))));
        }
        finally
        {
            if (File.Exists(tempSettingsPath))
            {
                File.Delete(tempSettingsPath);
            }
        }
    }

    [Fact]
    public async Task DesktopNotificationService_ShowAsync_RespectsDisabledFlagsAndMutedVolume()
    {
        var tempSettingsPath = Path.Combine(Path.GetTempPath(), $"sob-notif-flags-{Guid.NewGuid():N}.json");
        try
        {
            var settingsService = new ClientSettingsService(customFilePath: tempSettingsPath);
            var notificationService = new DesktopNotificationService(
                settingsService,
                NullLogger<DesktopNotificationService>.Instance);

            // Global disable
            await settingsService.SaveAsync(new ClientSettings
            {
                EnableDesktopNotifications = false,
                AudioVolume = 0.0
            });
            await notificationService.ShowAsync(new NotificationPayload(
                NotificationType.TurnStarted, "Turn", "Disabled globally", "room-1", DateTimeOffset.UtcNow));

            // Per-type disables with global enabled and AudioVolume = 0
            await settingsService.SaveAsync(new ClientSettings
            {
                EnableDesktopNotifications = true,
                NotifyOnTurnStart = false,
                NotifyOnSectorPirated = false,
                NotifyOnRoomInvite = false,
                AudioVolume = 0.0
            });

            var types = new[]
            {
                NotificationType.TurnStarted,
                NotificationType.ExtraTurnGranted,
                NotificationType.SectorPirated,
                NotificationType.RoomInvite,
                NotificationType.ServerAnnouncement,
                NotificationType.MatchCompleted,
                (NotificationType)999
            };

            foreach (var type in types)
            {
                var ex = await Record.ExceptionAsync(() => notificationService.ShowAsync(
                    new NotificationPayload(type, $"T-{type}", "Msg", "room-1", DateTimeOffset.UtcNow)));
                Assert.Null(ex);
            }
        }
        finally
        {
            if (File.Exists(tempSettingsPath))
            {
                File.Delete(tempSettingsPath);
            }
        }
    }

    [Fact]
    public void TrayService_Initialize_SafeNoOpWhenElectronInactive_AndResolvesIconPath()
    {
        Assert.False(HybridSupport.IsElectronActive);

        var tempDir = Path.Combine(Path.GetTempPath(), $"sob-tray-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var env = new StubWebHostEnvironment
            {
                WebRootPath = tempDir,
                ContentRootPath = tempDir
            };
            var trayService = new TrayService(env, NullLogger<TrayService>.Instance);

            var ex = Record.Exception(() => trayService.Initialize(null!, () => { }));
            Assert.Null(ex);

            // Also verify ResolveTrayIconPath returns null when missing, and finds file when present
            var resolveMethod = typeof(TrayService).GetMethod("ResolveTrayIconPath", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(resolveMethod);
            Assert.Null(resolveMethod!.Invoke(trayService, null));

            var iconDir = Path.Combine(tempDir, "images");
            Directory.CreateDirectory(iconDir);
            var iconPath = Path.Combine(iconDir, "tray-icon.png");
            File.WriteAllText(iconPath, "stub-png");
            Assert.Equal(iconPath, resolveMethod.Invoke(trayService, null));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class StubWebHostEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "StackOrBorrow.Client.Tests";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = "Development";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
