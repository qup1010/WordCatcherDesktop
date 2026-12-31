using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;

namespace WordCatcher.App.ViewModels;

/// <summary>
/// Adapts the popup lookup flow to a persistent, manually driven page.
/// </summary>
public sealed partial class WordLookupViewModel : ObservableObject
{
    private readonly LookupViewModel _lookup;
    private readonly IOfflineDictionaryService? _offlineDictionary;
    private readonly IOnlineDictionaryService? _onlineDictionary;
    private readonly ISettingsService? _settingsService;
    private readonly Func<bool>? _onlineSuggestionsAllowed;
    private readonly int _suggestDebounceMs;
    private CancellationTokenSource? _suggestCts;
    private bool _suppressSuggestions;

    [ObservableProperty]
    private string _query = string.Empty;

    [ObservableProperty]
    private bool _hasSearched;

    [ObservableProperty]
    private string _queryError = string.Empty;

    [ObservableProperty]
    private int _selectedSuggestionIndex = -1;

    [ObservableProperty]
    private bool _isSuggestionsOpen;

    public ObservableCollection<string> Suggestions { get; } = new();

    public WordLookupViewModel(
        LookupViewModel lookup,
        IOfflineDictionaryService? offlineDictionary = null,
        IOnlineDictionaryService? onlineDictionary = null,
        ISettingsService? settingsService = null,
        Func<bool>? onlineSuggestionsAllowed = null)
        : this(lookup, offlineDictionary, onlineDictionary, settingsService, suggestDebounceMs: 120, onlineSuggestionsAllowed)
    {
    }

    internal WordLookupViewModel(
        LookupViewModel lookup,
        IOfflineDictionaryService? offlineDictionary,
        int suggestDebounceMs)
        : this(lookup, offlineDictionary, onlineDictionary: null, settingsService: null, suggestDebounceMs)
    {
    }

    internal WordLookupViewModel(
        LookupViewModel lookup,
        IOfflineDictionaryService? offlineDictionary,
        IOnlineDictionaryService? onlineDictionary,
        ISettingsService? settingsService,
        int suggestDebounceMs,
        Func<bool>? onlineSuggestionsAllowed = null)
    {
        _lookup = lookup;
        _offlineDictionary = offlineDictionary;
        _onlineDictionary = onlineDictionary;
        _settingsService = settingsService;
        _onlineSuggestionsAllowed = onlineSuggestionsAllowed;
        _suggestDebounceMs = Math.Max(0, suggestDebounceMs);
        _lookup.KeepOpenAfterSave = true;
        _lookup.HistoryRecorded += () =>
        {
            if (HistoryExpanded) _ = LoadHistoryAsync();
        };
    }

    public LookupViewModel Lookup => _lookup;
    [ObservableProperty] private bool _historyExpanded;
    [ObservableProperty] private int _historyMode;
    [ObservableProperty] private string _historyStatus = "";
    [ObservableProperty] private IReadOnlyList<QueryHistoryItem> _recentLookups = [];
    [ObservableProperty] private IReadOnlyList<QueryFrequency> _frequencies = [];
    private int _historyVersion;

    partial void OnHistoryExpandedChanged(bool value)
    {
        if (value)
        {
            _ = LoadHistoryAsync();
            return;
        }

        ++_historyVersion;
        RecentLookups = [];
        Frequencies = [];
        HistoryStatus = "";
    }

    partial void OnHistoryModeChanged(int value)
    {
        Frequencies = [];
        if (HistoryExpanded) _ = LoadHistoryAsync();
    }

    [RelayCommand]
    private async Task LoadHistoryAsync()
    {
        if (!HistoryExpanded || Lookup.QueryHistory is not { } history) return;
        var version = ++_historyVersion;
        HistoryStatus = "";
        try
        {
            if (HistoryMode == 0)
            {
                var items = await Task.Run(() => history.ReadAsync());
                if (version != _historyVersion) return;
                RecentLookups = items;
                if (items.Count == 0) HistoryStatus = "还没有查询记录";
                return;
            }

            RecentLookups = [];
            var frequent = HistoryMode == 1;
            var counts = await Task.Run(() => history.ReadCountsAsync(frequent));
            if (version != _historyVersion) return;
            Frequencies = counts;
            if (counts.Count == 0)
                HistoryStatus = frequent ? "近 30 天还没有查过两次以上的未收藏词条" : "还没有查询过单词或短语";
        }
        catch (Exception)
        {
            if (version == _historyVersion) HistoryStatus = "读取历史失败，请重试";
        }
    }

