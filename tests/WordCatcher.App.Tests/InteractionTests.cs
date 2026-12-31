using System.IO;
using System.Reflection;
using WordCatcher.App.Services;
using WordCatcher.App.ViewModels;
using WordCatcher.Core.Enums;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;

namespace WordCatcher.App.Tests;

public class InteractionTests
{
    public class InstallerProxy : DispatchProxy
    {
        public int Calls;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != nameof(IDictionaryInstaller.InstallFromUrlAsync))
                throw new NotSupportedException(method.Name);
            Calls++;
            return Task.Delay(Timeout.Infinite, (CancellationToken)args![2]!);
        }
    }

    public class Proxy : DispatchProxy
    {
        public AppSettings Settings = new();
        public List<SyncJob> Jobs = [];
        public bool Fail;
        public int Writes;
        public int Triggers;
        public string? TestedUrl;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_Current" => Settings,
            "CheckVersionAtAsync" => TestAnki((string)args![0]!),
            "add_SettingsChanged" or "remove_SettingsChanged" => null,
            "GetApiKeyAsync" => Task.FromResult("test-key"),
            "SetApiKeyAsync" => Task.CompletedTask,
            "get_IsInstalled" => false,
            "SaveSettingsAsync" => Save((AppSettings)args![0]!),
            "GetSyncJobsAsync" => Fail ? Task.FromException<IReadOnlyList<SyncJob>>(new IOException()) : Task.FromResult<IReadOnlyList<SyncJob>>(Jobs.ToList()),
            "ResetSyncJobAsync" or "ResetAllFailedSyncJobsAsync" => Reset(),
            "TriggerSync" => Trigger(),
            _ => throw new NotSupportedException(method.Name)
        };
        private Task<int> TestAnki(string url) { TestedUrl = url; return Task.FromResult(6); }
        private Task Save(AppSettings value)
        {
            if (Fail) throw new IOException();
            Writes++;
            Settings = value;
            return Task.CompletedTask;
        }
        private Task Reset() { Writes++; return Task.CompletedTask; }
        private object? Trigger() { Triggers++; return null; }
    }

    [Theory]
    [InlineData("Alt+Q", true, 81)]
    [InlineData("Ctrl+Shift+D", true, 68)]
    [InlineData("Alt+F8", true, 119)]
    [InlineData("Ctrl+", false, 0)]
    [InlineData("Alt+banana", false, 0)]
    [InlineData("Q", false, 0)]
    [InlineData("Ctrl+A+B", false, 0)]
    [InlineData("Ctrl++A", false, 0)]
    public void HotkeyRejectsInvalidInputInsteadOfSilentlyUsingC(string text, bool valid, int key)
    {
        Assert.Equal(valid, HotkeyManager.TryParseHotkey(text, out _, out var actual));
        if (valid) Assert.Equal((uint)key, actual);
    }

    public static (SettingsViewModel Vm, Proxy Service) Settings(StartupService? startupService = null)
    {
        var settings = DispatchProxy.Create<ISettingsService, Proxy>();
        var secrets = DispatchProxy.Create<ISecretStore, Proxy>();
        var dict = DispatchProxy.Create<IOfflineDictionaryService, Proxy>();
        return (new SettingsViewModel(settings, secrets, dict, null!, null!, null!, new HotkeyManager(), startupService: startupService), (Proxy)settings);
    }

    [Fact]
    public async Task ScheduledRetryRemainsWaitingUntilAutomaticRetriesAreExhausted()
    {
        var repo = DispatchProxy.Create<IWordRepository, Proxy>();
        var job = new SyncJob { Status = SyncStatus.Retryable, NextAttemptAtUtc = DateTimeOffset.UtcNow.AddMinutes(2) };
        ((Proxy)repo).Jobs.Add(job);
        var settings = DispatchProxy.Create<ISettingsService, Proxy>();
        ((Proxy)settings).Settings.Anki.Enabled = true;
        var vm = new SyncViewModel(repo, DispatchProxy.Create<IAnkiSyncQueue, Proxy>(), settings);
        await vm.RefreshAsync();
        Assert.Equal(SyncPageState.Waiting, vm.PageState);
        Assert.Equal(1, vm.WaitingCount);
        Assert.Empty(vm.IssueJobs);
        Assert.False(vm.RetryAllCommand.CanExecute(null));

        job.NextAttemptAtUtc = null;
        await vm.RefreshAsync();
        Assert.Equal(SyncPageState.Attention, vm.PageState);
        Assert.Equal(0, vm.WaitingCount);
        Assert.Single(vm.IssueJobs);
        Assert.True(vm.RetryAllCommand.CanExecute(null));
    }

    [Fact]
    public async Task DictionaryInstallationCanBeCancelledAndRetried()
    {
        var installer = DispatchProxy.Create<IDictionaryInstaller, InstallerProxy>();
        using var hotkey = new HotkeyManager();
        var vm = new SettingsViewModel(DispatchProxy.Create<ISettingsService, Proxy>(),
            DispatchProxy.Create<ISecretStore, Proxy>(), DispatchProxy.Create<IOfflineDictionaryService, Proxy>(),
            installer, null!, null!, hotkey);
        vm.DictDownloadUrl = "https://example.test/dictionary.sqlite.gz";
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var installing = vm.InstallDictFromUrlCommand.ExecuteAsync(null);
            Assert.True(vm.IsDictInstalling);
            Assert.True(vm.IsDictProgressIndeterminate);
            vm.CancelDictionaryInstallCommand.Execute(null);
            await installing;
            Assert.False(vm.IsDictInstalling);
            Assert.Contains("已取消", vm.DictFeedback);
        }
        Assert.Equal(2, ((InstallerProxy)installer).Calls);
    }

    [Fact]
    public async Task InvalidDictionaryAddressShowsInlineFeedbackWithoutStartingInstall()
    {
        var (vm, _) = Settings();
        vm.DictDownloadUrl = "not a URL";
        await vm.InstallDictFromUrlCommand.ExecuteAsync(null);
        Assert.False(vm.IsDictInstalling);
        Assert.Contains("下载地址", vm.DictFeedback);
    }

    [Fact]
    public async Task DiscardRestoresAppliedSettingsWithoutWritingThem()
    {
        var (vm, service) = Settings();
        await vm.InitializeAsync();
        var original = vm.ApiModel;
        vm.ApiModel = "draft-model";
        vm.AnkiDeckName = "draft-deck";
        vm.AddAiProfileCommand.Execute(null);
        Assert.True(vm.HasUnsavedChanges);
        await vm.DiscardChangesCommand.ExecuteAsync(null);
        Assert.Equal(original, vm.ApiModel);
        Assert.Equal(service.Settings.Anki.DeckName, vm.AnkiDeckName);
        Assert.Single(vm.AiProfiles);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal(0, service.Writes);
    }

    [Fact]
    public async Task FailedSettingsSaveDoesNotChangeActiveConfiguration()
    {
        var (vm, service) = Settings();
        await vm.InitializeAsync();
        vm.ApiModel = "draft-model";
        service.Fail = true;
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Equal("gpt-4o-mini", service.Settings.ActiveTranslation.Model);
        Assert.Equal("draft-model", vm.ApiModel);
        Assert.False(vm.IsSaving);
        Assert.Contains("未完整保存", vm.StatusMessage);
    }

    [Fact]
    public async Task InvalidSettingsAreRejectedBeforeSaving()
    {
        var (vm, service) = Settings();
        await vm.InitializeAsync();
        vm.Hotkey = "Alt+";
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Contains("快捷键格式无效", vm.StatusMessage);
        Assert.Equal(0, service.Writes);
    }

    [Fact]
    public async Task EditedAnkiAddressIsTestedWithoutSavingDraft()
    {
        var settings = DispatchProxy.Create<ISettingsService, Proxy>();
        var anki = DispatchProxy.Create<IAnkiClient, Proxy>();
        using var hotkey = new HotkeyManager();
        var vm = new SettingsViewModel(settings, DispatchProxy.Create<ISecretStore, Proxy>(),
            DispatchProxy.Create<IOfflineDictionaryService, Proxy>(), null!, anki, null!, hotkey);
        await vm.InitializeAsync();
        vm.AnkiUrl = "http://localhost:1234";
        await vm.TestAnkiConnectionCommand.ExecuteAsync(null);
        Assert.Equal(vm.AnkiUrl, ((Proxy)anki).TestedUrl);
        Assert.Equal(0, ((Proxy)settings).Writes);
        Assert.Contains("连接成功", vm.StatusMessage);
    }

    [Fact]
    public async Task BidirectionalPreferenceAutoSavesWhileSelectionModeRequiresExplicitSave()
    {
        var (vm, service) = Settings();
        service.Settings.MouseSelection.TriggerMode = " AUTO-ALL ";
        await vm.InitializeAsync();

        Assert.True(vm.AutoBidirectionalTranslation);
        Assert.Equal(MouseSelectionSettings.AutoAll, vm.MouseSelectionTriggerMode);
        Assert.False(vm.HasUnsavedChanges);

        vm.MouseSelectionTriggerMode = MouseSelectionSettings.AutoEnglish;
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal(0, service.Writes);

        vm.AutoBidirectionalTranslation = false;
        await vm.PreferenceSaveTask;
        Assert.False(service.Settings.AutoBidirectionalTranslation);
        Assert.Equal(MouseSelectionSettings.AutoAll,
            MouseSelectionSettings.NormalizeTriggerMode(service.Settings.MouseSelection.TriggerMode));
        Assert.True(vm.HasUnsavedChanges);

        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Equal(MouseSelectionSettings.AutoEnglish, service.Settings.MouseSelection.TriggerMode);
        Assert.False(vm.HasUnsavedChanges);

        await vm.DiscardChangesCommand.ExecuteAsync(null);
        Assert.False(vm.AutoBidirectionalTranslation);
        Assert.Equal(MouseSelectionSettings.AutoEnglish, vm.MouseSelectionTriggerMode);
    }

    [Fact]
    public async Task OrdinaryPreferencesSaveWithoutCommittingConnectionDrafts()
    {
        var (vm, service) = Settings();
        await vm.InitializeAsync();
        vm.ApiModel = "unfinished-model";
        vm.AnkiDeckName = "unfinished-deck";
        vm.MachineTranslationProvider = "google";
        vm.ClosePopupAfterSave = !vm.ClosePopupAfterSave;
        await vm.PreferenceSaveTask;
        Assert.Equal("google", service.Settings.Translation.MachineTranslationProvider);
        Assert.Equal(vm.ClosePopupAfterSave, service.Settings.Ui.ClosePopupAfterSave);
        Assert.NotEqual(vm.ApiModel, service.Settings.ActiveTranslation.Model);
        Assert.NotEqual(vm.AnkiDeckName, service.Settings.Anki.DeckName);
        Assert.True(vm.HasUnsavedChanges);
        await vm.DiscardChangesCommand.ExecuteAsync(null);
        Assert.Equal("google", vm.MachineTranslationProvider);
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task FailedPreferenceSaveRemainsDirtyUntilExplicitRetry()
    {
        var (vm, service) = Settings();
        await vm.InitializeAsync();
        service.Fail = true;
        vm.MachineTranslationProvider = "google";
        await vm.PreferenceSaveTask;
        Assert.True(vm.HasUnsavedChanges);
        Assert.Contains("未保存", vm.DraftStatusText);
        Assert.Equal("microsoft", service.Settings.Translation.MachineTranslationProvider);
        // An unrelated connection edit must not hide the failed preference write.
        var original = vm.AnkiDeckName;
        vm.AnkiDeckName = "draft";
        vm.AnkiDeckName = original;
        Assert.True(vm.HasUnsavedChanges);
        service.Fail = false;
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Equal("google", service.Settings.Translation.MachineTranslationProvider);
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task FailedPreferencesCanBeDiscarded()
    {
        var (vm, service) = Settings();
        await vm.InitializeAsync();
        service.Fail = true;
        vm.ExplainLanguage = "English";
        await vm.PreferenceSaveTask;
        await vm.DiscardChangesCommand.ExecuteAsync(null);
        Assert.Equal(service.Settings.ExplainLanguage, vm.ExplainLanguage);
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task AiProfileSwitchDoesNotChangeQuickTranslationProvider()
    {
        var (vm, service) = Settings();
        service.Settings.TranslationProfiles = [new TranslationProfile { Id = "one", MachineTranslationProvider = "microsoft" }, new TranslationProfile { Id = "two", MachineTranslationProvider = "microsoft" }];
        service.Settings.ActiveTranslationProfileId = "one";
        service.Settings.Translation.MachineTranslationProvider = "google";
        await vm.InitializeAsync();
        vm.ActiveAiProfileId = "two";
        Assert.Equal("google", vm.MachineTranslationProvider);
        Assert.Equal(0, service.Writes);
    }

    [Fact]
    public async Task FailedJobsCanBeRetriedAndRefreshFailurePreservesList()
    {
        var repo = DispatchProxy.Create<IWordRepository, Proxy>();
        var proxy = (Proxy)repo;
        proxy.Jobs.Add(new SyncJob { Id = "synced", Status = SyncStatus.Synced });
        proxy.Jobs.Add(new SyncJob { Id = "failed", Status = SyncStatus.Failed });
        var queue = DispatchProxy.Create<IAnkiSyncQueue, Proxy>();
        var settings = DispatchProxy.Create<ISettingsService, Proxy>();
        ((Proxy)settings).Settings.Anki.Enabled = true;
        var vm = new SyncViewModel(repo, queue, settings);
        await vm.InitializeAsync();
        Assert.Equal(SyncPageState.Attention, vm.PageState);
        Assert.Single(vm.IssueJobs);
        Assert.True(vm.RetryAllCommand.CanExecute(null));
        await vm.RetryAllCommand.ExecuteAsync(null);
        Assert.Equal(1, proxy.Writes);
        Assert.Equal(1, ((Proxy)queue).Triggers);
        proxy.Fail = true;
        await vm.RefreshAsync();
        Assert.Equal(2, vm.SyncJobs.Count);
        Assert.False(vm.IsBusy);
        Assert.Contains("更新失败", vm.StatusMessage);
    }

    [Fact]
    public async Task SyncPageStatePrioritizesSetupIssuesAndPendingWork()
    {
        var repo = DispatchProxy.Create<IWordRepository, Proxy>();
        var jobs = (Proxy)repo;
        var queue = DispatchProxy.Create<IAnkiSyncQueue, Proxy>();
        var settings = DispatchProxy.Create<ISettingsService, Proxy>();
        ((Proxy)settings).Settings.Anki.Enabled = true;
        var vm = new SyncViewModel(repo, queue, settings);

        await vm.RefreshAsync();
        Assert.Equal(SyncPageState.Empty, vm.PageState);
        Assert.False(vm.HasHistory);

        jobs.Jobs.Add(new SyncJob { Status = SyncStatus.Pending });
        await vm.RefreshAsync();
        Assert.Equal(SyncPageState.Waiting, vm.PageState);
        Assert.Equal(1, vm.WaitingCount);

        jobs.Jobs[0].Status = SyncStatus.Synced;
        await vm.RefreshAsync();
        Assert.Equal(SyncPageState.Complete, vm.PageState);
        Assert.Equal(1, vm.SyncedCount);

        jobs.Jobs.Add(new SyncJob { Status = SyncStatus.Failed, LastError = "Anki unavailable" });
        await vm.RefreshAsync();
        Assert.Equal(SyncPageState.Attention, vm.PageState);
        Assert.True(vm.HasActionableIssues);
        Assert.Single(vm.IssueJobs);

        for (var index = 0; index < 24; index++)
            jobs.Jobs.Add(new SyncJob { Status = SyncStatus.Failed });
        await vm.RefreshAsync();
        Assert.Equal(25, vm.IssueCount);
        Assert.Equal(20, vm.IssueJobs.Count);
        Assert.Equal(5, vm.MoreIssuesCount);
        Assert.True(vm.HasMoreIssues);

        ((Proxy)settings).Settings.Anki.Enabled = false;
        await vm.RefreshAsync();
        Assert.Equal(SyncPageState.Disabled, vm.PageState);
        Assert.True(vm.NeedsSetup);
        Assert.False(vm.HasActionableIssues);
        Assert.False(vm.RetryAllCommand.CanExecute(null));
    }

    [Fact]
    public async Task SettingsDraftSurvivesReinitializationAndClearsOnlyAfterSuccessfulSave()
    {
        var (vm, service) = Settings();
        await vm.InitializeAsync();
        Assert.False(vm.AnkiEnabled);
        Assert.False(vm.HasUnsavedChanges);
        var original = vm.ApiModel;
        vm.ApiModel = "draft";
        Assert.True(vm.HasUnsavedChanges);
        vm.ApiModel = original;
        Assert.False(vm.HasUnsavedChanges);
        vm.ApiModel = "draft";
        await vm.InitializeAsync();
        Assert.Equal("draft", vm.ApiModel);
        service.Fail = true;
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.True(vm.HasUnsavedChanges);
        service.Fail = false;
        await vm.SaveSettingsCommand.ExecuteAsync(null);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal("draft", service.Settings.ActiveTranslation.Model);
    }

    [Fact]
    public async Task ThemeModePersistsAndNormalizes()
    {
        var (vm, service) = Settings();
        await vm.InitializeAsync();
        Assert.Equal(ThemeManager.LightMode, vm.ThemeMode);

        vm.ThemeMode = ThemeManager.DarkMode;
        await vm.PreferenceSaveTask;
        Assert.Equal(ThemeManager.DarkMode, service.Settings.Ui.ThemeMode);
        Assert.True(ThemeManager.ResolveIsDark(ThemeManager.DarkMode));
        Assert.False(ThemeManager.ResolveIsDark(ThemeManager.LightMode));
        Assert.Equal(ThemeManager.LightMode, ThemeManager.NormalizeMode("unknown"));

        vm.ThemeMode = ThemeManager.LightMode;
        await vm.PreferenceSaveTask;
    }

    [Fact]
    public async Task PersonalizationPresetsNormalizeAndPersistImmediately()
    {
        var (vm, service) = Settings();
        await vm.InitializeAsync();
        Assert.Equal(UiSettings.ThemePresetTeal, vm.ThemePreset);
        Assert.Equal(MouseSelectionSettings.PillSizeStandard, vm.MouseSelectionPillSize);
        Assert.Equal(MouseSelectionSettings.PillOpacitySolid, vm.MouseSelectionPillOpacityMode);

        vm.SelectThemePresetCommand.Execute(UiSettings.ThemePresetPrism);
        await vm.PreferenceSaveTask;
        Assert.Equal(UiSettings.ThemePresetPrism, service.Settings.Ui.ThemePreset);
        Assert.Equal(UiSettings.ThemePresetPrism, ThemeManager.ActivePreset);
        Assert.False(vm.HasUnsavedChanges);

        Assert.Equal(UiSettings.ThemePresetPrism, UiSettings.NormalizeThemePreset("iris"));
        Assert.Equal(UiSettings.ThemePresetLinen, UiSettings.NormalizeThemePreset("paper"));
        Assert.Equal(UiSettings.ThemePresetLinen, UiSettings.NormalizeThemePreset("claude"));
        Assert.Equal(UiSettings.ThemePresetInk, UiSettings.NormalizeThemePreset("openai"));
        Assert.Equal(UiSettings.ThemePresetInk, UiSettings.NormalizeThemePreset("slate"));

        vm.MouseSelectionPillSize = MouseSelectionSettings.PillSizeCompact;
        vm.MouseSelectionPillOpacityMode = MouseSelectionSettings.PillOpacitySubtle;
        await vm.PreferenceSaveTask;
        Assert.Equal(MouseSelectionSettings.PillSizeCompact, service.Settings.MouseSelection.PillSize);
        Assert.Equal(MouseSelectionSettings.PillOpacitySubtle, service.Settings.MouseSelection.PillOpacityMode);
        Assert.False(vm.HasUnsavedChanges);

        Assert.Equal(UiSettings.ThemePresetTeal, UiSettings.NormalizeThemePreset("unknown"));
        Assert.Equal(MouseSelectionSettings.PillSizeStandard, MouseSelectionSettings.NormalizePillSize("unknown"));
        Assert.Equal(MouseSelectionSettings.PillOpacitySolid, MouseSelectionSettings.NormalizePillOpacityMode("unknown"));

        vm.SelectThemePresetCommand.Execute(UiSettings.ThemePresetTeal);
        await vm.PreferenceSaveTask;
    }

    [Fact]
    public void MultiSelectFlagTracksMultipleSelectedWords()
    {
        var repo = DispatchProxy.Create<IWordRepository, Proxy>();
        var vm = new LibraryViewModel(repo, new WordCollectionEvents());
        Assert.False(vm.HasMultipleSelectedWords);

        vm.SetSelectedWords([new Word { Id = "w1", DisplayWord = "one" }]);
        Assert.False(vm.HasMultipleSelectedWords);

        vm.SetSelectedWords([new Word { Id = "w1", DisplayWord = "one" }, new Word { Id = "w2", DisplayWord = "two" }]);
        Assert.True(vm.HasMultipleSelectedWords);
    }

    [Fact]
    public async Task DictionarySourcePriorityAndOnlineFallbackPersistImmediately()
    {
        var (vm, service) = Settings();
        await vm.InitializeAsync();
        Assert.Equal(DictionarySettings.SourcePriorityOnlineFirst, vm.DictSourcePriority);
        Assert.False(vm.IsOfflinePrioritySelected);
        Assert.True(vm.DictOnlineFallbackEnabled);

        vm.DictSourcePriority = DictionarySettings.SourcePriorityOfflineFirst;
        await vm.PreferenceSaveTask;
        Assert.True(vm.IsOfflinePrioritySelected);
        Assert.Equal(DictionarySettings.SourcePriorityOfflineFirst, service.Settings.Dictionary.SourcePriority);

        vm.DictOnlineFallbackEnabled = false;
        await vm.PreferenceSaveTask;
        Assert.False(service.Settings.Dictionary.OnlineFallbackEnabled);
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task ReplayOnboardingCommand_InvokesEventOnlyWhenNoUnsavedChanges()
    {
        var (vm, _) = Settings();
        await vm.InitializeAsync();

        var triggered = 0;
        vm.ReplayOnboardingRequested += () => triggered++;

        vm.ReplayOnboardingCommand.Execute(null);
        Assert.Equal(1, triggered);

        vm.ApiModel = "gpt-4.1-mini";
        Assert.True(vm.HasUnsavedChanges);
        vm.ReplayOnboardingCommand.Execute(null);
        Assert.Equal(1, triggered);
        Assert.Contains("未保存", vm.StatusMessage);
    }

    [Fact]
    public async Task AutoCheckUpdatesPreferencePersistsImmediatelyWithoutDirtyDraft()
    {
        var (vm, service) = Settings();
        await vm.InitializeAsync();
        Assert.True(vm.AutoCheckUpdates);

        vm.AutoCheckUpdates = false;
        await vm.PreferenceSaveTask;
        Assert.False(service.Settings.Update.AutoCheckOnStartup);
        Assert.False(vm.HasUnsavedChanges);

        vm.AutoCheckUpdates = true;
        await vm.PreferenceSaveTask;
        Assert.True(service.Settings.Update.AutoCheckOnStartup);
        Assert.False(vm.HasUnsavedChanges);
    }
}
