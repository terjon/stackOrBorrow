/*
 * File: LobbyAndSettingsPageTests.cs
 * Purpose: bUnit UI tests for Lobby.razor, Settings.razor, and MainLayout.razor covering offline practice navigation, room management, settings persistence, and live SignalR updates.
 * Structure:
 *   - LobbyAndSettingsPageTests bUnit TestContext class with isolated ClientSettingsService and GameHubClientService DI setup
 *   - Lobby tests for practice launchers, Create Sector Room modal edition clamping, live room filtering/events, join/spectate/invite flows, and error banners
 *   - Settings persistence test and MainLayout dynamic theme/connection indicator test
 */
using AngleSharp.Html.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StackOrBorrow.Client.App.Components.Layout;
using StackOrBorrow.Client.App.Components.Pages;
using StackOrBorrow.Client.App.Services;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.Models;
using Xunit;

namespace StackOrBorrow.Client.Tests;

public sealed class LobbyAndSettingsPageTests : TestContext
{
    private readonly string _tempSettingsPath;

    public LobbyAndSettingsPageTests()
    {
        _tempSettingsPath = Path.Combine(Path.GetTempPath(), $"sob-lobby-settings-test-{Guid.NewGuid():N}.json");

        Services.AddSingleton(new ClientSettingsService(customFilePath: _tempSettingsPath));
        Services.AddSingleton<ILogger<GameHubClientService>>(NullLogger<GameHubClientService>.Instance);
        Services.AddSingleton<GameHubClientService>();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (File.Exists(_tempSettingsPath))
        {
            File.Delete(_tempSettingsPath);
        }
    }

    [Fact]
    public void Lobby_RendersOfflinePracticeCardsAndCreateRoomModalClampsMaxCommandersForEscapePod60()
    {
        var cut = RenderComponent<Lobby>();

        // Verify offline practice cards render
        var practiceCards = cut.FindAll(".practice-banner-card");
        Assert.Equal(2, practiceCards.Count);
        Assert.Contains("Offline Practice — 1v1 Duel", cut.Markup);
        Assert.Contains("Offline Practice — 4-Player Cosmic Skirmish", cut.Markup);

        // Click '+ Create Sector Room' button to open modal
        var createRoomButton = cut.FindAll("button")
            .Single(b => b.TextContent.Contains("+ Create Sector Room", StringComparison.Ordinal));
        createRoomButton.Click();

        var modal = cut.Find(".modal-card");
        Assert.Contains("Create Cosmic Sector Room", modal.TextContent);

        // Standard105 exposes 2..6 commanders
        var maxPlayersSelect = cut.Find("#maxPlayers");
        var initialOptionValues = maxPlayersSelect.QuerySelectorAll("option")
            .Select(o => o.GetAttribute("value"))
            .ToList();
        Assert.Contains("5", initialOptionValues);
        Assert.Contains("6", initialOptionValues);

        // Select 6 commanders, then switch Deck Edition to EscapePod60
        maxPlayersSelect.Change("6");
        cut.Find("#edition").Change(nameof(DeckEdition.EscapePod60));

        // Verify Max Commanders clamps to 4 and hides 5 and 6
        var clampedSelect = (IHtmlSelectElement)cut.Find("#maxPlayers");
        Assert.Equal("4", clampedSelect.Value);

        var escapePodOptionValues = clampedSelect.QuerySelectorAll("option")
            .Select(o => o.GetAttribute("value"))
            .ToList();
        Assert.Equal(["2", "3", "4"], escapePodOptionValues);
        Assert.DoesNotContain("5", escapePodOptionValues);
        Assert.DoesNotContain("6", escapePodOptionValues);

        // Toggle Hardcore Telemetry checkbox
        var hardcoreCheckbox = (IHtmlInputElement)cut.Find(".modal-card input[type='checkbox']");
        Assert.False(hardcoreCheckbox.IsChecked);

        hardcoreCheckbox.Change(true);
        Assert.True(((IHtmlInputElement)cut.Find(".modal-card input[type='checkbox']")).IsChecked);

        cut.Find(".modal-card input[type='checkbox']").Change(false);
        Assert.False(((IHtmlInputElement)cut.Find(".modal-card input[type='checkbox']")).IsChecked);
    }

