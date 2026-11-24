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

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }
}
