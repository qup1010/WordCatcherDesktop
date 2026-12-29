using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WordCatcher.Core.Enums;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;
using WordCatcher.Infrastructure.Translation;
using Xunit;

namespace WordCatcher.Infrastructure.Tests;

public sealed class LookupServiceTests
{
    [Fact]
    public async Task ShortText_UsesOfflineDictionaryWithoutCallingAi()
    {
        var offline = new FakeOfflineDictionary
        {
            Result = CreateResult(LookupSource.OpenDictionary)
        };
        var ai = new FakeTranslationService();
        var service = new LookupService(offline, ai);

        var result = await service.LookupAsync(CreateCapture("quick"), forceAi: false);

        Assert.Equal(LookupSource.OpenDictionary, result.Source);
        Assert.Equal(1, offline.LookupCount);
        Assert.Equal(0, ai.CallCount);
    }

    [Fact]
    public async Task OfflineLookupFailure_ContinuesToMachineTranslationWithoutCallingAi()
    {
        var offline = new FakeOfflineDictionary
        {
            ThrowOnLookup = true
        };
        var machine = new FakeMachineTranslationService { Result = "快速翻译结果" };
        var ai = new FakeTranslationService { Result = CreateResult(LookupSource.Ai) };
        var service = new LookupService(offline, ai, machineTranslation: machine);

        var result = await service.LookupAsync(CreateCapture("quick"), forceAi: false);

        Assert.Equal(LookupSource.MachineTranslation, result.Source);
        Assert.Equal(1, offline.LookupCount);
        Assert.Equal(1, machine.CallCount);
        Assert.Equal(0, ai.CallCount);
    }

    [Fact]
    public async Task DictionaryMiss_UsesMachineTranslationWithoutCallingAi_AndLeavesContextTranslationEmptyByDefault()
    {
        var offline = new FakeOfflineDictionary { Result = null };
        var machine = new FakeMachineTranslationService { Result = "快速翻译结果" };
        var ai = new FakeTranslationService { Result = CreateResult(LookupSource.Ai) };
        var service = new LookupService(offline, ai, machineTranslation: machine);

        var result = await service.LookupAsync(CreateCapture("unfamiliar"), forceAi: false);

        Assert.Equal(LookupSource.MachineTranslation, result.Source);
        Assert.Equal("快速翻译结果", result.Definition);
        Assert.Equal(string.Empty, result.ContextTranslation);
        Assert.Equal(1, machine.CallCount);
        Assert.Equal(0, ai.CallCount);
    }

    [Theory]
    [InlineData(true, "English")]
    [InlineData(false, "French")]
    public async Task ChineseSelection_UsesQuickTranslationEvenWhenDictionaryHasAMatch(bool auto, string expected)
    {
        var settings = new FakeSettingsService();
        settings.Current.ExplainLanguage = " French ";
        settings.Current.AutoBidirectionalTranslation = auto;
        var offline = new FakeOfflineDictionary { Result = CreateResult(LookupSource.OpenDictionary) };
        var machine = new FakeMachineTranslationService { Result = "translated" };
        var service = new LookupService(offline, new FakeTranslationService(),
            settingsService: settings, machineTranslation: machine);

        var result = await service.LookupAsync(CreateCapture("你好"), forceAi: false);

        Assert.Equal(LookupSource.MachineTranslation, result.Source);
        Assert.Equal(expected, machine.LastTargetLanguage);
        Assert.Equal(0, offline.LookupCount);
    }

    [Fact]
    public async Task SentenceCacheSeparatesResultsByEffectiveTarget()
    {
        var settings = new FakeSettingsService();
        settings.Current.ExplainLanguage = "French";
        var machine = new FakeMachineTranslationService();
        machine.Handler = () => Task.FromResult(machine.LastTargetLanguage!);
        var service = new LookupService(new FakeOfflineDictionary(), new FakeTranslationService(),
            settingsService: settings, machineTranslation: machine);

        Assert.Equal("English", await service.TranslateSentenceAsync("你好。"));
        settings.Current.AutoBidirectionalTranslation = false;
        Assert.Equal("French", await service.TranslateSentenceAsync("你好。"));
        settings.Current.AutoBidirectionalTranslation = true;
        Assert.Equal("English", await service.TranslateSentenceAsync("你好。"));
        Assert.Equal(2, machine.CallCount);
    }

