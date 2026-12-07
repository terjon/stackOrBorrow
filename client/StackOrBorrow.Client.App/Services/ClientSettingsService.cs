/*
 * File: ClientSettingsService.cs
 * Purpose: Manages thread-safe loading, sanitization, JSON persistence, and change notifications for local ClientSettings stored in AppData.
 * Structure:
 *   - ClientSettingsService class holding Current settings state, SemaphoreSlim I/O lock, and SettingsChanged event
 *   - LoadAsync and SaveAsync JSON file persistence methods
 *   - Sanitize helper normalizing server URL, display name, audio volume bounds, and theme selection
 */
using System.Text.Json;

namespace StackOrBorrow.Client.App.Services;

public sealed class ClientSettingsService
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _settingsFilePath;
    private readonly bool _persistToDisk;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public ClientSettings Current { get; private set; } = new();

    public event Action<ClientSettings>? SettingsChanged;

    public ClientSettingsService(
        IConfiguration? configuration = null,
        string? customFilePath = null,
        bool persistToDisk = true)
    {
        _persistToDisk = persistToDisk;

        if (!string.IsNullOrWhiteSpace(customFilePath))
        {
            _settingsFilePath = customFilePath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var folder = Path.Combine(appData, "StackOrBorrow");
            _settingsFilePath = Path.Combine(folder, "settings.json");
        }

        var defaultUrl = configuration?["GameClient:DefaultServerUrl"];
        if (!string.IsNullOrWhiteSpace(defaultUrl))
        {
            Current = Current with { ServerUrl = defaultUrl };
        }

        if (!_persistToDisk)
        {
            Current = Current with { PlayerDisplayName = $"Commander-{Random.Shared.Next(100, 999)}" };
        }
    }

    public async Task<ClientSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!_persistToDisk)
        {
            return Current;
        }

        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(_settingsFilePath))
            {
                return Current;
            }

            await using var stream = File.OpenRead(_settingsFilePath);
            var loaded = await JsonSerializer.DeserializeAsync<ClientSettings>(stream, SerializerOptions, cancellationToken);
            if (loaded is not null)
            {
                Current = Sanitize(loaded);
                SettingsChanged?.Invoke(Current);
            }

            return Current;
        }
        catch
        {
            return Current;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveAsync(ClientSettings settings, CancellationToken cancellationToken = default)
    {
        var sanitized = Sanitize(settings);

        if (!_persistToDisk)
        {
            Current = sanitized;
            SettingsChanged?.Invoke(Current);
            return;
        }

        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using var stream = File.Create(_settingsFilePath);
            await JsonSerializer.SerializeAsync(stream, sanitized, SerializerOptions, cancellationToken);

            Current = sanitized;
        }
        finally
        {
            _ioLock.Release();
        }

        SettingsChanged?.Invoke(Current);
    }

    private static ClientSettings Sanitize(ClientSettings settings) =>
        settings with
        {
            ServerUrl = string.IsNullOrWhiteSpace(settings.ServerUrl)
                ? "https://localhost:7140"
                : settings.ServerUrl.Trim().TrimEnd('/'),
            PlayerDisplayName = string.IsNullOrWhiteSpace(settings.PlayerDisplayName)
                ? "Player"
                : settings.PlayerDisplayName.Trim(),
            AudioVolume = Math.Clamp(settings.AudioVolume, 0.0, 1.0),
            Theme = string.Equals(settings.Theme, "light", StringComparison.OrdinalIgnoreCase)
                ? "light"
                : "dark"
        };
}
