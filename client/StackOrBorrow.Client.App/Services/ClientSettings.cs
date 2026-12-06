/*
 * File: ClientSettings.cs
 * Purpose: Immutable-friendly configuration record defining persisted local user preferences for the Stellar Mantis desktop client.
 * Structure:
 *   - ClientSettings record with defaults for server URL, commander callsign, audio volume, tactical HUD helper, notifications, tray behavior, and UI theme
 */
namespace StackOrBorrow.Client.App.Services;

public sealed record ClientSettings
{
    public string ServerUrl { get; init; } = "https://localhost:7140";
    public string PlayerDisplayName { get; init; } = "Commander";
    public double AudioVolume { get; init; } = 0.75;
    public bool ShowProbabilityHelper { get; set; } = true;
    public bool EnableDesktopNotifications { get; init; } = true;
    public bool NotifyOnTurnStart { get; init; } = true;
    public bool NotifyOnSectorPirated { get; set; } = true;
    public bool NotifyOnRoomInvite { get; init; } = true;
    public bool FlashWindowOnNotification { get; init; } = true;
    public bool MinimizeToTrayOnClose { get; init; } = true;
    public string Theme { get; init; } = "dark";
}
