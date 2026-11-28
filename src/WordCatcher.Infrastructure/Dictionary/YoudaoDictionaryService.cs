using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using WordCatcher.Core.Enums;
using WordCatcher.Core.Helpers;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;

namespace WordCatcher.Infrastructure.Dictionary;

public sealed partial class YoudaoDictionaryService : IOnlineDictionaryService, IDisposable
{
    public const string ProviderId = "youdao";
    public const string SchemaVersion = "youdao-jsonapi-v1";
    public const int DefaultMaxCacheEntries = 500;
    public static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromDays(14);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SuggestTimeout = TimeSpan.FromMilliseconds(2500);

    private const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        WriteIndented = false
    };

    private readonly HttpClient _httpClient;
    private readonly ISettingsService? _settingsService;
    private readonly ILogger<YoudaoDictionaryService>? _logger;
    private readonly string? _cacheFilePath;
    private readonly int _maxCacheEntries;
    private readonly TimeSpan _cacheTtl;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly SemaphoreSlim _cacheGate = new(1, 1);
    private readonly object _inFlightLock = new();
    private readonly Dictionary<string, Task<ParsedYoudaoPayload?>> _inFlight = new(StringComparer.Ordinal);
    private Dictionary<string, CachedDictionaryEntry>? _memoryCache;

    public YoudaoDictionaryService(
        HttpClient httpClient,
        ISettingsService? settingsService = null,
        ILogger<YoudaoDictionaryService>? logger = null,
        string? cacheFilePath = null,
        int maxCacheEntries = DefaultMaxCacheEntries,
        TimeSpan? cacheTtl = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _settingsService = settingsService;
        _logger = logger;
        _maxCacheEntries = Math.Max(1, maxCacheEntries);
        _cacheTtl = cacheTtl is { } ttl && ttl > TimeSpan.Zero ? ttl : DefaultCacheTtl;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

        if (cacheFilePath == null)
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _cacheFilePath = Path.Combine(localAppData, "WordCatcher", "cache", "online-dict-v1.json");
        }
        else if (string.IsNullOrWhiteSpace(cacheFilePath))
        {
            // Explicit empty string disables disk persistence (in-memory bounded cache only, helpful for tests).
            _cacheFilePath = null;
        }
        else
        {
            _cacheFilePath = cacheFilePath;
        }
    }

    public async Task<TranslationResult?> LookupAsync(string text, bool bypassCache = false, CancellationToken ct = default)
    {
        var query = NormalizeQuery(text);
        if (string.IsNullOrEmpty(query))
            return null;

        var accent = SpeechSettings.NormalizeAccent(_settingsService?.Current.Speech?.Accent);
        var cacheKey = BuildCacheKey(query);

        if (!bypassCache)
        {
            var cached = await TryGetCachedAsync(cacheKey, accent, ct).ConfigureAwait(false);
            if (cached != null)
                return cached;
        }

        Task<ParsedYoudaoPayload?> fetchTask;
        if (bypassCache)
        {
            fetchTask = FetchAndCacheCoreAsync(query, cacheKey);
        }
        else
        {
            TaskCompletionSource<ParsedYoudaoPayload?>? createdTcs = null;
            lock (_inFlightLock)
            {
                if (!_inFlight.TryGetValue(cacheKey, out fetchTask!))
                {
                    createdTcs = new TaskCompletionSource<ParsedYoudaoPayload?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    fetchTask = createdTcs.Task;
                    _inFlight[cacheKey] = fetchTask;
                }
            }

            if (createdTcs != null)
                _ = ExecuteInFlightAsync(query, cacheKey, createdTcs);
        }

        var payload = await fetchTask.WaitAsync(ct).ConfigureAwait(false);
        return payload == null ? null : ApplyAccent(payload, accent);
    }

    public async Task<IReadOnlyList<string>> SuggestAsync(string prefix, int limit = 6, CancellationToken ct = default)
    {
        var query = NormalizeQuery(prefix);
        var cappedLimit = Math.Clamp(limit, 1, 10);
        if (string.IsNullOrEmpty(query)
            || query.Length < 2
            || query.Length > 40
            || !TextLanguageDetector.IsEnglishText(query))
        {
            return Array.Empty<string>();
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(SuggestTimeout);

            var url = $"https://dict.youdao.com/suggest?num={cappedLimit}&ver=3.0&doctype=json&cache=false&le=en&q={Uri.EscapeDataString(query)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");

            using var response = await _httpClient.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return Array.Empty<string>();

            var json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            return ParseSuggestionsResponse(json, cappedLimit);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Youdao dictionary suggestion request failed");
            return Array.Empty<string>();
        }
    }

    public static IReadOnlyList<string> ParseSuggestionsResponse(string json, int limit = 6)
    {
        if (string.IsNullOrWhiteSpace(json) || limit <= 0)
            return Array.Empty<string>();

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Array.Empty<string>();

            if (root.TryGetProperty("result", out var resultEl)
                && resultEl.ValueKind == JsonValueKind.Object
                && resultEl.TryGetProperty("code", out var codeEl)
                && codeEl.ValueKind == JsonValueKind.Number
                && codeEl.GetInt32() != 200)
            {
                return Array.Empty<string>();
            }

            if (!root.TryGetProperty("data", out var dataEl)
                || dataEl.ValueKind != JsonValueKind.Object
                || !dataEl.TryGetProperty("entries", out var entriesEl)
                || entriesEl.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<string>();
            }

            var results = new List<string>(Math.Min(limit, entriesEl.GetArrayLength()));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in entriesEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    continue;
                var entry = GetTrimmedString(item, "entry");
                if (!string.IsNullOrEmpty(entry) && seen.Add(entry))
                {
                    results.Add(entry);
                    if (results.Count >= limit)
                        break;
                }
            }

            return results;
        }
    }

    public static TranslationResult? ParseResponse(
        string json,
        string query,
        string accent = SpeechSettings.AccentUs)
    {
        var payload = ParseResponsePayload(json, query, accent);
        return payload?.Result;
    }

    internal static ParsedYoudaoPayload? ParseResponsePayload(
        string json,
        string query,
        string accent = SpeechSettings.AccentUs)
    {
        if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(query))
            return null;

        var normalizedQuery = NormalizeQuery(query);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            // 防止内部接口偶发返回错词/随机词条，必须校验返回输入词与查询词一致。
            if (root.TryGetProperty("input", out var inputEl) && inputEl.ValueKind == JsonValueKind.String)
            {
                var returnedInput = NormalizeQuery(inputEl.GetString() ?? string.Empty);
                if (!string.Equals(returnedInput, normalizedQuery, StringComparison.OrdinalIgnoreCase))
                    return null;
            }

            if (!TryGetEcWord(root, out var ecEl, out var ecWord))
                return null;

            var headword = ExtractReturnPhrase(ecWord);
            if (string.IsNullOrWhiteSpace(headword))
                headword = normalizedQuery;
            else if (!root.TryGetProperty("input", out _))
            {
                if (!string.Equals(NormalizeQuery(headword), normalizedQuery, StringComparison.OrdinalIgnoreCase))
                    return null;
            }

            var ecLines = ExtractEcLines(ecWord);
            if (ecLines.Count == 0)
                return null;

            var ukPhone = GetTrimmedString(ecWord, "ukphone").Trim('/');
            var usPhone = GetTrimmedString(ecWord, "usphone").Trim('/');
            var reading = FormatPrimaryReading(usPhone, ukPhone, accent);

            var wordForms = ExtractWordForms(ecWord);
            var examTypes = ExtractExamTypes(ecEl);
            var bilingualExamples = ExtractBilingualExamples(root, maxCount: 3);
            var collinsEntries = ExtractCollinsMeanings(root, maxCount: 4);
            var memoryHook = ExtractMemoryHook(root);

            var usageNotes = new List<string>();
            if (!string.IsNullOrEmpty(usPhone) && !string.IsNullOrEmpty(ukPhone)
                && !string.Equals(usPhone, ukPhone, StringComparison.Ordinal))
            {
                usageNotes.Add($"英 /{ukPhone}/ · 美 /{usPhone}/");
            }
            if (examTypes.Count > 0)
            {
                usageNotes.Add($"考纲标签：{string.Join(" / ", examTypes)}");
            }
            if (wordForms.Count > 0)
            {
                usageNotes.Add($"词形变化：{string.Join(" · ", wordForms)}");
            }

            var firstUsageNote = usageNotes.Count > 0 ? string.Join("\n", usageNotes) : null;

            var posBuckets = new Dictionary<string, List<DictMeaning>>(StringComparer.OrdinalIgnoreCase);
            var posOrder = new List<string>();
            var definitionLines = new List<string>();
            var primaryPos = string.Empty;
            var attachedExtras = false;

            foreach (var rawLine in ecLines)
            {
                var (pos, gloss) = SplitPosAndDefinition(rawLine, normalizedQuery);
                if (string.IsNullOrWhiteSpace(gloss))
                    continue;

                if (string.IsNullOrEmpty(primaryPos) && !string.IsNullOrEmpty(pos))
                    primaryPos = pos;

                definitionLines.Add(string.IsNullOrEmpty(pos) ? gloss : $"{pos} {gloss}");

                var groupKey = pos;
                if (!posBuckets.TryGetValue(groupKey, out var meanings))
                {
                    meanings = new List<DictMeaning>();
                    posBuckets[groupKey] = meanings;
                    posOrder.Add(groupKey);
                }

                IReadOnlyList<DictExample> examples = Array.Empty<DictExample>();
                string? note = null;
                if (!attachedExtras)
                {
                    examples = bilingualExamples;
                    note = firstUsageNote;
                    attachedExtras = true;
                }

                meanings.Add(new DictMeaning(
                    SenseId: $"yd-{posOrder.Count}-{meanings.Count + 1}",
                    Priority: "core",
                    ShortGloss: gloss,
                    LearnerExplanation: null,
                    Examples: examples,
                    UsageNote: note));
            }

            if (definitionLines.Count == 0)
                return null;

            foreach (var collins in collinsEntries)
            {
                var posKey = collins.Pos;
                if (!posBuckets.TryGetValue(posKey, out var meanings))
                {
                    if (posOrder.Count == 1)
                    {
                        posKey = posOrder[0];
                        meanings = posBuckets[posKey];
                    }
                    else
                    {
                        meanings = new List<DictMeaning>();
                        posBuckets[posKey] = meanings;
                        posOrder.Add(posKey);
                    }
                }

                meanings.Add(new DictMeaning(
                    SenseId: $"yd-collins-{meanings.Count + 1}",
                    Priority: "rare",
                    ShortGloss: collins.Gloss,
                    LearnerExplanation: collins.Explanation,
                    Examples: collins.Examples,
                    UsageNote: collins.UsageNote));
            }

            var posGroups = new List<DictPosGroup>(posOrder.Count);
            foreach (var posKey in posOrder)
            {
                var ordered = posBuckets[posKey]
                    .OrderBy(m => m.PriorityRank)
                    .Select((m, idx) => m with { DisplayNumber = idx + 1 })
                    .ToList();
                var groupLabel = string.IsNullOrEmpty(posKey)
                    ? (normalizedQuery.Contains(' ') ? "phr." : "释义")
                    : posKey;
                posGroups.Add(new DictPosGroup(groupLabel, null, ordered));
            }

            var result = new TranslationResult(
                Word: headword,
                Reading: reading,
                PartOfSpeech: primaryPos,
                Definition: string.Join("\n", definitionLines),
                ContextTranslation: string.Empty,
                MemoryHook: memoryHook,
                Source: LookupSource.OnlineDictionary,
                SourceEntryId: ProviderId,
                SourceSchemaVersion: SchemaVersion,
                PosGroups: posGroups);

            return new ParsedYoudaoPayload(result, usPhone, ukPhone);
        }
    }

    public void Dispose()
    {
        _cacheGate.Dispose();
    }

    private async Task ExecuteInFlightAsync(
        string query,
        string cacheKey,
        TaskCompletionSource<ParsedYoudaoPayload?> tcs)
    {
        ParsedYoudaoPayload? payload = null;
        try
        {
            payload = await FetchAndCacheCoreAsync(query, cacheKey).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Unexpected failure in Youdao in-flight lookup");
        }
        finally
        {
            lock (_inFlightLock)
            {
                if (_inFlight.TryGetValue(cacheKey, out var current) && ReferenceEquals(current, tcs.Task))
                    _inFlight.Remove(cacheKey);
            }

            tcs.TrySetResult(payload);
        }
    }

    private async Task<ParsedYoudaoPayload?> FetchAndCacheCoreAsync(string query, string cacheKey)
    {
        string json;
        try
        {
            using var timeoutCts = new CancellationTokenSource(RequestTimeout);
            var url = $"https://dict.youdao.com/jsonapi?q={Uri.EscapeDataString(query)}&doctype=json";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");

            using var response = await _httpClient.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogWarning("Youdao dictionary returned HTTP {StatusCode}", (int)response.StatusCode);
                return null;
            }

            json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Youdao dictionary request failed");
            return null;
        }

        var payload = ParseResponsePayload(json, query, SpeechSettings.AccentUs);
        if (payload == null)
        {
            _logger?.LogDebug("Youdao dictionary returned no valid ec entry for query length {Length}", query.Length);
            return null;
        }

        await StoreCachedAsync(cacheKey, payload, CancellationToken.None).ConfigureAwait(false);
        return payload;
    }

    private async Task<TranslationResult?> TryGetCachedAsync(string key, string accent, CancellationToken ct)
    {
        await _cacheGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var cache = await EnsureCacheLoadedAsync(ct).ConfigureAwait(false);
            var now = _utcNow();
            var pruned = PruneExpired(cache, now);

            if (cache.TryGetValue(key, out var entry) && entry.Result != null)
            {
                entry.LastAccessedUtc = now;
                if (pruned)
                    await PersistCacheLockedAsync(cache, ct).ConfigureAwait(false);
                return ApplyAccent(new ParsedYoudaoPayload(entry.Result, entry.UsPhone, entry.UkPhone), accent);
            }

            if (pruned)
                await PersistCacheLockedAsync(cache, ct).ConfigureAwait(false);
            return null;
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    private async Task StoreCachedAsync(string key, ParsedYoudaoPayload payload, CancellationToken ct)
    {
        await _cacheGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var cache = await EnsureCacheLoadedAsync(ct).ConfigureAwait(false);
            var now = _utcNow();
            PruneExpired(cache, now);

            cache[key] = new CachedDictionaryEntry
            {
                Key = key,
                SchemaVersion = SchemaVersion,
                CachedAtUtc = now,
                LastAccessedUtc = now,
                UsPhone = payload.UsPhone,
                UkPhone = payload.UkPhone,
                Result = payload.Result
            };

            while (cache.Count > _maxCacheEntries)
            {
                var oldestKey = cache
                    .OrderBy(kv => kv.Value.LastAccessedUtc)
                    .Select(kv => kv.Key)
                    .FirstOrDefault();
                if (oldestKey == null) break;
                cache.Remove(oldestKey);
            }

            await PersistCacheLockedAsync(cache, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to update Youdao online dictionary cache");
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    private async Task<Dictionary<string, CachedDictionaryEntry>> EnsureCacheLoadedAsync(CancellationToken ct)
    {
        if (_memoryCache != null)
            return _memoryCache;

        var loaded = new Dictionary<string, CachedDictionaryEntry>(StringComparer.Ordinal);
        var needsPersist = false;
        if (!string.IsNullOrEmpty(_cacheFilePath) && File.Exists(_cacheFilePath))
        {
            try
            {
                var json = await File.ReadAllTextAsync(_cacheFilePath, ct).ConfigureAwait(false);
                var payload = JsonSerializer.Deserialize<OnlineDictionaryCacheFile>(json, CacheJsonOptions);
                if (payload?.Entries != null)
                {
                    var now = _utcNow();
                    foreach (var entry in payload.Entries)
                    {
                        if (entry == null
                            || string.IsNullOrEmpty(entry.Key)
                            || entry.SchemaVersion != SchemaVersion
                            || entry.Result == null
                            || now - entry.CachedAtUtc > _cacheTtl)
                        {
                            if (entry != null) needsPersist = true;
                            continue;
                        }

                        var normalizedEntry = NormalizeLoadedEntry(entry, out var migrated);
                        if (migrated)
                            needsPersist = true;

                        if (!loaded.TryGetValue(normalizedEntry.Key, out var existing)
                            || normalizedEntry.LastAccessedUtc > existing.LastAccessedUtc)
                        {
                            if (existing != null)
                            {
                                // Preserve whichever phone slot came from another legacy accent entry when merging.
                                if (string.IsNullOrEmpty(normalizedEntry.UsPhone) && !string.IsNullOrEmpty(existing.UsPhone))
                                    normalizedEntry.UsPhone = existing.UsPhone;
                                if (string.IsNullOrEmpty(normalizedEntry.UkPhone) && !string.IsNullOrEmpty(existing.UkPhone))
                                    normalizedEntry.UkPhone = existing.UkPhone;
                                needsPersist = true;
                            }

                            loaded[normalizedEntry.Key] = normalizedEntry;
                        }
                    }

                    while (loaded.Count > _maxCacheEntries)
                    {
                        var oldestKey = loaded
                            .OrderBy(kv => kv.Value.LastAccessedUtc)
                            .Select(kv => kv.Key)
                            .FirstOrDefault();
                        if (oldestKey == null) break;
                        loaded.Remove(oldestKey);
                        needsPersist = true;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Ignoring unreadable online dictionary cache file at {Path}", _cacheFilePath);
            }
        }

        _memoryCache = loaded;
        if (needsPersist)
        {
            try
            {
                await PersistCacheLockedAsync(_memoryCache, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Failed to persist migrated online dictionary cache");
            }
        }
        return _memoryCache;
    }

    private static CachedDictionaryEntry NormalizeLoadedEntry(CachedDictionaryEntry entry, out bool migrated)
    {
        migrated = false;
        var parts = entry.Key.Split('|');
        // Legacy v1 cache keys included an accent segment: provider|schema|accent|normalizedQuery
        if (parts.Length == 4 && parts[0] == ProviderId && parts[1] == SchemaVersion)
        {
            var legacyAccent = SpeechSettings.NormalizeAccent(parts[2]);
            var migratedKey = $"{ProviderId}|{SchemaVersion}|{parts[3].ToLowerInvariant()}";
            var readingIpa = entry.Result?.Reading?.Trim().Trim('/') ?? string.Empty;
            var usPhone = entry.UsPhone;
            var ukPhone = entry.UkPhone;
            if (!string.IsNullOrEmpty(readingIpa))
            {
                if (string.Equals(legacyAccent, SpeechSettings.AccentGb, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(ukPhone)) ukPhone = readingIpa;
                }
                else
                {
                    if (string.IsNullOrEmpty(usPhone)) usPhone = readingIpa;
                }
            }

            migrated = true;
            return new CachedDictionaryEntry
            {
                Key = migratedKey,
                SchemaVersion = entry.SchemaVersion,
                CachedAtUtc = entry.CachedAtUtc,
                LastAccessedUtc = entry.LastAccessedUtc,
                UsPhone = usPhone,
                UkPhone = ukPhone,
                Result = entry.Result
            };
        }

        return entry;
    }

    private async Task PersistCacheLockedAsync(Dictionary<string, CachedDictionaryEntry> cache, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(_cacheFilePath))
            return;

        var dir = Path.GetDirectoryName(_cacheFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var payload = new OnlineDictionaryCacheFile
        {
            Version = SchemaVersion,
            Entries = cache.Values.OrderByDescending(e => e.LastAccessedUtc).Take(_maxCacheEntries).ToList()
        };

        var json = JsonSerializer.Serialize(payload, CacheJsonOptions);
        var tempPath = $"{_cacheFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, json, ct).ConfigureAwait(false);
            File.Move(tempPath, _cacheFilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
            }
        }
    }

    private bool PruneExpired(Dictionary<string, CachedDictionaryEntry> cache, DateTimeOffset now)
    {
        var expiredKeys = cache
            .Where(kv => kv.Value.SchemaVersion != SchemaVersion || now - kv.Value.CachedAtUtc > _cacheTtl)
            .Select(kv => kv.Key)
            .ToList();

        foreach (var expired in expiredKeys)
            cache.Remove(expired);

        return expiredKeys.Count > 0;
    }

    private static TranslationResult ApplyAccent(ParsedYoudaoPayload payload, string accent)
    {
        if (string.IsNullOrEmpty(payload.UsPhone) && string.IsNullOrEmpty(payload.UkPhone))
            return payload.Result;

        var reading = FormatPrimaryReading(payload.UsPhone, payload.UkPhone, accent);
        return string.Equals(reading, payload.Result.Reading, StringComparison.Ordinal)
            ? payload.Result
            : payload.Result with { Reading = reading };
    }

    private static string BuildCacheKey(string normalizedQuery)
        => $"{ProviderId}|{SchemaVersion}|{normalizedQuery.ToLowerInvariant()}";

    private static string NormalizeQuery(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        return string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool TryGetEcWord(JsonElement root, out JsonElement ec, out JsonElement ecWord)
    {
        ecWord = default;
        if (!root.TryGetProperty("ec", out ec) || ec.ValueKind != JsonValueKind.Object)
            return false;
        if (!ec.TryGetProperty("word", out var wordEl))
            return false;

        if (wordEl.ValueKind == JsonValueKind.Array)
        {
            if (wordEl.GetArrayLength() == 0) return false;
            ecWord = wordEl[0];
            return ecWord.ValueKind == JsonValueKind.Object;
        }

        if (wordEl.ValueKind == JsonValueKind.Object)
        {
            ecWord = wordEl;
            return true;
        }

        return false;
    }

    private static List<string> ExtractExamTypes(JsonElement ecEl)
    {
        var tags = new List<string>();
        if (!ecEl.TryGetProperty("exam_type", out var examEl) || examEl.ValueKind != JsonValueKind.Array)
            return tags;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in examEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;
            var tag = item.GetString()?.Trim();
            if (!string.IsNullOrEmpty(tag) && seen.Add(tag))
            {
                tags.Add(tag);
                if (tags.Count >= 4) break;
            }
        }

        return tags;
    }

    private static string ExtractReturnPhrase(JsonElement ecWord)
    {
        if (!ecWord.TryGetProperty("return-phrase", out var rp))
            return string.Empty;
        if (rp.ValueKind == JsonValueKind.String)
            return rp.GetString()?.Trim() ?? string.Empty;
        if (rp.ValueKind == JsonValueKind.Object
            && rp.TryGetProperty("l", out var lEl)
            && lEl.ValueKind == JsonValueKind.Object
            && lEl.TryGetProperty("i", out var iEl))
        {
            return ReadStringOrArray(iEl);
        }
        return string.Empty;
    }

    private static List<string> ExtractEcLines(JsonElement ecWord)
    {
        var lines = new List<string>();
        if (!ecWord.TryGetProperty("trs", out var trs) || trs.ValueKind != JsonValueKind.Array)
            return lines;

        foreach (var item in trs.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var pos = GetTrimmedString(item, "pos");
            var tran = GetTrimmedString(item, "tran");
            if (!string.IsNullOrEmpty(tran))
            {
                lines.Add(string.IsNullOrEmpty(pos) ? tran : $"{pos} {tran}");
                continue;
            }

            if (item.TryGetProperty("tr", out var trArray) && trArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var tr in trArray.EnumerateArray())
                {
                    if (tr.ValueKind == JsonValueKind.Object
                        && tr.TryGetProperty("l", out var lEl)
                        && lEl.ValueKind == JsonValueKind.Object
                        && lEl.TryGetProperty("i", out var iEl))
                    {
                        var text = ReadStringOrArray(iEl);
                        if (!string.IsNullOrWhiteSpace(text))
                            lines.Add(text);
                    }
                }
            }
        }

        return lines;
    }

    private static List<string> ExtractWordForms(JsonElement ecWord)
    {
        var forms = new List<string>();
        if (!ecWord.TryGetProperty("wfs", out var wfs) || wfs.ValueKind != JsonValueKind.Array)
            return forms;

        foreach (var item in wfs.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("wf", out var wf) || wf.ValueKind != JsonValueKind.Object)
                continue;

            var name = GetTrimmedString(wf, "name");
            var value = GetTrimmedString(wf, "value");
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(value))
                forms.Add($"{name}:{value}");
        }

        return forms;
    }

    private static List<DictExample> ExtractBilingualExamples(JsonElement root, int maxCount)
    {
        var list = new List<DictExample>();
        if (!root.TryGetProperty("blng_sents_part", out var part) || part.ValueKind != JsonValueKind.Object)
            return list;
        if (!part.TryGetProperty("sentence-pair", out var pairs) || pairs.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var pair in pairs.EnumerateArray())
        {
            if (pair.ValueKind != JsonValueKind.Object) continue;
            var en = StripHtml(GetTrimmedString(pair, "sentence"));
            var zh = StripHtml(GetTrimmedString(pair, "sentence-translation"));
            if (!string.IsNullOrWhiteSpace(en))
            {
                list.Add(new DictExample(en, string.IsNullOrWhiteSpace(zh) ? null : zh));
                if (list.Count >= maxCount) break;
            }
        }

        return list;
    }

    private static List<CollinsSense> ExtractCollinsMeanings(JsonElement root, int maxCount)
    {
        var senses = new List<CollinsSense>();
        if (!root.TryGetProperty("collins", out var collins) || collins.ValueKind != JsonValueKind.Object)
            return senses;
        if (!collins.TryGetProperty("collins_entries", out var entriesWrap) || entriesWrap.ValueKind != JsonValueKind.Array)
            return senses;

        foreach (var group in entriesWrap.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object
                || !group.TryGetProperty("entries", out var entriesObj)
                || entriesObj.ValueKind != JsonValueKind.Object
                || !entriesObj.TryGetProperty("entry", out var entryArr)
                || entryArr.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var entry in entryArr.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("tran_entry", out var tranArr)
                    || tranArr.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var tranEntry in tranArr.EnumerateArray())
                {
                    if (tranEntry.ValueKind != JsonValueKind.Object) continue;

                    var rawTran = StripHtml(GetTrimmedString(tranEntry, "tran"));
                    if (string.IsNullOrWhiteSpace(rawTran)) continue;

                    var pos = string.Empty;
                    string? posTips = null;
                    if (tranEntry.TryGetProperty("pos_entry", out var posEntry) && posEntry.ValueKind == JsonValueKind.Object)
                    {
                        pos = NormalizeCollinsPos(GetTrimmedString(posEntry, "pos"));
                        var tips = GetTrimmedString(posEntry, "pos_tips");
                        if (!string.IsNullOrEmpty(tips)) posTips = tips;
                    }

                    var examples = new List<DictExample>();
                    if (tranEntry.TryGetProperty("exam_sents", out var examSents)
                        && examSents.ValueKind == JsonValueKind.Object
                        && examSents.TryGetProperty("sent", out var sentArr)
                        && sentArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var sent in sentArr.EnumerateArray())
                        {
                            if (sent.ValueKind != JsonValueKind.Object) continue;
                            var eng = StripHtml(GetTrimmedString(sent, "eng_sent"));
                            var chn = StripHtml(GetTrimmedString(sent, "chn_sent"));
                            if (!string.IsNullOrWhiteSpace(eng))
                            {
                                examples.Add(new DictExample(eng, string.IsNullOrWhiteSpace(chn) ? null : chn));
                                break;
                            }
                        }
                    }

                    var head = ExtractChineseHeadOrShort(rawTran);
                    senses.Add(new CollinsSense(pos, head, rawTran, examples, posTips));
                    if (senses.Count >= maxCount) return senses;
                }
            }
        }

        return senses;
    }

    private static string? ExtractMemoryHook(JsonElement root)
    {
        if (!root.TryGetProperty("etym", out var etym) || etym.ValueKind != JsonValueKind.Object)
            return null;
        if (!etym.TryGetProperty("etyms", out var etyms) || etyms.ValueKind != JsonValueKind.Object)
            return null;
        if (!etyms.TryGetProperty("zh", out var zhArr) || zhArr.ValueKind != JsonValueKind.Array || zhArr.GetArrayLength() == 0)
            return null;

        var first = zhArr[0];
        if (first.ValueKind != JsonValueKind.Object)
            return null;

        var value = StripHtml(GetTrimmedString(first, "value"));
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return $"词源：{value}";
    }

    private static string FormatPrimaryReading(string usPhone, string ukPhone, string accent)
    {
        var preferred = string.Equals(SpeechSettings.NormalizeAccent(accent), SpeechSettings.AccentGb, StringComparison.OrdinalIgnoreCase)
            ? (!string.IsNullOrEmpty(ukPhone) ? ukPhone : usPhone)
            : (!string.IsNullOrEmpty(usPhone) ? usPhone : ukPhone);

        return string.IsNullOrEmpty(preferred) ? string.Empty : $"/{preferred}/";
    }

    private static (string Pos, string Definition) SplitPosAndDefinition(string line, string normalizedQuery)
    {
        var trimmed = line.Trim();
        var match = EcPosPrefixRegex().Match(trimmed);
        if (match.Success)
        {
            return (match.Groups["pos"].Value.Trim(), match.Groups["def"].Value.Trim());
        }

        return (normalizedQuery.Contains(' ') ? "phr." : string.Empty, trimmed);
    }

    private static string NormalizeCollinsPos(string rawPos)
    {
        if (string.IsNullOrWhiteSpace(rawPos))
            return string.Empty;

        var upper = rawPos.Trim().ToUpperInvariant();
        if (upper.StartsWith("N-") || upper == "N" || upper == "N-COUNT" || upper == "N-UNCOUNT" || upper == "N-PLURAL")
            return "n.";
        if (upper.StartsWith("V-") || upper == "V" || upper == "VERB")
            return "v.";
        if (upper.StartsWith("ADJ"))
            return "adj.";
        if (upper.StartsWith("ADV"))
            return "adv.";
        if (upper == "PREP")
            return "prep.";
        if (upper == "CONJ")
            return "conj.";
        if (upper == "PRON")
            return "pron.";
        if (upper == "PHRASE" || upper == "PHR")
            return "phr.";
        return string.Empty;
    }

    private static string ExtractChineseHeadOrShort(string rawTran)
    {
        if (rawTran.Length <= 42)
            return rawTran;

        var sentenceEnd = rawTran.LastIndexOf(". ", StringComparison.Ordinal);
        if (sentenceEnd > 0 && sentenceEnd + 2 < rawTran.Length)
        {
            var tail = rawTran[(sentenceEnd + 2)..].Trim();
            if (!string.IsNullOrWhiteSpace(tail))
                return tail;
        }

        return "柯林斯双解";
    }

    private static string ReadStringOrArray(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
            return element.GetString()?.Trim() ?? string.Empty;
        if (element.ValueKind == JsonValueKind.Array)
            return string.Concat(element.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : string.Empty)).Trim();
        return string.Empty;
    }

    private static string GetTrimmedString(JsonElement obj, string propertyName)
        => obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()?.Trim() ?? string.Empty
            : string.Empty;

    private static string StripHtml(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;
        var withoutTags = HtmlTagRegex().Replace(raw, string.Empty);
        var collapsed = WhitespaceCollapseRegex().Replace(WebUtility.HtmlDecode(withoutTags), " ");
        return collapsed.Trim();
    }

    [GeneratedRegex(@"^(?<pos>(?:[a-z]{1,6}(?:/[a-z]{1,6})?\.|abbr\.|pl\.|prep\.|conj\.|pron\.|adj\.|adv\.|int\.|art\.|num\.|aux\.|vt\.|vi\.|n\.|v\.))\s+(?<def>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex EcPosPrefixRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceCollapseRegex();

    internal sealed record ParsedYoudaoPayload(TranslationResult Result, string UsPhone, string UkPhone);

    private sealed record CollinsSense(
        string Pos,
        string Gloss,
        string? Explanation,
        IReadOnlyList<DictExample> Examples,
        string? UsageNote);

    private sealed class OnlineDictionaryCacheFile
    {
        public string Version { get; set; } = SchemaVersion;
        public List<CachedDictionaryEntry> Entries { get; set; } = new();
    }

    private sealed class CachedDictionaryEntry
    {
        public string Key { get; set; } = string.Empty;
        public string SchemaVersion { get; set; } = YoudaoDictionaryService.SchemaVersion;
        public DateTimeOffset CachedAtUtc { get; set; }
        public DateTimeOffset LastAccessedUtc { get; set; }
        public string UsPhone { get; set; } = string.Empty;
        public string UkPhone { get; set; } = string.Empty;
        public TranslationResult? Result { get; set; }
    }
}
