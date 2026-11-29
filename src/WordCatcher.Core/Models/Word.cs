using System;

namespace WordCatcher.Core.Models;

public sealed class Word
{
    private static readonly string[] InlinePosPrefixes =
    [
        "adj.", "adv.", "prep.", "conj.", "pron.", "int.", "interj.", "aux.", "num.", "art.", "det.", "phr.", "vt.", "vi.", "n.", "v."
    ];

    [System.Text.Json.Serialization.JsonIgnore] public int? MatchingWordCount { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public int OccurrenceCount { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string OccurrenceBadgeText => OccurrenceCount > 1 ? $"×{OccurrenceCount}" : string.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasInlinePartOfSpeechInDefinition
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Definition))
                return false;

            var firstLine = Definition.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (firstLine.Length == 0)
                return false;

            var line = firstLine[0];
            if (!string.IsNullOrWhiteSpace(PartOfSpeech))
            {
                var pos = PartOfSpeech.Trim();
                if (line.StartsWith(pos, StringComparison.OrdinalIgnoreCase)
                    && (line.Length == pos.Length || char.IsWhiteSpace(line[pos.Length]) || pos.EndsWith('.')))
                {
                    return true;
                }
            }

            foreach (var prefix in InlinePosPrefixes)
            {
                if (line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && (line.Length == prefix.Length || char.IsWhiteSpace(line[prefix.Length])))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string NormalizedWord { get; set; } = string.Empty;
    public string DisplayWord { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string Reading { get; set; } = string.Empty;
    public string PartOfSpeech { get; set; } = string.Empty;
    public string Definition { get; set; } = string.Empty;
    public string DefinitionSummary => string.Join(" ", Definition.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    public string MemoryHook { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