    [Fact]
    public async Task Settings_RendersInputsAndPersistsChangesToTempFile()
    {
        var cut = RenderComponent<Settings>();

        // Verify all expected inputs render
        Assert.NotNull(cut.Find("#serverUrl"));
        Assert.NotNull(cut.Find("#displayName"));
        Assert.NotNull(cut.FindAll("label.checkbox-row")
            .Single(l => l.TextContent.Contains("Sensor Ping tactical probability", StringComparison.Ordinal))
            .QuerySelector("input[type='checkbox']"));
        Assert.NotNull(cut.FindAll("label.checkbox-row")
            .Single(l => l.TextContent.Contains("rival pirates my Sector Bay", StringComparison.Ordinal))
            .QuerySelector("input[type='checkbox']"));

        // Modify settings (re-query after each change as bUnit re-renders on bind updates)
        cut.Find("#serverUrl").Change("https://stellar.example.com:8443/");
        cut.Find("#displayName").Change("Captain Lyra");
        cut.FindAll("label.checkbox-row")
            .Single(l => l.TextContent.Contains("Sensor Ping tactical probability", StringComparison.Ordinal))
            .QuerySelector("input[type='checkbox']")!
            .Change(false);
        cut.FindAll("label.checkbox-row")
            .Single(l => l.TextContent.Contains("rival pirates my Sector Bay", StringComparison.Ordinal))
            .QuerySelector("input[type='checkbox']")!
            .Change(false);

        // Click Save Settings and wait for async persistence to complete
        var saveButton = cut.FindAll(".settings-actions button")
            .Single(b => b.TextContent.Trim() == "Save Settings");
        saveButton.Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Settings saved.", cut.Find(".alert-banner").TextContent);
        });
        Assert.True(File.Exists(_tempSettingsPath));

        // Reload using a fresh ClientSettingsService pointed at the same temp file
        var reader = new ClientSettingsService(customFilePath: _tempSettingsPath);
        var persisted = await reader.LoadAsync();

        Assert.Equal("https://stellar.example.com:8443", persisted.ServerUrl);
        Assert.Equal("Captain Lyra", persisted.PlayerDisplayName);
        Assert.False(persisted.ShowProbabilityHelper);
        Assert.False(persisted.NotifyOnSectorPirated);
    }

    [Fact]
    public void Lobby_PracticeLaunchButtons_NavigateToDuelAndCosmicModes()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = RenderComponent<Lobby>();

        cut.FindAll("button")
            .Single(b => b.TextContent.Trim() == "Launch 1v1 Duel")
            .Click();
        Assert.EndsWith("/table/practice?mode=duel", nav.Uri, StringComparison.Ordinal);

        cut.FindAll("button")
            .Single(b => b.TextContent.Trim() == "Launch 4P Skirmish")
            .Click();
        Assert.EndsWith("/table/practice?mode=cosmic", nav.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lobby_ConnectedToStubServer_ListsFiltersRefreshesAndReceivesLiveRoomEvents()
    {
        await using var server = await StubSignalRServer.StartAsync();
        var now = DateTimeOffset.UtcNow;
        server.State.PublicRooms.Add(new RoomSummaryDto(
            RoomId: "room-alpha",
            RoomName: "Alpha Nebula",
            Visibility: RoomVisibility.Public,
            Status: RoomStatus.Lobby,
            Edition: DeckEdition.Standard105,
            HardcoreTelemetry: true,
            PlayerCount: 1,
            MaxPlayers: 4,
            SpectatorCount: 2,
            HostDisplayName: "Captain Vega",
            CreatedAtUtc: now));
        server.State.PublicRooms.Add(new RoomSummaryDto(
            RoomId: "room-beta",
            RoomName: "Beta Quadrant",
            Visibility: RoomVisibility.Public,
            Status: RoomStatus.InProgress,
            Edition: DeckEdition.EscapePod60,
            HardcoreTelemetry: false,
            PlayerCount: 3,
            MaxPlayers: 4,
            SpectatorCount: 0,
            HostDisplayName: "Commander Orion",
            CreatedAtUtc: now.AddMinutes(-5)));

        var settingsService = Services.GetRequiredService<ClientSettingsService>();
        await settingsService.SaveAsync(new ClientSettings { ServerUrl = server.BaseUrl, PlayerDisplayName = "Tester" });

        var cut = RenderComponent<Lobby>();

        // Click Connect to Server
        cut.FindAll("button")
            .Single(b => b.TextContent.Trim() == "Connect to Server")
            .Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, cut.FindAll("article.room-card").Count);
        }, TimeSpan.FromSeconds(5));

        Assert.Contains("Alpha Nebula", cut.Markup);
        Assert.Contains("Hardcore Telemetry", cut.Markup);
        Assert.Contains("Spectators: 2", cut.Markup);
        Assert.Contains("Escape Pod 60", cut.Markup);
        Assert.Contains("Standard 105", cut.Markup);

        // Search filter by name/host
        cut.Find(".search-group input.text-input").Input("Orion");
        Assert.Single(cut.FindAll("article.room-card"));
        Assert.Contains("Beta Quadrant", cut.Markup);

        // Search filter matching nothing -> empty state
        cut.Find(".search-group input.text-input").Input("NonExistentSector");
        Assert.Contains("No active multiplayer sectors", cut.Markup);

        // Clear search and test status filter dropdown
        cut.Find(".search-group input.text-input").Input(string.Empty);
        cut.Find(".search-group select.select-input").Change("Lobby");
        Assert.Single(cut.FindAll("article.room-card"));
        Assert.Contains("Alpha Nebula", cut.Markup);

        cut.Find(".search-group select.select-input").Change(string.Empty);
        Assert.Equal(2, cut.FindAll("article.room-card").Count);

        // Click Refresh
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Refresh").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("article.room-card").Count), TimeSpan.FromSeconds(5));

        // Live SignalR events: RoomCreated, RoomUpdated (existing + new), RoomClosed
        var liveRoom = new RoomSummaryDto(
            RoomId: "room-gamma",
            RoomName: "Gamma Outpost",
            Visibility: RoomVisibility.Public,
            Status: RoomStatus.Lobby,
            Edition: DeckEdition.Standard105,
            HardcoreTelemetry: false,
            PlayerCount: 1,
            MaxPlayers: 4,
            SpectatorCount: 0,
            HostDisplayName: "Lyra",
            CreatedAtUtc: DateTimeOffset.UtcNow);
        await server.BroadcastRoomCreatedAsync(liveRoom);
        cut.WaitForAssertion(() => Assert.Contains("Gamma Outpost", cut.Markup), TimeSpan.FromSeconds(5));

        await server.BroadcastRoomUpdatedAsync(liveRoom with { PlayerCount = 3 });
        cut.WaitForAssertion(() => Assert.Contains("3 / 4", cut.Markup), TimeSpan.FromSeconds(5));

        // RoomUpdated for a room not yet in the list (hits else branch)
        var deltaRoom = liveRoom with { RoomId = "room-delta", RoomName = "Delta Station" };
        await server.BroadcastRoomUpdatedAsync(deltaRoom);
        cut.WaitForAssertion(() => Assert.Contains("Delta Station", cut.Markup), TimeSpan.FromSeconds(5));

        await server.BroadcastRoomClosedAsync("room-gamma");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Gamma Outpost", cut.Markup), TimeSpan.FromSeconds(5));

        await Services.GetRequiredService<GameHubClientService>().DisconnectAsync();
    }

    [Fact]
    public async Task Lobby_JoinSpectateInviteCodeAndCreateRoomModal_WorkEndToEndAndHandleErrors()
    {
        await using var server = await StubSignalRServer.StartAsync();
        server.State.PublicRooms.Add(new RoomSummaryDto(
            RoomId: "room-join-1",
            RoomName: "Joinable Sector",
            Visibility: RoomVisibility.Public,
            Status: RoomStatus.Lobby,
            Edition: DeckEdition.Standard105,
            HardcoreTelemetry: false,
            PlayerCount: 1,
            MaxPlayers: 4,
            SpectatorCount: 0,
            HostDisplayName: "HostA",
            CreatedAtUtc: DateTimeOffset.UtcNow));

        var settingsService = Services.GetRequiredService<ClientSettingsService>();
        await settingsService.SaveAsync(new ClientSettings { ServerUrl = server.BaseUrl, PlayerDisplayName = "Tester" });

        var hubClient = Services.GetRequiredService<GameHubClientService>();
        await hubClient.ConnectAsync();

        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = RenderComponent<Lobby>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("article.room-card")), TimeSpan.FromSeconds(5));

        // Join Bridge
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Join Bridge").Click();
        cut.WaitForAssertion(() => Assert.EndsWith("/table/room-join-1", nav.Uri, StringComparison.Ordinal), TimeSpan.FromSeconds(5));

        // Spectate
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Spectate").Click();
        cut.WaitForAssertion(() => Assert.Contains(server.State.RecordedCalls, c => c == "JoinRoom:room-join-1:spec=True"), TimeSpan.FromSeconds(5));

        // Join by Invite Code
        cut.Find(".invite-group input.text-input").Change("INV777");
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Join by Code").Click();
        cut.WaitForAssertion(() => Assert.Contains(server.State.RecordedCalls, c => c.Contains("INV777")), TimeSpan.FromSeconds(5));

        // Create room via modal
        await cut.InvokeAsync(() =>
            cut.FindAll("button").Single(b => b.TextContent.Contains("+ Create Sector Room", StringComparison.Ordinal)).Click());
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("#roomName")), TimeSpan.FromSeconds(5));
        await cut.InvokeAsync(() => cut.Find("#roomName").Change("Andromeda Base"));
        await cut.InvokeAsync(() => cut.Find("#roomPassword").Change("secret"));
        await cut.InvokeAsync(() =>
            cut.FindAll(".modal-actions button").Single(b => b.TextContent.Contains("Create & Enter Bridge", StringComparison.Ordinal)).Click());
        cut.WaitForAssertion(() => Assert.Contains(server.State.RecordedCalls, c => c == "CreateRoom:Andromeda Base"), TimeSpan.FromSeconds(5));

        // Exercise error banners: Refresh error, Join error, Invite code error, CreateRoom error
        server.State.ThrowOnGetPublicRooms = true;
        await cut.InvokeAsync(() =>
            cut.FindAll("button").Single(b => b.TextContent.Trim() == "Refresh").Click());
        cut.WaitForAssertion(() => Assert.Contains("Failed to load rooms:", cut.Find(".alert-error").TextContent), TimeSpan.FromSeconds(5));
        server.State.ThrowOnGetPublicRooms = false;

        server.State.ThrowOnJoinRoom = true;
        await cut.InvokeAsync(() =>
            cut.FindAll("button").Single(b => b.TextContent.Trim() == "Join Bridge").Click());
        cut.WaitForAssertion(() => Assert.Contains("Could not join room:", cut.Find(".alert-error").TextContent), TimeSpan.FromSeconds(5));

        await cut.InvokeAsync(() => cut.Find(".invite-group input.text-input").Change("BADCODE"));
        await cut.InvokeAsync(() =>
            cut.FindAll("button").Single(b => b.TextContent.Trim() == "Join by Code").Click());
        cut.WaitForAssertion(() => Assert.Contains("Invalid invite code:", cut.Find(".alert-error").TextContent), TimeSpan.FromSeconds(5));
        server.State.ThrowOnJoinRoom = false;

        server.State.ThrowOnCreateRoom = true;
        await cut.InvokeAsync(() =>
            cut.FindAll("button").Single(b => b.TextContent.Contains("+ Create Sector Room", StringComparison.Ordinal)).Click());
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find(".modal-actions")), TimeSpan.FromSeconds(5));
        await cut.InvokeAsync(() =>
            cut.FindAll(".modal-actions button").Single(b => b.TextContent.Contains("Create & Enter Bridge", StringComparison.Ordinal)).Click());
        cut.WaitForAssertion(() => Assert.Contains("Could not create room:", cut.Find(".alert-error").TextContent), TimeSpan.FromSeconds(5));

        await hubClient.DisconnectAsync();
    }

    [Fact]
    public async Task MainLayout_RendersNavigationThemeAndLiveConnectionIndicator()
    {
        await using var server = await StubSignalRServer.StartAsync();
        var settingsService = Services.GetRequiredService<ClientSettingsService>();
        await settingsService.SaveAsync(new ClientSettings { ServerUrl = server.BaseUrl, Theme = "dark" });

        var cut = RenderComponent<MainLayout>(parameters => parameters
            .Add(p => p.Body, builder => builder.AddContent(0, "Bridge Body Content")));

        Assert.Contains("Stellar Mantis", cut.Markup);
        Assert.Contains("Command Lobby", cut.Markup);
        Assert.Contains("1v1 Duel", cut.Markup);
        Assert.Contains("4P Skirmish", cut.Markup);
        Assert.Contains("Settings", cut.Markup);
        Assert.Contains("Bridge Body Content", cut.Markup);
        Assert.NotNull(cut.Find(".app-shell.theme-dark"));
        Assert.NotNull(cut.Find(".status-pill.status-disconnected"));

        // Changing settings theme updates MainLayout dynamically
        await settingsService.SaveAsync(new ClientSettings { ServerUrl = server.BaseUrl, Theme = "light" });
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find(".app-shell.theme-light")), TimeSpan.FromSeconds(5));

        // Connecting HubClient updates connection pill dynamically
        var hubClient = Services.GetRequiredService<GameHubClientService>();
        await hubClient.ConnectAsync();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find(".status-pill.status-connected")), TimeSpan.FromSeconds(5));

        await hubClient.DisconnectAsync();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find(".status-pill.status-disconnected")), TimeSpan.FromSeconds(5));
    }
}
