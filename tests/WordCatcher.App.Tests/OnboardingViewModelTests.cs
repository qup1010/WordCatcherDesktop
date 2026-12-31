using System;
using System.Threading;
using System.Threading.Tasks;
using WordCatcher.App.ViewModels;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;
using Xunit;

namespace WordCatcher.App.Tests;

public sealed class OnboardingViewModelTests
{
    [Fact]
    public void NavigationAndOfflineWarning_WorkAcrossTwoSteps()
    {
        var settings = new FakeSettingsService();
        var offline = new FakeOfflineDictionary { IsInstalled = false };
        var installer = new FakeDictionaryInstaller(offline);
        var vm = new OnboardingViewModel(settings, offline, installer);

        Assert.True(vm.IsStep1);
        Assert.False(vm.IsStep2);
        Assert.Equal("快速开始", vm.StepIndicatorText);
        Assert.Equal("选中文字，随手查词", vm.WindowTitleText);
        Assert.Equal("跳过", vm.SkipButtonText);
        Assert.True(vm.IsOnlineFirstSelected);
        Assert.Empty(vm.OfflinePriorityWarningText);

        vm.NextStepCommand.Execute(null);
        Assert.False(vm.IsStep1);
        Assert.True(vm.IsStep2);
        Assert.Equal("词典设置", vm.StepIndicatorText);
        Assert.Equal("选择词典", vm.WindowTitleText);

        vm.SelectOfflineFirstCommand.Execute(null);
        Assert.True(vm.IsOfflineFirstSelected);
        Assert.NotEmpty(vm.OfflinePriorityWarningText);

        vm.PreviousStepCommand.Execute(null);
        Assert.True(vm.IsStep1);
    }

    [Fact]
    public async Task FreshInstall_ClickToLookupRequiresConfirmation()
    {
        var settings = new FakeSettingsService();
        var offline = new FakeOfflineDictionary();
        var installer = new FakeDictionaryInstaller(offline);
        var vm = new OnboardingViewModel(settings, offline, installer, isFreshInstall: true);
        Assert.True(vm.MouseSelectionEnabled);
        Assert.Equal(MouseSelectionSettings.Pill, vm.MouseSelectionTriggerMode);
        Assert.False(settings.Current.MouseSelection.Enabled);
        Assert.False(new OnboardingViewModel(settings, offline, installer, isReplay: true, isFreshInstall: true).MouseSelectionEnabled);
        Assert.False(new OnboardingViewModel(settings, offline, installer).MouseSelectionEnabled);
        await vm.CompleteCommand.ExecuteAsync(null);
        Assert.True(settings.Current.MouseSelection.Enabled);
        Assert.Equal(MouseSelectionSettings.Pill, settings.Current.MouseSelection.TriggerMode);
    }

    [Fact]
    public async Task CompleteAsync_SavesPreferencesAndMarksOnboardingCompleted()
    {
        var settings = new FakeSettingsService();
        var offline = new FakeOfflineDictionary { IsInstalled = false };
        var installer = new FakeDictionaryInstaller(offline);
        var vm = new OnboardingViewModel(settings, offline, installer);

        bool? closedWithSave = null;
        vm.CloseRequested += saved => closedWithSave = saved;

        vm.MouseSelectionEnabled = true;
        vm.MouseSelectionTriggerMode = MouseSelectionSettings.AutoEnglish;
        vm.SelectOfflineFirstCommand.Execute(null);

        await vm.CompleteCommand.ExecuteAsync(null);

        Assert.True(closedWithSave);
        Assert.True(settings.Current.MouseSelection.Enabled);
        Assert.Equal(MouseSelectionSettings.AutoEnglish, settings.Current.MouseSelection.TriggerMode);
        Assert.Equal(DictionarySettings.SourcePriorityOfflineFirst, settings.Current.Dictionary.SourcePriority);
        Assert.True(settings.Current.Ui.HasCompletedOnboarding);
    }

    [Fact]
    public async Task SkipAsync_MarksCompletedOnFirstRun_AndLeavesSettingsUntouchedOnReplay()
    {
        var firstRunSettings = new FakeSettingsService();
        var offline = new FakeOfflineDictionary();
        var installer = new FakeDictionaryInstaller(offline);
        var firstRunVm = new OnboardingViewModel(firstRunSettings, offline, installer, isReplay: false);
        firstRunVm.MouseSelectionEnabled = true;

        bool? closedResult = null;
        firstRunVm.CloseRequested += saved => closedResult = saved;
        await firstRunVm.SkipCommand.ExecuteAsync(null);

        Assert.False(closedResult);
        Assert.True(firstRunSettings.Current.Ui.HasCompletedOnboarding);
        Assert.False(firstRunSettings.Current.MouseSelection.Enabled);

        // Replay mode: skipping should not trigger any settings write.
        var replaySettings = new FakeSettingsService();
        replaySettings.Current.Ui.HasCompletedOnboarding = true;
        replaySettings.Current.Dictionary.SourcePriority = DictionarySettings.SourcePriorityOfflineFirst;
        var replayVm = new OnboardingViewModel(replaySettings, offline, installer, isReplay: true);
        replayVm.SelectOnlineFirstCommand.Execute(null);

        await replayVm.SkipCommand.ExecuteAsync(null);

        Assert.Equal(0, replaySettings.SaveCount);
        Assert.Equal(DictionarySettings.SourcePriorityOfflineFirst, replaySettings.Current.Dictionary.SourcePriority);
    }

    [Fact]
    public async Task InstallOfflineDictionary_UpdatesInstalledStateAndClearsWarning()
    {
        var settings = new FakeSettingsService();
        var offline = new FakeOfflineDictionary { IsInstalled = false };
        var installer = new FakeDictionaryInstaller(offline);
        var vm = new OnboardingViewModel(settings, offline, installer);
        vm.SelectOfflineFirstCommand.Execute(null);
        Assert.NotEmpty(vm.OfflinePriorityWarningText);

        await vm.InstallOfflineDictionaryCommand.ExecuteAsync(null);

        Assert.True(vm.DictInstalled);
        Assert.Empty(vm.OfflinePriorityWarningText);
        Assert.Contains("就绪", vm.DictFeedback);
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        public AppSettings Current { get; private set; } = new();
        public int SaveCount { get; private set; }
        public event Action<AppSettings>? SettingsChanged { add { } remove { } }

        public Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default)
        {
            Current = settings;
            SaveCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeOfflineDictionary : IOfflineDictionaryService
    {
        public bool IsInstalled { get; set; }
        public DictionaryMetadata? Metadata => IsInstalled
            ? new DictionaryMetadata { EntryCount = 120000, InstalledAtUtc = DateTimeOffset.UtcNow }
            : null;

        public Task<TranslationResult?> LookupAsync(string word, CancellationToken ct = default) => Task.FromResult<TranslationResult?>(null);
    }

    private sealed class FakeDictionaryInstaller(FakeOfflineDictionary offline) : IDictionaryInstaller
    {
        public Task InstallFromUrlAsync(Uri url, IProgress<DictionaryInstallProgress> progress, CancellationToken ct = default)
        {
            progress.Report(new DictionaryInstallProgress(DictionaryInstallPhase.Downloading, 50, 100, "下载中"));
            offline.IsInstalled = true;
            return Task.CompletedTask;
        }

        public Task InstallFromFileAsync(string path, IProgress<DictionaryInstallProgress> progress, CancellationToken ct = default)
        {
            offline.IsInstalled = true;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(CancellationToken ct = default)
        {
            offline.IsInstalled = false;
            return Task.CompletedTask;
        }
    }
}
