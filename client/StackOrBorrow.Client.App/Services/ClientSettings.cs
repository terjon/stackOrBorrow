namespace StackOrBorrow.Client.App.Services;

public sealed record ClientSettings
{
    public string ServerUrl { get; init; } = "https://localhost:7140";
    public string PlayerDisplayName { get; init; } = "Player";
    public double AudioVolume { get; init; } = 0.75;
    public bool EnableDesktopNotifications { get; init; } = true;
    public bool NotifyOnTurnStart { get; init; } = true;
    public bool NotifyOnStackBorrowed { get; init; } = true;
    public bool NotifyOnRoomInvite { get; init; } = true;
    public bool FlashWindowOnNotification { get; init; } = true;
    public bool MinimizeToTrayOnClose { get; init; } = true;
    public string Theme { get; init; } = "dark";
}
