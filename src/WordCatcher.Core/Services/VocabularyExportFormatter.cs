using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WordCatcher.Core.Models;

namespace WordCatcher.Core.Services;

public sealed record VocabularyExportItem(Word Word, IReadOnlyList<Occurrence> Occurrences);

public static class VocabularyExportFormatter
{
    private static readonly UTF8Encoding Utf8BomEncoding = new(encoderShouldEmitUTF8Identifier: true);

    private static readonly string[] CsvHeaders =
    [
        "词条",
        "音标",
        "词性",
        "表达/词形",
        "释义",
        "记忆提示",
        "原句",
        "原句译文",
        "语境解析",
        "用法提示",
        "例句",
        "例句译文",
        "笔记",
        "来源应用",
        "来源窗口",
        "来源链接",
        "收藏时间(UTC)"
    ];

    public static byte[] ToUtf8BomBytes(string content)
    {
        var text = content ?? string.Empty;
        var preamble = Utf8BomEncoding.GetPreamble();
        var body = Utf8BomEncoding.GetBytes(text);
        var result = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, result, preamble.Length, body.Length);
        return result;
    }

    public static string FormatCsv(IEnumerable<VocabularyExportItem> items)
    {
        if (items == null) throw new ArgumentNullException(nameof(items));

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", CsvHeaders.Select(EscapeCsvCell)));

        foreach (var item in items)
        {
            if (item.Word == null) continue;

            if (item.Occurrences.Count == 0)
            {
                AppendCsvRow(sb, ResolveRow(item.Word, null));
                continue;
            }

            foreach (var occurrence in item.Occurrences)
            {
                AppendCsvRow(sb, ResolveRow(item.Word, occurrence));
            }
        }

        return sb.ToString();
    }

    public static byte[] FormatCsvUtf8Bom(IEnumerable<VocabularyExportItem> items)
        => ToUtf8BomBytes(FormatCsv(items));

    public static string FormatMarkdown(
        IEnumerable<VocabularyExportItem> items,
        DateTimeOffset? exportedAtUtc = null)
    {
        if (items == null) throw new ArgumentNullException(nameof(items));

        var itemList = items.Where(i => i.Word != null).ToList();
        var totalOccurrences = itemList.Sum(i => i.Occurrences.Count);
        var timestamp = (exportedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'");

        var sb = new StringBuilder();
        sb.AppendLine("# WordCatcher 生词本导出");
        sb.AppendLine();
        sb.AppendLine($"导出时间：{timestamp} · 共 {itemList.Count} 个词条 · {totalOccurrences} 条语境");

        foreach (var item in itemList)
        {
            var word = item.Word;
            sb.AppendLine();
            sb.Append("## ").AppendLine(EscapeMarkdownInline(word.DisplayWord.Trim()));

            var metaParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(word.Reading))
                metaParts.Add($"音标：`{EscapeMarkdownCode(word.Reading.Trim())}`");
            if (!string.IsNullOrWhiteSpace(word.PartOfSpeech))
                metaParts.Add($"词性：{EscapeMarkdownInline(word.PartOfSpeech.Trim())}");
            if (metaParts.Count > 0)
                sb.Append("- ").AppendLine(string.Join(" · ", metaParts));

            if (!string.IsNullOrWhiteSpace(word.Definition))
                sb.Append("- **核心释义**：").AppendLine(FormatMarkdownMultiline(word.Definition));

            if (!string.IsNullOrWhiteSpace(word.MemoryHook))
                sb.Append("- **记忆提示**：").AppendLine(FormatMarkdownMultiline(word.MemoryHook));

            for (var index = 0; index < item.Occurrences.Count; index++)
            {
                var row = ResolveRow(word, item.Occurrences[index]);
                sb.AppendLine();
                sb.Append("### 语境 ").AppendLine((index + 1).ToString());

                if (!string.IsNullOrWhiteSpace(row.Expression)
                    && !string.Equals(row.Expression, row.Word, StringComparison.OrdinalIgnoreCase))
                {
                    sb.Append("- **表达/词形**：").AppendLine(EscapeMarkdownInline(row.Expression));
                }

                if (!string.IsNullOrWhiteSpace(row.Reading)
                    && !string.Equals(row.Reading, word.Reading.Trim(), StringComparison.Ordinal))
                {
                    sb.Append("- **音标**：`").Append(EscapeMarkdownCode(row.Reading)).AppendLine("`");
                }

                if (!string.IsNullOrWhiteSpace(row.PartOfSpeech)
                    && !string.Equals(row.PartOfSpeech, word.PartOfSpeech.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    sb.Append("- **词性**：").AppendLine(EscapeMarkdownInline(row.PartOfSpeech));
                }

                if (!string.IsNullOrWhiteSpace(row.Definition)
                    && !string.Equals(NormalizeWhitespace(row.Definition), NormalizeWhitespace(word.Definition), StringComparison.Ordinal))
                {
                    sb.Append("- **语境释义**：").AppendLine(FormatMarkdownMultiline(row.Definition));
                }

                if (!string.IsNullOrWhiteSpace(row.Sentence))
                    sb.Append("- **原句**：").AppendLine(FormatMarkdownMultiline(row.Sentence));

                if (!string.IsNullOrWhiteSpace(row.Translation))
                    sb.Append("- **原句译文**：").AppendLine(FormatMarkdownMultiline(row.Translation));

                if (!string.IsNullOrWhiteSpace(row.KeyExplanation))
                    sb.Append("- **语境解析**：").AppendLine(FormatMarkdownMultiline(row.KeyExplanation));

                if (!string.IsNullOrWhiteSpace(row.UsageNote))
                    sb.Append("- **用法提示**：").AppendLine(FormatMarkdownMultiline(row.UsageNote));

                if (!string.IsNullOrWhiteSpace(row.Example))
                {
                    var exampleLine = string.IsNullOrWhiteSpace(row.ExampleTranslation)
                        ? FormatMarkdownMultiline(row.Example)
                        : $"{FormatMarkdownMultiline(row.Example)} — {FormatMarkdownMultiline(row.ExampleTranslation)}";
                    sb.Append("- **拓展例句**：").AppendLine(exampleLine);
                }

                if (!string.IsNullOrWhiteSpace(row.Note))
                    sb.Append("- **笔记**：").AppendLine(FormatMarkdownMultiline(row.Note));

                var sourceLine = FormatMarkdownSource(row.SourceProcess, row.SourceWindowTitle, row.SourceUri);
                if (!string.IsNullOrWhiteSpace(sourceLine))
                    sb.Append("- **来源**：").AppendLine(sourceLine);

                sb.Append("- **收藏时间**：").AppendLine(row.TimestampUtc);
            }
        }

        return sb.ToString();
    }

    internal static string EscapeCsvCell(string? value)
    {
        var text = value ?? string.Empty;
        if (NeedsSpreadsheetFormulaGuard(text))
            text = "'" + text;

        var needsQuotes = text.IndexOfAny([',', '"', '\r', '\n']) >= 0;
        if (!needsQuotes)
            return text;

        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    internal static string EscapeMarkdownInline(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var normalized = value.Replace("\r\n", "\n").Replace('\r', '\n');
        var sb = new StringBuilder(normalized.Length + 8);
        foreach (var ch in normalized)
        {
            if (ch is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '<' or '>' or '#' or '+' or '!' or '|')
                sb.Append('\\');
            sb.Append(ch);
        }

        return sb.ToString();
    }

    internal static string FormatMarkdownSource(string? process, string? windowTitle, string? sourceUri)
    {
        var labelParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(process))
            labelParts.Add(EscapeMarkdownInline(process.Trim()));
        if (!string.IsNullOrWhiteSpace(windowTitle))
            labelParts.Add(EscapeMarkdownInline(windowTitle.Trim()));

        var uriText = sourceUri?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(uriText))
            return string.Join(" · ", labelParts);

        var formattedUri = FormatSafeMarkdownLink(
            string.IsNullOrWhiteSpace(windowTitle) ? uriText : windowTitle.Trim(),
            uriText);

        if (string.IsNullOrWhiteSpace(windowTitle) && labelParts.Count > 0)
            return $"{labelParts[0]} · {formattedUri}";

        if (!string.IsNullOrWhiteSpace(process) && !string.IsNullOrWhiteSpace(windowTitle))
            return $"{EscapeMarkdownInline(process.Trim())} · {formattedUri}";

        return formattedUri;
    }

    internal static string FormatSafeMarkdownLink(string label, string rawUri)
    {
        var cleanUri = rawUri.Trim();
        if (Uri.TryCreate(cleanUri, UriKind.Absolute, out var parsed)
            && (string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                || string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            var safeLabel = EscapeMarkdownInline(label)
                .Replace("\r", " ")
                .Replace("\n", " ");
            var safeDestination = parsed.AbsoluteUri
                .Replace("(", "%28")
                .Replace(")", "%29")
                .Replace(" ", "%20");
            return $"[{safeLabel}]({safeDestination})";
        }

        return $"`{EscapeMarkdownCode(cleanUri)}`";
    }

    private static bool NeedsSpreadsheetFormulaGuard(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        if (text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            return true;

        var trimmedStart = text.TrimStart(' ');
        return trimmedStart.Length > 0 && trimmedStart[0] is '=' or '+' or '-' or '@';
    }

    private static string FormatMarkdownMultiline(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var escaped = EscapeMarkdownInline(value.Trim());
        return escaped.Replace("\n", "<br>");
    }

    private static string EscapeMarkdownCode(string value)
        => value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace("`", "'");

    private static string NormalizeWhitespace(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        return string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static void AppendCsvRow(StringBuilder sb, ExportRow row)
    {
        string[] fields =
        [
            row.Word,
            row.Reading,
            row.PartOfSpeech,
            row.Expression,
            row.Definition,
            row.MemoryHook,
            row.Sentence,
            row.Translation,
            row.KeyExplanation,
            row.UsageNote,
            row.Example,
            row.ExampleTranslation,
            row.Note,
            row.SourceProcess,
            row.SourceWindowTitle,
            row.SourceUri,
            row.TimestampUtc
        ];

        sb.Append(string.Join(",", fields.Select(EscapeCsvCell))).Append("\r\n");
    }

    private static ExportRow ResolveRow(Word word, Occurrence? occ)
    {
        var headword = word.DisplayWord.Trim();
        var reading = !string.IsNullOrWhiteSpace(occ?.LearningResult?.Reading)
            ? occ!.LearningResult!.Reading.Trim()
            : word.Reading.Trim();
        var pos = !string.IsNullOrWhiteSpace(occ?.LearningResult?.PartOfSpeech)
            ? occ!.LearningResult!.PartOfSpeech.Trim()
            : word.PartOfSpeech.Trim();
        var expression = occ == null
            ? headword
            : (!string.IsNullOrWhiteSpace(occ.Expression) ? occ.Expression.Trim() : headword);
        var definition = !string.IsNullOrWhiteSpace(occ?.Definition)
            ? occ!.Definition.Trim()
            : word.Definition.Trim();
        var memoryHook = !string.IsNullOrWhiteSpace(occ?.LearningResult?.MemoryHook)
            ? occ!.LearningResult!.MemoryHook!.Trim()
            : word.MemoryHook.Trim();

        var (example, exampleTranslation) = ResolveExample(occ);
        var timestamp = (occ?.CapturedAtUtc ?? word.CreatedAtUtc).ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'");

        return new ExportRow(
            headword,
            reading,
            pos,
            expression,
            definition,
            memoryHook,
            occ?.Sentence?.Trim() ?? string.Empty,
            occ?.Translation?.Trim() ?? string.Empty,
            occ?.KeyExplanation?.Trim() ?? string.Empty,
            occ?.UsageNote?.Trim() ?? string.Empty,
            example,
            exampleTranslation,
            occ?.Note?.Trim() ?? string.Empty,
            occ?.SourceProcess?.Trim() ?? string.Empty,
            occ?.SourceWindowTitle?.Trim() ?? string.Empty,
            occ?.SourceUri?.Trim() ?? string.Empty,
            timestamp);
    }

    private static (string Example, string ExampleTranslation) ResolveExample(Occurrence? occ)
    {
        if (occ == null)
            return (string.Empty, string.Empty);

        if (!string.IsNullOrWhiteSpace(occ.Example))
            return (occ.Example.Trim(), occ.ExampleTranslation.Trim());

        var dictExample = occ.LearningResult?.PosGroups?
            .Where(g => g.Meanings != null)
            .SelectMany(g => g.Meanings)
            .Where(m => m.Examples != null)
            .SelectMany(m => m.Examples)
            .FirstOrDefault(ex => !string.IsNullOrWhiteSpace(ex.Text));

        if (dictExample != null)
            return (dictExample.Text.Trim(), dictExample.Translation?.Trim() ?? string.Empty);

        return (string.Empty, string.Empty);
    }

    private sealed record ExportRow(
        string Word,
        string Reading,
        string PartOfSpeech,
        string Expression,
        string Definition,
        string MemoryHook,
        string Sentence,
        string Translation,
        string KeyExplanation,
        string UsageNote,
        string Example,
        string ExampleTranslation,
        string Note,
        string SourceProcess,
        string SourceWindowTitle,
        string SourceUri,
        string TimestampUtc);
}
