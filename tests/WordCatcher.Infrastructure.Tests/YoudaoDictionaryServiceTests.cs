using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WordCatcher.Core.Enums;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;
using WordCatcher.Infrastructure.Dictionary;
using Xunit;

namespace WordCatcher.Infrastructure.Tests;

public sealed class YoudaoDictionaryServiceTests : IDisposable
{
    private readonly string _tempDir;

    public YoudaoDictionaryServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"youdao_dict_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void ParseResponse_MapsWordPhoneticsFormsExamplesEtymologyAndCollinsWithoutPollutingQuickSummary()
    {
        const string json = """
        {
          "input": "leverage",
          "ec": {
            "word": [
              {
                "usphone": "ˈlevərɪdʒ",
                "ukphone": "ˈliːvərɪdʒ",
                "return-phrase": { "l": { "i": "leverage" } },
                "trs": [
                  { "tr": [ { "l": { "i": "n. 影响力，手段；杠杆作用" } } ] },
                  { "tr": [ { "l": { "i": "v. 充分利用（资源、观点等）" } } ] }
                ],
                "wfs": [
                  { "wf": { "name": "过去式", "value": "leveraged" } },
                  { "wf": { "name": "现在分词", "value": "leveraging" } }
                ]
              }
            ]
          },
          "blng_sents_part": {
            "sentence-pair": [
              { "sentence": "They <b>leverage</b> their strengths.", "sentence-translation": "他们充分利用自身优势。" }
            ]
          },
          "etym": {
            "etyms": {
              "zh": [
                { "value": "来自 lever，杠杆。" }
              ]
            }
          },
          "collins": {
            "collins_entries": [
              {
                "entries": {
                  "entry": [
                    {
                      "tran_entry": [
                        {
                          "pos_entry": { "pos": "N-UNCOUNT", "pos_tips": "不可数名词" },
                          "tran": "<b>Leverage</b> is the ability to influence situations. 影响力",
                          "exam_sents": { "sent": [ { "eng_sent": "Financial leverage matters.", "chn_sent": "财务杠杆很重要。" } ] }
                        }
                      ]
                    }
                  ]
                }
              }
            ]
          }
        }
        """;

        var usResult = YoudaoDictionaryService.ParseResponse(json, "leverage", SpeechSettings.AccentUs);
        Assert.NotNull(usResult);
        Assert.Equal("leverage", usResult!.Word);
        Assert.Equal("/ˈlevərɪdʒ/", usResult.Reading);
        Assert.Equal("n.", usResult.PartOfSpeech);
        Assert.Equal(LookupSource.OnlineDictionary, usResult.Source);
        Assert.Equal("词源：来自 lever，杠杆。", usResult.MemoryHook);
        Assert.Contains("n. 影响力，手段；杠杆作用", usResult.Definition);
        Assert.Contains("v. 充分利用（资源、观点等）", usResult.Definition);
        Assert.NotNull(usResult.PosGroups);
        Assert.Equal(2, usResult.PosGroups!.Count);
        Assert.Equal("影响力，手段；杠杆作用", usResult.PosGroups[0].QuickSummary);
        Assert.Equal(2, usResult.PosGroups[0].Meanings.Count); // core ec + rare Collins
        Assert.Equal("rare", usResult.PosGroups[0].Meanings[1].Priority);
        Assert.Contains("英 /ˈliːvərɪdʒ/ · 美 /ˈlevərɪdʒ/", usResult.PosGroups[0].Meanings[0].UsageNote);
        Assert.Contains("过去式:leveraged", usResult.PosGroups[0].Meanings[0].UsageNote);
        Assert.Equal("They leverage their strengths.", usResult.PosGroups[0].Meanings[0].Examples[0].Text);
        Assert.Equal("Financial leverage matters.", usResult.PosGroups[0].Meanings[1].Examples[0].Text);

        var ukResult = YoudaoDictionaryService.ParseResponse(json, "leverage", SpeechSettings.AccentGb);
        Assert.NotNull(ukResult);
        Assert.Equal("/ˈliːvərɪdʒ/", ukResult!.Reading);
    }

