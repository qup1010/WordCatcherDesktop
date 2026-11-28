using System.Text.RegularExpressions;

namespace WordCatcher.Core.Helpers;

public static class TextLanguageDetector
{
    private const string Han = @"\u3400-\u4DBF\u4E00-\u9FFF";
    private const string KanaOrHangul = @"\u3040-\u30FF\uAC00-\uD7AF";
    private static readonly Regex HanPattern = new($"[{Han}]");
    private static readonly Regex KanaOrHangulPattern = new($"[{KanaOrHangul}]");
    private static readonly Regex EnglishLetterPattern = new("[A-Za-z]");
    private static readonly Regex CjkPattern = new(
        $@"[{Han}{KanaOrHangul}\u1100-\u11FF\u3130-\u318F\u31F0-\u31FF\uA960-\uA97F\uD7B0-\uD7FF\uF900-\uFAFF\uFF66-\uFFDC]|[\uD840-\uD88F][\uDC00-\uDFFF]");
    private static readonly HashSet<string> CommonApostropheSContractions = new(StringComparer.OrdinalIgnoreCase)
    {
        "it's", "that's", "what's", "there's", "here's", "let's",
        "he's", "she's", "who's", "where's", "when's", "how's", "why's"
    };

    private static readonly HashSet<string> CommonDotAbbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "dr.", "mr.", "mrs.", "ms.", "prof.", "st.", "jr.", "sr.",
        "inc.", "ltd.", "vs.", "etc.", "e.g.", "i.e.", "u.s.", "u.k.", "no.", "fig."
    };

    public static bool IsChineseText(string? text) =>
        !string.IsNullOrWhiteSpace(text) && HanPattern.IsMatch(text) && !KanaOrHangulPattern.IsMatch(text);

    public static bool IsEnglishText(string? text) =>
        !string.IsNullOrWhiteSpace(text) && EnglishLetterPattern.IsMatch(text)
        && !CjkPattern.IsMatch(text) && !text.Contains("://", StringComparison.Ordinal);

    public static string NormalizeDictionaryLookupQuery(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var collapsed = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrEmpty(collapsed))
            return string.Empty;

        var span = UnwrapPairedWrapperBeforeTrailingPeriod(collapsed);
        span = span.Trim('"', '\'', '“', '”', '‘', '’', '(', ')', '[', ']', '{', '}', '`', '*', '_');
        span = span.TrimStart(',', ';', ':', '—', '-', ' ');
        span = span.TrimEnd(',', ';', ':', '—', ' ');

        var spaceCount = 0;
        foreach (var ch in span)
        {
            if (ch == ' ') spaceCount++;
        }

        if (spaceCount == 0 && span.Length > 1)
        {
            while (span.Length > 1 && span[^1] is '!' or '?')
                span = span[..^1];
        }

        return span.Trim('"', '“', '”', '‘', '’', '(', ')', '[', ']', ' ');
    }

    private static string UnwrapPairedWrapperBeforeTrailingPeriod(string value)
    {
        if (value.Length >= 4 && value[^1] == '.')
        {
            var open = value[0];
            var close = value[^2];
            var isMatchedPair = (open == '(' && close == ')')
                || (open == '[' && close == ']')
                || (open == '{' && close == '}')
                || (open == '"' && close == '"')
                || (open == '\'' && close == '\'')
                || (open == '“' && close == '”')
                || (open == '‘' && close == '’');
            if (isMatchedPair)
                return value[1..^2] + ".";
        }

        return value;
    }

    public static IReadOnlyList<string> GetDictionaryLookupCandidates(string? text)
    {
        var primary = NormalizeDictionaryLookupQuery(text);
        if (string.IsNullOrEmpty(primary))
            return Array.Empty<string>();

        var candidates = new List<string>(3) { primary };

        if (!primary.Contains(' '))
        {
            // Keep abbreviations like Dr. first, while allowing plain trailing-period words like "ephemeral." to fall back.
            var withoutDot = primary;
            if (primary.Length > 1 && primary[^1] == '.' && primary.Count(c => c == '.') == 1 && !CommonDotAbbreviations.Contains(primary))
            {
                var trimmedAfterDot = NormalizeDictionaryLookupQuery(primary[..^1]);
                if (!string.IsNullOrEmpty(trimmedAfterDot))
                {
                    withoutDot = trimmedAfterDot;
                    if (!candidates.Contains(withoutDot, StringComparer.OrdinalIgnoreCase))
                        candidates.Add(withoutDot);
                }
            }

            // Try possessive-stripped form only as a fallback after exact word (preserving McDonald's, Levi's, let's, etc.).
            if (withoutDot.Length > 2 && !CommonApostropheSContractions.Contains(withoutDot))
            {
                string? stem = null;
                if (withoutDot.EndsWith("'s", StringComparison.OrdinalIgnoreCase)
                    || withoutDot.EndsWith("’s", StringComparison.OrdinalIgnoreCase))
                {
                    stem = withoutDot[..^2];
                }
                else if (withoutDot.EndsWith("s'", StringComparison.OrdinalIgnoreCase)
                         || withoutDot.EndsWith("s’", StringComparison.OrdinalIgnoreCase))
                {
                    stem = withoutDot[..^1];
                }

                if (!string.IsNullOrWhiteSpace(stem) && !candidates.Contains(stem, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(stem);
            }
        }

        return candidates;
    }

    public static bool IsDictionaryEligibleText(string? rawText, int maxTokens = 5)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return false;

        var rawTrimmed = rawText.Trim();
        if (rawTrimmed.IndexOfAny(['\r', '\n', ';', '。', '？', '！']) >= 0
            || rawTrimmed.Contains("://", StringComparison.Ordinal)
            || rawTrimmed.Contains(", ", StringComparison.Ordinal)
            || IsChineseText(rawTrimmed))
        {
            return false;
        }

        var normalized = NormalizeDictionaryLookupQuery(rawTrimmed);
        if (string.IsNullOrEmpty(normalized) || normalized.Length > 64 || !IsEnglishText(normalized))
            return false;

        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || tokens.Length > maxTokens)
            return false;

        // Multi-word spans ending with sentence punctuation are sentences, not idioms/collocations.
        if (tokens.Length > 1 && (rawTrimmed[^1] is '.' or '!' or '?' || normalized[^1] is '.' or '!' or '?'))
            return false;

        return true;
    }

    public static string ResolveEffectiveTargetLanguage(
        string? sourceText, string? configuredExplainLanguage, bool autoBidirectionalTranslation) =>
        autoBidirectionalTranslation && IsChineseText(sourceText)
            ? "English"
            : string.IsNullOrWhiteSpace(configuredExplainLanguage) ? "简体中文" : configuredExplainLanguage.Trim();
}
