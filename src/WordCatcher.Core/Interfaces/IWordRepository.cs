using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WordCatcher.Core.Models;
using WordCatcher.Core.Enums;

namespace WordCatcher.Core.Interfaces;

public interface IWordRepository
{
    Task UndoNewOccurrenceAsync(string occurrenceId, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task UndoRestoredOccurrenceAsync(string occurrenceId, RestoredSaveUndo expected, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<(Word Word, Occurrence Occurrence, SyncJob SyncJob)> SaveAsync(SaveCardCommand command, CancellationToken ct = default);
    Task<IReadOnlyList<Word>> GetWordsAsync(string? query = null, int limit = 100, int offset = 0, CancellationToken ct = default);
    Task<IReadOnlyList<Word>> GetFilteredWordsAsync(string? query, WordFilter filter, int limit = 100, int offset = 0, CancellationToken ct = default, string? sourceProcess = null, int sort = 0);
    Task<Word?> FindWordAsync(string text, CancellationToken ct = default);
    Task MoveWordToTrashAsync(string wordId, CancellationToken ct = default);
    Task RestoreWordAsync(string wordId, CancellationToken ct = default);
    Task ResolveSyncConflictAsync(WebDavConflict conflict, bool keepLocal, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<Word?> GetWordByIdAsync(string id, CancellationToken ct = default);
    Task<Occurrence?> GetOccurrenceByIdAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<Occurrence>> GetOccurrencesByWordIdAsync(string wordId, CancellationToken ct = default);
    Task UpdateWordAsync(Word word, CancellationToken ct = default);
    Task UpdateOccurrenceEditsAsync(string id, LearningEdits edits, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task DeleteWordAsync(string wordId, CancellationToken ct = default);
    Task<string> ExportWordsJsonAsync(CancellationToken ct = default);
    Task<int> ImportWordsJsonAsync(string json, CancellationToken ct = default);
    Task<string> ExportSyncJsonAsync(CancellationToken ct = default)
        => ExportWordsJsonAsync(ct);
    Task<(int Added, int Updated, int Removed, int Total, bool NeedsPush)> MergeSyncJsonAsync(string json, CancellationToken ct = default)
        => throw new System.NotSupportedException();
    Task<IReadOnlyList<SyncJob>> GetSyncJobsAsync(CancellationToken ct = default);
    Task<SyncJob?> GetSyncJobByIdAsync(string id, CancellationToken ct = default);
    Task UpdateSyncJobAsync(SyncJob job, CancellationToken ct = default);
    Task RecoverInterruptedSyncJobsAsync(CancellationToken ct = default);
    Task ResetSyncJobAsync(string jobId, CancellationToken ct = default);
    Task ResetAllFailedSyncJobsAsync(CancellationToken ct = default);
}
