/*
 * File: GameTablePageTests.cs
 * Purpose: bUnit component tests verifying GameTable.razor across offline practice modes (1v1 Duel, 4P Cosmic Skirmish, Hardcore Telemetry) and live online multiplayer flows.
 * Structure:
 *   - GameTablePageTests bUnit TestContext class registering client services and cleaning up temporary settings files
 *   - Offline tests for board rendering, Hardcore modal, comms chat, Harvest/Raid maneuvers, and navigation
 *   - Online tests against StubSignalRServer for staging lobby, ready/start, action submission, animated event choreography, chat, and force-close handling
 */
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StackOrBorrow.Client.App.Components.Pages;
using StackOrBorrow.Client.App.Components.Shared;
using StackOrBorrow.Client.App.Services;
using StackOrBorrow.Contracts.Gameplay;
using StackOrBorrow.Contracts.Rooms;
using StackOrBorrow.Core.AI;
using StackOrBorrow.Core.Engine;
using StackOrBorrow.Core.Events;
using StackOrBorrow.Core.Models;
using Xunit;

namespace StackOrBorrow.Client.Tests;

public sealed class GameTablePageTests : TestContext
{
    private readonly string _tempSettingsPath;

    public GameTablePageTests()
    {
        _tempSettingsPath = Path.Combine(Path.GetTempPath(), $"sob-gametable-test-{Guid.NewGuid():N}.json");

        Services.AddSingleton<IStackOrBorrowEngine, StackOrBorrowEngine>();
        Services.AddSingleton<IBotPlayer, StellarMantisBot>();
        Services.AddSingleton<LocalMovePreviewService>();
        Services.AddSingleton(new ClientSettingsService(customFilePath: _tempSettingsPath));
        Services.AddSingleton<ILogger<DesktopNotificationService>>(NullLogger<DesktopNotificationService>.Instance);
        Services.AddSingleton<DesktopNotificationService>();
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
    public void PracticeDuelMode_Renders1v1DuelBoardComponentsAndActiveTurnBanner()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/table/practice?mode=duel");

        var cut = RenderComponent<GameTable>(parameters => parameters
            .Add(p => p.RoomId, "practice"));

        Assert.Contains("Vault Goal: 15", cut.Markup);
        Assert.Contains("Chain Piracy", cut.Find(".rule-chain").TextContent);
        Assert.Contains("YOUR TURN", cut.Find(".active-turn-banner").TextContent);

        var sensorPingBack = cut.FindComponent<SensorPingCardBack>();
        Assert.NotNull(sensorPingBack);

        var raidButtons = cut.FindAll("button.raid-btn");
        var raidButton = Assert.Single(raidButtons);
        Assert.Contains("Raid Bay", raidButton.TextContent);

        var sectorBays = cut.FindComponents<SectorBayView>();
        Assert.Equal(2, sectorBays.Count); // 1 rival + 1 local commander

        var warpVaults = cut.FindComponents<WarpVaultView>();
        Assert.Equal(2, warpVaults.Count); // 1 rival + 1 local commander
    }

    [Fact]
    public void PracticeCosmicMode_RendersFourPlayerSkirmishWithThreeRivalSeats()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/table/practice?mode=cosmic");

        var cut = RenderComponent<GameTable>(parameters => parameters
            .Add(p => p.RoomId, "practice"));

        Assert.Contains("Vault Goal: 10", cut.Markup);

        var rivalSeats = cut.FindAll("article.rival-seat");
        Assert.Equal(3, rivalSeats.Count);