    [Fact]
    public async Task TranslateSentenceAsync_AlwaysUsesSelectedQuickProviderAndCachesRepeatedRequests()
    {
        var settings = new FakeSettingsService();
        var machine = new FakeMachineTranslationService { Result = "机翻整句结果" };
        var ai = new FakeTranslationService { SentenceResult = "AI 整句结果" };
        var service = new LookupService(new FakeOfflineDictionary(), ai, settingsService: settings, machineTranslation: machine);

        settings.Current.ExplainLanguage = "English";
        settings.Current.Translation.MachineTranslationProvider = "google";
        settings.Current.TranslationProfiles = [new TranslationProfile { Id = "ai-profile", MachineTranslationProvider = "microsoft" }];
        settings.Current.ActiveTranslationProfileId = "ai-profile";
        var mtFirst = await service.TranslateSentenceAsync("We sat on the bank.", "bank");
        var mtSecond = await service.TranslateSentenceAsync("We sat on the bank.", "bank");
        Assert.Equal("机翻整句结果", mtFirst);
        Assert.Equal("机翻整句结果", mtSecond);
        Assert.Equal(1, machine.CallCount);
        Assert.Equal(0, ai.SentenceCallCount);
        Assert.Equal("English", machine.LastTargetLanguage);
        Assert.Equal("google", machine.LastProvider);
    }

    [Fact]
    public async Task TranslateSentenceWithAiAsync_UsesAiOnlyWhenExplicitlyRequested()
    {
        var settings = new FakeSettingsService();
        var machine = new FakeMachineTranslationService { Result = "机翻整句结果" };
        var ai = new FakeTranslationService { SentenceResult = "AI 整句结果" };
        var service = new LookupService(new FakeOfflineDictionary(), ai, settingsService: settings, machineTranslation: machine);

        var aiFirst = await service.TranslateSentenceWithAiAsync("We sat on the bank.", "bank");
        var aiSecond = await service.TranslateSentenceWithAiAsync("We sat on the bank.", "bank");
        Assert.Equal("AI 整句结果", aiFirst);
        Assert.Equal("AI 整句结果", aiSecond);
        Assert.Equal(1, ai.SentenceCallCount);
        Assert.Equal(0, machine.CallCount);
    }

    [Fact]
    public async Task TranslateSentenceAsync_ReportsQuickFailureWithoutCallingAi()
    {
        var machine = new FakeMachineTranslationService { Failure = new InvalidOperationException("provider unavailable") };
        var ai = new FakeTranslationService { SentenceResult = "AI 整句结果" };
        var service = new LookupService(new FakeOfflineDictionary(), ai, machineTranslation: machine);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.TranslateSentenceAsync("We sat on the bank.", "bank"));

        Assert.Contains("在线快译失败", error.Message);
        Assert.Equal(1, machine.CallCount);
        Assert.Equal(0, ai.SentenceCallCount);

