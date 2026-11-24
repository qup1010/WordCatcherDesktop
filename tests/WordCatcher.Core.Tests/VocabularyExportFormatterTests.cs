using System;
using System.Text;
using WordCatcher.Core.Enums;
using WordCatcher.Core.Models;
using WordCatcher.Core.Services;

namespace WordCatcher.Core.Tests;

public class VocabularyExportFormatterTests
{
    [Fact]
    public void FormatCsvUtf8Bom_IncludesBomAndEscapesSpecialCharactersAndFormulas()
    {
        var word = new Word
        {
            Id = "w1",
            DisplayWord = "serendipity",
            NormalizedWord = "serendipity",
            Reading = "/ˌserənˈdɪpəti/",
            PartOfSpeech = "n.",
            Definition = "n. 意外发现珍奇事物的本领",
            MemoryHook = "=MEMORY_FORMULA",
            CreatedAtUtc = new DateTimeOffset(2026, 11, 20, 8, 30, 0, TimeSpan.Zero)
        };

        var occ1 = new Occurrence
        {
            Id = "o1",
            WordId = "w1",
            SelectedText = "serendipity",
            Sentence = "He said, \"Pure serendipity!\"\nLine two.",
            ContextTranslation = "他说：“纯属机缘巧合！”",
            Edits = new LearningEdits(
                Definition: "- 自定义释义, 含逗号",
                ContextTranslation: "+自定义译文",
                Note: "@user note\twith tab"),
            SourceProcess = "chrome",
            SourceWindowTitle = "Nature, Vol 1",
            SourceUri = "https://example.com/article?a=1&b=2",
            CapturedAtUtc = new DateTimeOffset(2026, 11, 21, 10, 0, 0, TimeSpan.Zero),
            LearningResult = new TranslationResult(
                Word: "serendipity",
                Reading: "/ˌserənˈdɪpəti/",
                PartOfSpeech: "n.",
                Definition: "原释义",
                ContextTranslation: "原译文",
                MemoryHook: null,
                Source: LookupSource.Ai,
                SourceEntryId: null,
                SourceSchemaVersion: "learning-v1",
                Analysis: new LearningAnalysis(
                    InputKind: "word",
                    Expression: "pure serendipity",
                    KeyExplanation: "语境中指偶然幸运的发现",
                    UsageNote: "常与 pure 搭配",
                    Example: "Finding this book was pure serendipity.",
                    ExampleTranslation: "发现这本书纯属意外之喜。"))
        };

        var occ2 = new Occurrence
        {
            Id = "o2",
            WordId = "w1",
            SelectedText = "serendipity",
            Sentence = "Second context without edits.",
            ContextTranslation = "第二条语境。",
            CapturedAtUtc = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero)
        };

        var bytes = VocabularyExportFormatter.FormatCsvUtf8Bom([new VocabularyExportItem(word, [occ1, occ2])]);

