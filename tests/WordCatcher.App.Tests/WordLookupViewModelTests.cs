using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WordCatcher.App.ViewModels;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;

namespace WordCatcher.App.Tests;

public sealed class WordLookupViewModelTests
{
    private sealed class CountingHistory : IQueryHistory
    {
        public int ReadCount;
        public int RecordCount;
        public QueryHistoryItem? Latest;
        public Task<int> RecordAndCountAsync(CaptureResult capture, TranslationResult result, CancellationToken ct = default)
        {
            Latest = new QueryHistoryItem(capture, result);
            return Task.FromResult(++RecordCount);
        }

        public Task<IReadOnlyList<QueryHistoryItem>> ReadAsync(CancellationToken ct = default)
        {
            ++ReadCount;
            return Task.FromResult<IReadOnlyList<QueryHistoryItem>>(Latest == null ? [] : [Latest]);
        }

        public Task RecordAsync(CaptureResult capture, TranslationResult result, CancellationToken ct = default)
            => RecordAndCountAsync(capture, result, ct);
        public Task<IReadOnlyList<QueryFrequency>> ReadCountsAsync(bool frequentUnsaved, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<QueryFrequency>>([]);
        public Task ClearAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task HistoryOnlyReadsWhileOpenAndReleasesResultsWhenClosed()
    {
        var history = new CountingHistory();
        var (lookup, _, _, _) = LookupViewModelTests.Create(history: history);
        var page = new WordLookupViewModel(lookup);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        page.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(page.RecentLookups) && page.RecentLookups.Count > 0)
                loaded.TrySetResult();
        };

        await page.SearchForQueryAsync("digital");
        await page.SearchForQueryAsync("digital");
        Assert.Equal(2, history.RecordCount);
        Assert.Equal("已查 2 次", lookup.QueryCountText);
        Assert.Equal(0, history.ReadCount);
        page.HistoryExpanded = true;
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("digital", Assert.Single(page.RecentLookups).Capture.SelectedText);

        loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.SearchForQueryAsync("third");
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("third", Assert.Single(page.RecentLookups).Capture.SelectedText);
        page.HistoryExpanded = false;
        Assert.Empty(page.RecentLookups);
        await page.SearchForQueryAsync("fourth");
        Assert.Equal(4, history.RecordCount);
        Assert.Equal(2, history.ReadCount);
    }

    [Fact]
    public async Task SearchTrimsQueryAndReusesLookupResultFlow()
    {
        var (lookupVm, _, _, _) = LookupViewModelTests.Create();
        var pageVm = new WordLookupViewModel(lookupVm);

        pageVm.Query = "  digital  ";
        await pageVm.SearchCommand.ExecuteAsync(null);

        Assert.True(pageVm.HasSearched);
        Assert.Equal("digital", pageVm.Query);
        Assert.Equal("digital", lookupVm.SelectedText);
        Assert.True(lookupVm.HasResult);
    }

    [Fact]
    public async Task EmptyQueryShowsValidationAndDoesNotStartLookup()
    {
        var (lookupVm, _, _, _) = LookupViewModelTests.Create();
        var pageVm = new WordLookupViewModel(lookupVm);

        await pageVm.SearchCommand.ExecuteAsync(null);

        Assert.False(pageVm.HasSearched);
        Assert.Equal("请输入要查询的单词或短语", pageVm.QueryError);
        Assert.False(lookupVm.HasResult);
    }

    [Fact]
    public async Task ClearingQueryHidesPreviousResult()
    {
        var (lookupVm, _, _, _) = LookupViewModelTests.Create();
        var pageVm = new WordLookupViewModel(lookupVm) { Query = "digital" };
        await pageVm.SearchCommand.ExecuteAsync(null);

        pageVm.ClearQueryCommand.Execute(null);

        Assert.False(pageVm.HasSearched);
        Assert.False(lookupVm.HasResult);
        Assert.False(lookupVm.CanSave);
        Assert.Equal(string.Empty, pageVm.Query);
    }

