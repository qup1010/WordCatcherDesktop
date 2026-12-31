using System;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Text.Json;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using WordCatcher.App.Services;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;
using WordCatcher.Infrastructure.Sync;
using WordCatcher.Infrastructure.Translation;

namespace WordCatcher.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _settingsService;
    private readonly ISecretStore _secretStore;
    private readonly IOfflineDictionaryService _offlineDict;
    private readonly IDictionaryInstaller _dictInstaller;
    private readonly IAnkiClient _ankiClient;
    private readonly OpenAiTranslationService _translationService;
    private readonly HotkeyManager _hotkeyManager;
    private readonly UpdateCheckService? _updateCheckService;
    private readonly IAppUpdater? _appUpdater;
    private readonly StartupService _startupService;
    private readonly Func<string, bool> _registerLookupHotkey;
    private readonly Func<string, bool> _registerOcrHotkey;

    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _canChangeStartup = true;
    [ObservableProperty] private bool _startupPathNeedsRepair;
    [ObservableProperty] private string _startupStatus = "修改后立即生效，启动后驻留系统托盘。";
    private bool _refreshingStartup;

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_initializing || _refreshingStartup) return;
        try
        {
            _startupService.SetEnabled(value);
            RefreshStartupState();
        }
        catch (Exception ex)
        {
            SetStartupSwitch(!value);
            StartupStatus = $"自启动设置失败：{ex.Message}";
        }
    }

    private void SetStartupSwitch(bool value)
    {
        _refreshingStartup = true;
        try { StartWithWindows = value; }
        finally { _refreshingStartup = false; }
    }

    [RelayCommand]
    private void RepairStartupPath()
    {
        try
        {
            _startupService.SetEnabled(true);
            RefreshStartupState();
            StartupStatus = "已更新为当前程序路径，下次登录 Windows 时自动驻留系统托盘。";
        }
        catch (Exception ex) { StartupStatus = $"修复启动路径失败：{ex.Message}"; }
    }

    [RelayCommand]
    private void OpenWindowsStartupSettings()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:startupapps")
            {
                UseShellExecute = true
            });
        }
        catch (Exception) { StartupStatus = "无法打开系统设置，请手动打开 Windows 设置 → 应用 → 启动。"; }
    }

    public void RefreshStartupState()
    {
        try
        {
            // Refresh system state even when the editor contains unsaved changes.
            SetStartupSwitch(_startupService.IsEnabled);
            StartupPathNeedsRepair = _startupService.NeedsPathRepair;
            CanChangeStartup = true;
            StartupStatus = StartupPathNeedsRepair
                ? "启动项使用旧路径或旧启动方式，点击「修复启动路径」更新。"
                : StartWithWindows
                    ? "已登记自启动。若在 Windows 中禁用，请到「系统启动设置」重新开启。"
                    : "未开启自启动。切换后立即生效，启动后驻留系统托盘。";
        }
        catch (Exception ex)
        {
            CanChangeStartup = false;
            StartupPathNeedsRepair = false;
            StartupStatus = $"无法读取自启动设置：{ex.Message}";
        }
    }
    public event Action? UpdateInstallRequested;
    public event Action? ReplayOnboardingRequested;
    private readonly IWebDavSyncService? _webDavSyncService;

    [ObservableProperty]
    private string _hotkey = AppSettings.DefaultHotkey;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AppliedHotkeyDisplay))]
    private bool _hotkeyEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AppliedOcrHotkeyDisplay), nameof(IsOcrHotkeyUnavailable))]
    private bool _ocrHotkeyEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AppliedOcrHotkeyDisplay), nameof(IsOcrHotkeyUnavailable))]
    private bool _isOcrHotkeyRegistered;

    private bool _suppressHotkeyToggleHandler;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DictionaryDownloadText))]
    private bool _dictInstalled;
    public string DictionaryDownloadText => DictInstalled ? "重新下载词典" : "下载词典";
    [ObservableProperty] private string _dictionaryCountText = string.Empty;

    [ObservableProperty]
    private string _dictStatusText = "未安装";

    [ObservableProperty]
    private string _dictDetailsText = string.Empty;

    [ObservableProperty]
    private string _dictDownloadUrl = "https://github.com/ahpxex/open-dictionary/releases/latest/download/distribution.sqlite.gz";

    [ObservableProperty]
    private bool _isDictInstalling;

    [ObservableProperty]
    private string _dictProgressText = string.Empty;

    [ObservableProperty]
    private double _dictProgressValue;

    [ObservableProperty]
    private string _apiBaseUrl = "https://api.openai.com/v1";

    [ObservableProperty]
    private string _apiModel = "gpt-4o-mini";

    [ObservableProperty]
    private int _apiTimeoutSeconds = 30;

    [ObservableProperty]
    private ObservableCollection<TranslationProfile> _aiProfiles = new();

    [ObservableProperty]
    private string _activeAiProfileId = "default";

    [ObservableProperty]
    private string _aiProfileName = "默认";

    [ObservableProperty]
    private string _machineTranslationProvider = "microsoft";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOfflinePrioritySelected))]
    [NotifyPropertyChangedFor(nameof(DictOnlineFallbackDescription))]
    private string _dictSourcePriority = DictionarySettings.SourcePriorityOnlineFirst;

    public bool IsOfflinePrioritySelected =>
        DictionarySettings.NormalizeSourcePriority(DictSourcePriority) == DictionarySettings.SourcePriorityOfflineFirst;

    public string DictOnlineFallbackDescription => IsOfflinePrioritySelected
        ? "离线优先模式下，当词库未安装、离线未收录或查询 2~5 词英文短语时自动请求有道词典，失败再回落到在线快译"
        : "当前已优先使用有道在线词典；切换为「离线词典优先」后，此开关决定离线未命中与短语是否自动回退有道";

    [ObservableProperty]
    private bool _dictOnlineFallbackEnabled = true;

    [ObservableProperty]
    private bool _dictOnlineSuggestionsEnabled;

    [ObservableProperty] private bool _academicHintsEnabled;
    [ObservableProperty] private bool _phraseHintsEnabled = true;

    // An edit turns consent off immediately; turning it on still requires a persisted opt-in.
    internal bool AllowsOnlineSuggestions => _savedEditorState == null || DictOnlineSuggestionsEnabled;

    [ObservableProperty]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    private string _explainLanguage = "简体中文";

    [ObservableProperty]
    private bool _autoBidirectionalTranslation = true;

    [ObservableProperty]
    private bool _ankiEnabled;

    [ObservableProperty]
    private string _ankiUrl = "http://127.0.0.1:8765";

    [ObservableProperty]
    private string _ankiDeckName = "Word Catcher";

    [ObservableProperty]
    private string _ankiNoteTypeName = "Word Catcher";

    [ObservableProperty]
    private bool _ankiClozeContext = true;

    [ObservableProperty]
    private string _ankiTtsLang = "en_US";

    [ObservableProperty]
    private bool _webDavEnabled;

    [ObservableProperty]
    private string _webDavUrl = string.Empty;

    [ObservableProperty]
    private string _webDavUsername = string.Empty;

    [ObservableProperty]
    private string _webDavPassword = string.Empty;

    [ObservableProperty]
    private string _webDavRemotePath = WebDavSyncService.DefaultRemotePath;

    [ObservableProperty]
    private bool _webDavAutoSync = true;

    [ObservableProperty]
    private bool _closePopupAfterSave = true;

    [ObservableProperty]
    private string _themeMode = ThemeManager.LightMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTealPresetSelected))]
    [NotifyPropertyChangedFor(nameof(IsPrismPresetSelected))]
    [NotifyPropertyChangedFor(nameof(IsLinenPresetSelected))]
    [NotifyPropertyChangedFor(nameof(IsInkPresetSelected))]
    private string _themePreset = UiSettings.ThemePresetTeal;

    public bool IsTealPresetSelected => UiSettings.NormalizeThemePreset(ThemePreset) == UiSettings.ThemePresetTeal;
    public bool IsPrismPresetSelected => UiSettings.NormalizeThemePreset(ThemePreset) == UiSettings.ThemePresetPrism;
    public bool IsLinenPresetSelected => UiSettings.NormalizeThemePreset(ThemePreset) == UiSettings.ThemePresetLinen;
    public bool IsInkPresetSelected => UiSettings.NormalizeThemePreset(ThemePreset) == UiSettings.ThemePresetInk;

    [RelayCommand]
    private void SelectThemePreset(string? preset)
    {
        if (!string.IsNullOrWhiteSpace(preset))
            ThemePreset = UiSettings.NormalizeThemePreset(preset);
    }

    [ObservableProperty]
    private string _popupDefaultMode = UiSettings.PopupModeMini;

    [ObservableProperty]
    private bool _mouseSelectionEnabled;

    [ObservableProperty]
    private string _mouseSelectionTriggerMode = MouseSelectionSettings.Pill;

    [ObservableProperty]
    private bool _mouseSelectionHoverToShowMini;

    [ObservableProperty]
    private string _mouseSelectionBlacklistText = string.Empty;

    [ObservableProperty]
    private string _mouseSelectionSmartText = string.Empty;

    [ObservableProperty]
    private string _mouseSelectionPillText = string.Empty;

    [ObservableProperty]
    private string _mouseSelectionPillSize = MouseSelectionSettings.PillSizeStandard;

    [ObservableProperty]
    private string _mouseSelectionPillOpacityMode = MouseSelectionSettings.PillOpacitySolid;

    [ObservableProperty]
    private string _speechAccent = SpeechSettings.AccentUs;

    [ObservableProperty]
    private bool _speechUseOnlineVoice;

    [ObservableProperty]
    private bool _autoCheckUpdates = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DraftStatusText))]
    private bool _hasUnsavedChanges;
    public string DraftStatusText => HasUnsavedChanges ? "有未保存的修改" : "设置已保存";
    private string? _savedEditorState;
    private bool _initializing;
    private static readonly HashSet<string> EditableProperties = new()
    {
        nameof(Hotkey), nameof(OcrHotkey), nameof(ExplainLanguage), nameof(AutoBidirectionalTranslation), nameof(DictDownloadUrl),
        nameof(DictSourcePriority), nameof(DictOnlineFallbackEnabled), nameof(DictOnlineSuggestionsEnabled), nameof(AcademicHintsEnabled), nameof(PhraseHintsEnabled), nameof(ApiBaseUrl),
        nameof(ApiModel), nameof(ApiTimeoutSeconds), nameof(ActiveAiProfileId), nameof(AiProfileName),
        nameof(MachineTranslationProvider), nameof(ApiKey), nameof(AnkiEnabled), nameof(AnkiUrl),
        nameof(AnkiDeckName), nameof(AnkiNoteTypeName), nameof(AnkiClozeContext), nameof(AnkiTtsLang),
        nameof(WebDavEnabled), nameof(WebDavUrl), nameof(WebDavUsername), nameof(WebDavPassword),
        nameof(WebDavRemotePath), nameof(WebDavAutoSync),
        nameof(ClosePopupAfterSave), nameof(ThemeMode), nameof(ThemePreset), nameof(PopupDefaultMode),
        nameof(MouseSelectionEnabled), nameof(MouseSelectionTriggerMode),
        nameof(MouseSelectionHoverToShowMini), nameof(MouseSelectionBlacklistText),
        nameof(MouseSelectionSmartText), nameof(MouseSelectionPillText),
        nameof(MouseSelectionPillSize), nameof(MouseSelectionPillOpacityMode),
        nameof(SpeechAccent), nameof(SpeechUseOnlineVoice),
        nameof(AutoCheckUpdates)
    };

    private string EditorState() => JsonSerializer.Serialize(new
    {
        Hotkey, OcrHotkey, DictDownloadUrl, ApiBaseUrl, ApiModel, ApiTimeoutSeconds,
        ActiveAiProfileId, AiProfileName, ApiKey, AnkiEnabled,
        AnkiUrl, AnkiDeckName, AnkiNoteTypeName, AnkiClozeContext, AnkiTtsLang,
        WebDavEnabled, WebDavUrl, WebDavUsername, WebDavPassword, WebDavRemotePath, WebDavAutoSync,
        MouseSelectionEnabled, MouseSelectionTriggerMode,
        MouseSelectionHoverToShowMini, MouseSelectionBlacklistText,
        MouseSelectionSmartText, MouseSelectionPillText,
        Profiles = AiProfiles, Keys = _profileApiKeys
    });

    public Task PreferenceSaveTask { get; private set; } = Task.CompletedTask;
    private void RefreshUnsavedChanges()
    {
        var current = _settingsService.Current;
        var speech = current.Speech ?? new SpeechSettings();
        var mouse = current.MouseSelection ?? new MouseSelectionSettings();
        HasUnsavedChanges = EditorState() != _savedEditorState
            || HotkeyEnabled != current.HotkeyEnabled
            || OcrHotkeyEnabled != current.OcrHotkeyEnabled
            || ExplainLanguage.Trim() != current.ExplainLanguage
            || AutoBidirectionalTranslation != current.AutoBidirectionalTranslation
            || MachineTranslationProvider != current.Translation.MachineTranslationProvider
            || DictionarySettings.NormalizeSourcePriority(DictSourcePriority) != DictionarySettings.NormalizeSourcePriority(current.Dictionary.SourcePriority)
            || DictOnlineFallbackEnabled != current.Dictionary.OnlineFallbackEnabled
            || AcademicHintsEnabled != current.Dictionary.AcademicHintsEnabled
            || PhraseHintsEnabled != current.Dictionary.PhraseHintsEnabled
            || DictOnlineSuggestionsEnabled != current.Dictionary.OnlineSuggestionsEnabled
            || ClosePopupAfterSave != current.Ui.ClosePopupAfterSave
            || ThemeMode != ThemeManager.NormalizeMode(current.Ui.ThemeMode)
            || UiSettings.NormalizeThemePreset(ThemePreset) != UiSettings.NormalizeThemePreset(current.Ui.ThemePreset)
            || UiSettings.NormalizePopupMode(PopupDefaultMode) != UiSettings.NormalizePopupMode(current.Ui.PopupDefaultMode)
            || MouseSelectionSettings.NormalizePillSize(MouseSelectionPillSize) != MouseSelectionSettings.NormalizePillSize(mouse.PillSize)
            || MouseSelectionSettings.NormalizePillOpacityMode(MouseSelectionPillOpacityMode) != MouseSelectionSettings.NormalizePillOpacityMode(mouse.PillOpacityMode)
            || SpeechSettings.NormalizeAccent(SpeechAccent) != SpeechSettings.NormalizeAccent(speech.Accent)
            || SpeechUseOnlineVoice != speech.UseOnlineVoice
            || AutoCheckUpdates != (current.Update ?? new UpdateSettings()).AutoCheckOnStartup;
    }

    private void SavePreferences()
    {
        var language = ExplainLanguage.Trim();
        if (string.IsNullOrWhiteSpace(language)) { StatusMessage = "请填写目标语言。"; return; }
        var hotkeyEnabled = HotkeyEnabled;
        var ocrHotkeyEnabled = OcrHotkeyEnabled;
        var autoBidirectionalTranslation = AutoBidirectionalTranslation;
        var provider = MachineTranslationProvider;
        var dictSourcePriority = DictionarySettings.NormalizeSourcePriority(DictSourcePriority);
        var dictOnlineFallbackEnabled = DictOnlineFallbackEnabled;
        var dictOnlineSuggestionsEnabled = DictOnlineSuggestionsEnabled;
        var academicHints = AcademicHintsEnabled;
        var phraseHints = PhraseHintsEnabled;
        var closeAfterSave = ClosePopupAfterSave;
        var themeMode = ThemeManager.NormalizeMode(ThemeMode);
        var themePreset = UiSettings.NormalizeThemePreset(ThemePreset);
        var popupDefaultMode = UiSettings.NormalizePopupMode(PopupDefaultMode);
        var pillSize = MouseSelectionSettings.NormalizePillSize(MouseSelectionPillSize);
        var pillOpacityMode = MouseSelectionSettings.NormalizePillOpacityMode(MouseSelectionPillOpacityMode);
        var speechAccent = SpeechSettings.NormalizeAccent(SpeechAccent);
        var speechUseOnlineVoice = SpeechUseOnlineVoice;
        var autoCheckUpdates = AutoCheckUpdates;
        var previous = PreferenceSaveTask;
        PreferenceSaveTask = PersistAsync();
        async Task PersistAsync()
        {
            await previous.ConfigureAwait(true);
            try
            {
                await _settingsService.UpdateSettingsAsync(current =>
                {
                    current.HotkeyEnabled = hotkeyEnabled;
                    current.OcrHotkeyEnabled = ocrHotkeyEnabled;
                    current.ExplainLanguage = language;
                    current.AutoBidirectionalTranslation = autoBidirectionalTranslation;
                    current.Translation.MachineTranslationProvider = provider;
                    current.Dictionary ??= new DictionarySettings();
                    current.Dictionary.SourcePriority = dictSourcePriority;
                    current.Dictionary.OnlineFallbackEnabled = dictOnlineFallbackEnabled;
                    current.Dictionary.OnlineSuggestionsEnabled = dictOnlineSuggestionsEnabled;
                    current.Dictionary.AcademicHintsEnabled = academicHints;
                    current.Dictionary.PhraseHintsEnabled = phraseHints;
                    current.Ui.ClosePopupAfterSave = closeAfterSave;
                    current.Ui.ThemeMode = themeMode;
                    current.Ui.ThemePreset = themePreset;
                    current.Ui.PopupDefaultMode = popupDefaultMode;
                    current.MouseSelection ??= new MouseSelectionSettings();
                    current.MouseSelection.PillSize = pillSize;
                    current.MouseSelection.PillOpacityMode = pillOpacityMode;
                    current.Speech ??= new SpeechSettings();
                    current.Speech.Accent = speechAccent;
                    current.Speech.UseOnlineVoice = speechUseOnlineVoice;
                    current.Update ??= new UpdateSettings();
                    current.Update.AutoCheckOnStartup = autoCheckUpdates;
                }).ConfigureAwait(true);
                StatusMessage = string.Empty;
            }
            catch (Exception) { StatusMessage = "自动保存失败，请点击「保存设置」重试。填写的内容已保留。"; }
            finally { RefreshUnsavedChanges(); }
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_initializing && _savedEditorState != null && e.PropertyName != null && EditableProperties.Contains(e.PropertyName))
        {
            if (e.PropertyName is nameof(ThemeMode) or nameof(ThemePreset))
                ThemeManager.ApplyTheme(ThemeMode, ThemePreset);
            RefreshUnsavedChanges();
            if (e.PropertyName is nameof(ExplainLanguage) or nameof(AutoBidirectionalTranslation) or nameof(MachineTranslationProvider)
                or nameof(DictSourcePriority) or nameof(DictOnlineFallbackEnabled) or nameof(DictOnlineSuggestionsEnabled) or nameof(AcademicHintsEnabled) or nameof(PhraseHintsEnabled)
                or nameof(ClosePopupAfterSave) or nameof(ThemeMode) or nameof(ThemePreset) or nameof(PopupDefaultMode)
                or nameof(MouseSelectionPillSize) or nameof(MouseSelectionPillOpacityMode)
                or nameof(SpeechAccent) or nameof(SpeechUseOnlineVoice)
                or nameof(AutoCheckUpdates))
                SavePreferences();
        }
    }

    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private bool _isTestingAi;
    [ObservableProperty] private bool _isTestingAnki;
    [ObservableProperty] private bool _isTestingWebDav;
    [ObservableProperty] private bool _isSyncingWebDav;
    [ObservableProperty] private string _dictFeedback = string.Empty;
    [ObservableProperty] private bool _isDictProgressIndeterminate;
    private CancellationTokenSource? _dictionaryInstallCancellation;

    [RelayCommand]
    private void CancelDictionaryInstall()
    {
        _dictionaryInstallCancellation?.Cancel();
        DictProgressText = "正在取消…";
    }
    [ObservableProperty] private string _statusMessage = string.Empty;

    public static readonly TimeSpan AutoCheckCooldown = TimeSpan.FromHours(24);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBannerTitle))]
    [NotifyPropertyChangedFor(nameof(UpdateBannerMessage))]
    [NotifyPropertyChangedFor(nameof(UpdateBannerActionText))]
    [NotifyPropertyChangedFor(nameof(ShowUpdateBannerProgress))]
    [NotifyPropertyChangedFor(nameof(ShowUpdateBannerSecondaryAction))]
    private bool _isCheckingForUpdates;

    [ObservableProperty] private bool _hasCheckedForUpdates;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBannerTitle))]
    [NotifyPropertyChangedFor(nameof(UpdateBannerMessage))]
    [NotifyPropertyChangedFor(nameof(UpdateBannerActionText))]
    [NotifyPropertyChangedFor(nameof(ShowUpdateBannerProgress))]
    [NotifyPropertyChangedFor(nameof(ShowUpdateBannerSecondaryAction))]
    private bool _isUpdateReady;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBannerMessage))]
    private int _updateProgress;

    [ObservableProperty] private string _updateStatus = "尚未检查更新。";
    [ObservableProperty] private string _latestReleaseUrl = UpdateCheckService.RepositoryUrl + "/releases/latest";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBannerTitle))]
    [NotifyPropertyChangedFor(nameof(UpdateBannerMessage))]
    [NotifyPropertyChangedFor(nameof(UpdateBannerActionText))]
    [NotifyPropertyChangedFor(nameof(ShowUpdateBannerProgress))]
    [NotifyPropertyChangedFor(nameof(ShowUpdateBannerSecondaryAction))]
    private bool _hasAvailableUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBannerTitle))]
    [NotifyPropertyChangedFor(nameof(UpdateBannerMessage))]
    private string _availableUpdateVersion = string.Empty;

    [ObservableProperty] private bool _isUpdateBannerVisible;

    public bool CanInstallInApp => _appUpdater?.IsInstalled == true;
    public bool ShowUpdateBannerProgress => IsCheckingForUpdates && HasAvailableUpdate;
    public bool ShowUpdateBannerSecondaryAction => !IsCheckingForUpdates && !IsUpdateReady && CanInstallInApp;

    public string UpdateBannerTitle
    {
        get
        {
            if (IsUpdateReady)
                return string.IsNullOrWhiteSpace(AvailableUpdateVersion)
                    ? "新版本安装包已就绪"
                    : $"新版本 v{AvailableUpdateVersion} 安装包已就绪";
            if (IsCheckingForUpdates && HasAvailableUpdate)
                return $"正在下载 v{AvailableUpdateVersion} 更新…";
            return $"发现新版本 v{AvailableUpdateVersion}";
        }
    }

    public string UpdateBannerMessage
    {
        get
        {
            if (IsUpdateReady)
                return "点击「安装更新」将关闭当前应用并启动安装向导。";
            if (IsCheckingForUpdates && HasAvailableUpdate)
                return UpdateProgress > 0 ? $"已完成 {UpdateProgress}%，可随时取消。" : "正在连接 GitHub 下载安装包…";
            return CanInstallInApp
                ? "点击「下载更新」可在应用内自动下载安装向导。"
                : "当前为便携版，请前往发布页手动下载更新。";
        }
    }

    public string UpdateBannerActionText
    {
        get
        {
            if (IsUpdateReady) return "安装更新";
            if (IsCheckingForUpdates) return "取消下载";
            return CanInstallInApp ? "下载更新" : "前往下载";
        }
    }

    public string AppVersion => UpdateCheckService.CurrentVersion;
    public string ProjectUrl => UpdateCheckService.RepositoryUrl;

    public string AppliedHotkey => _settingsService.Current.Hotkey;
    public string AppliedHotkeyDisplay => HotkeyEnabled ? AppliedHotkey : "已关闭";
    [ObservableProperty] private string _ocrHotkey = AppSettings.DefaultOcrHotkey;
    public string AppliedOcrHotkey => _settingsService.Current.OcrHotkey;
    public string AppliedOcrHotkeyDisplay => !OcrHotkeyEnabled ? "已关闭" : IsOcrHotkeyRegistered ? AppliedOcrHotkey : "未生效";
    public bool IsOcrHotkeyUnavailable => OcrHotkeyEnabled && !IsOcrHotkeyRegistered;
    [ObservableProperty] private bool _isRecordingHotkey;
    [ObservableProperty] private string _hotkeyHint = "选中文字后，按此组合键查词。";
    private bool _hotkeyWasEnabled;
    [ObservableProperty] private bool _isRecordingOcrHotkey;
    [ObservableProperty] private string _ocrHotkeyHint = "按下快捷键后截取屏幕并识别文字。";
    private bool _ocrHotkeyWasEnabled;

    partial void OnHotkeyEnabledChanged(bool value)
    {
        if (_initializing || _suppressHotkeyToggleHandler) return;
        if (value)
        {
            if (OcrHotkeyEnabled
                && HotkeyManager.TryParseHotkey(AppliedHotkey, out var lookupMod, out var lookupKey)
                && HotkeyManager.TryParseHotkey(AppliedOcrHotkey, out var ocrMod, out var ocrKey)
                && lookupMod == ocrMod && lookupKey == ocrKey)
            {
                RevertHotkeyEnabled(false);
                HotkeyHint = $"该组合键与截屏 OCR 快捷键（{AppliedOcrHotkey}）冲突，请先修改组合键。";
                StatusMessage = "取词快捷键启用失败：与截屏 OCR 快捷键冲突。";
                return;
            }

            if (!_registerLookupHotkey(AppliedHotkey))
            {
                RevertHotkeyEnabled(false);
                HotkeyHint = $"无法启用 {AppliedHotkey}（可能已被其他程序占用），请先更换组合键。";
                StatusMessage = $"无法启用取词快捷键「{AppliedHotkey}」（可能已被占用）。";
                return;
            }

            HotkeyHint = $"已启用：{AppliedHotkey}。";
        }
        else
        {
            CancelHotkeyRecording();
            _hotkeyManager.Unregister();
            HotkeyHint = "已关闭，可在右侧重新开启。";
        }

        RefreshUnsavedChanges();
        SavePreferences();
    }

    partial void OnOcrHotkeyEnabledChanged(bool value)
    {
        if (_initializing || _suppressHotkeyToggleHandler) return;
        if (value)
        {
            if (HotkeyEnabled
                && HotkeyManager.TryParseHotkey(AppliedHotkey, out var lookupMod, out var lookupKey)
                && HotkeyManager.TryParseHotkey(AppliedOcrHotkey, out var ocrMod, out var ocrKey)
                && lookupMod == ocrMod && lookupKey == ocrKey)
            {
                RevertOcrHotkeyEnabled(false);
                OcrHotkeyHint = $"该组合键与取词快捷键（{AppliedHotkey}）冲突，请先修改组合键。";
                StatusMessage = "截屏 OCR 快捷键启用失败：与取词快捷键冲突。";
                return;
            }

            if (!TryRegisterOcrHotkey(AppliedOcrHotkey))
            {
                RevertOcrHotkeyEnabled(false);
                OcrHotkeyHint = $"无法启用 {AppliedOcrHotkey}（可能已被其他程序占用），请先更换组合键。";
                StatusMessage = $"无法启用截屏 OCR 快捷键「{AppliedOcrHotkey}」（可能已被占用）。";
                return;
            }

            OcrHotkeyHint = $"已启用：{AppliedOcrHotkey}。";
        }
        else
        {
            CancelOcrHotkeyRecording();
            UnregisterOcrHotkey();
            OcrHotkeyHint = "已关闭，可在右侧重新开启。";
        }

        RefreshUnsavedChanges();
        SavePreferences();
    }

    internal void RefreshOcrHotkeyRegistration() => IsOcrHotkeyRegistered = _hotkeyManager.IsOcrRegistered;

    private bool TryRegisterOcrHotkey(string shortcut)
    {
        if (!_registerOcrHotkey(shortcut)) return false;
        IsOcrHotkeyRegistered = true;
        return true;
    }

    private void UnregisterOcrHotkey()
    {
        _hotkeyManager.UnregisterOcr();
        IsOcrHotkeyRegistered = false;
    }

    [RelayCommand]
    private void RetryOcrHotkey()
    {
        if (!IsOcrHotkeyUnavailable || IsRecordingOcrHotkey || IsRecordingHotkey || IsSaving) return;
        if (TryRegisterOcrHotkey(AppliedOcrHotkey))
            OcrHotkeyHint = $"已生效：{AppliedOcrHotkey}。";
        else
            OcrHotkeyHint = $"仍无法启用 {AppliedOcrHotkey}，可点「修改」换一个组合键。";
    }

    private void RevertHotkeyEnabled(bool value)
    {
        _suppressHotkeyToggleHandler = true;
        try { HotkeyEnabled = value; }
        finally { _suppressHotkeyToggleHandler = false; }
    }

    private void RevertOcrHotkeyEnabled(bool value)
    {
        _suppressHotkeyToggleHandler = true;
        try { OcrHotkeyEnabled = value; }
        finally { _suppressHotkeyToggleHandler = false; }
    }

    [RelayCommand]
    private void RecordHotkey()
    {
        if (IsSaving || IsRecordingHotkey || !HotkeyEnabled) return;
        CancelOcrHotkeyRecording();
        _hotkeyWasEnabled = _hotkeyManager.IsEnabled;
        _hotkeyManager.SetEnabled(false);
        IsRecordingHotkey = true;
        HotkeyHint = "正在录入… 按组合键；Esc 取消，Tab 离开。";
    }

    [RelayCommand]
    public void CancelHotkeyRecording()
    {
        if (!IsRecordingHotkey) return;
        IsRecordingHotkey = false;
        _hotkeyManager.SetEnabled(_hotkeyWasEnabled);
        HotkeyHint = HotkeyEnabled ? "选中文字后，按此组合键查词。" : "已关闭，可在右侧重新开启。";
    }

    [RelayCommand]
    private void RecordOcrHotkey()
    {
        if (IsSaving || IsRecordingOcrHotkey) return;
        CancelHotkeyRecording();
        _ocrHotkeyWasEnabled = _hotkeyManager.IsEnabled;
        _hotkeyManager.SetEnabled(false);
        IsRecordingOcrHotkey = true;
        OcrHotkeyHint = "正在录入… 按组合键；Esc 取消，Tab 离开。";
    }

    [RelayCommand]
    public void CancelOcrHotkeyRecording()
    {
        if (!IsRecordingOcrHotkey) return;
        IsRecordingOcrHotkey = false;
        _hotkeyManager.SetEnabled(_ocrHotkeyWasEnabled);
        OcrHotkeyHint = OcrHotkeyEnabled ? "按下快捷键后截取屏幕并识别文字。" : "已关闭，可在右侧重新开启。";
    }

    [RelayCommand]
    private void ResetHotkey()
    {
        CancelHotkeyRecording();
        Hotkey = AppSettings.DefaultHotkey;
        HotkeyHint = $"已填入默认 {AppSettings.DefaultHotkey}，点击保存后生效。";
    }

    [RelayCommand]
    private void ResetOcrHotkey()
    {
        CancelOcrHotkeyRecording();
        OcrHotkey = AppSettings.DefaultOcrHotkey;
        OcrHotkeyHint = $"已填入默认 {AppSettings.DefaultOcrHotkey}，点击保存后生效。";
    }

    public void CaptureHotkey(Key key, ModifierKeys modifiers)
    {
        if (!IsRecordingHotkey) return;
        if (key == Key.Escape || key == Key.Tab) { CancelHotkeyRecording(); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (!TryFormatHotkey(key, modifiers, out var text))
        {
            HotkeyHint = "请使用 Ctrl / Alt / Shift / Win + 字母、数字或 F1–F24。";
            return;
        }
        CancelHotkeyRecording();
        Hotkey = text;
        HotkeyHint = $"已录入 {text}，点击保存后生效；如被占用会保留原快捷键。";
    }

    public void CaptureOcrHotkey(Key key, ModifierKeys modifiers)
    {
        if (!IsRecordingOcrHotkey) return;
        if (key == Key.Escape || key == Key.Tab) { CancelOcrHotkeyRecording(); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        if (!TryFormatHotkey(key, modifiers, out var text))
        {
            OcrHotkeyHint = "请使用 Ctrl / Alt / Shift / Win + 字母、数字或 F1–F24。";
            return;
        }
        CancelOcrHotkeyRecording();
        OcrHotkey = text;
        OcrHotkeyHint = OcrHotkeyEnabled
            ? $"已录入 {text}，点击保存后生效；如被占用会保留已保存的组合键。"
            : $"已录入 {text}；请先保存设置，再开启截屏快捷键。";
    }

    public static bool TryFormatHotkey(Key key, ModifierKeys modifiers, out string text)
    {
        text = string.Empty;
        string main;
        if (key >= Key.A && key <= Key.Z) main = key.ToString();
        else if (key >= Key.D0 && key <= Key.D9) main = ((int)key - (int)Key.D0).ToString();
        else if (key >= Key.F1 && key <= Key.F24) main = key.ToString();
        else return false;
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        if (parts.Count == 0) return false;
        parts.Add(main);
        text = string.Join("+", parts);
        return true;
    }

    private bool _profileEditorReady;
    private string _editingProfileId = string.Empty;
    private readonly Dictionary<string, string> _profileApiKeys = new(StringComparer.Ordinal);
    private string _webDavPasswordFallback = string.Empty;

    public SettingsViewModel(
        ISettingsService settingsService,
        ISecretStore secretStore,
        IOfflineDictionaryService offlineDict,
        IDictionaryInstaller dictInstaller,
        IAnkiClient ankiClient,
        OpenAiTranslationService translationService,
        HotkeyManager hotkeyManager,
        UpdateCheckService? updateCheckService = null,
        IWebDavSyncService? webDavSyncService = null,
        IAppUpdater? appUpdater = null,
        StartupService? startupService = null,
        Func<string, bool>? ocrHotkeyRegistrar = null,
        Func<string, bool>? lookupHotkeyRegistrar = null)
    {
        _settingsService = settingsService;
        _secretStore = secretStore;
        _offlineDict = offlineDict;
        _dictInstaller = dictInstaller;
        _ankiClient = ankiClient;
        _translationService = translationService;
        _hotkeyManager = hotkeyManager;
        _updateCheckService = updateCheckService;
        _appUpdater = appUpdater;
        _startupService = startupService ?? new StartupService();
        _autoCheckUpdates = (_settingsService.Current.Update ?? new UpdateSettings()).AutoCheckOnStartup;
        IsUpdateReady = appUpdater?.IsUpdateReady ?? false;
        _webDavSyncService = webDavSyncService;
        _registerLookupHotkey = lookupHotkeyRegistrar ?? (hotkey => hotkeyManager.Register(hotkey));
        _registerOcrHotkey = ocrHotkeyRegistrar ?? (hotkey => hotkeyManager.RegisterOcr(hotkey));
    }

    public async Task InitializeAsync()
    {
        RefreshStartupState();
        if (HasUnsavedChanges) return;
        _initializing = true;
        try
        {
            var s = _settingsService.Current;
            Hotkey = s.Hotkey;
            OcrHotkey = string.IsNullOrWhiteSpace(s.OcrHotkey) ? AppSettings.DefaultOcrHotkey : s.OcrHotkey;
            HotkeyEnabled = s.HotkeyEnabled;
            OcrHotkeyEnabled = s.OcrHotkeyEnabled;
            HotkeyHint = s.HotkeyEnabled ? "选中文字后，按此组合键查词。" : "已关闭，可在右侧重新开启。";
            OcrHotkeyHint = s.OcrHotkeyEnabled ? "按下快捷键后截取屏幕并识别文字。" : "已关闭，可在右侧重新开启。";
            ExplainLanguage = s.ExplainLanguage;
            AutoBidirectionalTranslation = s.AutoBidirectionalTranslation;

            var profiles = EnsureProfiles(s);
            AiProfiles = new ObservableCollection<TranslationProfile>(profiles.Select(CloneProfile));
            var active = AiProfiles.FirstOrDefault(p => p.Id == s.ActiveTranslationProfileId)
                ?? AiProfiles.FirstOrDefault()
                ?? CreateDefaultProfile();
            if (AiProfiles.Count == 0)
                AiProfiles.Add(active);

            _profileApiKeys.Clear();
            foreach (var profile in AiProfiles)
            {
                _profileApiKeys[profile.Id] = await ReadProfileApiKeyAsync(profile.Id).ConfigureAwait(true);
            }

            _profileEditorReady = false;
            ActiveAiProfileId = active.Id;
            LoadProfile(active);
            MachineTranslationProvider = s.Translation.MachineTranslationProvider;
            _editingProfileId = active.Id;
            _profileEditorReady = true;

            DictDownloadUrl = s.Dictionary.DownloadUrl;
            DictSourcePriority = DictionarySettings.NormalizeSourcePriority(s.Dictionary.SourcePriority);
            DictOnlineFallbackEnabled = s.Dictionary.OnlineFallbackEnabled;
            DictOnlineSuggestionsEnabled = s.Dictionary.OnlineSuggestionsEnabled;
            AcademicHintsEnabled = s.Dictionary.AcademicHintsEnabled;
            PhraseHintsEnabled = s.Dictionary.PhraseHintsEnabled;

            AnkiEnabled = s.Anki.Enabled;
            AnkiUrl = s.Anki.Url;
            AnkiDeckName = s.Anki.DeckName;
            AnkiNoteTypeName = s.Anki.NoteTypeName;
            AnkiClozeContext = s.Anki.ClozeContext;
            AnkiTtsLang = s.Anki.TtsLang;

            var webDav = s.WebDav ?? new WebDavSettings();
            WebDavEnabled = webDav.Enabled;
            WebDavUrl = webDav.Url;
            WebDavUsername = webDav.Username;
            WebDavRemotePath = string.IsNullOrWhiteSpace(webDav.RemotePath)
                ? WebDavSyncService.DefaultRemotePath
                : webDav.RemotePath;
            WebDavAutoSync = webDav.AutoSync;
            WebDavPassword = _secretStore is IProfileSecretStore profileSecrets
                ? await profileSecrets.GetApiKeyAsync(WebDavSyncService.SecretStoreKey).ConfigureAwait(true)
                : _webDavPasswordFallback;

            ClosePopupAfterSave = s.Ui.ClosePopupAfterSave;
            ThemeMode = ThemeManager.NormalizeMode(s.Ui.ThemeMode);
            ThemePreset = UiSettings.NormalizeThemePreset(s.Ui.ThemePreset);
            PopupDefaultMode = UiSettings.NormalizePopupMode(s.Ui.PopupDefaultMode);
            var mouseSelection = s.MouseSelection ?? new MouseSelectionSettings();
            MouseSelectionEnabled = mouseSelection.Enabled;
            MouseSelectionTriggerMode = MouseSelectionSettings.NormalizeTriggerMode(mouseSelection.TriggerMode);
            MouseSelectionHoverToShowMini = mouseSelection.HoverToShowMini;
            MouseSelectionBlacklistText = string.Join(Environment.NewLine, mouseSelection.BlacklistedProcesses ?? []);
            MouseSelectionSmartText = string.Join(", ", mouseSelection.SmartProcesses ?? []);
            MouseSelectionPillText = string.Join(", ", mouseSelection.PillProcesses ?? []);
            MouseSelectionPillSize = MouseSelectionSettings.NormalizePillSize(mouseSelection.PillSize);
            MouseSelectionPillOpacityMode = MouseSelectionSettings.NormalizePillOpacityMode(mouseSelection.PillOpacityMode);
            var speech = s.Speech ?? new SpeechSettings();
            SpeechAccent = SpeechSettings.NormalizeAccent(speech.Accent);
            SpeechUseOnlineVoice = speech.UseOnlineVoice;
            AutoCheckUpdates = (s.Update ?? new UpdateSettings()).AutoCheckOnStartup;

            RefreshDictStatus();
            OnPropertyChanged(nameof(AppliedHotkey));
            OnPropertyChanged(nameof(AppliedHotkeyDisplay));
            OnPropertyChanged(nameof(AppliedOcrHotkey));
            OnPropertyChanged(nameof(AppliedOcrHotkeyDisplay));
            _savedEditorState = EditorState();
        }
        finally { _initializing = false; }
        HasUnsavedChanges = false;
    }

    [RelayCommand]
    private async Task DiscardChangesAsync()
    {
        if (IsSaving || IsTestingAi || IsTestingAnki || IsTestingWebDav || IsSyncingWebDav || _initializing) return;
        CancelHotkeyRecording();
        HasUnsavedChanges = false;
        try
        {
            await PreferenceSaveTask.ConfigureAwait(true);
            HasUnsavedChanges = false;
            await InitializeAsync().ConfigureAwait(true);
            StatusMessage = "已放弃未保存的修改，自动保存的设置会保留。";
        }
        catch (Exception)
        {
            HasUnsavedChanges = true;
            StatusMessage = "恢复设置失败，请稍后重试。";
        }
    }

    partial void OnActiveAiProfileIdChanged(string value)
    {
        if (!_profileEditorReady || string.IsNullOrWhiteSpace(value))
            return;

        SaveEditorToProfile(_editingProfileId);
        var profile = AiProfiles.FirstOrDefault(p => p.Id == value);
        if (profile == null)
            return;

        LoadProfile(profile);
        _editingProfileId = profile.Id;
    }

    [RelayCommand]
    private void ApplyAiPreset(string? presetKey)
    {
        if (string.IsNullOrWhiteSpace(presetKey)) return;
        var (name, url, model) = presetKey.ToLowerInvariant() switch
        {
            "openai" => ("OpenAI", "https://api.openai.com/v1", "gpt-4o-mini"),
            "deepseek" => ("DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat"),
            "kimi" => ("Kimi", "https://api.moonshot.cn/v1", "moonshot-v1-8k"),
            "zhipu" => ("智谱 GLM", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash"),
            "siliconflow" => ("硅基流动", "https://api.siliconflow.cn/v1", "Qwen/Qwen2.5-7B-Instruct"),
            "ollama" => ("本地 Ollama", "http://127.0.0.1:11434/v1", "qwen2.5"),
            _ => ("", "", "")
        };
        if (string.IsNullOrEmpty(url)) return;
        ApiBaseUrl = url;
        ApiModel = model;
        if (AiProfileName == "默认" || AiProfileName.StartsWith("配置 ", StringComparison.Ordinal))
        {
            AiProfileName = name;
        }
        StatusMessage = $"已填入 {name} 预设地址与推荐模型（{model}），填写 API Key 并保存后即可生效。";
    }

    [RelayCommand]
    private void AddAiProfile()
    {
        SaveEditorToProfile(_editingProfileId);
        var profile = new TranslationProfile
        {
            Id = $"profile-{Guid.NewGuid():N}",
            Name = $"配置 {AiProfiles.Count + 1}",
            BaseUrl = ApiBaseUrl,
            Model = ApiModel,
            TimeoutSeconds = ApiTimeoutSeconds,
            MachineTranslationProvider = MachineTranslationProvider
        };
        AiProfiles.Add(profile);
        ActiveAiProfileId = profile.Id;
    }

    [RelayCommand]
    private void RemoveAiProfile()
    {
        if (AiProfiles.Count <= 1)
        {
            MessageBox.Show("至少需要保留一个 AI 配置。", "无法删除", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var profile = AiProfiles.FirstOrDefault(p => p.Id == ActiveAiProfileId);
        if (profile == null)
            return;

        var confirm = MessageBox.Show(
            $"确定删除 AI 配置「{profile.Name}」吗？",
            "删除配置",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        var index = AiProfiles.IndexOf(profile);
        AiProfiles.Remove(profile);
        var next = AiProfiles[Math.Min(index, AiProfiles.Count - 1)];
        ActiveAiProfileId = next.Id;
    }

    [RelayCommand]
    private void ReplayOnboarding()
    {
        if (HasUnsavedChanges)
        {
            StatusMessage = "请先保存或放弃当前未保存的设置，再重新打开引导。";
            return;
        }

        ReplayOnboardingRequested?.Invoke();
    }

    public void RefreshDictStatus()
    {
        DictionaryCountText = string.Empty;
        DictInstalled = _offlineDict.IsInstalled;
        if (DictInstalled)
        {
            var meta = _offlineDict.Metadata;
            DictStatusText = "已安装";
            if (meta != null)
            {
                DictionaryCountText = $"{meta.EntryCount:N0} 个词条";
                DictDetailsText = $"{meta.EntryCount:N0} 个词条 · 安装于 {meta.InstalledAtUtc.ToLocalTime():yyyy-MM-dd}";
            }
            else
            {
                DictDetailsText = "可以离线查词。";
            }
        }
        else
        {
            DictStatusText = "未安装离线词典";
            DictDetailsText = "下载后可离线查询单词。未收录的单词和句子使用在线翻译。";
        }
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        if (IsSaving) return;
        if (IsRecordingHotkey || IsRecordingOcrHotkey) { StatusMessage = "请先完成或取消快捷键录入。"; return; }
        var error = ValidateEditor();
        if (error != null) { StatusMessage = error; return; }
        IsSaving = true;
        StatusMessage = "正在保存…";
        var oldHotkey = _settingsService.Current.Hotkey;
        var oldOcrHotkey = _settingsService.Current.OcrHotkey;
        var hotkeyChanged = !string.Equals(oldHotkey, Hotkey.Trim(), StringComparison.OrdinalIgnoreCase);
        var ocrHotkey = OcrHotkey.Trim();
        var ocrHotkeyChanged = !string.Equals(oldOcrHotkey, ocrHotkey, StringComparison.OrdinalIgnoreCase);
        var hotkeyRegistered = false;
        var ocrHotkeyRegistered = false;
        var hadOcrRegistration = IsOcrHotkeyRegistered;
        try
        {
            await PreferenceSaveTask.ConfigureAwait(true);
            // Free an old combination first when the other shortcut is moving onto it.
            if (HotkeyEnabled && OcrHotkeyEnabled && hotkeyChanged && ocrHotkeyChanged
                && string.Equals(Hotkey.Trim(), oldOcrHotkey, StringComparison.OrdinalIgnoreCase))
            {
                UnregisterOcrHotkey();
                if (!_registerLookupHotkey(Hotkey.Trim()))
                {
                    if (hadOcrRegistration) TryRegisterOcrHotkey(oldOcrHotkey);
                    StatusMessage = "取词快捷键注册失败，原快捷键仍保持有效；设置未保存。";
                    return;
                }
                hotkeyRegistered = true;
            }
            if (HotkeyEnabled && hotkeyChanged && !hotkeyRegistered && !_registerLookupHotkey(Hotkey.Trim()))
            {
                StatusMessage = "快捷键已被占用，未保存设置；请更换组合键。";
                HotkeyHint = $"无法使用 {Hotkey}，当前仍使用 {oldHotkey}。请重新录入。";
                return;
            }
            if (HotkeyEnabled && hotkeyChanged) hotkeyRegistered = true;
            if (OcrHotkeyEnabled && ocrHotkeyChanged && !TryRegisterOcrHotkey(ocrHotkey))
            {
                if (hotkeyRegistered) _registerLookupHotkey(oldHotkey);
                if (hadOcrRegistration && !IsOcrHotkeyRegistered)
                    TryRegisterOcrHotkey(oldOcrHotkey);
                StatusMessage = "截屏 OCR 快捷键注册失败（可能已被其他程序占用），设置未保存。";
                OcrHotkeyHint = IsOcrHotkeyRegistered
                    ? $"无法使用 {ocrHotkey}。当前仍使用 {oldOcrHotkey}，请重新录入。"
                    : $"无法使用 {ocrHotkey}，原组合键 {oldOcrHotkey} 也未生效。请选择其他组合键。";
                return;
            }
            if (OcrHotkeyEnabled && ocrHotkeyChanged) ocrHotkeyRegistered = true;
            var s = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(_settingsService.Current))!;
            s.Hotkey = Hotkey.Trim();
            s.HotkeyEnabled = HotkeyEnabled;
            s.OcrHotkey = ocrHotkey;
            s.OcrHotkeyEnabled = OcrHotkeyEnabled;
            s.ExplainLanguage = ExplainLanguage.Trim();
            s.AutoBidirectionalTranslation = AutoBidirectionalTranslation;

            SaveEditorToProfile(ActiveAiProfileId);
            s.TranslationProfiles = AiProfiles.Select(CloneProfile).ToList();
            var active = s.TranslationProfiles.FirstOrDefault(p => p.Id == ActiveAiProfileId)
                ?? s.TranslationProfiles.First();
            s.ActiveTranslationProfileId = active.Id;
            // Keep the legacy property in sync for older settings readers and existing files.
            s.Translation = CloneSettings(active);
            s.Translation.MachineTranslationProvider = MachineTranslationProvider;

            s.Dictionary.DownloadUrl = DictDownloadUrl.Trim();
            s.Dictionary.SourcePriority = DictionarySettings.NormalizeSourcePriority(DictSourcePriority);
            s.Dictionary.OnlineFallbackEnabled = DictOnlineFallbackEnabled;
            s.Dictionary.OnlineSuggestionsEnabled = DictOnlineSuggestionsEnabled;
            s.Dictionary.AcademicHintsEnabled = AcademicHintsEnabled;
            s.Dictionary.PhraseHintsEnabled = PhraseHintsEnabled;

            s.Anki.Enabled = AnkiEnabled;
            s.Anki.Url = AnkiUrl.Trim();
            s.Anki.DeckName = AnkiDeckName.Trim();
            s.Anki.NoteTypeName = AnkiNoteTypeName.Trim();
            s.Anki.ClozeContext = AnkiClozeContext;
            s.Anki.TtsLang = AnkiTtsLang.Trim();

            s.WebDav ??= new WebDavSettings();
            s.WebDav.Enabled = WebDavEnabled;
            s.WebDav.Url = WebDavUrl.Trim();
            s.WebDav.Username = WebDavUsername.Trim();
            s.WebDav.RemotePath = string.IsNullOrWhiteSpace(WebDavRemotePath)
                ? WebDavSyncService.DefaultRemotePath
                : WebDavRemotePath.Trim();
            s.WebDav.AutoSync = WebDavAutoSync;

            s.Ui.ClosePopupAfterSave = ClosePopupAfterSave;
            s.Ui.ThemeMode = ThemeManager.NormalizeMode(ThemeMode);
            s.Ui.PopupDefaultMode = UiSettings.NormalizePopupMode(PopupDefaultMode);
            s.MouseSelection ??= new MouseSelectionSettings();
            s.MouseSelection.Enabled = MouseSelectionEnabled;
            s.MouseSelection.TriggerMode = MouseSelectionSettings.NormalizeTriggerMode(MouseSelectionTriggerMode);
            s.MouseSelection.HoverToShowMini = MouseSelectionHoverToShowMini;
            s.MouseSelection.BlacklistedProcesses = MouseSelectionMonitor.ParseBlacklistText(MouseSelectionBlacklistText);
            s.MouseSelection.SmartProcesses = MouseSelectionMonitor.ParseBlacklistText(MouseSelectionSmartText);
            s.MouseSelection.PillProcesses = MouseSelectionMonitor.ParseBlacklistText(MouseSelectionPillText);
            s.Speech = new SpeechSettings
            {
                Accent = SpeechSettings.NormalizeAccent(SpeechAccent),
                UseOnlineVoice = SpeechUseOnlineVoice
            };
            s.Update ??= new UpdateSettings();
            s.Update.AutoCheckOnStartup = AutoCheckUpdates;

            _profileApiKeys[ActiveAiProfileId] = ApiKey.Trim();
            _webDavPasswordFallback = WebDavPassword;
            if (_secretStore is IProfileSecretStore profileSecrets)
            {
                foreach (var profile in s.TranslationProfiles)
                {
                    _profileApiKeys.TryGetValue(profile.Id, out var key);
                    await profileSecrets.SetApiKeyAsync(profile.Id, key ?? string.Empty).ConfigureAwait(true);
                }
                await profileSecrets.SetApiKeyAsync(WebDavSyncService.SecretStoreKey, WebDavPassword).ConfigureAwait(true);
            }
            else
            {
                await _secretStore.SetApiKeyAsync(ApiKey.Trim()).ConfigureAwait(true);
            }

            await _settingsService.SaveSettingsAsync(s).ConfigureAwait(true);
            OnPropertyChanged(nameof(AppliedHotkey));
            OnPropertyChanged(nameof(AppliedHotkeyDisplay));
            OnPropertyChanged(nameof(AppliedOcrHotkey));
            OnPropertyChanged(nameof(AppliedOcrHotkeyDisplay));
            _savedEditorState = EditorState();
            HasUnsavedChanges = false;
            StatusMessage = "设置已保存并生效。";
            HotkeyHint = HotkeyEnabled ? $"当前快捷键：{s.Hotkey}。" : "已关闭，可在右侧重新开启。";
            OcrHotkeyHint = !OcrHotkeyEnabled ? "已关闭，可在右侧重新开启。"
                : IsOcrHotkeyRegistered ? $"当前快捷键：{s.OcrHotkey}。" : "已保存，但截屏快捷键尚未生效。";
        }
        catch (Exception)
        {
            if (hotkeyRegistered) _registerLookupHotkey(oldHotkey);
            if (ocrHotkeyRegistered)
            {
                if (hadOcrRegistration)
                {
                    if (!TryRegisterOcrHotkey(oldOcrHotkey)) UnregisterOcrHotkey();
                }
                else UnregisterOcrHotkey();
            }
            StatusMessage = "设置未完整保存，请重试。填写的内容已保留。";
        }
        finally { IsSaving = false; }
    }

    private string? ValidateEditor()
    {
        var conflict = MouseSelectionMonitor.ParseBlacklistText(MouseSelectionSmartText)
            .Intersect(MouseSelectionMonitor.ParseBlacklistText(MouseSelectionPillText), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (conflict != null) return $"请为 {conflict} 选择一种划词方式，智能查词或仅显示浮标。";
        if (!HotkeyManager.TryParseHotkey(Hotkey, out var lookupModifiers, out var lookupKey)) return "快捷键格式无效，例如 Ctrl+Shift+Z、Ctrl+Shift+D 或 Alt+F8。";
        if (!HotkeyManager.TryParseHotkey(OcrHotkey, out var ocrModifiers, out var ocrKey)) return "截屏 OCR 快捷键格式无效，例如 Ctrl+Shift+O 或 Alt+F8。";
        if (HotkeyEnabled && OcrHotkeyEnabled && lookupModifiers == ocrModifiers && lookupKey == ocrKey)
            return "截屏 OCR 快捷键不能与取词快捷键相同，请更换组合键。";
        if (string.IsNullOrWhiteSpace(ExplainLanguage)) return "请填写目标语言。";
        if (!IsWebUrl(ApiBaseUrl)) return "AI 接口地址必须以 http:// 或 https:// 开头。";
        if (string.IsNullOrWhiteSpace(ApiModel)) return "请填写 AI 模型名称。";
        if (ApiTimeoutSeconds <= 0) return "请求超时必须大于 0 秒。";
        if (AnkiEnabled && (!IsWebUrl(AnkiUrl) || string.IsNullOrWhiteSpace(AnkiDeckName) || string.IsNullOrWhiteSpace(AnkiNoteTypeName)))
            return "请填写有效的 Anki 地址、牌组名称和笔记类型。";
        if (WebDavEnabled && (!(Uri.TryCreate(WebDavUrl.Trim(), UriKind.Absolute, out var webDavUri) && webDavUri.Scheme == "https") || string.IsNullOrWhiteSpace(WebDavRemotePath)))
            return "启用 WebDAV 同步时，请填写 HTTPS 服务器地址和同步文件路径。";
        return null;
    }

    private static bool IsWebUrl(string text) => Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private static List<TranslationProfile> EnsureProfiles(AppSettings settings)
    {
        if (settings.TranslationProfiles is { Count: > 0 })
            return settings.TranslationProfiles;

        var legacy = settings.Translation ?? new TranslationSettings();
        return new List<TranslationProfile>
        {
            new()
            {
                Id = "default",
                Name = "默认",
                BaseUrl = legacy.BaseUrl,
                Model = legacy.Model,
                TimeoutSeconds = legacy.TimeoutSeconds,
                MachineTranslationProvider = legacy.MachineTranslationProvider
            }
        };
    }

    private static TranslationProfile CreateDefaultProfile() => new();

    private static TranslationProfile CloneProfile(TranslationProfile profile) => new()
    {
        Id = profile.Id,
        Name = profile.Name,
        BaseUrl = profile.BaseUrl,
        Model = profile.Model,
        TimeoutSeconds = profile.TimeoutSeconds,
        MachineTranslationProvider = profile.MachineTranslationProvider
    };

    private static TranslationSettings CloneSettings(TranslationProfile profile) => new()
    {
        BaseUrl = profile.BaseUrl,
        Model = profile.Model,
        TimeoutSeconds = profile.TimeoutSeconds,
        MachineTranslationProvider = profile.MachineTranslationProvider
    };

    private void LoadProfile(TranslationProfile profile)
    {
        AiProfileName = profile.Name;
        ApiKey = _profileApiKeys.TryGetValue(profile.Id, out var key) ? key : string.Empty;
        ApiBaseUrl = profile.BaseUrl;
        ApiModel = profile.Model;
        ApiTimeoutSeconds = profile.TimeoutSeconds;

    }

    private void SaveEditorToProfile(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return;

        var profile = AiProfiles.FirstOrDefault(p => p.Id == profileId);
        if (profile == null)
            return;

        profile.BaseUrl = ApiBaseUrl.Trim();
        profile.Model = ApiModel.Trim();
        profile.TimeoutSeconds = ApiTimeoutSeconds > 0 ? ApiTimeoutSeconds : 30;
        profile.Name = string.IsNullOrWhiteSpace(AiProfileName)
            ? profile.Name
            : AiProfileName.Trim();
        _profileApiKeys[profile.Id] = ApiKey.Trim();
    }

    private async Task<string> ReadProfileApiKeyAsync(string profileId)
    {
        if (_secretStore is IProfileSecretStore profileSecrets)
            return await profileSecrets.GetApiKeyAsync(profileId).ConfigureAwait(true);

        return profileId == ActiveAiProfileId
            ? await _secretStore.GetApiKeyAsync().ConfigureAwait(true)
            : string.Empty;
    }

    [RelayCommand]
    private async Task InstallDictFromUrlAsync()
    {
        if (IsDictInstalling) return;
        if (string.IsNullOrWhiteSpace(DictDownloadUrl) || !Uri.TryCreate(DictDownloadUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            DictFeedback = "请填写有效的词典下载地址（HTTP 或 HTTPS）。";
            return;
        }

        IsDictInstalling = true;
        using var installCancellation = new CancellationTokenSource();
        _dictionaryInstallCancellation = installCancellation;
        IsDictProgressIndeterminate = true;
        DictFeedback = string.Empty;
        DictProgressText = "准备下载…";
        DictProgressValue = 0;

        var progress = new Progress<DictionaryInstallProgress>(p =>
        {
            if (!ReferenceEquals(_dictionaryInstallCancellation, installCancellation)) return;
            DictProgressText = p.Message;
            IsDictProgressIndeterminate = !p.TotalBytes.HasValue || p.TotalBytes.Value <= 0;
            if (p.TotalBytes.HasValue && p.TotalBytes.Value > 0)
            {
                DictProgressValue = (double)p.BytesRead / p.TotalBytes.Value * 100.0;
            }
        });

        try
        {
            await _dictInstaller.InstallFromUrlAsync(uri, progress, installCancellation.Token).ConfigureAwait(true);
            RefreshDictStatus();
            DictFeedback = "词典已安装，可以离线查词。";
        }
        catch (OperationCanceledException) when (installCancellation.IsCancellationRequested)
        {
            DictFeedback = "已取消安装。";
        }
        catch (Exception ex) { DictFeedback = $"词典安装失败：{ex.Message}"; }
        finally
        {
            _dictionaryInstallCancellation = null;
            IsDictInstalling = false;
        }
    }

    [RelayCommand]
    private async Task InstallDictFromFileAsync()
    {
        if (IsDictInstalling) return;
        var ofd = new OpenFileDialog
        {
            Filter = "Open Dictionary 归档文件 (*.sqlite.gz;*.sqlite)|*.sqlite.gz;*.sqlite|所有文件 (*.*)|*.*",
            Title = "选择离线词典文件"
        };

        if (ofd.ShowDialog() == true)
        {
            IsDictInstalling = true;
            using var installCancellation = new CancellationTokenSource();
            _dictionaryInstallCancellation = installCancellation;
            IsDictProgressIndeterminate = true;
            DictFeedback = string.Empty;
            DictProgressText = "正在解压并校验…";
            DictProgressValue = 0;

            var progress = new Progress<DictionaryInstallProgress>(p =>
            {
                if (!ReferenceEquals(_dictionaryInstallCancellation, installCancellation)) return;
                DictProgressText = p.Message;
            });

            try
            {
                await _dictInstaller.InstallFromFileAsync(ofd.FileName, progress, installCancellation.Token).ConfigureAwait(true);
                RefreshDictStatus();
                DictFeedback = "词典已安装，可以离线查词。";
            }
            catch (OperationCanceledException) when (installCancellation.IsCancellationRequested)
            {
                DictFeedback = "已取消安装。";
            }
            catch (Exception ex) { DictFeedback = $"词典安装失败：{ex.Message}"; }
            finally
            {
                _dictionaryInstallCancellation = null;
                IsDictInstalling = false;
            }
        }
    }

    [RelayCommand]
    private async Task RemoveDictAsync()
    {
        if (IsDictInstalling) return;
        var confirm = MessageBox.Show(
            "确定删除离线词典吗？删除后将无法离线查词，已收藏的生词库不受影响。",
            "删除词典确认",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm == MessageBoxResult.Yes)
        {
            IsDictInstalling = true;
            try
            {
                await _dictInstaller.RemoveAsync().ConfigureAwait(true);
                RefreshDictStatus();
                StatusMessage = "离线词典已移除，收藏的词条不受影响。";
            }
            catch (Exception) { StatusMessage = "词典移除失败，请稍后重试。"; }
            finally { IsDictInstalling = false; }
        }
    }

    [RelayCommand]
    private async Task TestAnkiConnectionAsync()
    {
        if (IsTestingAnki) return;
        if (!IsWebUrl(AnkiUrl)) { StatusMessage = "请填写有效的 Anki 地址。"; return; }
        StatusMessage = "正在测试 Anki 连接…";
        IsTestingAnki = true;
        try
        {
            var version = await _ankiClient.CheckVersionAtAsync(AnkiUrl.Trim()).ConfigureAwait(true);
            StatusMessage = $"AnkiConnect 连接成功，API 版本 {version}。";
        }
        catch (Exception ex)
        {
            StatusMessage = $"连接 Anki 失败：{ex.Message} 请确认 Anki 与 AnkiConnect 已启动。";
        }
        finally { IsTestingAnki = false; }
    }

    [RelayCommand]
    private async Task TestWebDavConnectionAsync()
    {
        if (IsTestingWebDav || IsSyncingWebDav) return;
        if (_webDavSyncService == null)
        {
            StatusMessage = "WebDAV 同步服务未初始化。";
            return;
        }

        IsTestingWebDav = true;
        StatusMessage = "正在测试 WebDAV 连接…";
        try
        {
            var (exists, fileUrl) = await _webDavSyncService.TestConnectionAsync(
                WebDavUrl,
                WebDavRemotePath,
                WebDavUsername,
                WebDavPassword).ConfigureAwait(true);

            StatusMessage = exists
                ? $"WebDAV 连接成功，已检测到远端同步文件（{fileUrl}）。"
                : $"WebDAV 连接成功，远端目录就绪，首次同步将创建 {fileUrl}。";
        }
        catch (Exception ex)
        {
            StatusMessage = $"WebDAV 连接测试失败：{ex.Message}";
        }
        finally
        {
            IsTestingWebDav = false;
        }
    }

    [RelayCommand]
    private async Task SyncWebDavNowAsync()
    {
        if (IsSyncingWebDav || IsTestingWebDav) return;
        if (_webDavSyncService == null)
        {
            StatusMessage = "WebDAV 同步服务未初始化。";
            return;
        }
        if (HasUnsavedChanges)
        {
            await SaveSettingsAsync().ConfigureAwait(true);
            if (HasUnsavedChanges) return;
        }

        IsSyncingWebDav = true;
        StatusMessage = "正在与 WebDAV 云端同步生词库…";
        try
        {
            var res = await _webDavSyncService.SyncAsync().ConfigureAwait(true);
            var parts = new List<string>();
            if (res.Added > 0) parts.Add($"新增 {res.Added} 条");
            if (res.Updated > 0) parts.Add($"更新 {res.Updated} 条");
            if (res.Removed > 0) parts.Add($"删除 {res.Removed} 条");
            var summary = parts.Count > 0 ? string.Join("，", parts) : "云端与本地数据已一致";
            StatusMessage = $"WebDAV 同步完成：{summary}（当前共 {res.Total} 个词条）。";
        }
        catch (Exception ex)
        {
            StatusMessage = $"WebDAV 同步失败：{ex.Message}";
        }
        finally
        {
            IsSyncingWebDav = false;
        }
    }

    public async Task<UpdateCheckResult?> CheckForUpdatesSilentlyOnStartupAsync(
        DateTimeOffset? nowUtc = null,
        bool force = false,
        CancellationToken ct = default)
    {
        if (_updateCheckService == null || IsCheckingForUpdates)
            return null;

        var updateSettings = _settingsService.Current.Update ?? new UpdateSettings();
        if (!force && !updateSettings.AutoCheckOnStartup)
            return null;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        if (!force && updateSettings.LastCheckedUtc is { } lastChecked && now - lastChecked < AutoCheckCooldown)
            return null;

        try
        {
            var result = await _updateCheckService.CheckAsync(ct).ConfigureAwait(true);
            await PersistUpdateSettingsAsync(u => u.LastCheckedUtc = now, ct).ConfigureAwait(true);

            LatestReleaseUrl = result.ReleaseUrl;
            if (!result.IsUpdateAvailable)
            {
                HasAvailableUpdate = false;
                AvailableUpdateVersion = string.Empty;
                IsUpdateBannerVisible = false;
                return result;
            }

            HasAvailableUpdate = true;
            AvailableUpdateVersion = result.LatestVersion;
            HasCheckedForUpdates = true;
            UpdateStatus = IsUpdateReady
                ? $"{result.LatestVersion} 安装包已就绪。保存编辑后，点击“安装更新”打开安装向导。"
                : CanInstallInApp
                    ? $"发现新版本 {result.LatestVersion}，可点击“检查更新”或在顶部提示中下载安装包。"
                    : $"发现新版本 {result.LatestVersion}。请从下载页面获取安装版，后续即可在应用内直接更新。";

            var isDismissed = string.Equals(
                updateSettings.DismissedVersion,
                result.LatestVersion,
                StringComparison.OrdinalIgnoreCase);
            if (!isDismissed)
                IsUpdateBannerVisible = true;

            return result;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [RelayCommand]
    private async Task PrimaryUpdateBannerActionAsync()
    {
        if (IsUpdateReady)
        {
            InstallUpdate();
            return;
        }
        if (IsCheckingForUpdates)
        {
            CheckForUpdatesCancelCommand.Execute(null);
            return;
        }
        if (CanInstallInApp)
        {
            await CheckForUpdatesCommand.ExecuteAsync(null).ConfigureAwait(true);
            return;
        }

        OpenLatestReleasePage();
    }

    [RelayCommand]
    private async Task DismissUpdateBannerAsync()
    {
        IsUpdateBannerVisible = false;
        var version = AvailableUpdateVersion;
        if (!string.IsNullOrWhiteSpace(version))
            await PersistUpdateSettingsAsync(u => u.DismissedVersion = version, CancellationToken.None).ConfigureAwait(true);
    }

    private async Task PersistUpdateSettingsAsync(Action<UpdateSettings> mutate, CancellationToken ct)
    {
        try
        {
            if (_settingsService is IAtomicSettingsService atomic)
            {
                await atomic.UpdateSettingsAsync(current =>
                {
                    current.Update ??= new UpdateSettings();
                    mutate(current.Update);
                }, ct).ConfigureAwait(true);
                return;
            }

            var snapshot = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(_settingsService.Current))
                ?? new AppSettings();
            snapshot.Update ??= new UpdateSettings();
            mutate(snapshot.Update);
            await _settingsService.SaveSettingsAsync(snapshot, ct).ConfigureAwait(true);
        }
        catch (Exception)
        {
            // Best-effort metadata persistence; never block update checks or UI dismissal.
        }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task CheckForUpdatesAsync(CancellationToken ct)
    {
        if (IsCheckingForUpdates) return;
        HasCheckedForUpdates = true;
        if (_updateCheckService == null)
        {
            UpdateStatus = "暂时无法检查更新，请稍后重试。";
            return;
        }

        IsCheckingForUpdates = true;
        UpdateStatus = "正在检查 GitHub Release…";
        try
        {
            var result = await _updateCheckService.CheckAsync(ct).ConfigureAwait(true);
            await PersistUpdateSettingsAsync(u => u.LastCheckedUtc = DateTimeOffset.UtcNow, CancellationToken.None).ConfigureAwait(true);
            LatestReleaseUrl = result.ReleaseUrl;
            if (!result.IsUpdateAvailable)
            {
                HasAvailableUpdate = false;
                AvailableUpdateVersion = string.Empty;
                IsUpdateBannerVisible = false;
                UpdateStatus = $"当前已是最新版本（{result.CurrentVersion}）。";
                return;
            }
            HasAvailableUpdate = true;
            AvailableUpdateVersion = result.LatestVersion;
            if (_appUpdater?.IsInstalled != true)
            {
                UpdateStatus = $"发现新版本 {result.LatestVersion}。请从下载页面获取安装版，后续即可在应用内直接更新。";
                return;
            }
            UpdateProgress = 0;
            if (string.IsNullOrWhiteSpace(result.InstallerDownloadUrl))
            {
                UpdateStatus = "最新版本尚未提供安装包，请打开下载页面获取安装版。";
                return;
            }

            UpdateStatus = $"正在下载 {result.LatestVersion} 安装包…";
            IProgress<int> progress = new Progress<int>(value => UpdateProgress = value);
            IsUpdateReady = await _appUpdater.DownloadLatestAsync(
                new Uri(result.InstallerDownloadUrl), result.LatestVersion, progress.Report, ct).ConfigureAwait(true);
            UpdateStatus = IsUpdateReady
                ? $"{result.LatestVersion} 安装包已下载。保存编辑后，点击“安装更新”打开安装向导。"
                : "新版本安装包尚未就绪，请稍后重新检查或打开下载页面。";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            UpdateStatus = "更新下载已取消，可稍后重新检查。";
        }
        catch (InvalidOperationException ex)
        {
            UpdateStatus = ex.Message;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            UpdateStatus = "更新包尚未发布完整，请稍后重试或打开下载页面。";
        }
        catch (Exception)
        {
            UpdateStatus = "检查或下载更新失败，请检查网络连接后重试。";
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    [RelayCommand]
    private void InstallUpdate()
    {
        if (!IsUpdateReady || IsCheckingForUpdates) return;
        if (HasUnsavedChanges)
        {
            UpdateStatus = "请先保存或放弃设置修改，再打开安装向导。";
            return;
        }
        UpdateInstallRequested?.Invoke();
    }

    [RelayCommand]
    private void OpenProjectPage()
    {
        OpenUrl(ProjectUrl);
    }

    [RelayCommand]
    private void OpenLatestReleasePage()
    {
        OpenUrl(LatestReleaseUrl);
    }

    private void OpenUrl(string url)
    {
        try
        {
            UpdateCheckService.OpenUrl(url);
        }
        catch (Exception)
        {
            UpdateStatus = "无法打开浏览器，请手动访问项目页面。";
        }
    }

    [RelayCommand]
    private async Task TestAiConnectionAsync()
    {
        if (IsTestingAi) return;
        IsTestingAi = true;
        StatusMessage = "正在测试当前 AI 配置…";
        try
        {
            var sampleCapture = new CaptureResult("devastated", "WordCatcher.exe", "Connection Test", new ScreenPoint(0, 0), DateTimeOffset.UtcNow);
            var res = await _translationService.TranslateWithConfigurationAsync(
                sampleCapture,
                ApiBaseUrl,
                ApiModel,
                ApiTimeoutSeconds,
                ExplainLanguage,
                ApiKey,
                CancellationToken.None).ConfigureAwait(true);

            StatusMessage = $"AI 连接成功，测试词：{res.Word}。";
        }
        catch (Exception ex)
        {
            StatusMessage = $"AI 连接测试失败：{ex.Message}";
        }
        finally { IsTestingAi = false; }
    }
}