        var aiResult = await service.TranslateSentenceWithAiAsync("We sat on the bank.", "bank");
        Assert.Equal("AI 整句结果", aiResult);
        Assert.Equal(1, ai.SentenceCallCount);
    }

    [Fact]
    public async Task TranslateSentenceAsync_ClearsCacheWhenSettingsChange()
    {
        var settings = new FakeSettingsService();
        var machine = new FakeMachineTranslationService { Result = "译文" };
        var service = new LookupService(new FakeOfflineDictionary(), new FakeTranslationService(), settingsService: settings, machineTranslation: machine);

        await service.TranslateSentenceAsync("The bank is closed.", "bank");
        await service.TranslateSentenceAsync("The bank is closed.", "bank");
        Assert.Equal(1, machine.CallCount);

        settings.NotifySettingsChanged();
        await service.TranslateSentenceAsync("The bank is closed.", "bank");

        Assert.Equal(2, machine.CallCount);
    }

    [Fact]
    public async Task TranslateSentenceAsync_DoesNotCacheAnInFlightResultAfterSettingsChange()
    {
        var settings = new FakeSettingsService();
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var machine = new FakeMachineTranslationService
        {
            Handler = () => pending.Task
        };
        var service = new LookupService(new FakeOfflineDictionary(), new FakeTranslationService(), settingsService: settings, machineTranslation: machine);

        var firstRequest = service.TranslateSentenceAsync("The bank is closed.", "bank");
        settings.NotifySettingsChanged();
        pending.SetResult("旧设置的译文");
        Assert.Equal("旧设置的译文", await firstRequest);

        machine.Handler = () => Task.FromResult("新设置的译文");
        var secondResult = await service.TranslateSentenceAsync("The bank is closed.", "bank");

        Assert.Equal("新设置的译文", secondResult);
        Assert.Equal(2, machine.CallCount);
    }

    [Fact]
    public async Task QuickTranslationFailure_DoesNotSilentlyFallBackToAi()
    {
        var offline = new FakeOfflineDictionary { Result = null };
        var machine = new FakeMachineTranslationService { Failure = new InvalidOperationException("provider unavailable") };
        var ai = new FakeTranslationService { Result = CreateResult(LookupSource.Ai) };
        var service = new LookupService(offline, ai, machineTranslation: machine);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.LookupAsync(CreateCapture("A sentence to translate."), forceAi: false));

        Assert.Contains("在线快译失败", error.Message);
        Assert.Equal(1, machine.CallCount);
        Assert.Equal(0, ai.CallCount);
    }

    [Fact]
    public async Task ForceAi_CachesRepeatedLookupsAndBackfillsMemoryHookFromOfflineDictionary()
    {
        var offline = new FakeOfflineDictionary
        {
            Result = CreateResult(LookupSource.OpenDictionary) with { MemoryHook = "词根：quick（快）" }
        };
        var ai = new FakeTranslationService
        {
            Result = CreateResult(LookupSource.Ai) with { MemoryHook = null }
        };
        var service = new LookupService(offline, ai);
        var capture = CreateCapture("quick");

        var first = await service.LookupAsync(capture, forceAi: true);
        var second = await service.LookupAsync(capture, forceAi: true);

        Assert.Equal(LookupSource.Ai, first.Source);
        Assert.Equal("词根：quick（快）", first.MemoryHook);
        Assert.Equal("词根：quick（快）", second.MemoryHook);
        Assert.Equal(1, ai.CallCount);
    }

    private static CaptureResult CreateCapture(string text) =>
        new(text, "test.exe", "Test", new ScreenPoint(0, 0), DateTimeOffset.UtcNow);

    [Fact]
    public async Task StreamingLookupDelegatesCacheAndRegenerationToTranslationService()
    {
        var ai = new StreamingTranslationService();
        var service = new LookupService(new FakeOfflineDictionary(), ai);
        var progress = new Progress<TranslationResult>();
        var capture = CreateCapture("quick");
        await service.LookupStreamingAsync(capture, true, progress);
        await service.LookupStreamingAsync(capture, true, progress, bypassCache: true);
        await service.LookupStreamingAsync(capture, true, progress);
        Assert.Equal(new[] { false, true, false }, ai.BypassValues);
    }

    [Fact]
    public async Task OfflineFirst_UsesOfflineHitWithoutNetwork_AndFallsBackToOnlineForMissOrPhrase()
    {
        var settings = new FakeSettingsService();
        settings.Current.Dictionary.SourcePriority = DictionarySettings.SourcePriorityOfflineFirst;
        var offline = new FakeOfflineDictionary { Result = null };
        var online = new FakeOnlineDictionaryService { Result = CreateResult(LookupSource.OnlineDictionary) };
        var machine = new FakeMachineTranslationService { Result = "机翻" };
        var service = new LookupService(offline, new FakeTranslationService(),
            settingsService: settings, machineTranslation: machine, onlineDict: online);

        // 1. Offline miss -> Online dictionary
        var missResult = await service.LookupAsync(CreateCapture("tokenization"), forceAi: false);
        Assert.Equal(LookupSource.OnlineDictionary, missResult.Source);
        Assert.Equal(1, offline.LookupCount);
        Assert.Equal(1, online.CallCount);
        Assert.Equal(0, machine.CallCount);

        // 2. 4-word English phrase skips offline (>2 tokens) and hits online dictionary
        var phraseResult = await service.LookupAsync(CreateCapture("take it in stride"), forceAi: false);
        Assert.Equal(LookupSource.OnlineDictionary, phraseResult.Source);
        Assert.Equal(1, offline.LookupCount); // not incremented
        Assert.Equal(2, online.CallCount);

        // 3. Sentence skips both offline and online dictionaries -> machine translation
        var sentenceResult = await service.LookupAsync(CreateCapture("The results are preliminary."), forceAi: false);
        Assert.Equal(LookupSource.MachineTranslation, sentenceResult.Source);
        Assert.Equal(2, online.CallCount);
        Assert.Equal(1, machine.CallCount);

        // 4. Disabling OnlineFallback skips online dictionary on offline miss
        settings.Current.Dictionary.OnlineFallbackEnabled = false;
        var disabledFallback = await service.LookupAsync(CreateCapture("agentic"), forceAi: false);
        Assert.Equal(LookupSource.MachineTranslation, disabledFallback.Source);
        Assert.Equal(2, online.CallCount);
        Assert.Equal(2, machine.CallCount);
    }

    [Fact]
    public async Task OnlineFirst_PrefersOnlineDictionaryAndFallsBackToOfflineAndPropagatesBypassCache()
    {
        var settings = new FakeSettingsService();
        settings.Current.Dictionary.SourcePriority = DictionarySettings.SourcePriorityOnlineFirst;
        var offline = new FakeOfflineDictionary { Result = CreateResult(LookupSource.OpenDictionary) };
        var online = new FakeOnlineDictionaryService { Result = CreateResult(LookupSource.OnlineDictionary) };
        var machine = new FakeMachineTranslationService { Result = "机翻" };
        var service = new LookupService(offline, new FakeTranslationService(),
            settingsService: settings, machineTranslation: machine, onlineDict: online);

        var primary = await service.LookupStreamingAsync(CreateCapture("leverage"), forceAi: false, new Progress<TranslationResult>(), bypassCache: true);
        Assert.Equal(LookupSource.OnlineDictionary, primary.Source);
        Assert.Equal(1, online.CallCount);
        Assert.True(online.LastBypassCache);
        Assert.Equal(0, offline.LookupCount);

        // Online miss falls back to offline before machine translation
        online.Result = null;
        var fallback = await service.LookupAsync(CreateCapture("leverage"), forceAi: false);
        Assert.Equal(LookupSource.OpenDictionary, fallback.Source);
        Assert.Equal(1, offline.LookupCount);
        Assert.Equal(0, machine.CallCount);
    }

    [Fact]
    public async Task NonChineseTargetLanguage_SkipsChineseOnlineDictionary()
    {
        var settings = new FakeSettingsService();
        settings.Current.ExplainLanguage = "French";
        settings.Current.Dictionary.SourcePriority = DictionarySettings.SourcePriorityOnlineFirst;
        var offline = new FakeOfflineDictionary { Result = null };
        var online = new FakeOnlineDictionaryService { Result = CreateResult(LookupSource.OnlineDictionary) };
        var machine = new FakeMachineTranslationService { Result = "rapide" };
        var service = new LookupService(offline, new FakeTranslationService(),
            settingsService: settings, machineTranslation: machine, onlineDict: online);

        var result = await service.LookupAsync(CreateCapture("quick"), forceAi: false);
        Assert.Equal(LookupSource.MachineTranslation, result.Source);
        Assert.Equal(0, online.CallCount);
        Assert.Equal(1, machine.CallCount);
    }

    [Fact]
    public async Task DictionaryLookup_NormalizesFallbackWithoutMutatingAbbreviationsOrProperNouns()
    {
        var settings = new FakeSettingsService();
        settings.Current.Dictionary.SourcePriority = DictionarySettings.SourcePriorityOfflineFirst;
        var offline = new FakeOfflineDictionary
        {
            Handler = q => q == "model" ? CreateResult(LookupSource.OpenDictionary) : null
        };
        var online = new FakeOnlineDictionaryService
        {
            Handler = q => q == "McDonald's" ? CreateResult(LookupSource.OnlineDictionary) with { Word = "McDonald's" } : null
        };
        var machine = new FakeMachineTranslationService { Result = "句翻" };
        var service = new LookupService(offline, new FakeTranslationService(),
            settingsService: settings, machineTranslation: machine, onlineDict: online);

        // "model's" tries "model's" first, then falls back to "model"
        var possessive = await service.LookupAsync(CreateCapture("\"model's,\""), forceAi: false);
        Assert.Equal(LookupSource.OpenDictionary, possessive.Source);
        Assert.Equal(["model's", "model"], offline.Queries);

        // "McDonald's" hits exact form on online dict without falling back to "McDonald"
        offline.Queries.Clear();
        var properNoun = await service.LookupAsync(CreateCapture("McDonald's"), forceAi: false);
        Assert.Equal(LookupSource.OnlineDictionary, properNoun.Source);
        Assert.Equal("McDonald's", properNoun.Word);
        Assert.Equal(["McDonald's"], online.Queries);

        // Sentences and exclamation phrases skip both offline and online dictionaries
        var sentence = await service.LookupAsync(CreateCapture("Go now!"), forceAi: false);
        Assert.Equal(LookupSource.MachineTranslation, sentence.Source);
        Assert.Single(online.Queries);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingOnlineLookup_PreviewsOfflineAndReusesItOnMiss(bool onlineHit)
    {
        var offline = new FakeOfflineDictionary { Result = CreateResult(LookupSource.OpenDictionary) };
        var pending = new TaskCompletionSource<TranslationResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var online = new FakeOnlineDictionaryService { Pending = pending.Task };
        var service = new LookupService(offline, new FakeTranslationService(), onlineDict: online);
        var preview = new Preview();
        var lookup = service.LookupStreamingAsync(CreateCapture("quick"), false, preview);

        var first = await preview.Result.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(LookupSource.OpenDictionary, first.Source);
        Assert.False(lookup.IsCompleted);
        pending.SetResult(onlineHit ? CreateResult(LookupSource.OnlineDictionary) : null);
        Assert.Equal(onlineHit ? LookupSource.OnlineDictionary : LookupSource.OpenDictionary, (await lookup).Source);
        Assert.Equal(1, offline.LookupCount);
        Assert.Equal(1, online.CallCount);
    }

    [Fact]
    public async Task OfflineCache_RecomputesPhraseForSelectedOccurrenceAndRespectsRefresh()
    {
        var settings = new FakeSettingsService();
        var offline = new FakeOfflineDictionary { Result = CreateResult(LookupSource.OpenDictionary) };
        var service = new LookupService(offline, new FakeTranslationService(), settingsService: settings);
        const string sentence = "My account should take into account the fees.";
        var first = CreateCapture("account") with { Sentence = sentence, SentenceOffset = 3 };
        var second = first with { SentenceOffset = sentence.LastIndexOf("account", StringComparison.Ordinal) };
        Assert.Empty((await service.LookupAsync(first, false)).ReadingHint);
        Assert.Contains("take into account", (await service.LookupAsync(second, false)).ReadingHint);
        Assert.Empty((await service.LookupAsync(first with { SentenceOffset = -1 }, false)).ReadingHint);
        Assert.Equal(1, offline.LookupCount);
        settings.Current.Dictionary.PhraseHintsEnabled = false;
        Assert.Empty((await service.LookupStreamingAsync(second, false, new Preview(), bypassCache: true)).ReadingHint);
        Assert.Equal(2, offline.LookupCount);
        settings.NotifySettingsChanged();
        await service.LookupAsync(first, false);
        Assert.Equal(3, offline.LookupCount);
    }

    [Fact]
    public async Task AcademicHints_OptInAndDoNotRewriteDefinitionsOrLeakBetweenSentences()
    {
        var settings = new FakeSettingsService();
        var online = new FakeOnlineDictionaryService { Result = CreateResult(LookupSource.OnlineDictionary) };
        var service = new LookupService(new FakeOfflineDictionary(), new FakeTranslationService(),
            onlineDict: online, settingsService: settings);
        var capture = CreateCapture("representation") with { Sentence = "A visual representation of the image." };
        Assert.Empty((await service.LookupAsync(capture, false)).ReadingHint);
        settings.Current.Dictionary.AcademicHintsEnabled = true;
        var result = await service.LookupAsync(capture, false);
        Assert.Contains("视觉表征", result.ReadingHint);
        Assert.Equal(online.Result.Definition, result.Definition);
        var other = await service.LookupWithSourceAsync(capture with { Sentence = "Feature representation." },
            LookupSource.OnlineDictionary);
        Assert.Contains("特征表示", other!.ReadingHint);
        Assert.Empty(online.Result.ReadingHint);
    }

    private sealed class Preview : IProgress<TranslationResult>
    {
        public TaskCompletionSource<TranslationResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Report(TranslationResult value) => Result.TrySetResult(value);
    }

    private sealed class FakeOnlineDictionaryService : IOnlineDictionaryService
    {
        public Task<TranslationResult?>? Pending { get; init; }
        public int CallCount { get; private set; }
        public bool LastBypassCache { get; private set; }
        public string? LastQuery { get; private set; }
        public List<string> Queries { get; } = new();
        public TranslationResult? Result { get; set; }
        public Func<string, TranslationResult?>? Handler { get; set; }

        public Task<TranslationResult?> LookupAsync(string text, bool bypassCache = false, CancellationToken ct = default)
        {
            CallCount++;
            LastBypassCache = bypassCache;
            LastQuery = text;
            Queries.Add(text);
            return Pending ?? Task.FromResult(Handler != null ? Handler(text) : Result);
        }
    }

    private sealed class StreamingTranslationService : IStreamingTranslationService
    {
        public List<bool> BypassValues { get; } = new();
        public Task<TranslationResult> TranslateAsync(CaptureResult capture, CancellationToken ct = default)
            => throw new InvalidOperationException("Expected streaming path.");
        public Task<TranslationResult> TranslateStreamingAsync(CaptureResult capture,
            IProgress<TranslationResult> progress, bool bypassCache = false, CancellationToken ct = default)
        {
            BypassValues.Add(bypassCache);
            return Task.FromResult(CreateResult(LookupSource.Ai));
        }
    }

    private static TranslationResult CreateResult(LookupSource source) =>
        new("quick", "/kwɪk/", "adj.", "快速的", string.Empty, null, source, null, null);

    private sealed class FakeSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public event Action<AppSettings>? SettingsChanged;
        public Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default) => Task.FromResult(Current);
        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public void NotifySettingsChanged() => SettingsChanged?.Invoke(Current);
    }

    private sealed class FakeOfflineDictionary : IOfflineDictionaryService
    {
        public bool IsInstalled => true;
        public DictionaryMetadata? Metadata => null;
        public int LookupCount { get; private set; }
        public string? LastQuery { get; private set; }
        public List<string> Queries { get; } = new();
        public bool ThrowOnLookup { get; init; }
        public TranslationResult? Result { get; init; }
        public Func<string, TranslationResult?>? Handler { get; set; }

        public Task<TranslationResult?> LookupAsync(string text, CancellationToken ct = default)
        {
            LookupCount++;
            LastQuery = text;
            Queries.Add(text);
            if (ThrowOnLookup)
                throw new InvalidOperationException("fixture lookup failure");

            return Task.FromResult(Handler != null ? Handler(text) : Result);
        }
    }

    private sealed class FakeTranslationService : ITranslationService
    {
        public int CallCount { get; private set; }
        public int SentenceCallCount { get; private set; }
        public TranslationResult Result { get; init; } = CreateResult(LookupSource.Ai);
        public string SentenceResult { get; init; } = string.Empty;
        public Func<Task<string>>? SentenceHandler { get; set; }

        public Task<TranslationResult> TranslateAsync(CaptureResult capture, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(Result);
        }

        public Task<string> TranslateSentenceAsync(string sentence, string? selection = null, CancellationToken ct = default)
        {
            SentenceCallCount++;
            return SentenceHandler?.Invoke() ?? Task.FromResult(SentenceResult);
        }
    }

    private sealed class FakeMachineTranslationService : IMachineTranslationService
    {
        public int CallCount { get; private set; }
        public string Result { get; init; } = string.Empty;
        public Exception? Failure { get; init; }
        public Func<Task<string>>? Handler { get; set; }
        public string? LastTargetLanguage { get; private set; }
        public string? LastProvider { get; private set; }

        public Task<string> TranslateAsync(
            string text,
            string targetLanguage,
            string provider = "microsoft",
            CancellationToken ct = default)
        {
            CallCount++;
            LastTargetLanguage = targetLanguage;
            LastProvider = provider;
            if (Failure != null) throw Failure;
            return Handler?.Invoke() ?? Task.FromResult(Result);
        }
    }
}