        var rivalNames = rivalSeats.Select(s => s.QuerySelector(".seat-name")?.TextContent.Trim()).ToList();
        Assert.Contains("Vega-AI", rivalNames);
        Assert.Contains("Nova-AI", rivalNames);
        Assert.Contains("Orion-AI", rivalNames);
    }

    [Fact]
    public void HardcoreTelemetryModal_OpensWithThreeSensorPingSuitsAndClosesOnCancel()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/table/practice?mode=duel");

        var cut = RenderComponent<GameTable>(parameters => parameters
            .Add(p => p.RoomId, "practice"));

        // Toggle Hardcore checkbox in practice mode
        var hardcoreCheckbox = cut.Find(".inline-toggle input[type='checkbox']");
        hardcoreCheckbox.Change(true);

        Assert.Contains("Hardcore Telemetry", cut.Find(".rule-hardcore").TextContent);

        // Read the 3 active Sensor Ping suits from SensorPingCardBack's orbital rings
        var activeRingSuits = cut.FindAll("circle.orbital-ring")
            .Select(r => r.GetAttribute("data-suit"))
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
        Assert.Equal(3, activeRingSuits.Count);

        // Click Raid Bay on the rival
        cut.Find("button.raid-btn").Click();

        // Verify Hardcore Space Piracy modal opens with 3 suit buttons matching active Sensor Ping
        var modal = cut.Find(".hardcore-modal");
        Assert.Contains("Hardcore Space Piracy — Call Exact Suit", modal.TextContent);

        var suitButtons = modal.QuerySelectorAll("button.suit-pick-btn");
        Assert.Equal(3, suitButtons.Length);

        var expectedAtlasHrefs = activeRingSuits
            .Select(s => $"#suit-{s!.ToLowerInvariant()}")
            .ToList();
        var actualAtlasHrefs = suitButtons
            .Select(b => b.QuerySelector("use")?.GetAttribute("href") ?? string.Empty)
            .ToList();
        Assert.Equal(expectedAtlasHrefs, actualAtlasHrefs);

        // Click Cancel and verify modal closes
        cut.Find(".hardcore-modal .modal-actions button").Click();
        Assert.Empty(cut.FindAll(".hardcore-modal"));
    }

    [Fact]
    public void CommsChannel_SendingChatMessageInPracticeMode_DisplaysMessageInChatList()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/table/practice?mode=duel");

        var cut = RenderComponent<GameTable>(parameters => parameters
            .Add(p => p.RoomId, "practice"));

        const string messageText = "Tractor beam locked on Sector 7!";
        var chatInput = cut.Find(".chat-input-row input.text-input");
        chatInput.Change(messageText);

        var sendButton = cut.Find(".chat-input-row button");
        sendButton.Click();

        var chatMessages = cut.Find(".chat-messages");
        Assert.Contains(messageText, chatMessages.TextContent);
        Assert.Single(cut.FindAll(".chat-messages .chat-bubble"));
    }

    [Fact]
    public void PracticeDuel_HarvestFullFlow_NewMatch_AndExitBridge()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/table/practice?mode=duel");

        var cut = RenderComponent<GameTable>(parameters => parameters
            .Add(p => p.RoomId, "practice"));

        Assert.Single(cut.FindAll(".flight-log-entry"));

        // Click Harvest Top Telemetry
        cut.Find("button.harvest-btn").Click();

        // Wait for player maneuver animation + bot turn animation to finish
        cut.WaitForState(() =>
        {
            var entries = cut.FindAll(".flight-log-entry").Count;
            var banner = cut.Find(".active-turn-banner").TextContent;
            var harvestDisabled = cut.Find("button.harvest-btn").HasAttribute("disabled");
            return entries >= 2 && (!harvestDisabled || banner.Contains("MISSION", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(25));

        Assert.True(cut.FindAll(".flight-log-entry").Count >= 2);
        Assert.NotNull(cut.FindComponent<TelemetryCardFront>());
        Assert.NotEqual("Turn 1", cut.Find(".turn-banner-step").TextContent.Trim());

        // Click New Match -> resets to Turn 1
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "New Match").Click();
        Assert.Equal("Turn 1", cut.Find(".turn-banner-step").TextContent.Trim());

        // Click Exit Bridge -> navigates to /
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Exit Bridge").Click();
        Assert.EndsWith("/", nav.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public void PracticeDuel_RaidBayFullFlow_CompletesManeuverAndBotTurn()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/table/practice?mode=duel");

        var cut = RenderComponent<GameTable>(parameters => parameters
            .Add(p => p.RoomId, "practice"));

        cut.Find("button.raid-btn").Click();

        cut.WaitForState(() =>
        {
            var entries = cut.FindAll(".flight-log-entry").Count;
            var banner = cut.Find(".active-turn-banner").TextContent;
            var raidDisabled = cut.Find("button.raid-btn").HasAttribute("disabled");
            return entries >= 2 && (!raidDisabled || banner.Contains("MISSION", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(25));

        Assert.True(cut.FindAll(".flight-log-entry").Count >= 2);
        Assert.False(string.IsNullOrWhiteSpace(cut.Find(".table-feedback").TextContent));
        Assert.NotNull(cut.FindComponent<TelemetryCardFront>());
    }

    [Fact]
    public void PracticeDuel_HardcoreRaidConfirmFlow_CompletesManeuverAndBotTurn()
    {
        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/table/practice?mode=duel");

        var cut = RenderComponent<GameTable>(parameters => parameters
            .Add(p => p.RoomId, "practice"));

        // Enable Hardcore Telemetry
        cut.Find(".inline-toggle input[type='checkbox']").Change(true);
        Assert.Contains("Hardcore Telemetry", cut.Find(".rule-hardcore").TextContent);

        // Open Hardcore modal and click first suit choice
        cut.Find("button.raid-btn").Click();
        cut.Find("button.suit-pick-btn").Click();

        // Modal closes immediately
        Assert.Empty(cut.FindAll(".hardcore-modal"));

        // Wait for maneuver + bot turn completion
        cut.WaitForState(() =>
        {
            var entries = cut.FindAll(".flight-log-entry").Count;
            var banner = cut.Find(".active-turn-banner").TextContent;
            var raidDisabled = cut.Find("button.raid-btn").HasAttribute("disabled");
            return entries >= 2 && (!raidDisabled || banner.Contains("MISSION", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(25));

        Assert.True(cut.FindAll(".flight-log-entry").Count >= 2);
    }

    [Fact]
    public void OnlineMode_WhenRoomNotYetLoaded_RendersSynchronizingTelemetry()
    {
        var cut = RenderComponent<GameTable>(parameters => parameters
            .Add(p => p.RoomId, "room-sync-pending"));

        Assert.Contains("Synchronizing Telemetry...", cut.Markup);
        Assert.Contains("room-sync-pending", cut.Markup);
    }

    [Fact]
    public async Task OnlineMode_StagingLobbyLaunchLiveEventsChatAndForceClose_WorksEndToEnd()
    {
        await using var server = await StubSignalRServer.StartAsync();
        const string roomId = "room-online-1";
        const string hostId = "online-host";
        const string rivalId = "online-rival";
        server.State.UserId = hostId;

        var now = DateTimeOffset.UtcNow;
        var stagingRoom = new RoomDetailDto(
            RoomId: roomId,
            RoomName: "Orion Staging Bridge",
            InviteCode: "STAGING42",
            Visibility: RoomVisibility.Public,
            Status: RoomStatus.Lobby,
            RuleOptions: new CosmicRuleOptions(DeckEdition.Standard105, MaxPlayers: 2, HardcoreTelemetry: false),
            Participants:
            [
                new PlayerPresenceDto(hostId, "Captain Host", IsReady: false, IsConnected: true, IsSpectator: false, IsHost: true),
                new PlayerPresenceDto(rivalId, "Commander Rival", IsReady: true, IsConnected: true, IsSpectator: false, IsHost: false)
            ],
            CurrentTableView: null,
            CreatedAtUtc: now,
            LastActivityUtc: now);
        server.State.Rooms[roomId] = stagingRoom;

        var engine = new StackOrBorrowEngine();
        var gameState = engine.CreateNewGame(
            gameId: "game-online-1",
            players: [(hostId, "Captain Host", false), (rivalId, "Commander Rival", false)],
            options: new CosmicRuleOptions(DeckEdition.Standard105, MaxPlayers: 2));
        var activeView = TableViewProjector.Project(gameState);

        server.State.StartMatchRoomFactory = _ => stagingRoom with
        {
            Status = RoomStatus.InProgress,
            CurrentTableView = activeView
        };

        var settingsService = Services.GetRequiredService<ClientSettingsService>();
        await settingsService.SaveAsync(new ClientSettings { ServerUrl = server.BaseUrl, PlayerDisplayName = "Captain Host" });

        var hubClient = Services.GetRequiredService<GameHubClientService>();
        await hubClient.ConnectAsync();
        await hubClient.JoinRoomAsync(new JoinRoomRequest(RoomId: roomId));

        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = RenderComponent<GameTable>(parameters => parameters
            .Add(p => p.RoomId, roomId));

        // 1. Verify Staging Lobby renders room name, invite code, participants & Ready badges
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Orion Staging Bridge — Staging Lobby", cut.Markup);
            Assert.Contains("STAGING42", cut.Markup);
            Assert.Contains("Captain Host (Host)", cut.Markup);
            Assert.Contains("Commander Rival", cut.Markup);
        }, TimeSpan.FromSeconds(5));

        // 2. Click Ready Up -> calls SetReadyAsync -> broadcasts RoomStateUpdatedAsync
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Ready Up").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Cancel Ready", cut.Markup);
            Assert.Contains(server.State.RecordedCalls, c => c == $"SetReady:{roomId}:True");
        }, TimeSpan.FromSeconds(5));

        // 3. Host clicks Launch Mission -> calls StartMatchAsync -> transitions to active board
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Launch Mission").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains(server.State.RecordedCalls, c => c == $"StartMatch:{roomId}");
            Assert.NotNull(cut.Find("button.harvest-btn"));
        }, TimeSpan.FromSeconds(5));

        // 4. Online Harvest action rejected by server -> shows error feedback
        server.State.SubmitActionHandler = _ => new ActionResultDto(false, "REJECTED", "Server rejected maneuver.", null, []);
        cut.Find("button.harvest-btn").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Server rejected maneuver.", cut.Find(".table-feedback").TextContent);
        }, TimeSpan.FromSeconds(5));

        // 5. Online Harvest action accepted by server
        server.State.SubmitActionHandler = _ => new ActionResultDto(true, null, null, activeView, [], "corr-1");
        cut.Find("button.harvest-btn").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains(server.State.RecordedCalls, c => c == $"SubmitAction:{roomId}:HarvestAction");
        }, TimeSpan.FromSeconds(5));

        // 6. Online Chat via Enter key -> calls SendChatMessageAsync -> ChatMessageReceived renders bubble
        await cut.InvokeAsync(() =>
        {
            cut.Find(".chat-input-row input.text-input").Change("Online comms check!");
        });
        await cut.InvokeAsync(() =>
        {
            cut.Find(".chat-input-row input.text-input").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        });
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Online comms check!", cut.Find(".chat-messages").TextContent);
        }, TimeSpan.FromSeconds(5));

        // 7. Broadcast TableStateUpdatedAsync without CardRevealedEvent covering all GameEvent types
        var sampleCard = new TelemetryCard("card-01", StellarSuit.Quasar, new SensorPing(StellarSuit.Quasar, StellarSuit.EmeraldNebula, StellarSuit.Pulsar));
        var allEvents = new GameEvent[]
        {
            new CardsVaultedEvent(hostId, StellarSuit.Quasar, 2, 2, now),
            new CardsPiratedEvent(hostId, rivalId, StellarSuit.EmeraldNebula, 3, now),
            new HarvestMissedEvent(hostId, sampleCard, now),
            new RaidFailedEvent(hostId, rivalId, sampleCard, StellarSuit.Pulsar, now),
            new ExtraTurnGrantedEvent(hostId, "Chain Piracy", now),
            new DeckDepletedEvent(hostId, IsDraw: false, now),
            new DeckDepletedEvent(null, IsDraw: true, now),
            new GameWonEvent(hostId, 15, IsDraw: false, now),
            new GameWonEvent(null, 10, IsDraw: true, now)
        };
        await server.BroadcastTableStateUpdatedAsync(activeView, new ActionResultDto(true, null, null, activeView, allEvents, "corr-all"));
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("vaulted 2 Quasar", cut.Find(".flight-log-list").TextContent);
            Assert.Contains("pirated 3 Emerald Nebula", cut.Find(".flight-log-list").TextContent);
            Assert.Contains("earned an extra turn", cut.Find(".flight-log-list").TextContent);
            Assert.Contains("Deck depleted", cut.Find(".flight-log-list").TextContent);
        }, TimeSpan.FromSeconds(5));

        // Also test TableStateUpdatedAsync with Success = false (else branch)
        await server.BroadcastTableStateUpdatedAsync(activeView, new ActionResultDto(false, "ERR", "Sync error notice", activeView, []));
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Sync error notice", cut.Find(".table-feedback").TextContent);
        }, TimeSpan.FromSeconds(5));

        // 8. Broadcast animated TableStateUpdatedAsync covering all 4 resolve branches of PlayManeuverAnimationAsync
        var revealHarvest = new CardRevealedEvent(hostId, hostId, sampleCard, now);
        var revealPiracy = new CardRevealedEvent(hostId, rivalId, sampleCard, now);

        // Branch A: CardsPiratedEvent
        await server.BroadcastTableStateUpdatedAsync(activeView, new ActionResultDto(true, null, null, activeView,
            [revealPiracy, new CardsPiratedEvent(hostId, rivalId, StellarSuit.Quasar, 2, now)]));
        cut.WaitForAssertion(() => Assert.Contains("PIRATED +2", cut.Markup), TimeSpan.FromSeconds(8));

        // Branch B: CardsVaultedEvent
        await server.BroadcastTableStateUpdatedAsync(activeView, new ActionResultDto(true, null, null, activeView,
            [revealHarvest, new CardsVaultedEvent(hostId, StellarSuit.Quasar, 2, 4, now)]));
        cut.WaitForAssertion(() => Assert.Contains("VAULTED +2", cut.Markup), TimeSpan.FromSeconds(8));

        // Branch C: RaidFailedEvent
        await server.BroadcastTableStateUpdatedAsync(activeView, new ActionResultDto(true, null, null, activeView,
            [revealPiracy, new RaidFailedEvent(hostId, rivalId, sampleCard, null, now)]));
        cut.WaitForAssertion(() => Assert.Contains("RAID MISSED", cut.Markup), TimeSpan.FromSeconds(8));

        // Branch D: HarvestMissedEvent (else branch)
        await server.BroadcastTableStateUpdatedAsync(activeView, new ActionResultDto(true, null, null, activeView,
            [revealHarvest, new HarvestMissedEvent(hostId, sampleCard, now)]));
        cut.WaitForAssertion(() => Assert.Contains("NEW BAY CARD", cut.Markup), TimeSpan.FromSeconds(8));

        // 9. Broadcast RoomForceClosedAsync -> renders error feedback
        await server.BroadcastRoomForceClosedAsync(roomId, "Sector collapsed");
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Sector room closed by server: Sector collapsed", cut.Find(".table-feedback").TextContent);
        }, TimeSpan.FromSeconds(5));

        // 10. Exit Bridge calls LeaveRoomAsync and navigates to /
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Exit Bridge").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains(server.State.RecordedCalls, c => c == $"LeaveRoom:{roomId}");
            Assert.EndsWith("/", nav.Uri, StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(5));

        await hubClient.DisconnectAsync();
    }
}