        Assert.True(bytes.Length > 3);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);

        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.Contains("词条,音标,词性,表达/词形,释义,记忆提示,原句,原句译文,语境解析,用法提示,例句,例句译文,笔记,来源应用,来源窗口,来源链接,收藏时间(UTC)", text);
        // Formula injection neutralization
        Assert.Contains("'=MEMORY_FORMULA", text);
        Assert.Contains("\"'- 自定义释义, 含逗号\"", text);
        Assert.Contains("'+自定义译文", text);
        Assert.Contains("'@user note\twith tab", text);
        // RFC 4180 quote + newline escaping
        Assert.Contains("\"He said, \"\"Pure serendipity!\"\"\nLine two.\"", text);
        Assert.Contains("\"Nature, Vol 1\"", text);
        // Both occurrences appear as separate rows, second falls back to word-level definition
        Assert.Contains("pure serendipity", text);
        Assert.Contains("Second context without edits.", text);
        Assert.Contains("n. 意外发现珍奇事物的本领", text);
    }

    [Fact]
    public void FormatCsv_EmitsRowForWordWithoutOccurrences()
    {
        var word = new Word
        {
            Id = "w2",
            DisplayWord = "leverage",
            Reading = "/ˈlevərɪdʒ/",
            PartOfSpeech = "v.",
            Definition = "利用；杠杆作用",
            CreatedAtUtc = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)
        };

        var csv = VocabularyExportFormatter.FormatCsv([new VocabularyExportItem(word, [])]);
        var lines = csv.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.StartsWith("leverage,/ˈlevərɪdʒ/,v.,leverage,利用；杠杆作用,", lines[1]);
        Assert.EndsWith("2026-11-01 00:00:00 UTC", lines[1]);
    }

    [Fact]
    public void FormatCsv_FallsBackToDictionaryExampleWhenAnalysisExampleMissing()
    {
        var word = new Word { Id = "w3", DisplayWord = "resilient", Definition = "adj. 有韧性的" };
        var occ = new Occurrence
        {
            Id = "o3",
            WordId = "w3",
            SelectedText = "resilient",
            Sentence = "A resilient system.",
            LearningResult = new TranslationResult(
                Word: "resilient",
                Reading: "/rɪˈzɪliənt/",
                PartOfSpeech: "adj.",
                Definition: "adj. 有韧性的",
                ContextTranslation: string.Empty,
                MemoryHook: null,
                Source: LookupSource.OpenDictionary,
                SourceEntryId: "e1",
                SourceSchemaVersion: "distribution_entry_v5",
                PosGroups:
                [
                    new DictPosGroup("adj.", null,
                    [
                        new DictMeaning("s1", "core", "有韧性的", null,
                        [
                            new DictExample("She remained resilient under pressure.", "她在压力下依然坚韧。")
                        ])
                    ])
                ])
        };

        var csv = VocabularyExportFormatter.FormatCsv([new VocabularyExportItem(word, [occ])]);
        Assert.Contains("She remained resilient under pressure.,她在压力下依然坚韧。", csv);
    }

    [Fact]
    public void FormatMarkdown_EscapesTextSanitizesUnsafeUrlsAndIncludesMultiContexts()
    {
        var word = new Word
        {
            Id = "w1",
            DisplayWord = "ephemeral",
            Reading = "/ɪˈfemərəl/",
            PartOfSpeech = "adj.",
            Definition = "短暂的 *转瞬即逝* [test]",
            MemoryHook = "e- + phemer(day) <记忆>"
        };

        var safeOcc = new Occurrence
        {
            Id = "o1",
            WordId = "w1",
            SelectedText = "ephemeral",
            Sentence = "Fame is [ephemeral] in *tech*.",
            ContextTranslation = "名声在科技界是短暂的。",
            SourceProcess = "msedge",
            SourceWindowTitle = "Article (Part 1) [Draft]",
            SourceUri = "https://example.com/a_(b)?q=1 2",
            CapturedAtUtc = new DateTimeOffset(2026, 11, 24, 9, 0, 0, TimeSpan.Zero)
        };

        var unsafeOcc = new Occurrence
        {
            Id = "o2",
            WordId = "w1",
            SelectedText = "ephemeral",
            Sentence = "Line1\nLine2",
            Edits = new LearningEdits(Definition: "个人编辑释义", Note: "重点词"),
            SourceProcess = "noteapp",
            SourceWindowTitle = "Unsafe Link",
            SourceUri = "javascript:alert(1)",
            CapturedAtUtc = new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.Zero)
        };

        var md = VocabularyExportFormatter.FormatMarkdown(
            [new VocabularyExportItem(word, [safeOcc, unsafeOcc])],
            new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));

        Assert.Contains("# WordCatcher 生词本导出", md);
        Assert.Contains("导出时间：2026-11-24 12:00:00 UTC · 共 1 个词条 · 2 条语境", md);
        Assert.Contains("## ephemeral", md);
        Assert.Contains(@"短暂的 \*转瞬即逝\* \[test\]", md);
        Assert.Contains(@"e- \+ phemer(day) \<记忆\>", md);
        Assert.Contains("### 语境 1", md);
        Assert.Contains("### 语境 2", md);
        Assert.Contains(@"Fame is \[ephemeral\] in \*tech\*.", md);
        Assert.Contains("msedge · [Article (Part 1) \\[Draft\\]](https://example.com/a_%28b%29?q=1%202)", md);
        // Unsafe scheme must not become a markdown link
        Assert.DoesNotContain("](javascript:", md);
        Assert.Contains("`javascript:alert(1)`", md);
        Assert.Contains("- **语境释义**：个人编辑释义", md);
        Assert.Contains("- **笔记**：重点词", md);
        Assert.Contains("Line1<br>Line2", md);
    }
}
