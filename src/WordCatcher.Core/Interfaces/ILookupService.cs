using System.Threading;
using System.Threading.Tasks;
using WordCatcher.Core.Enums;
using WordCatcher.Core.Models;

namespace WordCatcher.Core.Interfaces;

public interface ILookupService
{
    Task<TranslationResult> LookupAsync(CaptureResult capture, bool forceAi, CancellationToken ct = default);
    Task<TranslationResult?> LookupWithSourceAsync(
        CaptureResult capture,
        LookupSource preferredSource,
        bool bypassCache = false,
        CancellationToken ct = default)
        => Task.FromResult<TranslationResult?>(null);
    Task<string> TranslateSentenceAsync(string sentence, string? selection = null, CancellationToken ct = default)
        => Task.FromResult(string.Empty);
    Task<string> TranslateSentenceWithAiAsync(string sentence, string? selection = null, CancellationToken ct = default)
        => Task.FromResult(string.Empty);
}
