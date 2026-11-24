using System.Threading;
using System.Threading.Tasks;
using WordCatcher.Core.Models;

namespace WordCatcher.Core.Interfaces;

public interface IOnlineDictionaryService
{
    Task<TranslationResult?> LookupAsync(string text, bool bypassCache = false, CancellationToken ct = default);
}