    [Fact]
    public async Task SuggestionsFallBackToOnlineDictionaryWhenOfflineMissingOrEmpty()
    {
        var (lookupVm, _, _, _) = LookupViewModelTests.Create();
        var offline = new FakeOfflineDict { IsInstalled = false, Suggestions = [] };
        var online = new FakeOnlineDict { Suggestions = ["ephemeral", "ephemera"] };
        var settings = new FakeSettingsService();
        settings.Current.Dictionary.SourcePriority = DictionarySettings.SourcePriorityOfflineFirst;
        settings.Current.Dictionary.OnlineSuggestionsEnabled = true;
        settings.Current.Dictionary.OnlineFallbackEnabled = false; // explicit lookups and typing are independent

        var pageVm = new WordLookupViewModel(lookupVm, offline, online, settings, suggestDebounceMs: 0);
        pageVm.Query = "ephem";
        await Task.Delay(30);

        Assert.True(pageVm.IsSuggestionsOpen);
        Assert.Equal(["ephemeral", "ephemera"], pageVm.Suggestions);
        Assert.Equal(0, offline.SuggestCalls);
        Assert.Equal(1, online.SuggestCalls);

        // Installed offline dictionary with hit does NOT call online suggest
        offline.IsInstalled = true;
        offline.Suggestions = ["digital", "digitally"];
        pageVm.Query = "dig";
        await Task.Delay(30);

        Assert.Equal(["digital", "digitally"], pageVm.Suggestions);
        Assert.Equal(1, offline.SuggestCalls);
        Assert.Equal(1, online.SuggestCalls);

        // OnlineFirst prefers online suggest even when offline dictionary is installed
        settings.Current.Dictionary.SourcePriority = DictionarySettings.SourcePriorityOnlineFirst;
        online.Suggestions = ["leverage", "lever"];
        pageVm.Query = "lev";
        await Task.Delay(30);

        Assert.Equal(["leverage", "lever"], pageVm.Suggestions);
        Assert.Equal(2, online.SuggestCalls);

        // Empty offline list while installed triggers online fallback; disabling dictionary stops suggestions
        settings.Current.Dictionary.SourcePriority = DictionarySettings.SourcePriorityOfflineFirst;
        offline.IsInstalled = true;
        offline.Suggestions = [];
        online.Suggestions = ["ubiquitous"];
        pageVm.Query = "ubiq";
        await Task.Delay(30);
        Assert.Equal(["ubiquitous"], pageVm.Suggestions);
        Assert.Equal(3, online.SuggestCalls);

        settings.Current.Dictionary.Enabled = false;
        pageVm.Query = "seren";
        await Task.Delay(30);
        Assert.False(pageVm.IsSuggestionsOpen);
        Assert.Equal(3, online.SuggestCalls);
    }

    [Theory]
    [InlineData(DictionarySettings.SourcePriorityOfflineFirst)]
    [InlineData(DictionarySettings.SourcePriorityOnlineFirst)]
    public void SuggestionsStayLocalByDefaultEvenIfOnlineLookupIsAllowed(string priority)
    {
        var (lookupVm, _, _, _) = LookupViewModelTests.Create();
        var offline = new FakeOfflineDict { IsInstalled = true, Suggestions = ["digital"] };
        var online = new FakeOnlineDict { Suggestions = ["digitally"] };
        var settings = new FakeSettingsService();
        settings.Current.Dictionary.SourcePriority = priority;
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<DictionarySettings>("{}")!.OnlineSuggestionsEnabled);
        var pageVm = new WordLookupViewModel(lookupVm, offline, online, settings, suggestDebounceMs: 0);

        pageVm.Query = "dig";
        Assert.Equal(["digital"], pageVm.Suggestions);
        offline.Suggestions = [];
        pageVm.Query = "digitali";
        Assert.False(pageVm.IsSuggestionsOpen);
        Assert.Equal(0, online.SuggestCalls);
    }

    [Fact]
    public async Task TurningOffConsentWhileOfflineLookupIsPendingBlocksOnlineRequest()
    {
        var (lookupVm, _, _, _) = LookupViewModelTests.Create();
        var offlineResult = new TaskCompletionSource<IReadOnlyList<string>>();
        var offline = new FakeOfflineDict { IsInstalled = true, Pending = offlineResult.Task };
        var online = new FakeOnlineDict { Suggestions = ["digital"] };
        var settings = new FakeSettingsService();
        settings.Current.Dictionary.SourcePriority = DictionarySettings.SourcePriorityOfflineFirst;
        settings.Current.Dictionary.OnlineSuggestionsEnabled = true;
        var allows = true;
        var pageVm = new WordLookupViewModel(lookupVm, offline, online, settings, suggestDebounceMs: 0, () => allows);
        pageVm.Query = "dig";
        Assert.Equal(1, offline.SuggestCalls);

        allows = false; // the settings file may still be saving
        offlineResult.SetResult([]);
        await Task.Yield();

        Assert.Equal(0, online.SuggestCalls);
        Assert.False(pageVm.IsSuggestionsOpen);
    }

    private sealed class FakeOfflineDict : IOfflineDictionaryService
    {
        public bool IsInstalled { get; set; }
        public DictionaryMetadata? Metadata => null;
        public IReadOnlyList<string> Suggestions { get; set; } = [];
        public int SuggestCalls { get; private set; }
        public Task<IReadOnlyList<string>>? Pending { get; set; }
        public Task<TranslationResult?> LookupAsync(string text, CancellationToken ct = default) => Task.FromResult<TranslationResult?>(null);
        public Task<IReadOnlyList<string>> SuggestAsync(string prefix, int limit = 6, CancellationToken ct = default)
        {
            SuggestCalls++;
            return Pending ?? Task.FromResult(Suggestions);
        }
    }

    private sealed class FakeOnlineDict : IOnlineDictionaryService
    {
        public IReadOnlyList<string> Suggestions { get; set; } = [];
        public int SuggestCalls { get; private set; }
        public Task<TranslationResult?> LookupAsync(string text, bool bypassCache = false, CancellationToken ct = default)
            => Task.FromResult<TranslationResult?>(null);
        public Task<IReadOnlyList<string>> SuggestAsync(string prefix, int limit = 6, CancellationToken ct = default)
        {
            SuggestCalls++;
            return Task.FromResult(Suggestions);
        }
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public event Action<AppSettings>? SettingsChanged { add { } remove { } }
        public Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default) => Task.FromResult(Current);
        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
    }
}
