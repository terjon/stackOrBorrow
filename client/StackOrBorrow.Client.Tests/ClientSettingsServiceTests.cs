/*
 * File: ClientSettingsServiceTests.cs
 * Purpose: Unit tests verifying JSON persistence and value sanitization for ClientSettingsService.
 * Structure:
 *   - ClientSettingsServiceTests xUnit test class asserting URL trimming, display name trimming, volume clamping, and theme/flag round-tripping
 */
using StackOrBorrow.Client.App.Services;
using Xunit;

namespace StackOrBorrow.Client.Tests;

public sealed class ClientSettingsServiceTests
{
    [Fact]
    public async Task SaveAndLoadAsync_PersistsCosmicSettingsAndSanitizesValues()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"sob-settings-{Guid.NewGuid():N}.json");
        try
        {
            var writer = new ClientSettingsService(customFilePath: tempFile);
            await writer.SaveAsync(new ClientSettings
            {
                ServerUrl = "  http://localhost:5000/  ",
                PlayerDisplayName = "  Commander Nova  ",
                AudioVolume = 1.5, // should clamp to 1.0
                ShowProbabilityHelper = false,
                NotifyOnSectorPirated = false,
                Theme = "light"
            });

            var reader = new ClientSettingsService(customFilePath: tempFile);
            var loaded = await reader.LoadAsync();

            Assert.Equal("http://localhost:5000", loaded.ServerUrl);
            Assert.Equal("Commander Nova", loaded.PlayerDisplayName);
            Assert.Equal(1.0, loaded.AudioVolume);
            Assert.False(loaded.ShowProbabilityHelper);
            Assert.False(loaded.NotifyOnSectorPirated);
            Assert.Equal("light", loaded.Theme);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}
