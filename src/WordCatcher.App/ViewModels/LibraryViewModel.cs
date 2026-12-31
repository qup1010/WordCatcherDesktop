using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Diagnostics;
using WordCatcher.Core.Enums;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using WordCatcher.App.Services;
using WordCatcher.Core.Algorithms;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;
using WordCatcher.Core.Services;

namespace WordCatcher.App.ViewModels;

public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly IWordRepository _wordRepository;
    private readonly ISpeechService? _speechService;
    private readonly IWebDavSyncService? _webDavSyncService;
    private readonly ILookupService? _lookupService;
    private readonly string? _preferencesPath;
    public ObservableCollection<Word> SelectedWords { get; } = new();
    [ObservableProperty] private int _matchingWordCount;
    public string ResultCountText => HasMore ? $"{MatchingWordCount} 个词条 · 已显示 {Words.Count}" : $"{MatchingWordCount} 个词条";
    public int ActiveFilterCount => (SelectedFilterIndex > 0 ? 1 : 0) + (!string.IsNullOrWhiteSpace(SourceFilter) ? 1 : 0);
    public bool HasActiveFilters => ActiveFilterCount > 0;
    public string FilterButtonText => ActiveFilterCount > 0 ? $"筛选 · {ActiveFilterCount}" : "筛选";
    public string FilterTagText => SelectedFilterIndex is > 0 and < 6 ? new[] { "", "待同步", "同步失败", "最近 7 天收藏", "有备注", "无备注" }[SelectedFilterIndex] + " ×" : string.Empty;
    public string SourceTagText => string.IsNullOrWhiteSpace(SourceFilter) ? string.Empty : SourceFilter.Trim() + " ×";
    private void RefreshFilterLabels()
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(FilterButtonText));
        OnPropertyChanged(nameof(FilterTagText));
        OnPropertyChanged(nameof(SourceTagText));
    }
    [RelayCommand] private void ClearStatusFilter() => SelectedFilterIndex = 0;
    [RelayCommand] private void ClearSourceFilter() => SourceFilter = string.Empty;
    partial void OnMatchingWordCountChanged(int value) => OnPropertyChanged(nameof(ResultCountText));
    [ObservableProperty] private int _selectedSortIndex;
    [ObservableProperty] private string _sourceFilter = string.Empty;
    partial void OnSelectedSortIndexChanged(int value) => _ = SearchAsync();
    partial void OnSourceFilterChanged(string value) { RefreshFilterLabels(); if (!_isFocusingWord) OnSearchQueryChanged(SearchQuery); }
    public string BatchSelectionText => $"已选 {SelectedWords.Count} 个 · Ctrl / Shift 多选";
    public bool HasMultipleSelectedWords => SelectedWords.Count > 1;
    public string StartReviewButtonText => HasMultipleSelectedWords ? $"复习所选 ({SelectedWords.Count})" : "卡片复习";
    public void SetSelectedWords(IEnumerable<Word> words)
    {
        SelectedWords.Clear();
        foreach (var word in words) SelectedWords.Add(word);
        OnPropertyChanged(nameof(BatchSelectionText));
        OnPropertyChanged(nameof(HasMultipleSelectedWords));
        OnPropertyChanged(nameof(StartReviewButtonText));
        DeleteSelectedCommand.NotifyCanExecuteChanged();
    }
    private const int PageSize = 100;
    private int _loadVersion;
    private int _occurrenceVersion;
    private string? _pendingFocusWordId;
    private string? _pendingOccurrenceId;
    private CancellationTokenSource? _searchDelay;
    private bool _isFocusingWord;
    private bool _refreshPending;

    [ObservableProperty] private Occurrence? _editingOccurrence;
    [ObservableProperty] private string _contextDefinition = string.Empty;
    [ObservableProperty] private string _contextTranslation = string.Empty;
    [ObservableProperty] private string _contextNote = string.Empty;
    [ObservableProperty] private bool _isSavingContext;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContextSentenceButtonText))]
    [NotifyPropertyChangedFor(nameof(CanUseAiContextSentence))]
    private bool _isTranslatingContextSentence;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContextSentenceButtonText))]
    [NotifyPropertyChangedFor(nameof(CanUseAiContextSentence))]
    private bool _contextSentenceTranslationFailed;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContextSentenceButtonText))]
    [NotifyPropertyChangedFor(nameof(CanUseAiContextSentence))]
    private bool _lastContextSentenceUsedAi;
    private Occurrence? _lastContextSentenceOccurrence;
    private bool _lastContextSentenceFromEditor;
    public string ContextSentenceButtonText => IsTranslatingContextSentence
        ? "翻译中…"
        : ContextSentenceTranslationFailed
            ? LastContextSentenceUsedAi ? "重试 AI" : "重试快译"
            : "翻译原句";
    public bool CanUseAiContextSentence => ContextSentenceTranslationFailed && !LastContextSentenceUsedAi && !IsTranslatingContextSentence;
    public bool ShowContextSentenceActions => ContextSentenceTranslationFailed && !IsEditingContext;
    public bool IsEditingContext => EditingOccurrence != null;
    public bool CanUseLibraryHeaderActions => !IsEditing && !IsEditingContext && !IsReviewMode && !IsPreparingReview;
    public bool CanInteractWithWordList => !IsEditing && !IsReviewMode && !IsPreparingReview;
    partial void OnEditingOccurrenceChanged(Occurrence? value)
    {
        OnPropertyChanged(nameof(IsEditingContext));
        OnPropertyChanged(nameof(CanUseLibraryHeaderActions));
        OnPropertyChanged(nameof(ShowContextSentenceActions));
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        DeleteWordCommand.NotifyCanExecuteChanged();
        UndoDeleteCommand.NotifyCanExecuteChanged();
        RefreshAfterEditing();
    }
    partial void OnIsSavingContextChanged(bool value)
    {
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        DeleteWordCommand.NotifyCanExecuteChanged();
        UndoDeleteCommand.NotifyCanExecuteChanged();
        RefreshAfterEditing();
    }

    private void RefreshAfterEditing()
    {
        if (!IsEditing && !IsEditingContext && !IsSavingContext && !IsChangingCollection && _refreshPending)
        {
            _refreshPending = false;
            _ = LoadWordsAsync();
        }
    }

    // ── 遮挡释义 & 卡片自测复习模式 ──────────────────────────────────────────
    private readonly List<(Word Word, Occurrence? Occurrence)> _reviewItems = new();
    private readonly HashSet<(string WordId, string? OccurrenceId)> _markedAgainKeys = new();
    private HighlightedSentenceParts _reviewPromptParts = new(string.Empty, string.Empty, string.Empty);
    [ObservableProperty] private bool _isDefinitionMasked;
    private CancellationTokenSource? _reviewPreparation;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseLibraryHeaderActions))]
    [NotifyPropertyChangedFor(nameof(CanInteractWithWordList))]
    [NotifyCanExecuteChangedFor(nameof(CancelReviewPreparationCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartReviewCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteWordCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(UndoDeleteCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartEditCommand))]
    private bool _isPreparingReview;
    [ObservableProperty] private string _reviewPreparationText = string.Empty;
    [ObservableProperty] private bool _isReviewMode;
    [ObservableProperty] private bool _isReviewCompleted;
    [ObservableProperty] private bool _isAnswerRevealed;
    [ObservableProperty] private int _reviewIndex;
    [ObservableProperty] private string _reviewScopeLabel = string.Empty;

    private static (string WordId, string? OccurrenceId) ReviewKey((Word Word, Occurrence? Occurrence) item)
        => (item.Word.Id, item.Occurrence?.Id);

    public int ReviewTotal => _reviewItems.Count;
    public Word? CurrentReviewWord => !IsReviewCompleted && _reviewItems.Count > 0 && ReviewIndex >= 0 && ReviewIndex < _reviewItems.Count ? _reviewItems[ReviewIndex].Word : null;
    public Occurrence? CurrentReviewOccurrence => !IsReviewCompleted && _reviewItems.Count > 0 && ReviewIndex >= 0 && ReviewIndex < _reviewItems.Count ? _reviewItems[ReviewIndex].Occurrence : null;
    public string ReviewProgressText => ReviewTotal > 0 ? $"{Math.Min(ReviewIndex + 1, ReviewTotal)} / {ReviewTotal}" : "0 / 0";
    public bool IsActiveReviewCard => IsReviewMode && !IsReviewCompleted;
    public bool CanGoPrevReviewCard => IsReviewMode && (IsReviewCompleted || ReviewIndex > 0);
    public bool IsLastReviewCard => IsReviewMode && !IsReviewCompleted && ReviewTotal > 0 && ReviewIndex >= ReviewTotal - 1;
    public string NextReviewButtonText => IsLastReviewCard ? "完成本轮" : "下一张";
    public int MarkedAgainCount => _markedAgainKeys.Count;
    public bool HasMarkedAgainItems => _markedAgainKeys.Count > 0;
    public bool IsCurrentReviewMarkedAgain => CurrentReviewWord is { } word
        && _markedAgainKeys.Contains((word.Id, CurrentReviewOccurrence?.Id));
    public string MarkAgainButtonText => IsCurrentReviewMarkedAgain ? "已标需再练" : "需再练";
    public string MarkedAgainBadgeText => HasMarkedAgainItems ? $"需再练 {MarkedAgainCount}" : string.Empty;
    public string ReviewCompletionSummary => HasMarkedAgainItems
        ? $"已完成本轮 {ReviewTotal} 张卡片复习，其中 {MarkedAgainCount} 张标记为「需再练」。"
        : $"已完成本轮 {ReviewTotal} 张卡片复习。";
    public string PracticeMarkedButtonText => $"只练需再练 ({MarkedAgainCount})";
    public string ReviewPromptSentence => !string.IsNullOrWhiteSpace(CurrentReviewOccurrence?.Sentence)
        ? CurrentReviewOccurrence!.Sentence
        : CurrentReviewWord?.DisplayWord ?? string.Empty;
    public string ReviewPromptPrefix => _reviewPromptParts.Prefix;
    public string ReviewPromptHighlight => _reviewPromptParts.Highlight;
    public string ReviewPromptSuffix => _reviewPromptParts.Suffix;
    public bool HasReviewPromptHighlight => _reviewPromptParts.HasHighlight;
    public string ReviewFallbackTargetWord => IsActiveReviewCard && !HasReviewPromptHighlight
        ? ReviewEffectiveExpression
        : string.Empty;
    public string ReviewEffectiveExpression => !string.IsNullOrWhiteSpace(CurrentReviewOccurrence?.Expression)
        ? CurrentReviewOccurrence!.Expression
        : CurrentReviewWord?.DisplayWord ?? string.Empty;
    public string ReviewEffectiveDefinition => !string.IsNullOrWhiteSpace(CurrentReviewOccurrence?.Definition)
        ? CurrentReviewOccurrence!.Definition
        : CurrentReviewWord?.Definition ?? string.Empty;
    public string ReviewEffectiveTranslation => CurrentReviewOccurrence?.Translation ?? string.Empty;
    public string ReviewEffectiveNote => CurrentReviewOccurrence?.Note ?? string.Empty;
    public string ReviewEffectiveKeyExplanation => CurrentReviewOccurrence?.KeyExplanation ?? string.Empty;
    public string ReviewEffectiveUsageNote => CurrentReviewOccurrence?.UsageNote ?? string.Empty;
    public string ReviewEffectiveExample => CurrentReviewOccurrence?.Example ?? string.Empty;
    public string ReviewEffectiveExampleTranslation => CurrentReviewOccurrence?.ExampleTranslation ?? string.Empty;
    public string ReviewSourceSummary => CurrentReviewOccurrence?.SourceSummary ?? string.Empty;

    private HighlightedSentenceParts ComputeReviewPromptParts()
    {
        var sentence = ReviewPromptSentence;
        if (string.IsNullOrEmpty(sentence))
            return new HighlightedSentenceParts(string.Empty, string.Empty, string.Empty);

        var occurrence = CurrentReviewOccurrence;
        var word = CurrentReviewWord;
        var preferredOffset = occurrence != null && !string.IsNullOrWhiteSpace(occurrence.Sentence)
            ? occurrence.SelectionOffset
            : -1;

        return SentenceHighlightResolver.Split(
            sentence,
            [
                occurrence?.SelectedText,
                occurrence?.Expression,
                word?.DisplayWord,
                word?.NormalizedWord
            ],
            preferredOffset);
    }

    private void NotifyReviewPropertiesChanged()
    {
        _reviewPromptParts = ComputeReviewPromptParts();
        OnPropertyChanged(nameof(ReviewTotal));
        OnPropertyChanged(nameof(CurrentReviewWord));
        OnPropertyChanged(nameof(CurrentReviewOccurrence));
        OnPropertyChanged(nameof(ReviewProgressText));
        OnPropertyChanged(nameof(IsActiveReviewCard));
        OnPropertyChanged(nameof(CanGoPrevReviewCard));
        OnPropertyChanged(nameof(IsLastReviewCard));
        OnPropertyChanged(nameof(NextReviewButtonText));
        OnPropertyChanged(nameof(MarkedAgainCount));
        OnPropertyChanged(nameof(HasMarkedAgainItems));
        OnPropertyChanged(nameof(IsCurrentReviewMarkedAgain));
        OnPropertyChanged(nameof(MarkAgainButtonText));
        OnPropertyChanged(nameof(MarkedAgainBadgeText));
        OnPropertyChanged(nameof(ReviewCompletionSummary));
        OnPropertyChanged(nameof(PracticeMarkedButtonText));
        OnPropertyChanged(nameof(ReviewPromptSentence));
        OnPropertyChanged(nameof(ReviewPromptPrefix));
        OnPropertyChanged(nameof(ReviewPromptHighlight));
        OnPropertyChanged(nameof(ReviewPromptSuffix));
        OnPropertyChanged(nameof(HasReviewPromptHighlight));
        OnPropertyChanged(nameof(ReviewFallbackTargetWord));
        OnPropertyChanged(nameof(ReviewEffectiveExpression));
        OnPropertyChanged(nameof(ReviewEffectiveDefinition));
        OnPropertyChanged(nameof(ReviewEffectiveTranslation));
        OnPropertyChanged(nameof(ReviewEffectiveNote));
        OnPropertyChanged(nameof(ReviewEffectiveKeyExplanation));
        OnPropertyChanged(nameof(ReviewEffectiveUsageNote));
        OnPropertyChanged(nameof(ReviewEffectiveExample));
        OnPropertyChanged(nameof(ReviewEffectiveExampleTranslation));
        OnPropertyChanged(nameof(ReviewSourceSummary));
    }

    partial void OnReviewIndexChanged(int value) => NotifyReviewPropertiesChanged();
    partial void OnIsReviewModeChanged(bool value)
    {
        OnPropertyChanged(nameof(CanUseLibraryHeaderActions));
        OnPropertyChanged(nameof(CanInteractWithWordList));
        StartReviewCommand.NotifyCanExecuteChanged();
        NotifyReviewPropertiesChanged();
    }
    partial void OnIsReviewCompletedChanged(bool value) => NotifyReviewPropertiesChanged();

    private sealed record ReviewRequest(
        Word[] VisibleWords, Word[] SelectedWords, string? SelectedWordId,
        string Search, int Filter, int Sort, string Source)
    {
        public bool UsesSelection => SelectedWords.Length > 1;
        public bool UsesFilter => Filter != 0 || !string.IsNullOrWhiteSpace(Source) || !string.IsNullOrWhiteSpace(Search);
    }

    private async Task<IReadOnlyList<Word>> LoadAllMatchingWordsAsync(ReviewRequest request, CancellationToken ct)
    {
        var all = new List<Word>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var offset = 0;
        const int batchSize = 200;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var batch = request.Filter == 0 && request.Sort == 0 && string.IsNullOrWhiteSpace(request.Source)
                ? await _wordRepository.GetWordsAsync(request.Search, limit: batchSize, offset: offset, ct: ct).ConfigureAwait(false)
                : await _wordRepository.GetFilteredWordsAsync(request.Search, (WordFilter)request.Filter,
                    limit: batchSize, offset: offset, ct: ct, sourceProcess: request.Source, sort: request.Sort).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            var addedAny = false;
            foreach (var word in batch)
            {
                if (seen.Add(word.Id))
                {
                    all.Add(word);
                    addedAny = true;
                }
            }

            if (batch.Count < batchSize || !addedAny)
                break;

            offset += batch.Count;
        }

        return all.Count > 0 ? all : request.VisibleWords;
    }

    private async Task<(int WordCount, List<(Word Word, Occurrence? Occurrence)> Cards)> PrepareReviewAsync(
        ReviewRequest request, IProgress<(int Prepared, int Total)> progress, CancellationToken ct)
    {
        IReadOnlyList<Word> words = request.UsesSelection
            ? request.SelectedWords
            : await LoadAllMatchingWordsAsync(request, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var cards = new List<(Word Word, Occurrence? Occurrence)>();
        progress.Report((0, words.Count));
        for (var index = 0; index < words.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var word = words[index];
            IReadOnlyList<Occurrence> contexts;
            try
            {
                contexts = await _wordRepository.GetOccurrencesByWordIdAsync(word.Id, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // A single unavailable context does not prevent reviewing the word itself.
                contexts = Array.Empty<Occurrence>();
            }
            ct.ThrowIfCancellationRequested();
            if (contexts.Count == 0)
                cards.Add((word, null));
            else
                foreach (var context in contexts)
                    cards.Add((word, context));

            var prepared = index + 1;
            if (prepared == 1 || prepared % 8 == 0 || prepared == words.Count)
                progress.Report((prepared, words.Count));
        }
        return (words.Count, cards);
    }

    private ReviewRequest CaptureReviewRequest() => new(Words.ToArray(), SelectedWords.DistinctBy(word => word.Id).ToArray(),
        SelectedWord?.Id, SearchQuery, SelectedFilterIndex, SelectedSortIndex, SourceFilter);

    private bool CanStartReview() => CanUseLibraryHeaderActions && !IsChangingCollection && !IsSavingContext;

    [RelayCommand(CanExecute = nameof(CanStartReview))]
    private async Task StartReviewAsync()
    {
        // The command normally disables itself, but callers can still invoke ExecuteAsync directly.
        if (_reviewPreparation != null || !CanUseLibraryHeaderActions || IsChangingCollection || IsSavingContext)
            return;
        if (Words.Count == 0 && SelectedWords.Count == 0)
        {
            StatusMessage = "当前列表没有可复习的词条。";
            return;
        }

        var request = CaptureReviewRequest();
        using var preparation = new CancellationTokenSource();
        _reviewPreparation = preparation;
        ReviewPreparationText = "正在整理复习范围…";
        IsPreparingReview = true;

        var progress = new Progress<(int Prepared, int Total)>(value =>
        {
            if (ReferenceEquals(_reviewPreparation, preparation) && !preparation.IsCancellationRequested)
                ReviewPreparationText = $"正在准备复习 · {value.Prepared} / {value.Total} 词";
        });
        try
        {
            // The SQLite provider can complete nominally async reads synchronously.
            // Prepare on a worker so the window stays responsive and can cancel.
            var (wordCount, cards) = await Task.Run(
                () => PrepareReviewAsync(request, progress, preparation.Token), preparation.Token).ConfigureAwait(true);
            preparation.Token.ThrowIfCancellationRequested();
            if (cards.Count == 0)
            {
                StatusMessage = "当前列表没有可复习的词条。";
                return;
            }

            ReviewScopeLabel = request.UsesSelection ? $"已选 {wordCount} 词"
                : request.UsesFilter ? $"当前筛选 · {wordCount} 词"
                : $"当前词库 · {wordCount} 词";
            var startIndex = request.SelectedWordId == null ? 0 : cards.FindIndex(item => item.Word.Id == request.SelectedWordId);
            _reviewItems.Clear();
            _markedAgainKeys.Clear();
            if (startIndex > 0)
            {
                _reviewItems.AddRange(cards.Skip(startIndex));
                _reviewItems.AddRange(cards.Take(startIndex));
            }
            else
            {
                _reviewItems.AddRange(cards);
            }
            IsReviewCompleted = false;
            IsAnswerRevealed = false;
            ReviewIndex = 0;
            IsReviewMode = true;
            NotifyReviewPropertiesChanged();
            SelectedWord = CurrentReviewWord;
            StatusMessage = $"已进入卡片复习（{ReviewScopeLabel}，共 {ReviewTotal} 张），按 Space 显示答案，← / → 切换，M 标需再练。";
        }
        catch (OperationCanceledException) when (preparation.IsCancellationRequested)
        {
            StatusMessage = "已取消准备复习。";
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Review preparation failed ({ex.GetType().Name}).");
            StatusMessage = "未能准备复习，请重试。";
        }
        finally
        {
            _reviewPreparation = null;
            IsPreparingReview = false;
            ReviewPreparationText = string.Empty;
        }
    }

    private bool CanCancelReviewPreparation() => _reviewPreparation is { IsCancellationRequested: false };

    [RelayCommand(CanExecute = nameof(CanCancelReviewPreparation))]
    private void CancelReviewPreparation()
    {
        if (_reviewPreparation is not { IsCancellationRequested: false } preparation) return;
        ReviewPreparationText = "正在取消…";
        preparation.Cancel();
        CancelReviewPreparationCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ExitReview()
    {
        if (!IsReviewMode) return;
        IsReviewMode = false;
        IsReviewCompleted = false;
        IsAnswerRevealed = false;
        _markedAgainKeys.Clear();
        ReviewScopeLabel = string.Empty;
        StatusMessage = ResultCountText;
    }

    [RelayCommand]
    private void ToggleAnswer()
    {
        if (!IsReviewMode || IsReviewCompleted) return;
        IsAnswerRevealed = !IsAnswerRevealed;
    }

    [RelayCommand]
    private void ToggleMarkReviewAgain()
    {
        if (!IsReviewMode || IsReviewCompleted || _reviewItems.Count == 0) return;
        var key = ReviewKey(_reviewItems[ReviewIndex]);
        if (!_markedAgainKeys.Add(key))
            _markedAgainKeys.Remove(key);
        NotifyReviewPropertiesChanged();
    }

    [RelayCommand]
    private void NextReviewCard()
    {
        if (!IsReviewMode || _reviewItems.Count == 0 || IsReviewCompleted) return;
        IsAnswerRevealed = false;
        if (ReviewIndex + 1 >= _reviewItems.Count)
        {
            IsReviewCompleted = true;
            NotifyReviewPropertiesChanged();
            StatusMessage = ReviewCompletionSummary;
            return;
        }

        ReviewIndex++;
        SelectedWord = CurrentReviewWord;
    }

    [RelayCommand]
    private void PrevReviewCard()
    {
        if (!IsReviewMode || _reviewItems.Count == 0) return;
        IsAnswerRevealed = false;
        if (IsReviewCompleted)
        {
            IsReviewCompleted = false;
            ReviewIndex = _reviewItems.Count - 1;
            SelectedWord = CurrentReviewWord;
            NotifyReviewPropertiesChanged();
            return;
        }

        if (ReviewIndex <= 0) return;
        ReviewIndex--;
        SelectedWord = CurrentReviewWord;
    }

    [RelayCommand]
    private void RestartReview()
    {
        if (!IsReviewMode || _reviewItems.Count == 0) return;
        _markedAgainKeys.Clear();
        IsReviewCompleted = false;
        IsAnswerRevealed = false;
        ReviewIndex = 0;
        SelectedWord = CurrentReviewWord;
        NotifyReviewPropertiesChanged();
        StatusMessage = $"已重新开始本轮复习（共 {ReviewTotal} 张）。";
    }

    [RelayCommand]
    private void PracticeMarkedAgain()
    {
        if (!IsReviewMode || _markedAgainKeys.Count == 0) return;
        var subset = _reviewItems.Where(item => _markedAgainKeys.Contains(ReviewKey(item))).ToList();
        if (subset.Count == 0) return;
        _reviewItems.Clear();
        _reviewItems.AddRange(subset);
        _markedAgainKeys.Clear();
        IsReviewCompleted = false;
        IsAnswerRevealed = false;
        ReviewIndex = 0;
        ReviewScopeLabel = $"需再练 · {_reviewItems.Count} 张";
        SelectedWord = CurrentReviewWord;
        NotifyReviewPropertiesChanged();
        StatusMessage = $"已进入「需再练」复习（共 {ReviewTotal} 张）。";
    }

    [RelayCommand]
    private void ShuffleReview()
    {
        if (!IsReviewMode || _reviewItems.Count <= 1) return;
        var rng = Random.Shared;
        for (var i = _reviewItems.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (_reviewItems[i], _reviewItems[j]) = (_reviewItems[j], _reviewItems[i]);
        }
        _markedAgainKeys.Clear();
        IsReviewCompleted = false;
        IsAnswerRevealed = false;
        ReviewIndex = 0;
        NotifyReviewPropertiesChanged();
        SelectedWord = CurrentReviewWord;
        StatusMessage = "已打乱复习卡片顺序。";
    }

    [RelayCommand]
    private void SpeakWord(string? text = null)
    {
        var target = !string.IsNullOrWhiteSpace(text)
            ? text
            : IsReviewMode
                ? (CurrentReviewWord?.DisplayWord ?? string.Empty)
                : (SelectedWord?.DisplayWord ?? string.Empty);
        if (string.IsNullOrWhiteSpace(target)) return;
        try
        {
            (_speechService ?? new SpeechService()).Speak(target);
        }
        catch (Exception ex)
        {
            StatusMessage = $"朗读未完成：{ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenSourceUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(parsed.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception)
        {
            StatusMessage = "无法在默认浏览器中打开来源链接。";
        }
    }

    [RelayCommand]
    private void EditContext(Occurrence occurrence)
    {
        EditingOccurrence = occurrence;
        ContextDefinition = string.IsNullOrWhiteSpace(occurrence.Definition) ? SelectedWord?.Definition ?? "" : occurrence.Definition;
        ContextTranslation = occurrence.Translation;
        ContextNote = occurrence.Note;
    }

    [RelayCommand]
    private void CancelContextEdit() { if (!IsSavingContext) EditingOccurrence = null; }

    [RelayCommand]
    private Task TranslateOccurrenceSentenceAsync(Occurrence? target = null)
        => TranslateOccurrenceSentenceCoreAsync(target, useAi: false);

    [RelayCommand]
    private Task UseAiOccurrenceSentenceAsync(Occurrence? target = null)
        => TranslateOccurrenceSentenceCoreAsync(target, useAi: true);

    [RelayCommand]
    private Task RetryContextSentenceAsync(Occurrence? target = null)
    {
        var retryTarget = target ?? (_lastContextSentenceFromEditor ? null : _lastContextSentenceOccurrence);
        var retryWithAi = ContextSentenceTranslationFailed && LastContextSentenceUsedAi;
        return TranslateOccurrenceSentenceCoreAsync(retryTarget, retryWithAi);
    }

    [RelayCommand]
    private Task UseAiFailedContextSentenceAsync()
        => TranslateOccurrenceSentenceCoreAsync(
            _lastContextSentenceFromEditor ? null : _lastContextSentenceOccurrence,
            useAi: true);

    private async Task TranslateOccurrenceSentenceCoreAsync(Occurrence? target, bool useAi)
    {
        if (IsTranslatingContextSentence) return;
        if (_lookupService == null)
        {
            StatusMessage = "翻译服务未初始化。";
            return;
        }

        var occ = target ?? EditingOccurrence;
        if (occ == null || string.IsNullOrWhiteSpace(occ.Sentence))
        {
            StatusMessage = "当前语境没有可翻译的原句。";
            return;
        }

        IsTranslatingContextSentence = true;
        ContextSentenceTranslationFailed = false;
        LastContextSentenceUsedAi = useAi;
        _lastContextSentenceOccurrence = occ;
        _lastContextSentenceFromEditor = target == null;
        var editingAtStart = EditingOccurrence;
        var translationAtStart = ContextTranslation;
        StatusMessage = useAi ? "正在使用 AI 翻译原句…" : "正在进行在线快译…";
        try
        {
            var translated = useAi
                ? await _lookupService.TranslateSentenceWithAiAsync(occ.Sentence, occ.SelectedText).ConfigureAwait(true)
                : await _lookupService.TranslateSentenceAsync(occ.Sentence, occ.SelectedText).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(translated))
                throw new InvalidOperationException(useAi ? "AI 翻译未返回结果。" : "在线快译未返回结果。");
            if (target == null && (!ReferenceEquals(EditingOccurrence, editingAtStart)
                || ContextTranslation != translationAtStart)) return;

            if (ReferenceEquals(EditingOccurrence, editingAtStart) && EditingOccurrence?.Id == occ.Id
                && ContextTranslation == translationAtStart)
            {
                ContextTranslation = translated.Trim();
            }

            if (target != null)
            {
                var def = !string.IsNullOrWhiteSpace(occ.Definition)
                    ? occ.Definition
                    : SelectedWord?.Definition ?? occ.SelectedText;
                var edits = new LearningEdits(def, translated.Trim(), occ.Note);
                await _wordRepository.UpdateOccurrenceEditsAsync(occ.Id, edits).ConfigureAwait(true);
                if (SelectedWord?.Id == occ.WordId)
                    await LoadOccurrencesForWordAsync(occ.WordId).ConfigureAwait(true);
                _webDavSyncService?.ScheduleAutoSync();
                StatusMessage = "原句翻译已生成并保存。";
            }
            else
            {
                StatusMessage = "原句翻译已填入，点击「保存语境」即可生效。";
            }
        }
        catch (Exception ex)
        {
            ContextSentenceTranslationFailed = true;
            StatusMessage = $"{(useAi ? "AI 翻译" : "在线快译")}失败：{ex.Message}";
        }
        finally
        {
            IsTranslatingContextSentence = false;
        }
    }

    [RelayCommand]
    private async Task SaveContextEditAsync()
    {
        if (EditingOccurrence == null || IsSavingContext) return;
        if (string.IsNullOrWhiteSpace(ContextDefinition)) { StatusMessage = "语境释义不能为空，请填写后保存。"; return; }
        IsSavingContext = true;
        var occurrence = EditingOccurrence;
        try
        {
            var edits = new LearningEdits(ContextDefinition.Trim(), ContextTranslation.Trim(), ContextNote.Trim());
            await _wordRepository.UpdateOccurrenceEditsAsync(occurrence.Id, edits);
            if (EditingOccurrence != occurrence) return;
            EditingOccurrence = null;
            if (SelectedWord?.Id == occurrence.WordId) await LoadOccurrencesForWordAsync(occurrence.WordId);
            StatusMessage = "语境修改已保存。";
            _webDavSyncService?.ScheduleAutoSync();
        }
        catch (Exception ex) { StatusMessage = "保存语境失败：" + ex.Message; }
        finally { IsSavingContext = false; }
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteWordCommand))]
    [NotifyCanExecuteChangedFor(nameof(UndoDeleteCommand))]
    [NotifyCanExecuteChangedFor(nameof(StartEditCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCommand))]
    private bool _isChangingCollection;
    partial void OnIsChangingCollectionChanged(bool value) { if (!value) RefreshAfterEditing(); }
    private bool CanChangeCollection => !IsChangingCollection && !IsEditing && !IsEditingContext && !IsSavingContext && !IsPreparingReview;

    private readonly Stack<List<(string Id, string Name)>> _deletedWords = new();
    [ObservableProperty] private bool _canUndoDelete;
    [ObservableProperty] private string _deleteStatusText = string.Empty;
    [ObservableProperty] private int _selectedFilterIndex;
    partial void OnSelectedFilterIndexChanged(int value) { RefreshFilterLabels(); if (!_isFocusingWord) _ = SearchAsync(); }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCommand))]
    private bool _isLoading;
    [ObservableProperty] private bool _hasLoadError;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelEditCommand))]
    private bool _isSavingEdit;
    [ObservableProperty] private bool _isExporting;
    [ObservableProperty] private bool _isSyncingWebDav;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _isCompact;
    [ObservableProperty] private bool _isDefinitionExpanded;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _emptyMessage = "还没有收藏的词条";
    public string DefinitionPreview => string.Join(" ", (SelectedWord?.Definition ?? string.Empty)
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    public bool ShowHeaderPartOfSpeech => SelectedWord != null
        && !string.IsNullOrWhiteSpace(SelectedWord.PartOfSpeech)
        && !SelectedWord.HasInlinePartOfSpeechInDefinition;
    public bool CanLookupSearchQuery => Words.Count == 0 && !IsLoading && !HasLoadError && !string.IsNullOrWhiteSpace(SearchQuery);
    public string LookupSearchQueryButtonText => string.IsNullOrWhiteSpace(SearchQuery) ? string.Empty : $"在查词页查找「{SearchQuery.Trim()}」";

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(CanLookupSearchQuery));
    partial void OnHasLoadErrorChanged(bool value) => OnPropertyChanged(nameof(CanLookupSearchQuery));
    partial void OnWordsChanged(ObservableCollection<Word> value) => OnPropertyChanged(nameof(CanLookupSearchQuery));

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(CanLookupSearchQuery));
        OnPropertyChanged(nameof(LookupSearchQueryButtonText));
        if (_isFocusingWord) return;
        _searchDelay?.Cancel();
        _searchDelay?.Dispose();
        _searchDelay = new CancellationTokenSource();
        ++_loadVersion;
        IsLoading = true;
        _ = SearchAfterDelayAsync(_searchDelay.Token);
    }

    private async Task SearchAfterDelayAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(300, token);
            await LoadWordsAsync();
        }
        catch (OperationCanceledException) { }
    }

    [RelayCommand]
    private void ClearSearch() => SearchQuery = string.Empty;

    public Task FocusWordAsync(string wordText) => FocusWordAsync(wordText, null, null);

    public async Task FocusWordAsync(string wordText, string? preferredWordId, string? preferredOccurrenceId)
    {
        if (string.IsNullOrWhiteSpace(wordText) && string.IsNullOrWhiteSpace(preferredWordId)) return;
        if (!CanChangeCollection || IsSavingEdit) return;
        Word? target = null;
        if (!string.IsNullOrWhiteSpace(preferredWordId))
        {
            try { target = await _wordRepository.GetWordByIdAsync(preferredWordId).ConfigureAwait(true); }
            catch (NotSupportedException) { }
        }
        if (target == null && !string.IsNullOrWhiteSpace(wordText))
        {
            target = await _wordRepository.FindWordAsync(wordText.Trim()).ConfigureAwait(true);
        }
        if (!CanChangeCollection || IsSavingEdit || target == null) return;
        _searchDelay?.Cancel();
        _isFocusingWord = true;
        try
        {
            SelectedFilterIndex = 0;
            SourceFilter = string.Empty;
            SearchQuery = target.DisplayWord;
        }
        finally { _isFocusingWord = false; }
        _pendingFocusWordId = target.Id;
        _pendingOccurrenceId = preferredOccurrenceId;
        await LoadWordsAsync().ConfigureAwait(true);
        while (CanChangeCollection && !IsSavingEdit && !HasLoadError && HasMore && Words.All(w => w.Id != target.Id))
        {
            var count = Words.Count;
            await LoadWordsAsync(append: true).ConfigureAwait(true);
            if (Words.Count <= count) break;
        }
        if (!CanChangeCollection || IsSavingEdit)
        {
            _pendingFocusWordId = null;
            _pendingOccurrenceId = null;
            return;
        }
        var matched = Words.FirstOrDefault(w => w.Id == target.Id);
        if (matched == null)
        {
            _pendingFocusWordId = null;
            _pendingOccurrenceId = null;
            return;
        }
        if (ReferenceEquals(SelectedWord, matched) && !string.IsNullOrWhiteSpace(_pendingOccurrenceId))
        {
            await LoadOccurrencesForWordAsync(matched.Id).ConfigureAwait(true);
            return;
        }
        SelectedWord = matched;
    }

    [RelayCommand]
    private Task LoadMoreAsync() => LoadWordsAsync(append: true);

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private ObservableCollection<Word> _words = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartEditCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteWordCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyWordCommand))]
    private Word? _selectedWord;

    [ObservableProperty]
    private ObservableCollection<Occurrence> _occurrences = new();

    [ObservableProperty]
    private Occurrence? _selectedOccurrence;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _editWordText = string.Empty;

    [ObservableProperty]
    private string _editReading = string.Empty;

    [ObservableProperty]
    private string _editPartOfSpeech = string.Empty;

    [ObservableProperty]
    private string _editDefinition = string.Empty;

    [ObservableProperty]
    private string _editMemoryHook = string.Empty;

    public LibraryViewModel(
        IWordRepository wordRepository,
        WordCollectionEvents wordCollectionEvents,
        ISpeechService? speechService = null,
        IWebDavSyncService? webDavSyncService = null,
        ILookupService? lookupService = null,
        string? preferencesPath = null)
    {
        _wordRepository = wordRepository;
        _speechService = speechService;
        _webDavSyncService = webDavSyncService;
        _lookupService = lookupService;
        _preferencesPath = preferencesPath;
        var preferences = LibraryViewPreferences.Load(preferencesPath);
        _selectedFilterIndex = Math.Clamp(preferences.Filter, 0, 5);
        _selectedSortIndex = Math.Clamp(preferences.Sort, 0, 2);
        _sourceFilter = preferences.Source ?? "";
        wordCollectionEvents.CollectionChanged += OnWordSaved;
    }

    private void OnWordSaved()
    {
        if (IsEditing || IsEditingContext || IsSavingContext || IsChangingCollection)
        {
            _refreshPending = true;
            return;
        }

        _ = LoadWordsAsync();
    }

    partial void OnIsEditingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanUseLibraryHeaderActions));
        OnPropertyChanged(nameof(CanInteractWithWordList));
        StartEditCommand.NotifyCanExecuteChanged();
        DeleteWordCommand.NotifyCanExecuteChanged();
        UndoDeleteCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        RefreshAfterEditing();
    }

    public async Task InitializeAsync()
    {
        await LoadWordsAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task SearchAsync()
    {
        _searchDelay?.Cancel();
        await LoadWordsAsync().ConfigureAwait(true);
    }

    private async Task LoadWordsAsync(bool append = false)
    {
        if (IsEditing || IsEditingContext || IsSavingContext)
        {
            _refreshPending = true;
            IsLoading = false;
            return;
        }
        var version = ++_loadVersion;
        IsLoading = true;
        HasLoadError = false;
        StatusMessage = "正在加载词条…";
        try
        {
            var list = SelectedFilterIndex == 0 && SelectedSortIndex == 0 && string.IsNullOrWhiteSpace(SourceFilter)
                ? await _wordRepository.GetWordsAsync(SearchQuery, limit: PageSize + 1, offset: append ? Words.Count : 0).ConfigureAwait(true)
                : await _wordRepository.GetFilteredWordsAsync(SearchQuery, (WordFilter)SelectedFilterIndex,
                    limit: PageSize + 1, offset: append ? Words.Count : 0,
                    sourceProcess: SourceFilter, sort: SelectedSortIndex).ConfigureAwait(true);
            if (version != _loadVersion) return;
            var selectedId = SelectedWord?.Id;
            if (append)
            {
                foreach (var word in list.Take(PageSize)) Words.Add(word);
            }
            else
            {
                Words = new ObservableCollection<Word>(list.Take(PageSize));
                SelectedWord = Words.FirstOrDefault(w => w.Id == selectedId) ?? Words.FirstOrDefault();
            }
            HasMore = list.Count > PageSize;
            MatchingWordCount = list.FirstOrDefault()?.MatchingWordCount ?? Words.Count;
            OnPropertyChanged(nameof(ResultCountText));
            OnPropertyChanged(nameof(CanLookupSearchQuery));
            EmptyMessage = string.IsNullOrWhiteSpace(SearchQuery) && SelectedFilterIndex == 0 && string.IsNullOrWhiteSpace(SourceFilter) ? "还没有收藏的词条" : "没有匹配的词条";
            StatusMessage = string.Empty;
            try { new LibraryViewPreferences(SelectedFilterIndex, SelectedSortIndex, SourceFilter).Save(_preferencesPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusMessage += " · 视图偏好保存失败"; }
        }
        catch (Exception)
        {
            if (version == _loadVersion)
            {
                HasLoadError = true;
                EmptyMessage = "词库暂时无法加载";
                StatusMessage = "加载失败，请重试；本地词条不会因此丢失。";
            }
        }
        finally
        {
            if (version == _loadVersion) IsLoading = false;
        }
    }

    partial void OnSelectedWordChanged(Word? value)
    {
        EditingOccurrence = null;
        SelectedOccurrence = null;
        IsEditing = false;
        IsDefinitionExpanded = false;
        OnPropertyChanged(nameof(DefinitionPreview));
        OnPropertyChanged(nameof(ShowHeaderPartOfSpeech));
        ++_occurrenceVersion;
        Occurrences.Clear();
        if (value != null)
        {
            _ = LoadOccurrencesForWordAsync(value.Id);
        }
        else
        {
            _pendingFocusWordId = null;
            _pendingOccurrenceId = null;
            Occurrences.Clear();
        }
    }

    public string WordDefinitionLabel => Occurrences.FirstOrDefault(o =>
        string.Equals(o.Definition.Trim(), SelectedWord?.Definition.Trim(), StringComparison.Ordinal))?.DefinitionLabel ?? "释义";
    public string SavedSentencesTitle => Occurrences.Count > 1 ? $"收藏原句 · {Occurrences.Count}" : "收藏原句";

    private async Task LoadOccurrencesForWordAsync(string wordId)
    {
        var version = _occurrenceVersion;
        try
        {
            var list = await _wordRepository.GetOccurrencesByWordIdAsync(wordId).ConfigureAwait(true);
            if (version != _occurrenceVersion || SelectedWord?.Id != wordId) return;
            foreach (var occurrence in list)
            {
                occurrence.WordDefinition = SelectedWord.Definition;
                occurrence.WordDisplayWord = SelectedWord.DisplayWord;
                occurrence.WordNormalizedWord = SelectedWord.NormalizedWord;
            }
            Occurrences = new ObservableCollection<Occurrence>(list);
            if (string.Equals(_pendingFocusWordId, wordId, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(_pendingOccurrenceId))
            {
                var targetOcc = Occurrences.FirstOrDefault(o => o.Id == _pendingOccurrenceId);
                _pendingFocusWordId = null;
                _pendingOccurrenceId = null;
                if (targetOcc != null) SelectedOccurrence = targetOcc;
            }
            OnPropertyChanged(nameof(WordDefinitionLabel));
            OnPropertyChanged(nameof(SavedSentencesTitle));
        }
        catch (Exception)
        {
            if (version == _occurrenceVersion) StatusMessage = "语境加载失败，请重新选择词条。";
        }
    }

    private bool CanStartEdit() => SelectedWord != null && !IsChangingCollection && !IsEditing;

    [RelayCommand(CanExecute = nameof(CanStartEdit))]
    private void StartEdit()
    {
        if (!CanStartEdit() || SelectedWord == null) return;
        _searchDelay?.Cancel();
        ++_loadVersion;
        IsLoading = false;
        EditWordText = SelectedWord.DisplayWord;
        EditReading = SelectedWord.Reading;
        EditPartOfSpeech = SelectedWord.PartOfSpeech;
        EditDefinition = SelectedWord.Definition;
        EditMemoryHook = SelectedWord.MemoryHook;
        IsEditing = true;
        StatusMessage = "正在编辑词条，保存或取消后可继续搜索和切换。";
    }

    [RelayCommand]
    private async Task SaveEditAsync()
    {
        if (SelectedWord == null) return;

        if (string.IsNullOrWhiteSpace(EditWordText) || string.IsNullOrWhiteSpace(EditDefinition))
        {
            StatusMessage = "单词和释义不能为空，请补充后保存。";
            return;
        }
        var word = new Word
        {
            Id = SelectedWord.Id, DisplayWord = EditWordText.Trim(), Reading = EditReading.Trim(),
            PartOfSpeech = EditPartOfSpeech.Trim(), Definition = EditDefinition.Trim(),
            MemoryHook = EditMemoryHook.Trim()
        };
        IsSavingEdit = true;
        try
        {
            await _wordRepository.UpdateWordAsync(word).ConfigureAwait(true);
            IsEditing = false;
            await LoadWordsAsync().ConfigureAwait(true);
            if (!HasLoadError) StatusMessage = "词条修改已保存。";
            _webDavSyncService?.ScheduleAutoSync();
        }
        catch (Exception) { StatusMessage = "保存失败，修改内容已保留，请重试。"; }
        finally { IsSavingEdit = false; }
    }

    private bool CanCancelEdit() => !IsSavingEdit;

    [RelayCommand(CanExecute = nameof(CanCancelEdit))]
    private void CancelEdit()
    {
        if (!CanCancelEdit()) return;
        IsEditing = false;
        StatusMessage = "已取消编辑。";
    }

    [RelayCommand(CanExecute = nameof(CanChangeCollection))]
    private async Task DeleteWordAsync()
    {
        if (SelectedWord == null || !CanChangeCollection) return;

        var word = SelectedWord;
        IsChangingCollection = true;
        try
        {
            await _wordRepository.MoveWordToTrashAsync(word.Id).ConfigureAwait(true);
            _deletedWords.Push(new() { (word.Id, word.DisplayWord) });
            CanUndoDelete = true;
            DeleteStatusText = $"已删除「{word.DisplayWord}」及其语境记录，可撤销。";
            if (SelectedWord?.Id == word.Id) SelectedWord = null;
            await LoadWordsAsync().ConfigureAwait(true);
            _webDavSyncService?.ScheduleAutoSync();
        }
        catch (Exception) { StatusMessage = "删除失败，请重试。"; }
        finally { IsChangingCollection = false; }
    }

    [RelayCommand(CanExecute = nameof(CanChangeCollection))]
    private async Task UndoDeleteAsync()
    {
        if (!CanChangeCollection || !_deletedWords.TryPeek(out var deleted)) return;
        IsChangingCollection = true;
        var restored = 0;
        var firstId = deleted[0].Id;
        try
        {
            while (deleted.Count > 0)
            {
                await _wordRepository.RestoreWordAsync(deleted[^1].Id).ConfigureAwait(true);
                deleted.RemoveAt(deleted.Count - 1);
                restored++;
            }
            _deletedWords.Pop();
            CanUndoDelete = _deletedWords.Count > 0;
            DeleteStatusText = $"已恢复 {restored} 个词条及全部语境记录。";
        }
        catch (Exception) { DeleteStatusText = $"恢复失败：已恢复 {restored} 个，剩余 {deleted.Count} 个可再次撤销。"; }
        finally
        {
            if (restored > 0)
            {
                await LoadWordsAsync().ConfigureAwait(true);
                SelectedWord = Words.FirstOrDefault(word => word.Id == firstId) ?? SelectedWord;
                _webDavSyncService?.ScheduleAutoSync();
            }
            IsChangingCollection = false;
        }
    }

    private bool CanDeleteSelected() => CanChangeCollection && !IsLoading && SelectedWords.Count > 0;

    [RelayCommand(CanExecute = nameof(CanDeleteSelected))]
    private async Task DeleteSelectedAsync()
    {
        if (!CanDeleteSelected()) return;
        var selected = SelectedWords.DistinctBy(w => w.Id).ToArray();
        var deleted = new List<(string Id, string Name)>();
        IsChangingCollection = true;
        try
        {
            foreach (var word in selected)
            {
                await _wordRepository.MoveWordToTrashAsync(word.Id).ConfigureAwait(true);
                deleted.Add((word.Id, word.DisplayWord));
            }
            DeleteStatusText = $"已删除 {deleted.Count} 个词条及其语境，可整批撤销。";
        }
        catch (Exception) { DeleteStatusText = $"删除中断：已删除 {deleted.Count} / {selected.Length} 个，已删除部分可撤销。"; }
        finally
        {
            if (deleted.Count > 0)
            {
                _deletedWords.Push(deleted);
                CanUndoDelete = true;
                SetSelectedWords(Array.Empty<Word>());
                await LoadWordsAsync().ConfigureAwait(true);
                _webDavSyncService?.ScheduleAutoSync();
            }
            IsChangingCollection = false;
        }
    }

    private bool CanCopyWord() => SelectedWord != null;

    [RelayCommand(CanExecute = nameof(CanCopyWord))]
    private void CopyWord()
    {
        if (SelectedWord is not { } word) return;
        try
        {
            Clipboard.SetText($"{word.DisplayWord}\n{word.Definition}");
            StatusMessage = "已复制单词与释义。";
        }
        catch (Exception) { StatusMessage = "复制失败，请稍后重试。"; }
    }

    [RelayCommand]
    private async Task SyncWebDavAsync()
    {
        if (IsSyncingWebDav || IsExporting) return;
        if (_webDavSyncService == null)
        {
            StatusMessage = "请先在「设置」页面配置并启用 WebDAV 同步。";
            return;
        }

        IsSyncingWebDav = true;
        StatusMessage = "正在与 WebDAV 云端同步词库…";
        try
        {
            var res = await _webDavSyncService.SyncAsync().ConfigureAwait(true);
            await LoadWordsAsync().ConfigureAwait(true);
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

    [RelayCommand]
    private async Task ExportJsonAsync()
    {
        var sfd = new SaveFileDialog
        {
            Filter = "JSON 文件 (*.json)|*.json",
            FileName = $"wordcatcher_backup_{DateTime.Now:yyyyMMdd}.json",
            Title = "导出词库备份"
        };

        if (sfd.ShowDialog() == true)
        {
            IsExporting = true;
            StatusMessage = "正在导出全部词条与语境…";
            try
            {
                var json = await _wordRepository.ExportWordsJsonAsync().ConfigureAwait(true);
                await File.WriteAllTextAsync(sfd.FileName, json).ConfigureAwait(true);
                StatusMessage = "词库备份已导出。";
            }
            catch (Exception) { StatusMessage = "导出失败，请检查目标文件是否可写后重试。"; }
            finally { IsExporting = false; }
        }
    }

    internal async Task<List<VocabularyExportItem>> BuildExportItemsAsync(CancellationToken ct = default)
    {
        var request = CaptureReviewRequest();
        var poolWords = request.UsesSelection ? request.SelectedWords
            : await LoadAllMatchingWordsAsync(request, ct).ConfigureAwait(true);

        var items = new List<VocabularyExportItem>(poolWords.Count);
        foreach (var word in poolWords)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<Occurrence> occurrences = Array.Empty<Occurrence>();
            try
            {
                occurrences = await _wordRepository.GetOccurrencesByWordIdAsync(word.Id, ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Ignore individual occurrence read errors and export word-level fields.
            }

            items.Add(new VocabularyExportItem(word, occurrences));
        }

        return items;
    }

    internal async Task<(byte[] Bytes, int WordCount, int OccurrenceCount)> BuildCsvExportBytesAsync(CancellationToken ct = default)
    {
        var items = await BuildExportItemsAsync(ct).ConfigureAwait(true);
        var occurrenceCount = items.Sum(i => i.Occurrences.Count);
        return (VocabularyExportFormatter.FormatCsvUtf8Bom(items), items.Count, occurrenceCount);
    }

    internal async Task<(string Markdown, int WordCount, int OccurrenceCount)> BuildMarkdownExportAsync(CancellationToken ct = default)
    {
        var items = await BuildExportItemsAsync(ct).ConfigureAwait(true);
        var occurrenceCount = items.Sum(i => i.Occurrences.Count);
        return (VocabularyExportFormatter.FormatMarkdown(items), items.Count, occurrenceCount);
    }

    private string GetExportScopeLabel() => SelectedWords.Count > 1
        ? $"已选 {SelectedWords.DistinctBy(w => w.Id).Count()} 词"
        : (ActiveFilterCount > 0 || !string.IsNullOrWhiteSpace(SearchQuery) ? "当前筛选列表" : "当前词库");

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        if (Words.Count == 0 && SelectedWords.Count <= 1)
        {
            StatusMessage = "当前列表没有可导出的词条。";
            return;
        }

        var scopeLabel = GetExportScopeLabel();
        var sfd = new SaveFileDialog
        {
            Filter = "CSV 表格 (UTF-8 BOM) (*.csv)|*.csv",
            FileName = $"wordcatcher_vocab_{DateTime.Now:yyyyMMdd}.csv",
            Title = $"导出 CSV（{scopeLabel}）"
        };

        if (sfd.ShowDialog() != true) return;

        IsExporting = true;
        StatusMessage = $"正在导出 CSV（{scopeLabel}）…";
        try
        {
            var (bytes, wordCount, occurrenceCount) = await BuildCsvExportBytesAsync().ConfigureAwait(true);
            if (wordCount == 0)
            {
                StatusMessage = "当前列表没有可导出的词条。";
                return;
            }

            await File.WriteAllBytesAsync(sfd.FileName, bytes).ConfigureAwait(true);
            StatusMessage = $"已导出 CSV：{wordCount} 个词条、{occurrenceCount} 条语境。";
        }
        catch (Exception)
        {
            StatusMessage = "导出 CSV 失败，请检查目标文件是否被占用或只读后重试。";
        }
        finally
        {
            IsExporting = false;
        }
    }

    [RelayCommand]
    private async Task ExportMarkdownAsync()
    {
        if (Words.Count == 0 && SelectedWords.Count <= 1)
        {
            StatusMessage = "当前列表没有可导出的词条。";
            return;
        }

        var scopeLabel = GetExportScopeLabel();
        var sfd = new SaveFileDialog
        {
            Filter = "Markdown 文档 (*.md)|*.md",
            FileName = $"wordcatcher_vocab_{DateTime.Now:yyyyMMdd}.md",
            Title = $"导出 Markdown（{scopeLabel}）"
        };

        if (sfd.ShowDialog() != true) return;

        IsExporting = true;
        StatusMessage = $"正在导出 Markdown（{scopeLabel}）…";
        try
        {
            var (markdown, wordCount, occurrenceCount) = await BuildMarkdownExportAsync().ConfigureAwait(true);
            if (wordCount == 0)
            {
                StatusMessage = "当前列表没有可导出的词条。";
                return;
            }

            await File.WriteAllTextAsync(sfd.FileName, markdown, new System.Text.UTF8Encoding(false)).ConfigureAwait(true);
            StatusMessage = $"已导出 Markdown：{wordCount} 个词条、{occurrenceCount} 条语境。";
        }
        catch (Exception)
        {
            StatusMessage = "导出 Markdown 失败，请检查目标文件是否可写后重试。";
        }
        finally
        {
            IsExporting = false;
        }
    }

    [RelayCommand]
    private async Task ImportJsonAsync()
    {
        var ofd = new OpenFileDialog
        {
            Filter = "JSON 备份文件 (*.json)|*.json",
            Title = "导入词库或浏览器插件备份"
        };

        if (ofd.ShowDialog() == true)
        {
            IsExporting = true;
            StatusMessage = "正在导入词库备份…";
            try
            {
                var json = await File.ReadAllTextAsync(ofd.FileName).ConfigureAwait(true);
                var count = await _wordRepository.ImportWordsJsonAsync(json).ConfigureAwait(true);
                await LoadWordsAsync().ConfigureAwait(true);
                if (count > 0) _webDavSyncService?.ScheduleAutoSync();
                StatusMessage = count > 0
                    ? $"已导入 {count} 条词条或语境记录。"
                    : "备份文件已解析，未发现新的词条或语境。";
            }
            catch (Exception)
            {
                StatusMessage = "导入失败，请确认所选文件是有效的 JSON 备份。";
            }
            finally
            {
                IsExporting = false;
            }
        }
    }
}
