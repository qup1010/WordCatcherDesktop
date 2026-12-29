using System.Text.RegularExpressions;
using WordCatcher.Core.Helpers;
using WordCatcher.Core.Models;

namespace WordCatcher.Infrastructure.Translation;

internal static class ReadingHints
{
    private static readonly Dictionary<string, string> Phrases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["take into account"] = "考虑到",
        ["takes into account"] = "考虑到",
        ["taken into account"] = "被考虑在内",
        ["taking into account"] = "考虑到",
        ["took into account"] = "考虑到",
        ["in terms of"] = "就……而言",
        ["with respect to"] = "关于；相对于",
        ["give rise to"] = "引起；导致",
        ["gives rise to"] = "引起；导致",
        ["state of the art"] = "当前最先进的水平",
        ["out of distribution"] = "分布外",
        ["as opposed to"] = "与……相对",
        ["in contrast to"] = "与……相比",
        ["in light of"] = "鉴于",
        ["in addition to"] = "除……之外",
        ["on the other hand"] = "另一方面",
        ["in the absence of"] = "在缺少……的情况下",
        ["in spite of"] = "尽管",
        ["due to"] = "由于",
        ["based on"] = "基于",
        ["according to"] = "根据",
        ["rely on"] = "依赖",
        ["account for"] = "解释；占……比例",
        ["lead to"] = "导致",
        ["carry out"] = "执行；开展",
        ["rather than"] = "而非",
        ["as well as"] = "以及"
    };

    private static readonly Dictionary<string, string> Academic = new(StringComparer.OrdinalIgnoreCase)
    {
        ["visual representation"] = "视觉表征",
        ["feature representation"] = "特征表示",
        ["representation learning"] = "表征学习",
        ["image retrieval"] = "图像检索",
        ["cross modal retrieval"] = "跨模态检索",
        ["feature alignment"] = "特征对齐",
        ["visual grounding"] = "视觉定位",
        ["ablation study"] = "消融实验",
        ["ablation studies"] = "消融实验",
        ["novel method"] = "新提出的方法",
        ["novel approach"] = "新提出的方法",
        ["loss function"] = "损失函数",
        ["latent space"] = "潜在空间",
        ["attention mechanism"] = "注意力机制",
        ["contrastive learning"] = "对比学习",
        ["zero shot learning"] = "零样本学习",
        ["representation"] = "表征；表示",
        ["representations"] = "表征；表示",
        ["retrieval"] = "检索",
        ["alignment"] = "对齐",
        ["grounding"] = "将语言与具体对象或区域关联",
        ["ablation"] = "消融",
        ["prompt"] = "提示词",
        ["embedding"] = "嵌入向量",
        ["inference"] = "推理",
        ["baseline"] = "基线方法",
        ["benchmark"] = "评测基准",
        ["novel"] = "新提出的；新颖的"
    };

    private static readonly Regex Token = new(@"[A-Za-z0-9_']+");

    public static TranslationResult Apply(TranslationResult result, CaptureResult capture, DictionarySettings? settings)
    {
        var academic = settings?.AcademicHintsEnabled == true;
        var phrases = settings?.PhraseHintsEnabled != false;
        if (!academic && !phrases) return result;

        var query = TextLanguageDetector.NormalizeDictionaryLookupQuery(capture.SelectedText).TrimEnd('.');
        if (query.Length == 0 || query.Length > 64) return result;
        if (capture.Sentence?.Length > query.Length && Token.Match(query).Length == query.Length)
        {
            var hint = MatchContext(capture, query, academic, phrases);
            if (hint != null) return result with { ReadingHint = hint };
        }
        return academic && Academic.TryGetValue(query, out var meaning)
            ? result with { ReadingHint = $"学术用法 · {meaning}" }
            : result;
    }

    // Only use a phrase containing this exact selection. Without an offset,
    // multiple occurrences of a word in the same sentence are ambiguous.
    private static string? MatchContext(CaptureResult capture, string query, bool academic, bool phrases)
    {
        var sentence = capture.Sentence;
        var offset = capture.SentenceOffset;
        if (offset >= 0)
        {
            offset += capture.SelectedText.IndexOf(query, StringComparison.OrdinalIgnoreCase);
            if (offset < 0 || offset > sentence.Length - query.Length) return null;
            // A full OCR page can be thousands of words; all phrases fit in this window.
            var startIndex = Math.Max(0, offset - 80);
            sentence = sentence.Substring(startIndex, Math.Min(sentence.Length - startIndex, offset - startIndex + query.Length + 80));
            offset -= startIndex;
        }
        var tokens = Token.Matches(sentence);
        var anchor = -1;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (offset >= 0 && tokens[i].Index != offset) continue;
            if (!tokens[i].Value.Equals(query, StringComparison.OrdinalIgnoreCase)) continue;
            if (anchor >= 0) return null;
            anchor = i;
            if (offset >= 0) break;
        }
        if (anchor < 0) return null;

        for (var length = Math.Min(4, tokens.Count); length >= 2; length--)
        {
            for (var start = Math.Max(0, anchor - length + 1); start <= Math.Min(anchor, tokens.Count - length); start++)
            {
                var last = tokens[start + length - 1];
                var span = sentence.AsSpan(tokens[start].Index, last.Index + last.Length - tokens[start].Index);
                if (span.Length > 80 || span.ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ- \r\n\t"))
                    continue;
                var phrase = string.Join(' ', tokens.Skip(start).Take(length).Select(t => t.Value));
                if (academic && Academic.TryGetValue(phrase, out var academicMeaning))
                    return $"学术用法 · {phrase}  {academicMeaning}";
                if (phrases && Phrases.TryGetValue(phrase, out var meaning))
                    return $"相关短语 · {phrase}  {meaning}";
            }
        }
        return null;
    }
}
