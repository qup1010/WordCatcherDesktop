using System.Net;
using System.Net.Http;
using System.IO;
using WordCatcher.App.Services;
using WordCatcher.App.ViewModels;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;

namespace WordCatcher.App.Tests;

public sealed class AppUpdateTests
{
    [Theory]
    [InlineData(@"D:\1_Software\WordCatcherDesktop\", @"D:\1_Software\WordCatcherDesktop")]
    [InlineData(@"D:\我的应用\Word Catcher\", @"D:\我的应用\Word Catcher")]
    [InlineData(@"D:\", @"D:\")]
    public void InstallerTargetsCurrentApplicationDirectory(string currentDirectory, string expectedDirectory)
    {
        var startInfo = AppUpdater.CreateInstallerStartInfo(@"C:\Downloads\WordCatcher Setup.exe", currentDirectory);

        Assert.Equal(@"C:\Downloads\WordCatcher Setup.exe", startInfo.FileName);
        Assert.True(startInfo.UseShellExecute);
        Assert.Equal(new[] { "/DIR=" + expectedDirectory }, startInfo.ArgumentList);
    }

    [Fact]
    public void DevelopmentBuildDoesNotClaimToBeInnoManagedInstallation()
    {
        using var httpClient = new HttpClient();
        var updater = new AppUpdater(httpClient);
        Assert.False(updater.IsInstalled);
        Assert.False(updater.IsUpdateReady);
    }

    [Fact]
    public async Task NewReleaseDownloadsButDoesNotRestartUntilRequested()
    {
        var updater = new FakeUpdater();
        var vm = Create(updater);
        var installs = 0;
        vm.UpdateInstallRequested += () => installs++;

        Assert.False(vm.HasCheckedForUpdates);
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.Equal(1, updater.Downloads);
        Assert.Equal("99.0.0", updater.DownloadedVersion);
        Assert.Equal("https://github.com/qup1010/WordCatcherDesktop/releases/download/v99.0.0/WordCatcherDesktop-win-Setup.exe", updater.DownloadedInstallerUri!.ToString());
        Assert.True(vm.HasCheckedForUpdates);
        Assert.True(vm.IsUpdateReady);
        Assert.Equal(0, installs);
        vm.InstallUpdateCommand.Execute(null);
        Assert.Equal(1, installs);
    }

    [Fact]
    public async Task UnmanagedPortableBuildProvidesDownloadPageInsteadOfReplacingItself()
    {
        var updater = new FakeUpdater { IsInstalled = false };
        var vm = Create(updater);
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal(0, updater.Downloads);
        Assert.False(vm.IsUpdateReady);
        Assert.Contains("安装版", vm.UpdateStatus);
    }

    [Fact]
    public async Task SettingsDraftBlocksRestartWithoutDroppingDraft()
    {
        var vm = Create(new FakeUpdater());
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        vm.HasUnsavedChanges = true;
        var installs = 0;
        vm.UpdateInstallRequested += () => installs++;
        vm.InstallUpdateCommand.Execute(null);
        Assert.Equal(0, installs);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Contains("保存", vm.UpdateStatus);
    }

    [Fact]
    public async Task FailedDownloadLeavesRetryAvailableAndNoInstallButton()
    {
        var vm = Create(new FakeUpdater { Fail = true });
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.False(vm.IsUpdateReady);
        Assert.False(vm.IsCheckingForUpdates);
    }

    [Fact]
    public async Task CancelledDownloadDoesNotBecomeReadyAndCanRetry()
    {
        var updater = new FakeUpdater { WaitForCancel = true };
        var vm = Create(updater);
        var task = vm.CheckForUpdatesCommand.ExecuteAsync(null);
        await updater.Started.Task;
        vm.CheckForUpdatesCancelCommand.Execute(null);
        await task;
        Assert.False(vm.IsUpdateReady);
        Assert.False(vm.IsCheckingForUpdates);
        Assert.Contains("取消", vm.UpdateStatus);
        updater.WaitForCancel = false;
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(vm.IsUpdateReady);
    }

    [Fact]
    public async Task StartupAutoCheckShowsBannerWithoutDownloadingInstaller()
    {
        var updater = new FakeUpdater();
        var settings = new AtomicFakeSettings();
        var handler = new ConfigurableReleaseHandler();
        var vm = Create(updater, settings, handler);
        var now = new DateTimeOffset(2026, 11, 30, 9, 30, 0, TimeSpan.Zero);

        var result = await vm.CheckForUpdatesSilentlyOnStartupAsync(nowUtc: now);

        Assert.NotNull(result);
        Assert.True(result!.IsUpdateAvailable);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(0, updater.Downloads);
        Assert.False(vm.IsUpdateReady);
        Assert.True(vm.HasAvailableUpdate);
        Assert.Equal("99.0.0", vm.AvailableUpdateVersion);
        Assert.True(vm.IsUpdateBannerVisible);
        Assert.Equal("下载更新", vm.UpdateBannerActionText);
        Assert.Equal(now, settings.Current.Update.LastCheckedUtc);
    }

    [Fact]
    public async Task StartupAutoCheckRespectsCooldownDisabledFlagAndDismissedVersion()
    {
        var updater = new FakeUpdater();
        var settings = new AtomicFakeSettings();
        var handler = new ConfigurableReleaseHandler();
        var vm = Create(updater, settings, handler);
        var t0 = new DateTimeOffset(2026, 11, 30, 9, 30, 0, TimeSpan.Zero);

        // Disabled setting skips startup check.
        settings.Current.Update.AutoCheckOnStartup = false;
        Assert.Null(await vm.CheckForUpdatesSilentlyOnStartupAsync(nowUtc: t0));
        Assert.Equal(0, handler.Calls);

        // Enabled setting checks and starts cooldown.
        settings.Current.Update.AutoCheckOnStartup = true;
        Assert.NotNull(await vm.CheckForUpdatesSilentlyOnStartupAsync(nowUtc: t0));
        Assert.Equal(1, handler.Calls);
        Assert.True(vm.IsUpdateBannerVisible);

        // Within 24h cooldown: does not re-hit GitHub.
        Assert.Null(await vm.CheckForUpdatesSilentlyOnStartupAsync(nowUtc: t0.AddHours(6)));
        Assert.Equal(1, handler.Calls);

        // Dismiss hides banner and remembers version across cooldown expiry.
        await vm.DismissUpdateBannerCommand.ExecuteAsync(null);
        Assert.False(vm.IsUpdateBannerVisible);
        Assert.Equal("99.0.0", settings.Current.Update.DismissedVersion);

        Assert.NotNull(await vm.CheckForUpdatesSilentlyOnStartupAsync(nowUtc: t0.AddHours(25)));
        Assert.Equal(2, handler.Calls);
        Assert.False(vm.IsUpdateBannerVisible);

        // A newer release re-shows the banner.
        handler.TagName = "v100.0.0";
        Assert.NotNull(await vm.CheckForUpdatesSilentlyOnStartupAsync(nowUtc: t0.AddHours(50)));
        Assert.Equal("100.0.0", vm.AvailableUpdateVersion);
        Assert.True(vm.IsUpdateBannerVisible);
    }

    [Fact]
    public async Task StartupAutoCheckSwallowsErrorsSilently()
    {
        var updater = new FakeUpdater();
        var settings = new AtomicFakeSettings();
        var handler = new ConfigurableReleaseHandler { Status = HttpStatusCode.Forbidden };
        var vm = Create(updater, settings, handler);

        var result = await vm.CheckForUpdatesSilentlyOnStartupAsync(nowUtc: DateTimeOffset.UtcNow);

        Assert.Null(result);
        Assert.False(vm.IsUpdateBannerVisible);
        Assert.False(vm.HasCheckedForUpdates);
        Assert.Equal("尚未检查更新。", vm.UpdateStatus);
        Assert.Null(settings.Current.Update.LastCheckedUtc);
    }

    [Fact]
    public async Task PrimaryUpdateBannerActionDownloadsThenInstalls()
    {
        var updater = new FakeUpdater();
        var settings = new AtomicFakeSettings();
        var handler = new ConfigurableReleaseHandler();
        var vm = Create(updater, settings, handler);
        var installs = 0;
        vm.UpdateInstallRequested += () => installs++;

        await vm.CheckForUpdatesSilentlyOnStartupAsync(nowUtc: DateTimeOffset.UtcNow);
        Assert.True(vm.IsUpdateBannerVisible);
        Assert.Equal("下载更新", vm.UpdateBannerActionText);

        await vm.PrimaryUpdateBannerActionCommand.ExecuteAsync(null);
        Assert.Equal(1, updater.Downloads);
        Assert.True(vm.IsUpdateReady);
        Assert.Equal("安装更新", vm.UpdateBannerActionText);
        Assert.Equal(0, installs);

        await vm.PrimaryUpdateBannerActionCommand.ExecuteAsync(null);
        Assert.Equal(1, installs);
    }

    private static SettingsViewModel Create(
        FakeUpdater updater,
        ISettingsService? settings = null,
        HttpMessageHandler? handler = null)
    {
        settings ??= new FakeSettings();
        var client = new HttpClient(handler ?? new ReleaseHandler());
        return new SettingsViewModel(settings, null!, null!, null!, null!, null!, null!,
            new UpdateCheckService(client), appUpdater: updater);
    }

    private sealed class AtomicFakeSettings : IAtomicSettingsService
    {
        public AppSettings Current { get; private set; } = new();
        public event Action<AppSettings>? SettingsChanged { add { } remove { } }
        public Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default) => Task.FromResult(Current);
        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
        {
            Current = settings;
            return Task.CompletedTask;
        }
        public Task UpdateSettingsAsync(Action<AppSettings> mutate, CancellationToken ct = default)
        {
            mutate(Current);
            return Task.CompletedTask;
        }
    }

    private sealed class ConfigurableReleaseHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string TagName { get; set; } = "v99.0.0";
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = new StringContent(
                    $"{{\"tag_name\":\"{TagName}\",\"html_url\":\"{UpdateCheckService.RepositoryUrl}/releases/tag/{TagName}\",\"assets\":[{{\"name\":\"{UpdateCheckService.InstallerAssetName}\",\"browser_download_url\":\"{UpdateCheckService.RepositoryUrl}/releases/download/{TagName}/{UpdateCheckService.InstallerAssetName}\"}}]}}")
            });
        }
    }

    private sealed class FakeUpdater : IAppUpdater
    {
        public bool IsInstalled { get; set; } = true;
        public bool IsUpdateReady { get; private set; }
        public int Downloads;
        public string? DownloadedVersion;
        public Uri? DownloadedInstallerUri;
        public bool Fail;
        public bool WaitForCancel;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<bool> DownloadLatestAsync(Uri installerUri, string version, Action<int> progress, CancellationToken ct)
        {
            Downloads++;
            DownloadedInstallerUri = installerUri;
            DownloadedVersion = version;
            Started.TrySetResult();
            if (WaitForCancel) await Task.Delay(Timeout.Infinite, ct);
            if (Fail) throw new IOException("download failed");
            IsUpdateReady = true;
            return true;
        }
        public void LaunchInstaller() => throw new InvalidOperationException("Tests must not start an installer.");
    }

    private sealed class FakeSettings : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public event Action<AppSettings>? SettingsChanged { add { } remove { } }
        public Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default) => Task.FromResult(Current);
        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ReleaseHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"tag_name\":\"v99.0.0\",\"assets\":[{\"name\":\"WordCatcherDesktop-win-Setup.exe\",\"browser_download_url\":\"https://github.com/qup1010/WordCatcherDesktop/releases/download/v99.0.0/WordCatcherDesktop-win-Setup.exe\"}]}")
            });
    }
}