    [RelayCommand]
    private async Task ClearHistoryAsync()
    {
        if (Lookup.QueryHistory is not { } history) return;
        try
        {
            await history.ClearAsync();
            Lookup.ClearPopupReadings();
            RecentLookups = [];
            Frequencies = [];
            Lookup.QueryCountText = "";
            await LoadHistoryAsync();
        }
        catch (Exception)
        {
            HistoryStatus = "清空历史失败，请重试";
        }
    }

    partial void OnQueryChanged(string value)
    {
        CancelPendingSuggest();
        if (_suppressSuggestions || (_offlineDictionary == null && _onlineDictionary == null) || string.IsNullOrWhiteSpace(value))
        {
            DismissSuggestions();
            return;
        }

        var trimmed = value.Trim();
        if (trimmed.Length < 2 || trimmed.Length > 40 || trimmed.IndexOfAny(['\r', '\n']) >= 0)
        {
            DismissSuggestions();
            return;
        }

        var cts = new CancellationTokenSource();
        _suggestCts = cts;
        _ = LoadSuggestionsAsync(trimmed, cts);
    }

    private bool CanSendOnlineSuggestions() => _onlineDictionary != null
        && _settingsService?.Current.Dictionary is { Enabled: true, OnlineSuggestionsEnabled: true }
        && (_onlineSuggestionsAllowed?.Invoke() ?? true);

    private async Task<IReadOnlyList<string>> LoadOnlineSuggestionsAsync(string prefix, CancellationTokenSource cts)
    {
        if (cts.IsCancellationRequested || !ReferenceEquals(_suggestCts, cts) || !CanSendOnlineSuggestions())
            return Array.Empty<string>();

        var suggestions = await _onlineDictionary!.SuggestAsync(prefix, 6, cts.Token).ConfigureAwait(true);
        return CanSendOnlineSuggestions() ? suggestions : Array.Empty<string>();
    }

    private async Task LoadSuggestionsAsync(string prefix, CancellationTokenSource cts)
    {
        try
        {
            var settings = _settingsService?.Current;
            var dictEnabled = settings?.Dictionary.Enabled ?? true;
            if (!dictEnabled)
            {
                DismissSuggestions();
                return;
            }

            var preferOnline = DictionarySettings.NormalizeSourcePriority(settings?.Dictionary.SourcePriority)
                == DictionarySettings.SourcePriorityOnlineFirst;
            var canUseOffline = _offlineDictionary != null && _offlineDictionary.IsInstalled;
            var canUseOnline = CanSendOnlineSuggestions();

            if (!canUseOffline && !canUseOnline)
            {
                DismissSuggestions();
                return;
            }

            if (_suggestDebounceMs > 0)
            {
                var initialDelay = preferOnline && canUseOnline ? Math.Max(_suggestDebounceMs, 220) : _suggestDebounceMs;
                await Task.Delay(initialDelay, cts.Token).ConfigureAwait(true);
            }

            IReadOnlyList<string> items = Array.Empty<string>();
            if (preferOnline && canUseOnline && CanSendOnlineSuggestions())
            {
                items = await LoadOnlineSuggestionsAsync(prefix, cts).ConfigureAwait(true);
                if (items.Count == 0 && canUseOffline)
                    items = await _offlineDictionary!.SuggestAsync(prefix, 6, cts.Token).ConfigureAwait(true);
            }
            else
            {
                if (canUseOffline)
                    items = await _offlineDictionary!.SuggestAsync(prefix, 6, cts.Token).ConfigureAwait(true);

                if (items.Count == 0 && canUseOnline)
                {
                    if (_suggestDebounceMs > 0)
                        await Task.Delay(_suggestDebounceMs, cts.Token).ConfigureAwait(true);

                    items = await LoadOnlineSuggestionsAsync(prefix, cts).ConfigureAwait(true);
                }
            }
            if (cts.IsCancellationRequested || !ReferenceEquals(_suggestCts, cts))
                return;

            var current = (Query ?? string.Empty).Trim();
            if (!string.Equals(current, prefix, StringComparison.OrdinalIgnoreCase))
                return;

            if (items.Count == 0 || (items.Count == 1 && string.Equals(items[0], current, StringComparison.OrdinalIgnoreCase)))
            {
                DismissSuggestions();
                return;
            }

            Suggestions.Clear();
            foreach (var item in items)
                Suggestions.Add(item);

            SelectedSuggestionIndex = -1;
            IsSuggestionsOpen = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (ReferenceEquals(_suggestCts, cts))
                DismissSuggestions();
        }
    }

