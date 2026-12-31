using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WordCatcher.Core.Enums;
using WordCatcher.Core.Helpers;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;
using WordCatcher.Core.Services;
using WordCatcher.App.Services;

namespace WordCatcher.App.ViewModels;

public sealed record OcrSentencePreview(CaptureResult Capture, IReadOnlyList<OcrWordToken> Tokens);

public sealed partial class LookupViewModel : ObservableObject
{
    private readonly ILookupService _lookupService;
    private readonly IWordRepository _wordRepository;
    private readonly IAnkiSyncQueue _syncQueue;
    private readonly ISettingsService _settingsService;
    private readonly ISpeechService _speechService;
    private readonly WordCollectionEvents _wordCollectionEvents;
    private readonly IQueryHistory? _history;
    public IQueryHistory? QueryHistory => _history;
    internal bool IsPopup { get; set; }
    internal event Action? SavedForDismissal;
    [ObservableProperty] private string _readingHint = string.Empty;
    [ObservableProperty] private string _queryCountText = string.Empty;
    public bool ShowSkeleton => IsLoading && !HasResult;
    internal event Action? HistoryRecorded;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OcrSentenceTokens))]
    [NotifyPropertyChangedFor(nameof(ShowOcrWordPicker))]
    private OcrSentencePreview? _ocrPreview;
    public IReadOnlyList<OcrWordToken> OcrSentenceTokens => OcrPreview?.Tokens ?? Array.Empty<OcrWordToken>();
    public bool ShowOcrWordPicker => OcrPreview != null;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLearningExpression), nameof(HasSecondaryContent))]
    private LearningAnalysis? _analysis;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomDefinition), nameof(HasPersonalContent))]
    private string _editDefinition = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSecondaryContent), nameof(HasSentenceContext), nameof(CanTranslateSentence))]
    private string _editTranslation = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPersonalContent))]
    private string _learningNote = string.Empty;

    public bool HasCustomDefinition => !string.IsNullOrWhiteSpace(EditDefinition) && EditDefinition != Definition;
    public bool HasPersonalContent => HasCustomDefinition || !string.IsNullOrWhiteSpace(LearningNote);

    [ObservableProperty] private bool _hasSavedContext;
    private LearningEdits? _savedDraft;
    partial void OnEditDefinitionChanged(string value) => RefreshSaveAvailability();
    partial void OnEditTranslationChanged(string value) => RefreshSaveAvailability();
    partial void OnLearningNoteChanged(string value) => RefreshSaveAvailability();
    private void RefreshSaveAvailability()
    {
        if (_savedDraft != null && !IsSaving && !IsSwitchingSource && HasResult && _currentTranslation != null)
            CanSave = _savedDraft != new LearningEdits(EditDefinition, EditTranslation, LearningNote);
    }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TranslateSentenceButtonText))]
    [NotifyPropertyChangedFor(nameof(CanUseAiSentenceTranslation))]
    private bool _isTranslatingSentence;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TranslateSentenceButtonText))]
    [NotifyPropertyChangedFor(nameof(CanUseAiSentenceTranslation))]
    private bool _sentenceTranslationFailed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TranslateSentenceButtonText))]
    [NotifyPropertyChangedFor(nameof(CanUseAiSentenceTranslation))]
    private bool _lastSentenceTranslationUsedAi;
    [ObservableProperty]
    private string _sentenceTranslationError = string.Empty;
    private bool _lastForceAi;
    private string? _undoOccurrenceId;
    private RestoredSaveUndo? _restoreUndo;
    private string? _savedWordId;
    private string? _savedOccurrenceId;
    private int _collectionVersion;
    private bool _wasSavedBeforeCollection;
    private int _encounterCountBeforeCollection;
    [ObservableProperty] private bool _canUndoSave;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SwitchDictionarySourceCommand), nameof(ForceAiCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviousReadingCommand), nameof(NextReadingCommand))]
    private bool _isUndoingSave;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveButtonText), nameof(SaveTooltip), nameof(IsContextSaved))]
    private bool _saveFailed;
    public bool CanUseQuickFallback => HasError && _lastForceAi && _currentCapture != null;
    public string LearningExpression => string.IsNullOrWhiteSpace(Analysis?.Expression) ? Word : Analysis.Expression;
    public bool ShowLearningExpression
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Analysis?.Expression))
                return false;

            var expression = LearningExpression.Trim();
            return IsLongText
                ? !string.Equals(expression, SelectedText.Trim(), StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(expression, OriginalSentence.Trim(), StringComparison.OrdinalIgnoreCase)
                : !string.Equals(expression, Word.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
    public bool HasAnalysis => Analysis != null;
    public bool HasLearningDetails => !string.IsNullOrWhiteSpace(Analysis?.KeyExplanation) || !string.IsNullOrWhiteSpace(Analysis?.UsageNote) || !string.IsNullOrWhiteSpace(Analysis?.Example);
    public string AiButtonText => Source == LookupSource.Ai ? "重新生成" : "AI 详解";
    public bool CanTranslateSentence => !string.IsNullOrWhiteSpace(OriginalSentence) && !IsLongText && string.IsNullOrWhiteSpace(EditTranslation);
    public bool CanUseAiFallback => HasError && !_lastForceAi && _currentCapture != null;
    public bool CanUseAiSentenceTranslation => SentenceTranslationFailed && !LastSentenceTranslationUsedAi && !IsTranslatingSentence;
    public string TranslateSentenceButtonText => IsTranslatingSentence ? "翻译中…" : SentenceTranslationFailed ? (LastSentenceTranslationUsedAi ? "重试 AI" : "重试快译") : "翻译原句";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SwitchDictionarySourceButtonText))]
    [NotifyCanExecuteChangedFor(nameof(SwitchDictionarySourceCommand), nameof(ForceAiCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviousReadingCommand), nameof(NextReadingCommand))]
    private bool _isSwitchingSource;

    public bool CanSwitchDictionarySource
    {
        get
        {
            if (IsLoading || !HasResult || IsLongText || _currentCapture == null)
                return false;

            var maxTokens = Source == LookupSource.OnlineDictionary ? 2 : 5;
            return TextLanguageDetector.IsDictionaryEligibleText(SelectedText, maxTokens);
        }
    }

    private bool CanExecuteSwitchDictionarySource() => !IsSwitchingSource && !IsSaving && !IsUndoingSave && CanSwitchDictionarySource;

    public string SwitchDictionarySourceButtonText => IsSwitchingSource
        ? "切换中…"
        : Source == LookupSource.OnlineDictionary ? "查离线词典" : "有道对照";

    public string SwitchDictionarySourceTooltip => Source == LookupSource.OnlineDictionary
        ? "按需切换查看本地离线词典释义"
        : "按需查询有道在线词典对照";

    partial void OnSourceChanged(LookupSource value)
    {
        OnPropertyChanged(nameof(AiButtonText));
        OnPropertyChanged(nameof(CanSwitchDictionarySource));
        OnPropertyChanged(nameof(SwitchDictionarySourceButtonText));
        OnPropertyChanged(nameof(SwitchDictionarySourceTooltip));
        SwitchDictionarySourceCommand.NotifyCanExecuteChanged();
    }
    partial void OnHasErrorChanged(bool value)
    {
        OnPropertyChanged(nameof(CanUseAiFallback));
        OnPropertyChanged(nameof(CanUseQuickFallback));
        OnPropertyChanged(nameof(MinimalDisplayText));
    }
    partial void OnAnalysisChanged(LearningAnalysis? value) { OnPropertyChanged(nameof(LearningExpression)); OnPropertyChanged(nameof(HasAnalysis)); OnPropertyChanged(nameof(HasLearningDetails)); }
    partial void OnWordChanged(string value) { OnPropertyChanged(nameof(LearningExpression)); OnPropertyChanged(nameof(IsMediumHeadword)); OnPropertyChanged(nameof(IsExtraLongHeadword)); }
    partial void OnHasSavedContextChanged(bool value)
    {
        NotifySaveState();
        OnPropertyChanged(nameof(EncounterBadgeText));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchDictionarySource))]
    [NotifyCanExecuteChangedFor(nameof(SwitchDictionarySourceCommand), nameof(ForceAiCommand))]
    [NotifyPropertyChangedFor(nameof(ShowSkeleton))]
    [NotifyPropertyChangedFor(nameof(MinimalDisplayText))]
    [NotifyCanExecuteChangedFor(nameof(PreviousReadingCommand), nameof(NextReadingCommand))]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusText = "正在查询…";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSwitchDictionarySource))]
    [NotifyCanExecuteChangedFor(nameof(SwitchDictionarySourceCommand), nameof(ForceAiCommand))]
    [NotifyPropertyChangedFor(nameof(ShowSkeleton))]
    [NotifyPropertyChangedFor(nameof(MinimalDisplayText))]
    private bool _hasResult;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ForceAiCommand))]
    private bool _hasError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MinimalDisplayText))]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLearningExpression))]
    private string _selectedText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLearningExpression))]
    private string _word = string.Empty;

    [ObservableProperty]
    private string _reading = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHeaderPartOfSpeech))]
    private string _partOfSpeech = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MinimalDisplayText))]
    [NotifyPropertyChangedFor(nameof(HasCustomDefinition), nameof(HasPersonalContent))]
    private string _definition = string.Empty;

    [ObservableProperty]
    private string _contextTranslation = string.Empty;

    [ObservableProperty]
    private string? _memoryHook;

    [ObservableProperty]
    private LookupSource _source = LookupSource.OpenDictionary;

    [ObservableProperty]
    private IReadOnlyList<DictPosGroup>? _posGroups;

    [ObservableProperty]
    private IReadOnlyList<DictPosGroup>? _displayPosGroups;

    [ObservableProperty]
    private bool _canExpandDetails;

    [ObservableProperty]
    private string _detailsToggleText = "展开全部词性与义项";

    [ObservableProperty]
    private bool _isDetailsExpanded;

    [ObservableProperty]
    private bool _isMemoryHookExpanded;

    [ObservableProperty]
    private bool _isEditingDefinition;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMiniMode))]
    [NotifyPropertyChangedFor(nameof(IsMinimalMode))]
    [NotifyPropertyChangedFor(nameof(IsStandardCard))]
    [NotifyPropertyChangedFor(nameof(IsCompactWordCard))]
    [NotifyPropertyChangedFor(nameof(IsCompactSentenceCard))]
    [NotifyPropertyChangedFor(nameof(IsFullCard))]
    [NotifyPropertyChangedFor(nameof(CanCollapseCard))]
    [NotifyPropertyChangedFor(nameof(IsMediumHeadword))]
    [NotifyPropertyChangedFor(nameof(IsExtraLongHeadword))]
    [NotifyPropertyChangedFor(nameof(ShortcutHintText))]
    [NotifyPropertyChangedFor(nameof(MinimalDisplayText))]
    private string _popupMode = UiSettings.PopupModeFull;

    public bool IsMiniMode
    {
        get => PopupMode == UiSettings.PopupModeMini;
        set => PopupMode = value ? UiSettings.PopupModeMini : UiSettings.PopupModeFull;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EncounterBadgeText), nameof(SaveTooltip))]
    private int _encounterCount;

    public bool IsMinimalMode => PopupMode == UiSettings.PopupModeMinimal;
    public bool IsStandardCard => !IsMinimalMode;
    public bool IsCompactWordCard => PopupMode == UiSettings.PopupModeMini && !IsLongText;
    public bool IsCompactSentenceCard => PopupMode == UiSettings.PopupModeMini && IsLongText;
    public bool IsFullCard => PopupMode == UiSettings.PopupModeFull;
    public string ShortcutHintText => IsMinimalMode
        ? string.Empty
        : IsMiniMode
            ? (CanSave ? "Tab 展开 · Enter 保存 · 右键关闭" : "Tab 展开 · 右键关闭")
            : (CanSave ? "Enter 保存 · Ctrl+Enter AI" : "Ctrl+Enter AI");
    public string MinimalDisplayText
    {
        get
        {
            if (HasError) return ErrorMessage;
            if (ShowSkeleton) return "正在翻译…";
            if (!IsLongText && DisplayPosGroups is { Count: > 0 } groups)
            {
                var lines = groups
                    .Select(g => string.IsNullOrWhiteSpace(g.DisplayPos)
                        ? g.QuickSummary.Trim()
                        : $"{g.DisplayPos.Trim()} {g.QuickSummary.Trim()}".Trim())
                    .Where(line => !string.IsNullOrWhiteSpace(line))
                    .ToList();
                if (lines.Count > 0)
                    return string.Join("\n", lines);
            }
            return Definition;
        }
    }
    public string EncounterBadgeText => !IsSaved
        ? string.Empty
        : HasSavedContext
            ? (EncounterCount > 1 ? $"已收藏 · 第 {EncounterCount} 次遇到" : "已收藏")
            : $"已收藏 · 第 {Math.Max(1, EncounterCount) + 1} 次遇到";

    public IReadOnlyList<DictPosGroup>? MiniPosGroups =>
        DisplayPosGroups is { Count: > 2 } groups ? [groups[0], groups[1]] : DisplayPosGroups;

    private string? _compactMode;
    public bool CanCollapseCard => IsFullCard && _compactMode != null
        && (_compactMode != UiSettings.PopupModeMinimal || !KeepOpenAfterSave);
    public string CollapseCardHint => _compactMode == UiSettings.PopupModeMinimal ? "收起为极简译文" : "收起为迷你卡片";

    [RelayCommand]
    private void ExpandToFull()
    {
        if (IsFullCard) return;
        _compactMode = PopupMode;
        OnPropertyChanged(nameof(CollapseCardHint));
        PopupMode = UiSettings.PopupModeFull;
    }

    [RelayCommand]
    private void CollapseCard()
    {
        if (CanCollapseCard) PopupMode = _compactMode!;
    }

    public bool HasStructuredDefinitions => DisplayPosGroups?.Count > 0;
    public bool ShowHeaderPartOfSpeech => !HasStructuredDefinitions && !string.IsNullOrWhiteSpace(PartOfSpeech);

    partial void OnDisplayPosGroupsChanged(IReadOnlyList<DictPosGroup>? value)
    {
        OnPropertyChanged(nameof(HasStructuredDefinitions));
        OnPropertyChanged(nameof(ShowHeaderPartOfSpeech));
        OnPropertyChanged(nameof(MiniPosGroups));
        OnPropertyChanged(nameof(MinimalDisplayText));
    }

    [ObservableProperty]
    private bool _isSaved;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShortcutHintText))]
    private bool _canSave;

    // The compact save control confirms success in place. Errors and undo still need a message.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SavedStatusText), nameof(SaveTooltip))]
    private string _saveConfirmation = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SavedStatusText))]
    private string _saveFeedback = string.Empty;

    public string SavedStatusText => SaveFeedback.Length > 0 ? SaveFeedback : SaveConfirmation;

    internal void ClearSaveFeedback()
    {
        SaveConfirmation = string.Empty;
        SaveFeedback = string.Empty;
        SyncStatusText = string.Empty;
        SaveFailed = false;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveButtonText), nameof(SaveTooltip), nameof(IsContextSaved))]
    [NotifyCanExecuteChangedFor(nameof(SwitchDictionarySourceCommand), nameof(ForceAiCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviousReadingCommand), nameof(NextReadingCommand))]
    private bool _isSaving;

    [ObservableProperty]
    private string _actionStatusText = string.Empty;

    [ObservableProperty]
    private string _syncStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLearningExpression))]
    private string _originalSentence = string.Empty;

    public bool IsLongText => SelectedText.Length > 45 || SelectedText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 5;
    public bool IsMediumHeadword => !IsLongText && (IsMiniMode ? Word.Length is >= 9 and < 15 : Word.Length is >= 13 and < 22);
    public bool IsExtraLongHeadword => !IsLongText && (IsMiniMode ? Word.Length >= 15 : Word.Length >= 22);
    public bool HasSentenceContext => !string.IsNullOrWhiteSpace(OriginalSentence) || !string.IsNullOrWhiteSpace(EditTranslation);
    public bool HasSecondaryContent => HasSentenceContext || !string.IsNullOrWhiteSpace(MemoryHook) || HasLearningDetails;
    public string CaptureSourceSummary
    {
        get
        {
            if (_currentCapture == null) return string.Empty;
            var process = _currentCapture.SourceProcess?.Trim() ?? string.Empty;
            var title = _currentCapture.SourceWindowTitle?.Trim() ?? string.Empty;
            if (string.Equals(process, "WordCatcher", StringComparison.OrdinalIgnoreCase) && title == "查词页面")
                return string.Empty;
            return string.Join(" · ", new[] { process, title }.Where(part => !string.IsNullOrWhiteSpace(part)));
        }
    }
    public bool IsContextSaved => HasSavedContext && !CanSave && !IsSaving && !SaveFailed;
    public string SaveTooltip => IsContextSaved && SaveConfirmation.Length > 0 ? SaveConfirmation
        : IsSaved && EncounterCount > 1 ? $"{SaveButtonText} · 已收录 {EncounterCount} 条语境"
        : SaveButtonText;
    public string SaveButtonText => IsSaving ? "保存中…" : SaveFailed ? "重试保存" : !CanSave && IsSaved ? "已收藏" : HasSavedContext ? "更新当前语境" : IsSaved ? "保存新语境" : "存入生词库";
    partial void OnIsSavedChanged(bool value)
    {
        NotifySaveState();
        OnPropertyChanged(nameof(EncounterBadgeText));
    }
    partial void OnCanSaveChanged(bool value) => NotifySaveState();
    private void NotifySaveState()
    {
        OnPropertyChanged(nameof(SaveButtonText));
        OnPropertyChanged(nameof(SaveTooltip));
        OnPropertyChanged(nameof(IsContextSaved));
    }
    partial void OnSelectedTextChanged(string value)
    {
        OnPropertyChanged(nameof(IsLongText));
        OnPropertyChanged(nameof(IsCompactWordCard));
        OnPropertyChanged(nameof(IsCompactSentenceCard));
        OnPropertyChanged(nameof(IsMediumHeadword));
        OnPropertyChanged(nameof(IsExtraLongHeadword));
        OnPropertyChanged(nameof(CanTranslateSentence));
        OnPropertyChanged(nameof(MinimalDisplayText));
        OnPropertyChanged(nameof(CanSwitchDictionarySource));
        SwitchDictionarySourceCommand.NotifyCanExecuteChanged();
    }
    partial void OnMemoryHookChanged(string? value) => OnPropertyChanged(nameof(HasSecondaryContent));
    partial void OnOriginalSentenceChanged(string value) { OnPropertyChanged(nameof(HasSentenceContext)); OnPropertyChanged(nameof(HasSecondaryContent)); OnPropertyChanged(nameof(CanTranslateSentence)); }
    private long _actionVersion;

    private async Task ShowActionStatusAsync(string message)
    {
        var version = ++_actionVersion;
        ActionStatusText = message;
        await Task.Delay(2500).ConfigureAwait(true);
        if (version == _actionVersion) ActionStatusText = string.Empty;
    }

    public event Action? RequestClose;
    public event Action<string, bool>? OpenInMainRequested;
    public event Action<MainWindowLookupHandoff>? OpenInMainHandoffRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCollapseCard))]
    private bool _keepOpenAfterSave;

    private CaptureResult? _currentCapture;
    private TranslationResult? _currentTranslation;
    private CancellationTokenSource? _lookupCancellation;
    private CancellationTokenSource? _switchCancellation;
    private CancellationTokenSource? _sentenceCancellation;
    private long _lookupVersion;

    public LookupViewModel(
        ILookupService lookupService,
        IWordRepository wordRepository,
        IAnkiSyncQueue syncQueue,
        ISettingsService settingsService,
        ISpeechService speechService,
        WordCollectionEvents wordCollectionEvents, IQueryHistory? history = null,
        PopupReadingSession? readingSession = null)
    {
        _lookupService = lookupService;
        _wordRepository = wordRepository;
        _syncQueue = syncQueue;
        _settingsService = settingsService;
        _speechService = speechService;
        _wordCollectionEvents = wordCollectionEvents;
        _history = history;
        _readingSession = readingSession ?? new PopupReadingSession();
    }

    public Task StartLookupAsync(CaptureResult capture, bool forceAi = false, bool bypassCache = false, TranslationResult? historyResult = null)
        => StartLookupCoreAsync(capture, forceAi, bypassCache, historyResult, restoredEdits: null, recordHistory: historyResult == null && (!bypassCache || _currentTranslation == null));

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SelectOcrTokenAsync(OcrWordToken? token)
    {
        if (token is null || OcrPreview is not { } preview ||
            !preview.Tokens.Any(candidate => ReferenceEquals(candidate, token)))
            return Task.CompletedTask;

        return StartLookupAsync(preview.Capture with
        {
            SelectedText = token.Text,
            SentenceOffset = token.Offset
        });
    }

    private void UpdateOcrWordPicker(CaptureResult capture)
    {
        if (!string.Equals(capture.SourceProcess, "ScreenOcr", StringComparison.OrdinalIgnoreCase))
        {
            OcrPreview = null;
            return;
        }

        // Keep the same links and their focus when choosing another word in this capture.
        // A different screenshot or history item gets new token identities.
        if (OcrPreview is { Capture: var original } &&
            (capture with { SelectedText = original.SelectedText, SentenceOffset = original.SentenceOffset }) == original)
            return;

        var tokens = OcrTokenExtractor.ExtractWords(capture.Sentence);
        OcrPreview = tokens.Count > 1 ? new OcrSentencePreview(capture, tokens) : null;
    }

    private readonly PopupReadingSession _readingSession;

    internal void ClearPopupReadings()
    {
        _readingSession.Clear();
        RefreshNavigation();
    }

    public bool HasReadingHistory => _readingSession.CanMove(-1) || _readingSession.CanMove(1);

    private void RefreshNavigation()
    {
        OnPropertyChanged(nameof(HasReadingHistory));
        PreviousReadingCommand.NotifyCanExecuteChanged();
        NextReadingCommand.NotifyCanExecuteChanged();
    }

    private bool CanNavigate => IsPopup && !IsLoading && !IsSaving && !IsUndoingSave && !IsSwitchingSource;
    private bool HasPreviousReading => CanNavigate && _readingSession.CanMove(-1);
    private bool HasNextReading => CanNavigate && _readingSession.CanMove(1);

    [RelayCommand(CanExecute = nameof(HasPreviousReading))]
    private Task PreviousReadingAsync() => NavigateReadingAsync(-1);

    [RelayCommand(CanExecute = nameof(HasNextReading))]
    private Task NextReadingAsync() => NavigateReadingAsync(1);

    private Task NavigateReadingAsync(int delta)
    {
        if (!CanNavigate || !_readingSession.CanMove(delta)) return Task.CompletedTask;
        var entry = _readingSession.Move(delta);
        RefreshNavigation();
        var replay = StartLookupAsync(entry.Item.Capture, historyResult: entry.Item.Result);
        QueryCountText = entry.CountText;
        return replay;
    }

    public async Task RestoreHandoffAsync(MainWindowLookupHandoff handoff)
    {
        if (handoff.Result == null)
        {
            await StartLookupCoreAsync(handoff.Capture, handoff.WasForceAi, bypassCache: false, historyResult: null, restoredEdits: handoff.Edits, recordHistory: false).ConfigureAwait(true);
            return;
        }

        await StartLookupCoreAsync(handoff.Capture, handoff.WasForceAi, bypassCache: false, historyResult: handoff.Result, restoredEdits: handoff.Edits, recordHistory: false).ConfigureAwait(true);
        if (HasResult)
        {
            UpdateStructuredDetails(handoff.IsDetailsExpanded);
            IsMemoryHookExpanded = handoff.IsMemoryHookExpanded && !string.IsNullOrWhiteSpace(MemoryHook);
        }
    }

    private async Task StartLookupCoreAsync(
        CaptureResult capture,
        bool forceAi,
        bool bypassCache,
        TranslationResult? historyResult,
        LearningEdits? restoredEdits,
        bool recordHistory)
    {
        _sentenceCancellation?.Cancel();
        var keepEdits = restoredEdits != null || (_currentTranslation != null && _currentCapture?.SelectedText == capture.SelectedText
            && _currentCapture?.Sentence == capture.Sentence && _currentCapture?.SentenceOffset == capture.SentenceOffset
            && _currentCapture?.SourceUri == capture.SourceUri);
        var previousEdits = restoredEdits ?? (keepEdits ? new LearningEdits(
            EditDefinition != _currentTranslation?.Definition ? EditDefinition : null,
            EditTranslation != _currentTranslation?.ContextTranslation ? EditTranslation : null, LearningNote) : null);
        var previousSavedContext = HasSavedContext;
        var previousSaved = IsSaved;
        _lastForceAi = forceAi;
        OnPropertyChanged(nameof(CanUseAiFallback));
        Analysis = null;
        HasSavedContext = false;
        _savedDraft = null;
        _savedWordId = null;
        _savedOccurrenceId = null;
        IsTranslatingSentence = false;
        SentenceTranslationFailed = false;
        LastSentenceTranslationUsedAi = false;
        SentenceTranslationError = string.Empty;
        ++_lookupVersion;
        var oldSwitch = _switchCancellation;
        _switchCancellation = null;
        IsSwitchingSource = false;
        oldSwitch?.Cancel();
        var previousLookup = _lookupCancellation;
        var currentLookup = new CancellationTokenSource();
        _lookupCancellation = currentLookup;
        previousLookup?.Cancel();

        var previousTranslation = forceAi && _currentCapture != null &&
                                  string.Equals(_currentCapture.SelectedText, capture.SelectedText, StringComparison.OrdinalIgnoreCase)
            ? _currentTranslation
            : null;

        _currentCapture = capture;
        OnPropertyChanged(nameof(CanUseAiFallback));
        OnPropertyChanged(nameof(CaptureSourceSummary));
        EditDefinition = EditTranslation = LearningNote = string.Empty;
        SelectedText = capture.SelectedText;
        Word = capture.SelectedText;
        QueryCountText = string.Empty;
        ReadingHint = string.Empty;
        Reading = string.Empty;
        PartOfSpeech = string.Empty;
        PosGroups = null;
        DisplayPosGroups = null;
        CanExpandDetails = false;
        IsDetailsExpanded = false;
        IsMemoryHookExpanded = false;
        IsEditingDefinition = false;
        Definition = string.Empty;
        ContextTranslation = string.Empty;
        MemoryHook = null;
        _currentTranslation = null;
        IsLoading = true;
        HasResult = false;
        HasError = false;
        IsSaved = false;
        EncounterCount = 0;
        ClearSaveFeedback();
        CanUndoSave = false;
        _undoOccurrenceId = null;
        _restoreUndo = null;
        IsSaving = false;
        ++_actionVersion;
        ActionStatusText = string.Empty;
        OriginalSentence = capture.Sentence == capture.SelectedText ? string.Empty : capture.Sentence;
        UpdateOcrWordPicker(capture);
        CanSave = false;
        StatusText = forceAi ? "正在结合语境生成 AI 详解…" : "正在查询词典与翻译…";

        TranslationResult? displayedPreview = null;
        try
        {
            var progress = new Progress<TranslationResult>(partial =>
            {
                if (!ReferenceEquals(_lookupCancellation, currentLookup) || currentLookup.IsCancellationRequested || _currentTranslation != null) return;
                if (partial.Source == LookupSource.OpenDictionary) displayedPreview = partial;
                Word = partial.Word;
                Reading = partial.Reading;
                PartOfSpeech = partial.PartOfSpeech;
                Definition = partial.Definition;
                if (EditTranslation == ContextTranslation)
                    EditTranslation = partial.ContextTranslation;
                ContextTranslation = partial.ContextTranslation;
                Analysis = partial.Analysis;
                Source = partial.Source;
                ReadingHint = partial.ReadingHint;
                PosGroups = partial.PosGroups;
                UpdateStructuredDetails(expanded: false);
                HasResult = true;
            });
            var result = historyResult ?? (_lookupService is IStreamingLookupService streaming
                ? await streaming.LookupStreamingAsync(capture, forceAi, progress, bypassCache, currentLookup.Token).ConfigureAwait(true)
                : await _lookupService.LookupAsync(capture, forceAi, currentLookup.Token).ConfigureAwait(true));
            if (!ReferenceEquals(_lookupCancellation, currentLookup))
                return;

            if (previousTranslation != null)
            {
                result = result with
                {
                    Reading = !string.IsNullOrWhiteSpace(result.Reading) ? result.Reading : previousTranslation.Reading,
                    MemoryHook = !string.IsNullOrWhiteSpace(result.MemoryHook) ? result.MemoryHook : previousTranslation.MemoryHook,
                    PosGroups = result.PosGroups is { Count: > 0 } ? result.PosGroups : previousTranslation.PosGroups
                };
            }

            displayedPreview = null;
            _currentTranslation = result;

            Word = result.Word;
            Reading = result.Reading;
            PartOfSpeech = result.PartOfSpeech;
            Definition = result.Definition;
            ContextTranslation = result.ContextTranslation;
            MemoryHook = result.MemoryHook;
            Analysis = result.Analysis;
            EditDefinition = previousEdits?.Definition ?? result.Definition;
            EditTranslation = previousEdits?.ContextTranslation ?? result.ContextTranslation;
            LearningNote = previousEdits?.Note ?? string.Empty;
            Source = result.Source;
            ReadingHint = result.ReadingHint;
            PosGroups = result.PosGroups;
            UpdateStructuredDetails(expanded: false);

            var collectionVersion = _collectionVersion;
            HasResult = true;
            CanSave = true;
            var reading = IsPopup && historyResult == null && !bypassCache
                ? _readingSession.Remember(new QueryHistoryItem(capture, result))
                : null;
            if (reading != null) RefreshNavigation();
            if (recordHistory && _history != null)
            {
                try
                {
                    var count = await _history.RecordAndCountAsync(capture, result, currentLookup.Token);
                    if (!ReferenceEquals(_lookupCancellation, currentLookup)) return;
                    QueryCountText = count > 1 ? $"已查 {count} 次" : string.Empty;
                    if (reading != null) reading.CountText = QueryCountText;
                    HistoryRecorded?.Invoke();
                }
                catch (Exception) when (!currentLookup.IsCancellationRequested) { }
                if (!ReferenceEquals(_lookupCancellation, currentLookup)) return;
            }
            // A save or undo on the visible result takes precedence over the earlier library read.
            if (collectionVersion != _collectionVersion) return;
            var snapshot = await FetchSavedOccurrenceStateAsync(capture, result, currentLookup.Token).ConfigureAwait(true);
            if (!ReferenceEquals(_lookupCancellation, currentLookup) || collectionVersion != _collectionVersion
                || snapshot.QueryFailed) return;
            ApplySavedOccurrenceSnapshot(snapshot, result, previousEdits);
        }
        catch (OperationCanceledException) when (currentLookup.IsCancellationRequested)
        {
            // A newer lookup replaced this one, or the window was closed.
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_lookupCancellation, currentLookup))
            {
                HasError = true;
                HasResult = false;
                CanSave = false;
                ErrorMessage = ex.Message;
                if (previousTranslation != null && keepEdits)
                {
                    _currentTranslation = previousTranslation;
                    Word = previousTranslation.Word;
                    Reading = previousTranslation.Reading;
                    PartOfSpeech = previousTranslation.PartOfSpeech;
                    Definition = previousTranslation.Definition;
                    ContextTranslation = previousTranslation.ContextTranslation;
                    MemoryHook = previousTranslation.MemoryHook;
                    ReadingHint = previousTranslation.ReadingHint;
                    PosGroups = previousTranslation.PosGroups;
                    Analysis = previousTranslation.Analysis;
                    Source = previousTranslation.Source;
                    EditDefinition = previousEdits?.Definition ?? previousTranslation.Definition;
                    EditTranslation = previousEdits?.ContextTranslation ?? previousTranslation.ContextTranslation;
                    LearningNote = previousEdits?.Note ?? string.Empty;
                    HasSavedContext = previousSavedContext;
                    IsSaved = previousSaved;
                    HasResult = true;
                    CanSave = true;
                    UpdateStructuredDetails(false);
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_lookupCancellation, currentLookup))
            {
                _lookupCancellation = null;
                IsLoading = false;
            }
            // The reader may have moved on after seeing the offline result.
            var savePreview = currentLookup.IsCancellationRequested && recordHistory;
            currentLookup.Dispose();
            if (savePreview && displayedPreview != null && _history != null)
            {
                try { await _history.RecordAsync(capture, displayedPreview).ConfigureAwait(true); }
                catch (Exception ex) { Debug.WriteLine($"Preview history unavailable: {ex.GetType().Name}"); }
            }
        }
    }

    private sealed record SavedOccurrenceSnapshot(
        string? WordId, int EncounterCount, Occurrence? Saved, bool QueryFailed = false);

    private async Task<SavedOccurrenceSnapshot> FetchSavedOccurrenceStateAsync(
        CaptureResult capture,
        TranslationResult result,
        CancellationToken ct)
    {
        try
        {
            var existing = await _wordRepository.FindWordAsync(result.Word, ct).ConfigureAwait(true);
            if (existing == null)
                return new SavedOccurrenceSnapshot(null, 0, null);

            var contexts = await _wordRepository.GetOccurrencesByWordIdAsync(existing.Id, ct).ConfigureAwait(true);
            var targetSentence = string.IsNullOrWhiteSpace(capture.Sentence) ? capture.SelectedText : capture.Sentence;
            var saved = contexts.FirstOrDefault(o => o.SelectedText == capture.SelectedText
                && o.Sentence == targetSentence
                && o.SelectionOffset == capture.SentenceOffset && o.SourceUri == capture.SourceUri);

            return new SavedOccurrenceSnapshot(existing.Id, contexts.Count, saved);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new SavedOccurrenceSnapshot(null, 0, null, QueryFailed: true);
        }
    }

    private void ApplySavedOccurrenceSnapshot(
        SavedOccurrenceSnapshot snapshot,
        TranslationResult result,
        LearningEdits? previousEdits)
    {
        IsSaved = snapshot.WordId != null;
        _savedWordId = snapshot.WordId;
        EncounterCount = snapshot.EncounterCount;
        HasSavedContext = snapshot.Saved != null;
        _savedOccurrenceId = snapshot.Saved?.Id;
        if (snapshot.Saved is not { } saved)
        {
            _savedDraft = null;
            CanSave = true;
            return;
        }

        // A sentence translated after lookup is stored on the occurrence, separately from manual edits.
        var translation = string.IsNullOrWhiteSpace(result.ContextTranslation)
            ? saved.ContextTranslation : result.ContextTranslation;
        var savedDefinition = saved.Edits?.Definition ?? result.Definition;
        var savedTranslation = saved.Edits?.ContextTranslation ?? translation;
        _savedDraft = new LearningEdits(savedDefinition, savedTranslation, saved.Note);

        // Merge only untouched fields. Editing and sentence translation can finish before the read.
        if (string.IsNullOrWhiteSpace(ContextTranslation) && !string.IsNullOrWhiteSpace(translation))
        {
            ContextTranslation = translation;
            _currentTranslation = result with { ContextTranslation = translation };
        }
        if (previousEdits?.Definition == null && EditDefinition == result.Definition)
            EditDefinition = savedDefinition;
        if (previousEdits?.ContextTranslation == null && EditTranslation == result.ContextTranslation)
            EditTranslation = savedTranslation;
        if (previousEdits == null && LearningNote.Length == 0)
            LearningNote = saved.Note;

        RefreshSaveAvailability();
    }

    public void CancelLookup()
    {
        ++_lookupVersion;
        _sentenceCancellation?.Cancel();
        IsTranslatingSentence = false;
        IsLoading = false;
        OcrPreview = null;
        var switchCts = _switchCancellation;
        _switchCancellation = null;
        IsSwitchingSource = false;
        switchCts?.Cancel();
        var lookup = _lookupCancellation;
        _lookupCancellation = null;
        lookup?.Cancel();
    }

    [RelayCommand(AllowConcurrentExecutions = true, CanExecute = nameof(CanExecuteSwitchDictionarySource))]
    private async Task SwitchDictionarySourceAsync()
    {
        if (!CanExecuteSwitchDictionarySource() || _currentCapture is not { } capture)
            return;

        var targetSource = Source == LookupSource.OnlineDictionary
            ? LookupSource.OpenDictionary
            : LookupSource.OnlineDictionary;

        var version = _lookupVersion;
        var collectionVersion = _collectionVersion;
        var previousCanSave = CanSave;
        var oldSwitch = _switchCancellation;
        using var switchCts = new CancellationTokenSource();
        _switchCancellation = switchCts;
        oldSwitch?.Cancel();
        CanSave = false;
        IsSwitchingSource = true;

        try
        {
            var switched = await _lookupService.LookupWithSourceAsync(
                capture, targetSource, bypassCache: false, switchCts.Token).ConfigureAwait(true);

            if (version != _lookupVersion || collectionVersion != _collectionVersion || !ReferenceEquals(_switchCancellation, switchCts))
                return;

            if (switched == null)
            {
                CanSave = previousCanSave;
                _ = ShowActionStatusAsync(targetSource == LookupSource.OnlineDictionary
                    ? "有道词典暂未收录该词条"
                    : "本地离线词典未安装或未收录");
                return;
            }

            var snapshot = await FetchSavedOccurrenceStateAsync(capture, switched, switchCts.Token).ConfigureAwait(true);
            if (version != _lookupVersion || collectionVersion != _collectionVersion || !ReferenceEquals(_switchCancellation, switchCts))
                return;

            // Translation may have completed while the library was being read.
            if (string.IsNullOrWhiteSpace(switched.ContextTranslation) && !string.IsNullOrWhiteSpace(ContextTranslation))
                switched = switched with { ContextTranslation = ContextTranslation };

            var hasCustomDefinition = HasCustomDefinition;
            var previousTranslation = _currentTranslation?.ContextTranslation ?? ContextTranslation;
            var hasCustomTranslation = !string.IsNullOrWhiteSpace(EditTranslation)
                && !string.Equals(EditTranslation, previousTranslation, StringComparison.Ordinal);

            LearningEdits? preservedEdits = hasCustomDefinition || hasCustomTranslation || !string.IsNullOrWhiteSpace(LearningNote)
                ? new LearningEdits(
                    hasCustomDefinition ? EditDefinition : null,
                    hasCustomTranslation ? EditTranslation : null,
                    LearningNote)
                : null;

            _currentTranslation = switched;
            ClearSaveFeedback();
            _undoOccurrenceId = null;
            _restoreUndo = null;
            CanUndoSave = false;
            Word = switched.Word;
            Reading = switched.Reading;
            PartOfSpeech = switched.PartOfSpeech;
            Definition = switched.Definition;
            ContextTranslation = switched.ContextTranslation;
            MemoryHook = switched.MemoryHook;
            Analysis = switched.Analysis;
            EditDefinition = preservedEdits?.Definition ?? switched.Definition;
            EditTranslation = preservedEdits?.ContextTranslation ?? switched.ContextTranslation;
            Source = switched.Source;
            ReadingHint = switched.ReadingHint;
            PosGroups = switched.PosGroups;
            UpdateStructuredDetails(expanded: IsDetailsExpanded);
            ApplySavedOccurrenceSnapshot(snapshot, switched, preservedEdits);
        }
        catch (OperationCanceledException) when (switchCts.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (version == _lookupVersion && ReferenceEquals(_switchCancellation, switchCts))
            {
                CanSave = previousCanSave;
                _ = ShowActionStatusAsync($"切换词典失败：{ex.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(_switchCancellation, switchCts))
            {
                _switchCancellation = null;
                IsSwitchingSource = false;
                RefreshSaveAvailability();
            }
        }
    }

    [RelayCommand]
    private void ToggleEditDefinition()
    {
        if (IsMiniMode) ExpandToFull();
        IsEditingDefinition = !IsEditingDefinition;
    }

    [RelayCommand]
    private Task TranslateSentenceAsync() => TranslateSentenceCoreAsync(useAi: SentenceTranslationFailed && LastSentenceTranslationUsedAi);

    [RelayCommand]
    private Task UseAiSentenceTranslationAsync() => TranslateSentenceCoreAsync(useAi: true);

    private async Task TranslateSentenceCoreAsync(bool useAi)
    {
        if (IsTranslatingSentence || string.IsNullOrWhiteSpace(OriginalSentence))
            return;

        var version = _lookupVersion;
        var targetSentence = OriginalSentence;
        var targetSelection = SelectedText;
        var translationAtStart = EditTranslation;
        using var cancellation = new CancellationTokenSource();
        _sentenceCancellation = cancellation;
        IsTranslatingSentence = true;
        SentenceTranslationFailed = false;
        LastSentenceTranslationUsedAi = useAi;
        SentenceTranslationError = string.Empty;
        try
        {
            var translated = useAi
                ? await _lookupService.TranslateSentenceWithAiAsync(targetSentence, targetSelection, cancellation.Token).ConfigureAwait(true)
                : await _lookupService.TranslateSentenceAsync(targetSentence, targetSelection, cancellation.Token).ConfigureAwait(true);
            if (version != _lookupVersion)
                return;
            if (string.IsNullOrWhiteSpace(translated))
                throw new InvalidOperationException(useAi ? "AI 翻译未返回结果。" : "在线快译未返回结果。请重试，或改用 AI。");

            if (EditTranslation != translationAtStart)
            {
                ActionStatusText = "译文草稿已修改，未覆盖你的输入。";
                return;
            }

            ContextTranslation = translated.Trim();
            EditTranslation = translated.Trim();
            if (_currentTranslation != null)
            {
                _currentTranslation = _currentTranslation with { ContextTranslation = translated.Trim() };
            }
            if (IsSaved && !IsSaving && !IsSwitchingSource)
            {
                CanSave = true;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (version == _lookupVersion)
            {
                SentenceTranslationFailed = true;
                SentenceTranslationError = $"{(useAi ? "AI 翻译" : "在线快译")}失败：{ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(_sentenceCancellation, cancellation)) _sentenceCancellation = null;
            if (version == _lookupVersion)
            {
                IsTranslatingSentence = false;
            }
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanSave || IsSwitchingSource || IsUndoingSave || _currentCapture == null || _currentTranslation == null)
            return;

        CanSave = false;
        IsSaving = true;
        ClearSaveFeedback();
        var wasSaved = IsSaved;
        var hadSavedContext = HasSavedContext;
        var savedDraft = new LearningEdits(EditDefinition, EditTranslation, LearningNote);
        var collectionVersion = ++_collectionVersion;
        var version = _lookupVersion;

        try
        {
            if (string.IsNullOrWhiteSpace(EditDefinition)) throw new InvalidOperationException("释义不能为空。");
            var edits = new LearningEdits(
                EditDefinition != _currentTranslation.Definition ? EditDefinition.Trim() : null,
                EditTranslation != _currentTranslation.ContextTranslation ? EditTranslation.Trim() : null,
                LearningNote.Trim());
            var cmd = new SaveCardCommand(_currentCapture, _currentTranslation, edits, HasSavedContext);
            var (savedWord, occ, syncJob) = await _wordRepository.SaveAsync(cmd).ConfigureAwait(true);
            var ankiStatusText = AnkiSaveFeedback.Notify(syncJob, _settingsService.Current.Anki.Enabled, _syncQueue);
            NotifyCollectionSaved();
            if (version != _lookupVersion) return;

            IsSaved = true;
            HasSavedContext = true;
            _encounterCountBeforeCollection = EncounterCount;
            if (occ.WasCreated || occ.RestoreUndo != null) EncounterCount = Math.Max(1, EncounterCount + 1);
            else if (EncounterCount == 0) EncounterCount = 1;
            _savedWordId = savedWord.Id;
            _savedOccurrenceId = occ.Id;
            _savedDraft = savedDraft;
            _wasSavedBeforeCollection = wasSaved;
            _restoreUndo = occ.RestoreUndo;
            _undoOccurrenceId = occ.WasCreated || _restoreUndo != null ? occ.Id : null;
            CanUndoSave = _undoOccurrenceId != null;
            IsSaving = false;
            RefreshSaveAvailability();
            if (!CanSave) IsEditingDefinition = false;
            SaveConfirmation = _restoreUndo != null ? "已重新收藏这条语境"
                : hadSavedContext ? "已更新当前语境" : wasSaved ? "已新增语境记录" : "已存入生词库";
            SyncStatusText = ankiStatusText;

            if (_settingsService.Current.Ui.ClosePopupAfterSave && !KeepOpenAfterSave &&
                collectionVersion == _collectionVersion && !CanSave && !IsUndoingSave && SavedForDismissal != null)
            {
                try
                {
                    SavedForDismissal.Invoke();
                    RequestClose?.Invoke();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Could not show save notice: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            if (version != _lookupVersion) return;
            IsSaving = false;
            CanSave = true;
            SaveFailed = true;
            SaveFeedback = $"保存失败：{ex.Message}";
        }
    }

    private void NotifyCollectionSaved()
    {
        try { _wordCollectionEvents.NotifyWordSaved(); }
        catch (Exception ex) { Debug.WriteLine($"Could not refresh the library after a local change ({ex.GetType().Name})."); }
    }

    [RelayCommand]
    private async Task UndoSaveAsync()
    {
        if (!CanUndoSave || _undoOccurrenceId == null || IsUndoingSave || IsSaving || IsSwitchingSource) return;
        var id = _undoOccurrenceId;
        var restoreUndo = _restoreUndo;
        ++_collectionVersion;
        var version = _lookupVersion;
        IsUndoingSave = true;
        try
        {
            if (restoreUndo == null)
                await _wordRepository.UndoNewOccurrenceAsync(id).ConfigureAwait(true);
            else
                await _wordRepository.UndoRestoredOccurrenceAsync(id, restoreUndo).ConfigureAwait(true);
            NotifyCollectionSaved();
            if (version != _lookupVersion) return;
            CanUndoSave = false;
            _undoOccurrenceId = null;
            _restoreUndo = null;
            _savedOccurrenceId = null;
            if (!_wasSavedBeforeCollection) _savedWordId = null;
            IsSaved = _wasSavedBeforeCollection;
            HasSavedContext = false;
            EncounterCount = _encounterCountBeforeCollection;
            _savedDraft = null;
            CanSave = true;
            ClearSaveFeedback();
            SaveFeedback = "已撤销收藏";
            SyncStatusText = _settingsService.Current.Anki.Enabled
                ? "Anki：若卡片已同步，撤销本地收藏不会删除 Anki 中的卡片。"
                : string.Empty;
        }
        catch (Exception ex)
        {
            if (version == _lookupVersion) SaveFeedback = $"撤销失败：{ex.Message}";
        }
        finally { IsUndoingSave = false; }
    }

    [RelayCommand]
    private async Task QuickFallbackAsync()
    {
        if (_currentCapture != null)
            await StartLookupAsync(_currentCapture, forceAi: false, bypassCache: true).ConfigureAwait(true);
    }

    private bool CanForceAi() => _currentCapture != null && (HasResult || HasError)
        && !IsLoading && !IsSwitchingSource && !IsSaving && !IsUndoingSave;

    [RelayCommand(CanExecute = nameof(CanForceAi))]
    private async Task ForceAiAsync()
    {
        if (_currentCapture is not { } capture || !CanForceAi()) return;
        ExpandToFull();
        await StartLookupAsync(capture, forceAi: true, bypassCache: true).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RetryAsync()
    {
        if (_currentCapture != null)
        {
            await StartLookupAsync(_currentCapture, forceAi: _lastForceAi, bypassCache: true).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void ToggleDetails()
    {
        UpdateStructuredDetails(!IsDetailsExpanded);
    }

    private void UpdateStructuredDetails(bool expanded)
    {
        var groups = PosGroups?.Where(group => group.Meanings.Count > 0 || !string.IsNullOrWhiteSpace(group.Summary))
            .Select(group => group with { Meanings = group.Meanings.OrderBy(m => m.PriorityRank).ToList() }).ToList();
        DisplayPosGroups = groups;
        var count = groups?.Sum(group => group.Meanings.Count) ?? 0;
        CanExpandDetails = count > 0;
        IsDetailsExpanded = expanded && CanExpandDetails;
        DetailsToggleText = IsDetailsExpanded ? "收起完整释义" : $"完整释义（{count}）";
    }

    [RelayCommand]
    private void Close()
    {
        RequestClose?.Invoke();
    }

    [RelayCommand]
    private void OpenInMain()
    {
        var query = IsSaved && !string.IsNullOrWhiteSpace(Word) ? Word : SelectedText;
        if (string.IsNullOrWhiteSpace(query)) return;
        if (_currentCapture != null)
        {
            var hasCompletedResult = HasResult && _currentTranslation != null;
            LearningEdits? edits = hasCompletedResult
                ? new LearningEdits(
                    EditDefinition != _currentTranslation!.Definition ? EditDefinition : null,
                    EditTranslation != _currentTranslation.ContextTranslation ? EditTranslation : null,
                    LearningNote)
                : !string.IsNullOrWhiteSpace(LearningNote)
                    ? new LearningEdits(null, null, LearningNote)
                    : null;
            var hasUnsavedEdits = hasCompletedResult && CanSave && (
                HasSavedContext
                || edits?.Definition != null
                || edits?.ContextTranslation != null
                || !string.IsNullOrWhiteSpace(edits?.Note));
            var handoff = new MainWindowLookupHandoff(
                _currentCapture,
                _currentTranslation,
                edits,
                IsSaved,
                HasSavedContext,
                hasUnsavedEdits,
                _savedWordId,
                _savedOccurrenceId,
                IsDetailsExpanded,
                IsMemoryHookExpanded,
                _lastForceAi);
            OpenInMainHandoffRequested?.Invoke(handoff);
        }
        OpenInMainRequested?.Invoke(query, IsSaved);
    }

    [RelayCommand]
    private void Speak()
    {
        ++_actionVersion;
        ActionStatusText = string.Empty;

        try
        {
            var text = !string.IsNullOrWhiteSpace(Word) ? Word : SelectedText;
            _speechService.Speak(text);
        }
        catch (Exception ex)
        {
            ActionStatusText = $"无法朗读：{ex.Message}";
        }
    }

    [RelayCommand]
    private void CopyResult()
    {
        if (!HasResult)
            return;

        var heading = string.Join(" ", new[] { Word, Reading, PartOfSpeech }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        var lines = new List<string> { heading, Definition };
        if (!string.IsNullOrWhiteSpace(EditTranslation)
            && !string.Equals(EditTranslation.Trim(), Definition.Trim(), StringComparison.Ordinal))
        {
            lines.Add(EditTranslation);
        }

        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, lines.Where(line => !string.IsNullOrWhiteSpace(line))));
            _ = ShowActionStatusAsync("已复制到剪贴板");
        }
        catch (Exception ex)
        {
            ++_actionVersion;
            ActionStatusText = $"复制失败：{ex.Message}";
        }
    }
}

public sealed record MainWindowLookupHandoff(
    CaptureResult Capture,
    TranslationResult? Result,
    LearningEdits? Edits,
    bool IsSaved,
    bool HasSavedContext,
    bool HasUnsavedEdits,
    string? SavedWordId,
    string? SavedOccurrenceId,
    bool IsDetailsExpanded,
    bool IsMemoryHookExpanded,
    bool WasForceAi)
{
    public bool ShouldOpenInLibrary => IsSaved && HasSavedContext && !HasUnsavedEdits;
}
