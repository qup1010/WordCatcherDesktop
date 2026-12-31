using System;
using System.IO;
using WordCatcher.Core.Models;
using WordCatcher.Infrastructure.Settings;
using Xunit;

namespace WordCatcher.Infrastructure.Tests;

public sealed class JsonSettingsServiceTests : IDisposable
{
    private readonly string _tempDir;

    public JsonSettingsServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "WordCatcher_SettingsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void FreshInstall_DefaultsToOnlineFirstAndPendingOnboarding()
    {
        var path = Path.Combine(_tempDir, "fresh-settings.json");
        var service = new JsonSettingsService(path);

        Assert.Equal(DictionarySettings.SourcePriorityOnlineFirst, service.Current.Dictionary.SourcePriority);
        Assert.False(service.Current.Ui.HasCompletedOnboarding);
        Assert.True(File.Exists(path));
        Assert.True(service.CreatedInitialSettings);
        Assert.False(new JsonSettingsService(path).CreatedInitialSettings);
    }

    [Fact]
    public void LegacySettingsFile_MarksOnboardingCompletedAndPreservesOfflineFirstDefault()
    {
        var path = Path.Combine(_tempDir, "legacy-settings.json");
        File.WriteAllText(path, """
            {
              "Hotkey": "Ctrl+Shift+Z",
              "Dictionary": {
                "Enabled": true
              },
              "Ui": {
                "ThemeMode": "Dark"
              }
            }
            """);

        var service = new JsonSettingsService(path);

        Assert.True(service.Current.Ui.HasCompletedOnboarding);
        Assert.Equal(DictionarySettings.SourcePriorityOfflineFirst, service.Current.Dictionary.SourcePriority);
        Assert.Equal("Dark", service.Current.Ui.ThemeMode);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup failure.
        }
    }
}