    public void MoveSuggestionSelection(int delta)
    {
        if (!IsSuggestionsOpen || Suggestions.Count == 0)
            return;

        if (SelectedSuggestionIndex < 0)
            SelectedSuggestionIndex = delta > 0 ? 0 : Suggestions.Count - 1;
        else
            SelectedSuggestionIndex = (SelectedSuggestionIndex + delta + Suggestions.Count) % Suggestions.Count;
    }

    public void DismissSuggestions()
    {
        CancelPendingSuggest();
        IsSuggestionsOpen = false;
        SelectedSuggestionIndex = -1;
        if (Suggestions.Count > 0)
            Suggestions.Clear();
    }

    private void CancelPendingSuggest()
    {
        _suggestCts?.Cancel();
        _suggestCts?.Dispose();
        _suggestCts = null;
    }

    private void SetQueryWithoutSuggestions(string value)
    {
        _suppressSuggestions = true;
        try
        {
            Query = value;
        }
        finally
        {
            _suppressSuggestions = false;
        }
    }

    [RelayCommand]
    private async Task SelectSuggestionAsync(string? word)
    {
        var selected = (word ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(selected))
            return;

        DismissSuggestions();
        SetQueryWithoutSuggestions(selected);
        await SearchForQueryAsync(selected).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task OpenHistoryAsync(QueryHistoryItem item)
    {
        HistoryExpanded = false;
        DismissSuggestions();
        SetQueryWithoutSuggestions(item.Capture.SelectedText);
        HasSearched = true;
        QueryError = "";
        await _lookup.StartLookupAsync(item.Capture, historyResult: item.Result);
    }

    [RelayCommand]
    private async Task SearchHistoryWordAsync(QueryFrequency item)
    {
        HistoryExpanded = false;
        await SearchForQueryAsync(item.LastSelection);
    }

    public async Task OpenHandoffAsync(MainWindowLookupHandoff handoff)
    {
        DismissSuggestions();
        SetQueryWithoutSuggestions(string.IsNullOrWhiteSpace(handoff.Result?.Word) ? handoff.Capture.SelectedText : handoff.Result.Word);
        QueryError = string.Empty;
        HasSearched = true;
        await _lookup.RestoreHandoffAsync(handoff).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task SearchAsync() => SearchForQueryAsync(Query);

    public async Task SearchForQueryAsync(string rawQuery)
    {
        var query = (rawQuery ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            DismissSuggestions();
            QueryError = "请输入要查询的单词或短语";
            HasSearched = false;
            return;
        }

        DismissSuggestions();
        SetQueryWithoutSuggestions(query);
        QueryError = string.Empty;
        HasSearched = true;

        var capture = new CaptureResult(
            query,
            "WordCatcher",
            "查词页面",
            new ScreenPoint(0, 0),
            DateTimeOffset.Now);

        await _lookup.StartLookupAsync(capture).ConfigureAwait(true);
    }

    [RelayCommand]
    private void ClearQuery()
    {
        DismissSuggestions();
        _lookup.CancelLookup();
        _lookup.IsLoading = false;
        _lookup.HasResult = false;
        _lookup.HasError = false;
        _lookup.CanSave = false;
        _lookup.IsEditingDefinition = false;
        _lookup.ClearSaveFeedback();
        _lookup.ActionStatusText = string.Empty;
        SetQueryWithoutSuggestions(string.Empty);
        QueryError = string.Empty;
        HasSearched = false;
    }
}
