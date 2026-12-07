/*
 * File: Program.cs
 * Purpose: Entry point for the Stellar Mantis Blazor Server and Electron.NET desktop client application.
 * Structure:
 *   - WebApplicationBuilder setup registering Electron, InteractiveServer Razor components, core engine/bot, and client services
 *   - HTTP middleware pipeline and Razor component routing
 *   - BootstrapElectronAsync helper configuring desktop BrowserWindow options, OS-aware close/tray lifecycle, and notification forwarding
 */
using ElectronNET.API;
using ElectronNET.API.Entities;
using StackOrBorrow.Client.App.Components;
using StackOrBorrow.Client.App.Services;
using StackOrBorrow.Core.AI;
using StackOrBorrow.Core.Engine;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.UseElectron(args);

builder.Services.AddElectron();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Core game engine & practice bot
builder.Services.AddSingleton<IStackOrBorrowEngine, StackOrBorrowEngine>();
builder.Services.AddSingleton<IBotPlayer, StellarMantisBot>();
builder.Services.AddSingleton<LocalMovePreviewService>();

// Desktop & SignalR client services:
// - Electron desktop mode: single-user Singleton with disk-persisted settings.json
// - Browser / container web mode: Scoped per Blazor Server circuit so every browser tab gets its own isolated session
builder.Services.AddSingleton<TrayService>();
if (HybridSupport.IsElectronActive)
{
    builder.Services.AddSingleton<ClientSettingsService>();
    builder.Services.AddSingleton<DesktopNotificationService>();
    builder.Services.AddSingleton<GameHubClientService>();
}
else
{
    builder.Services.AddScoped(sp =>
        new ClientSettingsService(sp.GetRequiredService<IConfiguration>(), persistToDisk: false));
    builder.Services.AddScoped<DesktopNotificationService>();
    builder.Services.AddScoped<GameHubClientService>();
}

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStaticFiles();
app.MapStaticAssets();
app.UseAntiforgery();

app.MapRazorComponents<StackOrBorrow.Client.App.Components.App>()
    .AddInteractiveServerRenderMode();

if (HybridSupport.IsElectronActive)
{
    await BootstrapElectronAsync(app);
}

app.Run();

static async Task BootstrapElectronAsync(WebApplication app)
{
    var settingsService = app.Services.GetRequiredService<ClientSettingsService>();
    var settings = await settingsService.LoadAsync();
    var trayService = app.Services.GetRequiredService<TrayService>();
    var notificationService = app.Services.GetRequiredService<DesktopNotificationService>();
    var hubClient = app.Services.GetRequiredService<GameHubClientService>();

    if (OperatingSystem.IsWindows())
    {
        var appUserModelId = app.Configuration["GameClient:AppUserModelId"] ?? "com.stackorborrow.client";
        Electron.App.SetAppUserModelId(appUserModelId);
    }

    var windowOptions = new BrowserWindowOptions
    {
        Width = 1360,
        Height = 860,
        MinWidth = 1024,
        MinHeight = 700,
        Show = false,
        Title = "Stellar Mantis — Cosmic Edition",
        AutoHideMenuBar = !OperatingSystem.IsMacOS(),
        WebPreferences = new WebPreferences
        {
            NodeIntegration = false,
            ContextIsolation = true
        }
    };

    var mainWindow = await Electron.WindowManager.CreateWindowAsync(windowOptions);
    mainWindow.OnReadyToShow += () => mainWindow.Show();

    var isQuitting = false;
    Electron.App.BeforeQuit += _ =>
    {
        isQuitting = true;
        return Task.CompletedTask;
    };

    // OS-aware window close behavior:
    // - macOS: hide window so app stays active in Dock until Cmd+Q
    // - Windows/Linux: hide to system tray when MinimizeToTrayOnClose is enabled
    mainWindow.OnClose += () =>
    {
        if (isQuitting)
        {
            return;
        }

        if (OperatingSystem.IsMacOS() || settingsService.Current.MinimizeToTrayOnClose)
        {
            mainWindow.Hide();
        }
    };

    if (OperatingSystem.IsMacOS())
    {
        Electron.App.WindowAllClosed += () =>
        {
            // Keep macOS app alive until explicit quit
        };
    }

    trayService.Initialize(mainWindow, () =>
    {
        isQuitting = true;
        Electron.App.Exit(0);
    });

    // Forward hub notifications to native desktop notifications
    hubClient.NotificationReceived += payload =>
    {
        _ = notificationService.ShowAsync(payload);
    };
}
