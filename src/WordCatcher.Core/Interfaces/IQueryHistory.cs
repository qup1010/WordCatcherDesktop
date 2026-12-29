using WordCatcher.Core.Models;

namespace WordCatcher.Core.Interfaces;

public sealed record QueryHistoryItem(CaptureResult Capture, TranslationResult Result);
public sealed record QueryFrequency(string Word, string LastSelection, int Count);

public interface IQueryHistory
{
    Task RecordAsync(CaptureResult capture, TranslationResult result, CancellationToken ct = default);
    Task<int> RecordAndCountAsync(CaptureResult capture, TranslationResult result, CancellationToken ct = default);
    Task<IReadOnlyList<QueryFrequency>> ReadCountsAsync(bool frequentUnsaved, CancellationToken ct = default);
    Task ClearAsync(CancellationToken ct = default);
    Task<IReadOnlyList<QueryHistoryItem>> ReadAsync(CancellationToken ct = default);
}
