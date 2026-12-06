/*
 * File: TrayService.cs
 * Purpose: Registers and manages the native OS system tray icon and context menu when running under Electron.NET.
 * Structure:
 *   - TrayService class initializing the Electron tray menu (Show / Quit) and click-to-restore behavior
 *   - RestoreWindow and ResolveTrayIconPath helper methods
 */
using ElectronNET.API;
using ElectronNET.API.Entities;

namespace StackOrBorrow.Client.App.Services;

public sealed class TrayService
{
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<TrayService> _logger;
    private bool _isInitialized;

    public TrayService(IWebHostEnvironment environment, ILogger<TrayService> logger)
    {
        _environment = environment;
        _logger = logger;
    }

    public void Initialize(BrowserWindow mainWindow, Action onQuitRequested)
    {
        if (_isInitialized || !HybridSupport.IsElectronActive)
        {
            return;
        }

        var iconPath = ResolveTrayIconPath();
        if (string.IsNullOrWhiteSpace(iconPath))
        {
            _logger.LogWarning("Tray icon asset not found; skipping system tray registration.");
            return;
        }

        var menuItems = new[]
        {
            new MenuItem
            {
                Label = "Show Stack Or Borrow",
                Click = () => RestoreWindow(mainWindow)
            },
            new MenuItem
            {
                Type = MenuType.separator
            },
            new MenuItem
            {
                Label = "Quit",
                Click = onQuitRequested
            }
        };

        Electron.Tray.Show(iconPath, menuItems);
        Electron.Tray.SetToolTip("Stack Or Borrow");
        Electron.Tray.OnClick += (_, _) => RestoreWindow(mainWindow);

        _isInitialized = true;
    }

    private static void RestoreWindow(BrowserWindow mainWindow)
    {
        mainWindow.Show();
        mainWindow.Focus();
    }

    private string? ResolveTrayIconPath()
    {
        var candidates = new[]
        {
            Path.Combine(_environment.WebRootPath ?? string.Empty, "images", "tray-icon.png"),
            Path.Combine(_environment.ContentRootPath, "wwwroot", "images", "tray-icon.png")
        };

        return candidates.FirstOrDefault(File.Exists);
    }
}
