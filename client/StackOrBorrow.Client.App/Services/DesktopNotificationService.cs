/*
 * File: DesktopNotificationService.cs
 * Purpose: Dispatches native OS desktop notifications and unfocused window attention alerts (Dock bounce or taskbar flash) under Electron.NET.
 * Structure:
 *   - DesktopNotificationService class filtering NotificationPayload items against ClientSettings preferences
 *   - ShowAsync method displaying Electron notifications or logging when running outside Electron
 *   - IsNotificationTypeEnabled and RequestWindowAttentionAsync OS-aware helpers
 */
using ElectronNET.API;
using ElectronNET.API.Entities;
using StackOrBorrow.Contracts.Notifications;

namespace StackOrBorrow.Client.App.Services;

public sealed class DesktopNotificationService
{
    private readonly ClientSettingsService _settingsService;
    private readonly ILogger<DesktopNotificationService> _logger;

    public DesktopNotificationService(
        ClientSettingsService settingsService,
        ILogger<DesktopNotificationService> logger)
    {
        _settingsService = settingsService;
        _logger = logger;
    }

    public async Task ShowAsync(NotificationPayload payload)
    {
        var settings = _settingsService.Current;
        if (!settings.EnableDesktopNotifications || !IsNotificationTypeEnabled(settings, payload.Type))
        {
            return;
        }

        if (!HybridSupport.IsElectronActive)
        {
            _logger.LogInformation("[Notification:{Type}] {Title}: {Message}", payload.Type, payload.Title, payload.Message);
            return;
        }

        var options = new NotificationOptions(payload.Title, payload.Message)
        {
            Silent = settings.AudioVolume <= 0.01
        };

        Electron.Notification.Show(options);

        if (settings.FlashWindowOnNotification)
        {
            await RequestWindowAttentionAsync();
        }
    }

    private static bool IsNotificationTypeEnabled(ClientSettings settings, NotificationType type) =>
        type switch
        {
            NotificationType.TurnStarted => settings.NotifyOnTurnStart,
            NotificationType.SectorPirated => settings.NotifyOnSectorPirated,
            NotificationType.ExtraTurnGranted => settings.NotifyOnTurnStart,
            NotificationType.RoomInvite => settings.NotifyOnRoomInvite,
            NotificationType.ServerAnnouncement => true,
            NotificationType.MatchCompleted => true,
            _ => true
        };

    private static async Task RequestWindowAttentionAsync()
    {
        var mainWindow = Electron.WindowManager.BrowserWindows.FirstOrDefault();
        if (mainWindow is null)
        {
            return;
        }

        var isFocused = await mainWindow.IsFocusedAsync();
        if (isFocused)
        {
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            await Electron.Dock.BounceAsync(DockBounceType.Informational);
        }
        else
        {
            mainWindow.FlashFrame(true);
        }
    }
}