    [Fact]
    public void ParseResponse_RejectsMismatchedReturnedWordAndSupportsPhrases()
    {
        const string mismatched = """
        {
          "input": "treason",
          "ec": { "word": [ { "return-phrase": { "l": { "i": "treason" } }, "trs": [ { "tr": [ { "l": { "i": "n. 叛国罪" } } ] } ] } ] }
        }
        """;
        Assert.Null(YoudaoDictionaryService.ParseResponse(mismatched, "digital"));

        const string phraseJson = """
        {
          "input": "take it in stride",
          "ec": {
            "word": [
              {
                "return-phrase": { "l": { "i": "take it in stride" } },
                "trs": [ { "tr": [ { "l": { "i": "从容应对：以平静的态度应对困难。" } } ] } ]
              }
            ]
          },
          "blng_sents_part": {
            "sentence-pair": [
              { "sentence": "Smile and take it in stride.", "sentence-translation": "微笑并从容应对。" }
            ]
          }
        }
        """;
        var phrase = YoudaoDictionaryService.ParseResponse(phraseJson, "take it in stride");
        Assert.NotNull(phrase);
        Assert.Equal("take it in stride", phrase!.Word);
        Assert.Equal("phr.", phrase.PosGroups![0].Pos);
        Assert.Equal("phr. 从容应对：以平静的态度应对困难。", phrase.Definition);
        Assert.Single(phrase.PosGroups[0].Meanings[0].Examples);
    }

