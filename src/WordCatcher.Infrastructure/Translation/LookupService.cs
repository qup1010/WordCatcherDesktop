using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using WordCatcher.Core.Helpers;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Enums;
using WordCatcher.Core.Models;

namespace WordCatcher.Infrastructure.Translation;

public sealed class LookupService : IStreamingLookupService
{
    private const int MaxAiCacheSize = 50;
    private const int MaxSentenceCacheSize = 100;
    private const int MaxOfflineCacheSize = 256;

    private readonly Dictionary<string, TranslationResult> _offlineCache = new(StringComparer.Ordinal);
    private readonly Queue<string> _offlineOrder = new();
    private DictionaryMetadata? _offlineVersion;

    private readonly IOfflineDictionaryService _offlineDict;
    private readonly IOnlineDictionaryService? _onlineDict;
    private readonly ITranslationService _aiTranslation;
    private readonly ILogger<LookupService>? _logger;
    private readonly ISettingsService? _settingsService;
    private readonly IMachineTranslationService? _machineTranslation;

    private readonly object _aiCacheLock = new();
    private readonly Dictionary<string, TranslationResult> _aiCache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _aiCacheOrder = new();

    private readonly object _sentenceCacheLock = new();
    private readonly Dictionary<string, string> _sentenceCache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _sentenceCacheOrder = new();
    private long _sentenceCacheSettingsVersion;

    public LookupService(
        IOfflineDictionaryService offlineDict,
        ITranslationService aiTranslation,
        ILogger<LookupService>? logger = null,
        ISettingsService? settingsService = null,
        IMachineTranslationService? machineTranslation = null,
        IOnlineDictionaryService? onlineDict = null)
    {
        _offlineDict = offlineDict;
        _onlineDict = onlineDict;
        _aiTranslation = aiTranslation;
        _logger = logger;
        _settingsService = settingsService;
        _machineTranslation = machineTranslation;
        if (_settingsService != null)
        {
            _settingsService.SettingsChanged += OnSettingsChanged;
        }
    }

    private void OnSettingsChanged(AppSettings _)
    {
        lock (_offlineCache)
        {
            _offlineCache.Clear();
            _offlineOrder.Clear();
        }
        lock (_sentenceCacheLock)
        {
            _sentenceCacheSettingsVersion++;
            _sentenceCache.Clear();
            _sentenceCacheOrder.Clear();
        }
    }

    public Task<TranslationResult> LookupAsync(CaptureResult capture, bool forceAi, CancellationToken ct = default)
        => LookupCoreAsync(capture, forceAi, null, false, ct);

    public async Task<TranslationResult?> LookupWithSourceAsync(
        CaptureResult capture,
        LookupSource preferredSource,
        bool bypassCache = false,
        CancellationToken ct = default)
    {
        var rawText = capture.SelectedText.Trim();
        if (string.IsNullOrEmpty(rawText))
            return null;

        var candidates = TextLanguageDetector.GetDictionaryLookupCandidates(rawText);
        if (candidates.Count == 0)
            return null;

        var textInfo = DescribeText(rawText);

        var result = preferredSource switch
        {
            LookupSource.OnlineDictionary when _onlineDict != null && TextLanguageDetector.IsDictionaryEligibleText(rawText, maxTokens: 5)
                => await TryLookupOnlineCandidatesAsync(candidates, bypassCache, textInfo, ct).ConfigureAwait(false),
            LookupSource.OpenDictionary when _offlineDict.IsInstalled && TextLanguageDetector.IsDictionaryEligibleText(rawText, maxTokens: 2)
                => await TryLookupOfflineCandidatesAsync(candidates, bypassCache, textInfo, ct).ConfigureAwait(false),
            _ => null
        };
        return result == null ? null : ReadingHints.Apply(result, capture, _settingsService?.Current.Dictionary);
    }

    public Task<string> TranslateSentenceAsync(string sentence, string? selection = null, CancellationToken ct = default)
        => TranslateSentenceCoreAsync(sentence, selection, useAi: false, ct);

    public Task<string> TranslateSentenceWithAiAsync(string sentence, string? selection = null, CancellationToken ct = default)
        => TranslateSentenceCoreAsync(sentence, selection, useAi: true, ct);

