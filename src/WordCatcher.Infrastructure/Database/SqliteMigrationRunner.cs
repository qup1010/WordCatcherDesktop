using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace WordCatcher.Infrastructure.Database;

public sealed class SqliteMigrationRunner
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ILogger<SqliteMigrationRunner>? _logger;

    public SqliteMigrationRunner(SqliteConnectionFactory connectionFactory, ILogger<SqliteMigrationRunner>? logger = null)
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    private static readonly IReadOnlyList<(int Version, string Description, string Sql)> Migrations = new[]
    {
        (
            1,
            "Initial schema",
            @"
CREATE TABLE IF NOT EXISTS app_meta (
  key TEXT PRIMARY KEY,
  value TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS words (
  id                TEXT PRIMARY KEY,
  normalized_word   TEXT NOT NULL,
  display_word      TEXT NOT NULL,
  language          TEXT NOT NULL DEFAULT '',
  reading           TEXT NOT NULL DEFAULT '',
  part_of_speech    TEXT NOT NULL DEFAULT '',
  definition        TEXT NOT NULL,
  memory_hook       TEXT NOT NULL DEFAULT '',
  created_at_utc    TEXT NOT NULL,
  updated_at_utc    TEXT NOT NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_words_identity
ON words(language, normalized_word);

CREATE TABLE IF NOT EXISTS occurrences (
  id                    TEXT PRIMARY KEY,
  word_id               TEXT NOT NULL REFERENCES words(id) ON DELETE CASCADE,
  selected_text         TEXT NOT NULL,
  sentence              TEXT NOT NULL DEFAULT '',
  context_translation   TEXT NOT NULL DEFAULT '',
  source_process        TEXT NOT NULL DEFAULT '',
  source_window_title   TEXT NOT NULL DEFAULT '',
  source_uri            TEXT NOT NULL DEFAULT '',
  lookup_source         TEXT NOT NULL DEFAULT '',
  source_entry_id       TEXT NOT NULL DEFAULT '',
  source_schema_version TEXT NOT NULL DEFAULT '',
  captured_at_utc       TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_occurrences_word_id ON occurrences(word_id);

CREATE TABLE IF NOT EXISTS sync_jobs (
  id                  TEXT PRIMARY KEY,
  word_id             TEXT NOT NULL REFERENCES words(id) ON DELETE CASCADE,
  occurrence_id       TEXT NOT NULL REFERENCES occurrences(id) ON DELETE CASCADE,
  target              TEXT NOT NULL DEFAULT 'anki',
  status              TEXT NOT NULL,
  attempts            INTEGER NOT NULL DEFAULT 0,
  last_error          TEXT NOT NULL DEFAULT '',
  next_attempt_at_utc TEXT NULL,
  created_at_utc      TEXT NOT NULL,
  updated_at_utc      TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS ix_sync_jobs_status ON sync_jobs(status, next_attempt_at_utc);
"
        ),
        (
            2,
            "Store selection offsets for exact context",
            @"
ALTER TABLE occurrences ADD COLUMN selection_offset INTEGER NOT NULL DEFAULT -1;
"
        ),
        (
            3,
            "Preserve deleted words for undo",
            @"
ALTER TABLE words ADD COLUMN deleted_at_utc TEXT NULL;
CREATE INDEX IF NOT EXISTS ix_sync_jobs_word_status ON sync_jobs(word_id, status);
"
        ),
        (
            4,
            "Store per-context learning snapshots and user edits",
            @"
ALTER TABLE occurrences ADD COLUMN learning_json TEXT NOT NULL DEFAULT '';
ALTER TABLE occurrences ADD COLUMN user_edits_json TEXT NOT NULL DEFAULT 'null';
ALTER TABLE sync_jobs ADD COLUMN revision INTEGER NOT NULL DEFAULT 0;
UPDATE occurrences SET learning_json = (
 SELECT json_object('Word', w.display_word, 'Reading', w.reading, 'PartOfSpeech', w.part_of_speech,
 'Definition', w.definition, 'ContextTranslation', occurrences.context_translation,
 'MemoryHook', w.memory_hook, 'Source', 0, 'SourceEntryId', NULL, 'SourceSchemaVersion', NULL)
 FROM words w WHERE w.id = occurrences.word_id);
CREATE INDEX IF NOT EXISTS ix_occurrences_context ON occurrences(word_id, selected_text, sentence, selection_offset);
CREATE TABLE IF NOT EXISTS lookup_history (
 id TEXT PRIMARY KEY, capture_json TEXT NOT NULL, result_json TEXT NOT NULL, queried_at_utc TEXT NOT NULL
);
"
        ),
        (
            5,
            "Create sync_records_meta table for cross-device WebDAV synchronization",
            @"
CREATE TABLE IF NOT EXISTS sync_records_meta (
  occurrence_id    TEXT PRIMARY KEY,
  word_id          TEXT NOT NULL,
  normalized_word  TEXT NOT NULL DEFAULT '',
  display_word     TEXT NOT NULL DEFAULT '',
  selection        TEXT NOT NULL DEFAULT '',
  sentence         TEXT NOT NULL DEFAULT '',
  selection_offset INTEGER NOT NULL DEFAULT -1,
  source_uri       TEXT NOT NULL DEFAULT '',
  revision         INTEGER NOT NULL DEFAULT 1,
  saved_at_utc     TEXT NOT NULL,
  updated_at_utc   TEXT NOT NULL,
  deleted_at_utc   TEXT NULL,
  snapshot_json    TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS ix_sync_records_meta_word ON sync_records_meta(word_id);
CREATE INDEX IF NOT EXISTS ix_sync_records_meta_context ON sync_records_meta(selection, sentence, selection_offset, source_uri);
INSERT OR IGNORE INTO sync_records_meta (
  occurrence_id, word_id, normalized_word, display_word, selection, sentence, selection_offset, source_uri,
  revision, saved_at_utc, updated_at_utc, deleted_at_utc, snapshot_json
)
SELECT
  o.id, o.word_id, w.normalized_word, w.display_word, o.selected_text, o.sentence, o.selection_offset, o.source_uri,
  MAX(1, COALESCE((SELECT j.revision FROM sync_jobs j WHERE j.occurrence_id = o.id LIMIT 1), 1)),
  o.captured_at_utc, w.updated_at_utc, w.deleted_at_utc, ''
FROM occurrences o
INNER JOIN words w ON w.id = o.word_id;
"
        ),
        (
            6,
            "Track causal WebDAV revisions per device",
            @"
ALTER TABLE sync_records_meta ADD COLUMN version_vector_json TEXT NOT NULL DEFAULT '{}';
"
        ),
        (
            7,
            "Local vocabulary lookup counts independent of recent context snapshots",
            @"
CREATE TABLE IF NOT EXISTS lookup_counts (
  word TEXT PRIMARY KEY,
  last_selection TEXT NOT NULL,
  total INTEGER NOT NULL,
  last_counted INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS lookup_daily (
  day INTEGER NOT NULL,
  word TEXT NOT NULL REFERENCES lookup_counts(word) ON DELETE CASCADE,
  hits INTEGER NOT NULL,
  PRIMARY KEY(day, word)
);
CREATE INDEX IF NOT EXISTS ix_lookup_daily_word ON lookup_daily(word);
CREATE INDEX IF NOT EXISTS ix_words_active_normalized ON words(normalized_word) WHERE deleted_at_utc IS NULL;
"
        )
    };

    public async Task MigrateAsync(CancellationToken ct = default)
    {
        await using var connection = await _connectionFactory.CreateConnectionAsync(ct).ConfigureAwait(false);

        // Ensure app_meta exists first
        await using (var initMetaCmd = connection.CreateCommand())
        {
            initMetaCmd.CommandText = @"
CREATE TABLE IF NOT EXISTS app_meta (
  key TEXT PRIMARY KEY,
  value TEXT NOT NULL
);";
            await initMetaCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        int currentVersion = 0;
        await using (var getVersionCmd = connection.CreateCommand())
        {
            getVersionCmd.CommandText = "SELECT value FROM app_meta WHERE key = 'schema_version';";
            var result = await getVersionCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (result != null && int.TryParse(result.ToString(), out var v))
            {
                currentVersion = v;
            }
        }

        foreach (var (version, description, sql) in Migrations)
        {
            if (version > currentVersion)
            {
                _logger?.LogInformation("Applying migration {Version}: {Description}", version, description);
                await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
                try
                {
                    await using (var cmd = connection.CreateCommand())
                    {
                        cmd.Transaction = transaction;
                        cmd.CommandText = sql;
                        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }

                    await using (var updateCmd = connection.CreateCommand())
                    {
                        updateCmd.Transaction = transaction;
                        updateCmd.CommandText = @"
INSERT INTO app_meta (key, value) VALUES ('schema_version', $v)
ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
                        updateCmd.Parameters.AddWithValue("$v", version.ToString());
                        await updateCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    currentVersion = version;
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "Migration {Version} failed", version);
                    await transaction.RollbackAsync(ct).ConfigureAwait(false);
                    throw new InvalidOperationException($"Migration {version} failed: {ex.Message}", ex);
                }
            }
        }
    }
}
