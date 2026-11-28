using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WordCatcher.App.ViewModels;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;

namespace WordCatcher.App.Tests;

public sealed class WordLookupViewModelTests
{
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

    private sealed class FakeOfflineDict : IOfflineDictionaryService
    {
        public bool IsInstalled { get; set; }
        public DictionaryMetadata? Metadata => null;
        public IReadOnlyList<string> Suggestions { get; set; } = [];
        public int SuggestCalls { get; private set; }
        public Task<TranslationResult?> LookupAsync(string text, CancellationToken ct = default) => Task.FromResult<TranslationResult?>(null);
        public Task<IReadOnlyList<string>> SuggestAsync(string prefix, int limit = 6, CancellationToken ct = default)
        {
            SuggestCalls++;
            return Task.FromResult(Suggestions);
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