    private async Task<string> TranslateSentenceCoreAsync(string sentence, string? selection, bool useAi, CancellationToken ct)
    {
        var trimmedSentence = sentence?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedSentence))
            throw new ArgumentException("原句内容为空，无法翻译。", nameof(sentence));

        long cacheSettingsVersion;
        lock (_sentenceCacheLock)
        {
            cacheSettingsVersion = _sentenceCacheSettingsVersion;
        }

        var settings = _settingsService?.Current;
        var effectiveTargetLanguage = TextLanguageDetector.ResolveEffectiveTargetLanguage(
            trimmedSentence, settings?.ExplainLanguage, settings?.AutoBidirectionalTranslation ?? true);
        var provider = settings?.Translation.MachineTranslationProvider ?? "microsoft";
        var cacheKey = System.Text.Json.JsonSerializer.Serialize(new
        {
            mode = useAi ? "ai" : "mt",
            effectiveTargetLanguage,
            provider = useAi ? settings?.ActiveTranslationProfileId : provider,
            sentence = trimmedSentence,
            selection = selection?.Trim() ?? string.Empty
        });

        lock (_sentenceCacheLock)
        {
            if (_sentenceCacheSettingsVersion == cacheSettingsVersion
                && _sentenceCache.TryGetValue(cacheKey, out var cached))
            {
                _sentenceCacheOrder.Remove(cacheKey);
                _sentenceCacheOrder.AddLast(cacheKey);
                return cached;
            }
        }

        string translated;
        if (useAi)
        {
            translated = await _aiTranslation.TranslateSentenceAsync(trimmedSentence, selection, ct).ConfigureAwait(false);
        }
        else
        {
            if (_machineTranslation == null)
                throw new InvalidOperationException("在线翻译服务未初始化。");
            try
            {
                translated = await _machineTranslation.TranslateAsync(trimmedSentence, effectiveTargetLanguage, provider, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"在线快译失败：{ex.Message}", ex);
            }
        }

        if (string.IsNullOrWhiteSpace(translated))
            throw new InvalidOperationException(useAi ? "AI 翻译未返回结果。" : "在线快译未返回结果。请重试，或改用 AI。");

        lock (_sentenceCacheLock)
        {
            if (_sentenceCacheSettingsVersion != cacheSettingsVersion)
            {
                return translated;
            }

            if (_sentenceCache.ContainsKey(cacheKey))
            {
                _sentenceCacheOrder.Remove(cacheKey);
            }
            else if (_sentenceCache.Count >= MaxSentenceCacheSize && _sentenceCacheOrder.First is { } oldest)
            {
                _sentenceCache.Remove(oldest.Value);
                _sentenceCacheOrder.RemoveFirst();
            }

            _sentenceCache[cacheKey] = translated;
            _sentenceCacheOrder.AddLast(cacheKey);
        }

        return translated;
    }

    private async Task<TranslationResult> LookupCoreAsync(
        CaptureResult capture,
        bool forceAi,
        IProgress<TranslationResult>? progress,
        bool bypassCache,
        CancellationToken ct = default)
    {
        var rawText = capture.SelectedText.Trim();
        var textInfo = DescribeText(rawText);
        if (string.IsNullOrEmpty(rawText))
        {
            throw new ArgumentException("选中文本为空，无法查词。", nameof(capture));
        }

        var candidates = TextLanguageDetector.GetDictionaryLookupCandidates(rawText);
        var dictQuery = candidates.Count > 0 ? candidates[0] : string.Empty;
        var dictTokens = string.IsNullOrEmpty(dictQuery)
            ? Array.Empty<string>()
            : dictQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var isShortText = dictTokens.Length is > 0 and <= 2;

        var settings = _settingsService?.Current;
        var effectiveTargetLanguage = TextLanguageDetector.ResolveEffectiveTargetLanguage(
            rawText, settings?.ExplainLanguage, settings?.AutoBidirectionalTranslation ?? true);
        var dictionaryEnabled = settings?.Dictionary.Enabled ?? true;
        var isTargetChinese = IsChineseTargetLanguage(effectiveTargetLanguage);
        var canUseOffline = dictionaryEnabled && isTargetChinese && _offlineDict.IsInstalled
            && TextLanguageDetector.IsDictionaryEligibleText(rawText, maxTokens: 2);
        var canUseOnline = dictionaryEnabled && isTargetChinese && _onlineDict != null
            && TextLanguageDetector.IsDictionaryEligibleText(rawText, maxTokens: 5);
        var sourcePriority = DictionarySettings.NormalizeSourcePriority(settings?.Dictionary.SourcePriority);
        var onlineFallbackEnabled = settings?.Dictionary.OnlineFallbackEnabled ?? true;

        TranslationResult WithHints(TranslationResult result) => ReadingHints.Apply(result, capture, settings?.Dictionary);

        if (!forceAi)
        {
            if (sourcePriority == DictionarySettings.SourcePriorityOnlineFirst)
            {
                var online = canUseOnline
                    ? TryLookupOnlineCandidatesAsync(candidates, bypassCache, textInfo, ct)
                    : Task.FromResult<TranslationResult?>(null);
                Task<TranslationResult?>? preview = null;
                // Cached online hits need no extra work. If the network is slow,
                // show the local entry and reuse it if the preferred source misses.
                if (!online.IsCompleted && canUseOffline && progress != null)
                {
                    preview = TryLookupOfflineCandidatesAsync(candidates, bypassCache, textInfo, ct);
                    if (await Task.WhenAny(online, preview).ConfigureAwait(false) == preview
                        && !online.IsCompleted && await preview.ConfigureAwait(false) is { } partial)
                        progress.Report(WithHints(partial));
                }

                if (await online.ConfigureAwait(false) is { } onlineResult)
                    return WithHints(onlineResult);

                if (canUseOffline)
                {
                    var offlineResult = await (preview ?? TryLookupOfflineCandidatesAsync(candidates, bypassCache, textInfo, ct)).ConfigureAwait(false);
                    if (offlineResult != null)
                        return WithHints(offlineResult);
                }
            }
            else
            {
                if (canUseOffline)
                {
                    var offlineResult = await TryLookupOfflineCandidatesAsync(candidates, bypassCache, textInfo, ct).ConfigureAwait(false);
                    if (offlineResult != null)
                        return WithHints(offlineResult);
                }

                if (onlineFallbackEnabled && canUseOnline)
                {
                    var onlineResult = await TryLookupOnlineCandidatesAsync(candidates, bypassCache, textInfo, ct).ConfigureAwait(false);
                    if (onlineResult != null)
                        return WithHints(onlineResult);
                }
            }
        }

        // 2. Misses and sentences use the selected quick-translation provider.
        // AI is only requested by the explicit "AI 详解" action.
        if (!forceAi)
        {
            if (_machineTranslation == null)
                throw new InvalidOperationException("在线快译服务未初始化。请重试，或改用 AI 详解。");

            string translated;
            try
            {
                translated = await _machineTranslation.TranslateAsync(
                    rawText,
                    effectiveTargetLanguage,
                    settings?.Translation.MachineTranslationProvider ?? "microsoft",
                    ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Machine translation failed for selected text {TextInfo}", textInfo);
                throw new InvalidOperationException($"在线快译失败：{ex.Message}", ex);
            }

            if (string.IsNullOrWhiteSpace(translated))
                throw new InvalidOperationException("在线快译未返回结果。请重试，或改用 AI 详解。");

            _logger?.LogInformation("Machine translation hit for selected text {TextInfo}", textInfo);
            var quickResult = new TranslationResult(
                Word: rawText,
                Reading: string.Empty,
                PartOfSpeech: string.Empty,
                Definition: translated,
                ContextTranslation: string.Empty,
                MemoryHook: null,
                Source: LookupSource.MachineTranslation,
                SourceEntryId: null,
                SourceSchemaVersion: null);
            return isTargetChinese && isShortText ? WithHints(quickResult) : quickResult;
        }

        // 3. Explicit AI lookup (with LRU cache + dictionary MemoryHook/Reading backfill).
        var cacheKey = BuildAiCacheKey(capture, rawText, settings, effectiveTargetLanguage);
        var useLookupCache = _aiTranslation is not IStreamingTranslationService;
        if (useLookupCache && !bypassCache && TryGetCachedAiResult(cacheKey, out var cachedResult))
        {
            _logger?.LogInformation("AI translation cache hit for selected text {TextInfo}", textInfo);
            return cachedResult;
        }

        _logger?.LogInformation("Using AI translation for selected text {TextInfo} (forceAi={ForceAi}, isShort={IsShort})", textInfo, forceAi, isShortText);
        var aiResult = _aiTranslation is IStreamingTranslationService streaming && progress != null
            ? await streaming.TranslateStreamingAsync(capture, progress, bypassCache, ct).ConfigureAwait(false)
            : await _aiTranslation.TranslateAsync(capture, ct).ConfigureAwait(false);

        if ((canUseOffline || (canUseOnline && (sourcePriority == DictionarySettings.SourcePriorityOnlineFirst || onlineFallbackEnabled)))
            && (string.IsNullOrWhiteSpace(aiResult.MemoryHook) || string.IsNullOrWhiteSpace(aiResult.Reading)))
        {
            var rawBackfillTarget = !string.IsNullOrWhiteSpace(aiResult.Word) ? aiResult.Word : dictQuery;
            var lookupWord = TextLanguageDetector.NormalizeDictionaryLookupQuery(rawBackfillTarget);
            if (string.IsNullOrEmpty(lookupWord))
                lookupWord = dictQuery;

            TranslationResult? dictBackfill = null;

            if (canUseOffline && !string.IsNullOrEmpty(lookupWord))
            {
                try
                {
                    dictBackfill = await _offlineDict.LookupAsync(lookupWord, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    _logger?.LogDebug(ex, "Optional offline dictionary backfill skipped after AI lookup");
                }
            }

            if ((dictBackfill == null || string.IsNullOrWhiteSpace(aiResult.Reading) && string.IsNullOrWhiteSpace(dictBackfill.Reading))
                && string.IsNullOrWhiteSpace(aiResult.Reading)
                && canUseOnline
                && !string.IsNullOrEmpty(lookupWord)
                && (sourcePriority == DictionarySettings.SourcePriorityOnlineFirst || onlineFallbackEnabled))
            {
                try
                {
                    dictBackfill = await _onlineDict!.LookupAsync(lookupWord, bypassCache: false, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    _logger?.LogDebug(ex, "Optional online dictionary backfill skipped after AI lookup");
                }
            }

            if (dictBackfill != null)
            {
                aiResult = aiResult with
                {
                    Reading = !string.IsNullOrWhiteSpace(aiResult.Reading) ? aiResult.Reading : dictBackfill.Reading,
                    MemoryHook = !string.IsNullOrWhiteSpace(aiResult.MemoryHook) ? aiResult.MemoryHook : dictBackfill.MemoryHook,
                    PosGroups = aiResult.PosGroups is { Count: > 0 } ? aiResult.PosGroups : dictBackfill.PosGroups
                };
            }
        }

        if (useLookupCache) StoreCachedAiResult(cacheKey, aiResult);
        return aiResult;
    }

    private static string BuildAiCacheKey(
        CaptureResult capture, string trimmedText, AppSettings? settings, string effectiveTargetLanguage)
    {
        var active = settings?.ActiveTranslation;
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            settings?.ActiveTranslationProfileId, active?.BaseUrl, active?.Model,
            effectiveTargetLanguage, capture.Sentence, Text = trimmedText
        });
    }

    private bool TryGetCachedAiResult(string key, out TranslationResult result)
    {
        lock (_aiCacheLock)
        {
            if (_aiCache.TryGetValue(key, out result!))
            {
                _aiCacheOrder.Remove(key);
                _aiCacheOrder.AddLast(key);
                return true;
            }
        }

        result = null!;
        return false;
    }

    private void StoreCachedAiResult(string key, TranslationResult result)
    {
        lock (_aiCacheLock)
        {
            if (_aiCache.ContainsKey(key))
            {
                _aiCacheOrder.Remove(key);
            }
            else if (_aiCache.Count >= MaxAiCacheSize && _aiCacheOrder.First is { } oldest)
            {
                _aiCache.Remove(oldest.Value);
                _aiCacheOrder.RemoveFirst();
            }

            _aiCache[key] = result;
            _aiCacheOrder.AddLast(key);
        }
    }

    public Task<TranslationResult> LookupStreamingAsync(CaptureResult capture, bool forceAi,
        IProgress<TranslationResult> progress, bool bypassCache = false, CancellationToken ct = default)
        => LookupCoreAsync(capture, forceAi, progress, bypassCache, ct);

    private async Task<TranslationResult?> TryLookupOfflineCandidatesAsync(
        IReadOnlyList<string> candidates,
        bool bypassCache,
        string textInfo,
        CancellationToken ct)
    {
        foreach (var candidate in candidates)
        {
            var result = await TryLookupOfflineDictionaryAsync(candidate, bypassCache, textInfo, ct).ConfigureAwait(false);
            if (result != null)
                return result;
        }
        return null;
    }

    private async Task<TranslationResult?> TryLookupOnlineCandidatesAsync(
        IReadOnlyList<string> candidates,
        bool bypassCache,
        string textInfo,
        CancellationToken ct)
    {
        foreach (var candidate in candidates)
        {
            var result = await TryLookupOnlineDictionaryAsync(candidate, bypassCache, textInfo, ct).ConfigureAwait(false);
            if (result != null)
                return result;
        }
        return null;
    }

    private async Task<TranslationResult?> TryLookupOfflineDictionaryAsync(string text, bool bypassCache, string textInfo, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var version = _offlineDict.Metadata;
            lock (_offlineCache)
            {
                if (!ReferenceEquals(version, _offlineVersion))
                {
                    _offlineVersion = version;
                    _offlineCache.Clear();
                    _offlineOrder.Clear();
                }
                if (!bypassCache && _offlineCache.TryGetValue(text, out var cached))
                    return cached;
            }

            // Microsoft.Data.Sqlite performs its reads synchronously.
            var dictResult = await Task.Run(() => _offlineDict.LookupAsync(text, ct), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (dictResult != null)
            {
                lock (_offlineCache)
                {
                    if (ReferenceEquals(version, _offlineVersion))
                    {
                        if (!_offlineCache.ContainsKey(text))
                        {
                            if (_offlineCache.Count >= MaxOfflineCacheSize)
                                _offlineCache.Remove(_offlineOrder.Dequeue());
                            _offlineOrder.Enqueue(text);
                        }
                        _offlineCache[text] = dictResult;
                    }
                }
                _logger?.LogInformation("Offline dictionary hit for selected text {TextInfo}", textInfo);
                return dictResult;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Offline dictionary lookup failed for selected text {TextInfo}", textInfo);
        }

        return null;
    }

    private async Task<TranslationResult?> TryLookupOnlineDictionaryAsync(
        string text,
        bool bypassCache,
        string textInfo,
        CancellationToken ct)
    {
        if (_onlineDict == null)
            return null;

        try
        {
            var dictResult = await _onlineDict.LookupAsync(text, bypassCache, ct).ConfigureAwait(false);
            if (dictResult != null)
            {
                _logger?.LogInformation("Online dictionary hit for selected text {TextInfo}", textInfo);
                return dictResult;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Online dictionary lookup failed for selected text {TextInfo}", textInfo);
        }

        return null;
    }

    internal static bool IsOnlineDictionaryCandidate(string rawTrimmedText, string normalizedQuery, string[] normalizedTokens)
        => TextLanguageDetector.IsDictionaryEligibleText(rawTrimmedText, maxTokens: 5);

    internal static bool IsChineseTargetLanguage(string? targetLanguage)
    {
        if (string.IsNullOrWhiteSpace(targetLanguage))
            return true;

        var normalized = targetLanguage.Trim().ToLowerInvariant();
        return normalized.Contains("中文")
            || normalized.StartsWith("zh", StringComparison.Ordinal)
            || normalized.Contains("chinese");
    }

    private static string DescribeText(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..12].ToLowerInvariant();
        return $"length={text.Length},sha256={hash}";
    }
}
