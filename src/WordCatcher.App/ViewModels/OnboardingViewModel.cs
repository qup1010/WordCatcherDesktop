using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WordCatcher.App.Services;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;

namespace WordCatcher.App.ViewModels;

public sealed partial class OnboardingViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly IOfflineDictionaryService _offlineDict;
    private readonly IDictionaryInstaller _dictInstaller;
    private readonly StartupService? _startupService;
    private CancellationTokenSource? _dictionaryInstallCancellation;
    private bool _hasFinalized;

    public event Action<bool>? CloseRequested;

    public bool IsReplay { get; }

    public string WindowTitleText => IsStep1
        ? "选中文字，随手查词"
        : "选择词典";
    public string WindowSubtitleText => IsStep1
        ? "点击「存入生词库」收藏单词。极简模式下，鼠标移到译文上即可收藏。"
        : "默认使用在线词典。需要断网查词时，可下载本地词库。";
    public string SkipButtonText => IsReplay ? "取消" : "跳过";
    public string CompleteButtonText => IsReplay ? "保存并完成" : "开始使用";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep1))]
    [NotifyPropertyChangedFor(nameof(IsStep2))]
    [NotifyPropertyChangedFor(nameof(StepIndicatorText))]
    [NotifyPropertyChangedFor(nameof(WindowTitleText))]
    [NotifyPropertyChangedFor(nameof(WindowSubtitleText))]
    private int _currentStep;

    public bool IsStep1 => CurrentStep == 0;
    public bool IsStep2 => CurrentStep == 1;
    public string StepIndicatorText => IsStep1 ? "快速开始" : "词典设置";

    [ObservableProperty] private string _hotkeyText = AppSettings.DefaultHotkey;
    [ObservableProperty] private string _ocrHotkeyText = AppSettings.DefaultOcrHotkey;
    [ObservableProperty] private bool _mouseSelectionEnabled;
    [ObservableProperty] private string _mouseSelectionTriggerMode = MouseSelectionSettings.Pill;
    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _canChangeStartup;
    [ObservableProperty] private string _startupHint = "登录电脑后静默驻留托盘，想查词时随时可用";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOnlineFirstSelected))]
    [NotifyPropertyChangedFor(nameof(IsOfflineFirstSelected))]
    [NotifyPropertyChangedFor(nameof(OfflinePriorityWarningText))]
    private string _dictSourcePriority = DictionarySettings.SourcePriorityOnlineFirst;

    public bool IsOnlineFirstSelected =>
        DictionarySettings.NormalizeSourcePriority(DictSourcePriority) == DictionarySettings.SourcePriorityOnlineFirst;

    public bool IsOfflineFirstSelected =>
        DictionarySettings.NormalizeSourcePriority(DictSourcePriority) == DictionarySettings.SourcePriorityOfflineFirst;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DictDownloadButtonText))]
    [NotifyPropertyChangedFor(nameof(OfflinePriorityWarningText))]
    private bool _dictInstalled;

    public string DictDownloadButtonText => DictInstalled ? "已安装" : "下载词库";

    public string OfflinePriorityWarningText => IsOfflineFirstSelected && !DictInstalled
        ? "已选「本地词库优先」，建议下载下方离线词库；未下载前会自动使用在线词典。"
        : string.Empty;

    [ObservableProperty] private string _dictStatusText = "未下载";
    [ObservableProperty] private bool _isDictInstalling;
    [ObservableProperty] private double _dictProgressValue;
    [ObservableProperty] private bool _isDictProgressIndeterminate;
    [ObservableProperty] private string _dictProgressText = string.Empty;
    [ObservableProperty] private string _dictFeedback = string.Empty;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private string _statusMessage = string.Empty;

    public OnboardingViewModel(
        ISettingsService settingsService,
        IOfflineDictionaryService offlineDict,
        IDictionaryInstaller dictInstaller,
        StartupService? startupService = null,
        bool isReplay = false,
        bool isFreshInstall = false)
    {
        _settingsService = settingsService;
        _offlineDict = offlineDict;
        _dictInstaller = dictInstaller;
        _startupService = startupService;
        IsReplay = isReplay;

        LoadCurrentState();
        // Suggest click-to-lookup only in a new profile. Skip never writes this draft.
        if (isFreshInstall && !IsReplay && !settingsService.Current.Ui.HasCompletedOnboarding && !MouseSelectionEnabled)
        {
            MouseSelectionEnabled = true;
            MouseSelectionTriggerMode = MouseSelectionSettings.Pill;
        }
    }

    private void LoadCurrentState()
    {
        var current = _settingsService.Current;
        HotkeyText = current.HotkeyEnabled
            ? (string.IsNullOrWhiteSpace(current.Hotkey) ? AppSettings.DefaultHotkey : current.Hotkey)
            : "已关闭";
        OcrHotkeyText = current.OcrHotkeyEnabled
            ? (string.IsNullOrWhiteSpace(current.OcrHotkey) ? AppSettings.DefaultOcrHotkey : current.OcrHotkey)
            : "已关闭";

        var mouse = current.MouseSelection ?? new MouseSelectionSettings();
        MouseSelectionEnabled = mouse.Enabled;
        MouseSelectionTriggerMode = MouseSelectionSettings.NormalizeTriggerMode(mouse.TriggerMode);

        var dict = current.Dictionary ?? new DictionarySettings();
        DictSourcePriority = DictionarySettings.NormalizeSourcePriority(dict.SourcePriority);

        RefreshStartupState();
        RefreshDictStatus();
    }

    private void RefreshStartupState()
    {
        if (_startupService == null)
        {
            CanChangeStartup = false;
            StartWithWindows = false;
            StartupHint = "可稍后在「设置 → 常规」中配置开机自启。";
            return;
        }

        try
        {
            StartWithWindows = _startupService.IsEnabled;
            CanChangeStartup = true;
            StartupHint = "登录电脑后静默驻留托盘，想查词时随时可用";
        }
        catch (Exception ex)
        {
            CanChangeStartup = false;
            StartWithWindows = false;
            StartupHint = $"无法读取系统自启动状态：{ex.Message}";
        }
    }

    public void RefreshDictStatus()
    {
        DictInstalled = _offlineDict.IsInstalled;
        if (DictInstalled)
        {
            var meta = _offlineDict.Metadata;
            DictStatusText = meta != null
                ? $"已安装 · {meta.EntryCount:N0} 词条"
                : "已安装";
        }
        else
        {
            DictStatusText = "未下载";
        }
    }

    [RelayCommand]
    private void NextStep()
    {
        if (CurrentStep < 1)
        {
            StatusMessage = string.Empty;
            CurrentStep++;
        }
    }

    [RelayCommand]
    private void PreviousStep()
    {
        if (CurrentStep > 0 && !IsDictInstalling)
        {
            StatusMessage = string.Empty;
            CurrentStep--;
        }
    }

    [RelayCommand]
    private void SelectOnlineFirst()
    {
        DictSourcePriority = DictionarySettings.SourcePriorityOnlineFirst;
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void SelectOfflineFirst()
    {
        DictSourcePriority = DictionarySettings.SourcePriorityOfflineFirst;
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private async Task InstallOfflineDictionaryAsync()
    {
        if (IsDictInstalling) return;

        var rawUrl = _settingsService.Current.Dictionary?.DownloadUrl;
        if (string.IsNullOrWhiteSpace(rawUrl))
            rawUrl = new DictionarySettings().DownloadUrl;

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            DictFeedback = "词典下载地址无效，请在「设置 → 词典与翻译」检查配置。";
            return;
        }

        IsDictInstalling = true;
        using var cts = new CancellationTokenSource();
        _dictionaryInstallCancellation = cts;
        IsDictProgressIndeterminate = true;
        DictFeedback = string.Empty;
        DictProgressText = "正在连接词库下载源…";
        DictProgressValue = 0;

        var progress = new Progress<DictionaryInstallProgress>(p =>
        {
            if (!ReferenceEquals(_dictionaryInstallCancellation, cts)) return;
            DictProgressText = p.Message;
            IsDictProgressIndeterminate = !p.TotalBytes.HasValue || p.TotalBytes.Value <= 0;
            if (p.TotalBytes.HasValue && p.TotalBytes.Value > 0)
            {
                DictProgressValue = (double)p.BytesRead / p.TotalBytes.Value * 100.0;
            }
        });

        try
        {
            await _dictInstaller.InstallFromUrlAsync(uri, progress, cts.Token).ConfigureAwait(true);
            RefreshDictStatus();
            DictFeedback = "本地离线词库已安装就绪：无网时也能秒查，在线词典会自动作为补充。";
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            DictFeedback = "已取消下载，你随时可在「设置 → 词典与翻译」重新安装。";
        }
        catch (Exception ex)
        {
            DictFeedback = $"本地词库下载失败：{ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_dictionaryInstallCancellation, cts))
                _dictionaryInstallCancellation = null;
            IsDictInstalling = false;
        }
    }

    [RelayCommand]
    private void CancelDictionaryInstall()
    {
        _dictionaryInstallCancellation?.Cancel();
        DictProgressText = "正在取消…";
    }

    [RelayCommand]
    private async Task CompleteAsync()
    {
        if (IsSaving) return;
        if (IsDictInstalling)
        {
            StatusMessage = "本地离线词库正在下载中，请等待完成或先点击「取消下载」。";
            return;
        }

        IsSaving = true;
        StatusMessage = string.Empty;
        try
        {
            var mouseEnabled = MouseSelectionEnabled;
            var triggerMode = MouseSelectionSettings.NormalizeTriggerMode(MouseSelectionTriggerMode);
            var sourcePriority = DictionarySettings.NormalizeSourcePriority(DictSourcePriority);

            await _settingsService.UpdateSettingsAsync(s =>
            {
                s.MouseSelection ??= new MouseSelectionSettings();
                s.MouseSelection.Enabled = mouseEnabled;
                s.MouseSelection.TriggerMode = triggerMode;

                s.Dictionary ??= new DictionarySettings();
                s.Dictionary.SourcePriority = sourcePriority;

                s.Ui ??= new UiSettings();
                s.Ui.HasCompletedOnboarding = true;
            }).ConfigureAwait(true);

            if (CanChangeStartup && _startupService != null)
            {
                try
                {
                    if (_startupService.IsEnabled != StartWithWindows)
                        _startupService.SetEnabled(StartWithWindows);
                }
                catch
                {
                    // Do not block completing onboarding if registry access fails.
                }
            }

            _hasFinalized = true;
            CloseRequested?.Invoke(true);
        }
        catch (Exception ex)
        {
            StatusMessage = $"保存配置失败：{ex.Message}";
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private async Task SkipAsync()
    {
        if (IsSaving) return;
        _dictionaryInstallCancellation?.Cancel();

        if (!IsReplay)
        {
            try
            {
                await _settingsService.UpdateSettingsAsync(s =>
                {
                    s.Ui ??= new UiSettings();
                    s.Ui.HasCompletedOnboarding = true;
                }).ConfigureAwait(true);
            }
            catch
            {
                // Best effort when skipping onboarding.
            }
        }

        _hasFinalized = true;
        CloseRequested?.Invoke(false);
    }

    public void HandleWindowClosing()
    {
        _dictionaryInstallCancellation?.Cancel();
        if (_hasFinalized || IsReplay)
            return;

        _hasFinalized = true;
        _ = _settingsService.UpdateSettingsAsync(s =>
        {
            s.Ui ??= new UiSettings();
            s.Ui.HasCompletedOnboarding = true;
        });
    }
}