    [Fact]
    public async Task LookupAsync_PersistsBoundedCacheHonorsTtlEvictionAndBypassCache()
    {
        var cachePath = Path.Combine(_tempDir, "cache.json");
        var now = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
        var callCount = 0;

        string BuildJson(string word, string gloss) => $$"""
        {
          "input": "{{word}}",
          "ec": { "word": [ { "usphone": "test", "trs": [ { "tr": [ { "l": { "i": "n. {{gloss}}" } } ] } ] } ] }
        }
        """;

        var handler = new StubHttpHandler(req =>
        {
            callCount++;
            var q = System.Web.HttpUtility.ParseQueryString(req.RequestUri!.Query)["q"]!;
            if (q == "mismatch")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(BuildJson("other", "错误词"), Encoding.UTF8, "application/json") };
            if (q == "error")
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(BuildJson(q, $"{q}-v{callCount}"), Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        using (var service = new YoudaoDictionaryService(
            http,
            settingsService: null,
            logger: null,
            cacheFilePath: cachePath,
            maxCacheEntries: 2,
            cacheTtl: TimeSpan.FromDays(7),
            utcNow: () => now))
        {
            var r1 = await service.LookupAsync("alpha");
            Assert.NotNull(r1);
            Assert.Contains("alpha-v1", r1!.Definition);

            // Second lookup hits in-memory cache
            var r1Cached = await service.LookupAsync("alpha");
            Assert.Contains("alpha-v1", r1Cached!.Definition);
            Assert.Equal(1, callCount);

            // Mismatched or error responses are not cached and return null cleanly
            Assert.Null(await service.LookupAsync("mismatch"));
            Assert.Null(await service.LookupAsync("error"));

            // Fill cache beyond max=2 (alpha -> beta -> gamma should evict oldest)
            now = now.AddMinutes(1);
            await service.LookupAsync("beta");
            now = now.AddMinutes(1);
            // Access alpha so beta becomes oldest
            await service.LookupAsync("alpha");
            now = now.AddMinutes(1);
            await service.LookupAsync("gamma");

            Assert.Equal(5, callCount); // alpha, mismatch, error, beta, gamma
        }

        // Reload in new instance from disk cache
        using (var reloaded = new YoudaoDictionaryService(
            http,
            settingsService: null,
            logger: null,
            cacheFilePath: cachePath,
            maxCacheEntries: 2,
            cacheTtl: TimeSpan.FromDays(7),
            utcNow: () => now))
        {
            // alpha and gamma remain cached
            var rAlpha = await reloaded.LookupAsync("alpha");
            Assert.Contains("alpha-v1", rAlpha!.Definition);
            Assert.Equal(5, callCount);

            // beta was evicted by LRU
            var rBeta = await reloaded.LookupAsync("beta");
            Assert.Contains("beta-v6", rBeta!.Definition);
            Assert.Equal(6, callCount);

            // bypassCache forces fresh fetch
            var rBetaFresh = await reloaded.LookupAsync("beta", bypassCache: true);
            Assert.Contains("beta-v7", rBetaFresh!.Definition);
            Assert.Equal(7, callCount);

            // Advance past TTL (7 days) -> cache expires explicitly
            now = now.AddDays(8);
            var rBetaExpired = await reloaded.LookupAsync("beta");
            Assert.Contains("beta-v8", rBetaExpired!.Definition);
            Assert.Equal(8, callCount);
        }
    }

    [Fact]
    public async Task LookupAsync_SharesCacheAcrossAccentsAndCoalescesConcurrentRequests()
    {
        var settings = new FakeSettingsService();
        settings.Current.Speech.Accent = SpeechSettings.AccentUs;
        var callCount = 0;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        const string leverageJson = """
        {
          "input": "leverage",
          "ec": {
            "exam_type": ["CET6", "考研", "商务英语"],
            "word": [
              {
                "usphone": "ˈlevərɪdʒ",
                "ukphone": "ˈliːvərɪdʒ",
                "return-phrase": { "l": { "i": "leverage" } },
                "trs": [ { "tr": [ { "l": { "i": "n. 影响力" } } ] } ]
              }
            ]
          }
        }
        """;

        var handler = new AsyncStubHttpHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("suggest"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"result":{"code":200},"data":{"entries":[{"entry":"leverage"},{"entry":"leveraged"},{"entry":"leverage"}]}}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }

            Interlocked.Increment(ref callCount);
            await gate.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(leverageJson, Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        using var service = new YoudaoDictionaryService(
            http,
            settingsService: settings,
            logger: null,
            cacheFilePath: string.Empty);

        var t1 = service.LookupAsync("leverage");
        var t2 = service.LookupAsync("leverage");
        gate.SetResult(true);
        var results = await Task.WhenAll(t1, t2);

        Assert.Equal(1, callCount);
        Assert.Equal("/ˈlevərɪdʒ/", results[0]!.Reading);
        Assert.Equal("/ˈlevərɪdʒ/", results[1]!.Reading);
        Assert.Contains("考纲标签：CET6 / 考研 / 商务英语", results[0]!.PosGroups![0].Meanings[0].UsageNote);

        // Switching accent reuses cached payload without issuing a second HTTP call
        settings.Current.Speech.Accent = SpeechSettings.AccentGb;
        var ukResult = await service.LookupAsync("leverage");
        Assert.Equal(1, callCount);
        Assert.Equal("/ˈliːvərɪdʒ/", ukResult!.Reading);

        // SuggestAsync parses and deduplicates entries cleanly
        var suggestions = await service.SuggestAsync("lever", limit: 5);
        Assert.Equal(["leverage", "leveraged"], suggestions);
    }

    [Fact]
    public async Task LookupAsync_SynchronousFailureIsRetryableAndWaiterCancellationDoesNotAbortOtherWaiter()
    {
        var shouldFail = true;
        var calls = 0;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new AsyncStubHttpHandler(async (req, ct) =>
        {
            var q = System.Web.HttpUtility.ParseQueryString(req.RequestUri!.Query)["q"]!;
            if (q == "syncfail")
            {
                if (shouldFail)
                    return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"input":"syncfail","ec":{"word":[{"usphone":"ok","trs":[{"tr":[{"l":{"i":"n. 恢复"}}]}]}]}}""", Encoding.UTF8, "application/json")
                };
            }

            Interlocked.Increment(ref calls);
            await gate.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"input":"shared","ec":{"word":[{"usphone":"ʃerd","trs":[{"tr":[{"l":{"i":"adj. 共享的"}}]}]}]}}""", Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        using var service = new YoudaoDictionaryService(http, cacheFilePath: string.Empty);

        // Synchronous-ish failure must NOT get stuck in _inFlight
        Assert.Null(await service.LookupAsync("syncfail"));
        shouldFail = false;
        var recovered = await service.LookupAsync("syncfail");
        Assert.NotNull(recovered);
        Assert.Equal("n. 恢复", recovered!.Definition);

        // One waiter cancels while the other finishes cleanly
        using var ctsA = new CancellationTokenSource();
        var waiterA = service.LookupAsync("shared", ct: ctsA.Token);
        var waiterB = service.LookupAsync("shared");
        ctsA.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiterA);
        gate.SetResult(true);
        var resultB = await waiterB;
        Assert.Equal(1, calls);
        Assert.NotNull(resultB);
        Assert.Equal("adj. 共享的", resultB!.Definition);
    }

    [Fact]
    public async Task CacheLoad_MigratesLegacyAccentKeysAndEnforcesMaxEntries()
    {
        var cachePath = Path.Combine(_tempDir, "legacy-cache.json");
        var now = new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);
        var legacyJson = $$"""
        {
          "Version": "youdao-jsonapi-v1",
          "Entries": [
            {
              "Key": "youdao|youdao-jsonapi-v1|en-US|alpha",
              "SchemaVersion": "youdao-jsonapi-v1",
              "CachedAtUtc": "{{now:O}}",
              "LastAccessedUtc": "{{now.AddMinutes(-5):O}}",
              "Result": { "Word": "alpha", "Reading": "/ˈælfə/", "PartOfSpeech": "n.", "Definition": "n. 阿尔法", "ContextTranslation": "", "Source": 1 }
            },
            {
              "Key": "youdao|youdao-jsonapi-v1|en-GB|alpha",
              "SchemaVersion": "youdao-jsonapi-v1",
              "CachedAtUtc": "{{now:O}}",
              "LastAccessedUtc": "{{now.AddMinutes(-1):O}}",
              "Result": { "Word": "alpha", "Reading": "/ˈælfə-uk/", "PartOfSpeech": "n.", "Definition": "n. 阿尔法", "ContextTranslation": "", "Source": 1 }
            },
            {
              "Key": "youdao|youdao-jsonapi-v1|beta",
              "SchemaVersion": "youdao-jsonapi-v1",
              "CachedAtUtc": "{{now:O}}",
              "LastAccessedUtc": "{{now.AddMinutes(-10):O}}",
              "UsPhone": "ˈbeɪtə",
              "UkPhone": "ˈbiːtə",
              "Result": { "Word": "beta", "Reading": "/ˈbeɪtə/", "PartOfSpeech": "n.", "Definition": "n. 贝塔", "ContextTranslation": "", "Source": 1 }
            }
          ]
        }
        """;
        await File.WriteAllTextAsync(cachePath, legacyJson);

        var calls = 0;
        var settings = new FakeSettingsService();
        settings.Current.Speech.Accent = SpeechSettings.AccentGb;
        using var http = new HttpClient(new StubHttpHandler(_ => { calls++; return new HttpResponseMessage(HttpStatusCode.NotFound); }));
        using var service = new YoudaoDictionaryService(http, settings, null, cachePath, maxCacheEntries: 1, utcNow: () => now);

        // Migrated alpha survives (newest LastAccessedUtc), beta was trimmed on load (max=1)
        var alpha = await service.LookupAsync("alpha");
        Assert.NotNull(alpha);
        Assert.Equal("/ˈælfə-uk/", alpha!.Reading);
        Assert.Equal(0, calls);

        settings.Current.Speech.Accent = SpeechSettings.AccentUs;
        var alphaUs = await service.LookupAsync("alpha");
        Assert.Equal("/ˈælfə/", alphaUs!.Reading);
        Assert.Equal(0, calls);

        // beta was trimmed so it attempts HTTP call
        Assert.Null(await service.LookupAsync("beta"));
        Assert.Equal(1, calls);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    private sealed class AsyncStubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public event Action<AppSettings>? SettingsChanged;
        public Task<AppSettings> LoadSettingsAsync(CancellationToken ct = default) => Task.FromResult(Current);
        public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public void NotifySettingsChanged() => SettingsChanged?.Invoke(Current);
    }
}
