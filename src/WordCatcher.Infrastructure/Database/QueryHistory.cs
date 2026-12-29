using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using WordCatcher.Core.Enums;
using WordCatcher.Core.Helpers;
using WordCatcher.Core.Interfaces;
using WordCatcher.Core.Models;

namespace WordCatcher.Infrastructure.Database;

public sealed class QueryHistory(SqliteConnectionFactory factory, TimeProvider? clock = null) : IQueryHistory
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Task RecordAsync(CaptureResult capture, TranslationResult result, CancellationToken ct = default)
        => RecordAndCountAsync(capture, result, ct);

    public async Task<int> RecordAndCountAsync(CaptureResult capture, TranslationResult result, CancellationToken ct = default)
    {
        await using var connection = await factory.CreateConnectionAsync(ct);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        var now = _clock.GetLocalNow();
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = @"INSERT INTO lookup_history(id, capture_json, result_json, queried_at_utc) VALUES ($id, $capture, $result, $time)
ON CONFLICT(id) DO UPDATE SET capture_json = excluded.capture_json, result_json = excluded.result_json, queried_at_utc = excluded.queried_at_utc;
DELETE FROM lookup_history WHERE id NOT IN (SELECT id FROM lookup_history ORDER BY queried_at_utc DESC LIMIT 100);";
        cmd.Parameters.AddWithValue("$id", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { capture.SelectedText, capture.Sentence, capture.SentenceOffset, capture.SourceUri })))));
        cmd.Parameters.AddWithValue("$capture", JsonSerializer.Serialize(capture));
        cmd.Parameters.AddWithValue("$result", JsonSerializer.Serialize(result));
        cmd.Parameters.AddWithValue("$time", now.ToUniversalTime().ToString("o"));
        await cmd.ExecuteNonQueryAsync(ct);
        var count = await UpdateCountsAsync(cmd, capture, result, now, ct);
        await transaction.CommitAsync(ct);
        return count;
    }

    private static async Task<int> UpdateCountsAsync(SqliteCommand cmd, CaptureResult capture,
        TranslationResult result, DateTimeOffset now, CancellationToken ct)
    {
        var selected = TextLanguageDetector.NormalizeDictionaryLookupQuery(capture.SelectedText);
        if (selected.Length is 0 or > 45 || selected.Count(c => c == ' ') >= 5 || !selected.Any(char.IsLetter))
            return 0;

        // Dictionary headwords resolve inflections without guessing stems of e.g. "news" or "reading".
        var headword = result.Source is LookupSource.OpenDictionary or LookupSource.OnlineDictionary
            && !string.IsNullOrWhiteSpace(result.Word) ? result.Word.Trim() : selected;
        var word = headword.ToLowerInvariant();
        cmd.Parameters.Clear();
        cmd.CommandText = """
            INSERT INTO lookup_counts(word, last_selection, total, last_counted) VALUES ($word, $selection, 1, $now)
            ON CONFLICT(word) DO UPDATE SET last_selection = excluded.last_selection,
                total = total + 1, last_counted = excluded.last_counted
            WHERE excluded.last_counted - last_counted >= 30 OR excluded.last_counted < last_counted
            RETURNING total;
            """;
        cmd.Parameters.AddWithValue("$word", word);
        cmd.Parameters.AddWithValue("$selection", selected);
        cmd.Parameters.AddWithValue("$now", now.ToUnixTimeSeconds());
        var total = await cmd.ExecuteScalarAsync(ct);
        if (total == null)
        {
            cmd.CommandText = "SELECT total FROM lookup_counts WHERE word = $word;";
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
        }

        cmd.CommandText = """
            INSERT INTO lookup_daily(day, word, hits) VALUES ($day, $word, 1)
            ON CONFLICT(day, word) DO UPDATE SET hits = hits + 1;
            DELETE FROM lookup_daily WHERE day < $day - 29;
            """;
        cmd.Parameters.AddWithValue("$day", DateOnly.FromDateTime(now.Date).DayNumber);
        await cmd.ExecuteNonQueryAsync(ct);
        return Convert.ToInt32(total);
    }

    public async Task<IReadOnlyList<QueryFrequency>> ReadCountsAsync(bool frequentUnsaved, CancellationToken ct = default)
    {
        await using var connection = await factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = frequentUnsaved ? """
            SELECT c.word, c.last_selection, SUM(d.hits) AS hits
            FROM lookup_daily d JOIN lookup_counts c ON c.word = d.word
            WHERE d.day BETWEEN $day - 29 AND $day AND NOT EXISTS (
                SELECT 1 FROM words w WHERE w.normalized_word = c.word AND w.deleted_at_utc IS NULL
            )
            GROUP BY c.word HAVING SUM(d.hits) >= 2
            ORDER BY hits DESC, c.last_counted DESC, c.word;
            """ : """
            SELECT word, last_selection, total FROM lookup_counts ORDER BY last_counted DESC, word;
            """;
        if (frequentUnsaved)
            cmd.Parameters.AddWithValue("$day", DateOnly.FromDateTime(_clock.GetLocalNow().Date).DayNumber);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<QueryFrequency>();
        while (await reader.ReadAsync(ct))
            list.Add(new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        return list;
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await using var connection = await factory.CreateConnectionAsync(ct);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "DELETE FROM lookup_history; DELETE FROM lookup_counts;";
        await cmd.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<QueryHistoryItem>> ReadAsync(CancellationToken ct = default)
    {
        await using var connection = await factory.CreateConnectionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT capture_json, result_json FROM lookup_history ORDER BY queried_at_utc DESC LIMIT 100;";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<QueryHistoryItem>();
        while (await reader.ReadAsync(ct))
            list.Add(new(JsonSerializer.Deserialize<CaptureResult>(reader.GetString(0))!,
                JsonSerializer.Deserialize<TranslationResult>(reader.GetString(1))!));
        return list;
    }
}
