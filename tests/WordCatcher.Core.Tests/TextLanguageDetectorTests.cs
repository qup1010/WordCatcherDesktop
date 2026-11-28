using WordCatcher.Core.Helpers;

namespace WordCatcher.Core.Tests;

public class TextLanguageDetectorTests
{
    [Theory]
    [InlineData(null, false, false)]
    [InlineData("  ", false, false)]
    [InlineData("42?!", false, false)]
    [InlineData("你好，世界！", true, false)]
    [InlineData("㐀", true, false)]
    [InlineData("Hello 中文", true, false)]
    [InlineData("漢字かな", false, false)]
    [InlineData("漢字カナ", false, false)]
    [InlineData("漢字한글", false, false)]
    [InlineData("Hello, world! 42", false, true)]
    [InlineData("https://example.com", false, false)]
    [InlineData("Aᄒ", false, false)]
    [InlineData("A𠀀", false, false)]
    public void DetectsChineseAndEnglish(string? text, bool chinese, bool english)
    {
        Assert.Equal(chinese, TextLanguageDetector.IsChineseText(text));
        Assert.Equal(english, TextLanguageDetector.IsEnglishText(text));
    }

    [Theory]
    [InlineData("你好", " French ", true, "English")]
    [InlineData("你好", " French ", false, "French")]
    [InlineData("hello", " Japanese ", true, "Japanese")]
    [InlineData("漢字かな", "", true, "简体中文")]
    [InlineData(null, null, true, "简体中文")]
    [InlineData("hello", "  ", false, "简体中文")]
    public void ResolvesTargetLanguage(string? text, string? configured, bool auto, string expected)
    {
        Assert.Equal(expected, TextLanguageDetector.ResolveEffectiveTargetLanguage(text, configured, auto));
    }

    [Theory]
    [InlineData("  model's  ", new[] { "model's", "model" })]
    [InlineData("System’s", new[] { "System’s", "System" })]
    [InlineData("tokens'", new[] { "tokens" })]
    [InlineData("\"resilient,\"", new[] { "resilient" })]
    [InlineData("(ephemeral).", new[] { "ephemeral.", "ephemeral" })]
    [InlineData("McDonald's", new[] { "McDonald's", "McDonald" })]
    [InlineData("Dr.", new[] { "Dr." })]
    [InlineData("it's", new[] { "it's" })]
    [InlineData("let's", new[] { "let's" })]
    [InlineData("e.g.", new[] { "e.g." })]
    [InlineData("for God's", new[] { "for God's" })]
    [InlineData("\"take it in stride\"", new[] { "take it in stride" })]
    public void BuildsOrderedDictionaryLookupCandidatesSafely(string raw, string[] expected)
    {
        Assert.Equal(expected, TextLanguageDetector.GetDictionaryLookupCandidates(raw));
    }

    [Theory]
    [InlineData("leverage", 5, true)]
    [InlineData("take it in stride", 5, true)]
    [InlineData("take it in stride", 2, false)]
    [InlineData("Go now!", 5, false)]
    [InlineData("The results are preliminary.", 5, false)]
    [InlineData("line1\nline2", 5, false)]
    [InlineData("https://example.com", 5, false)]
    [InlineData("你好", 5, false)]
    public void EvaluatesDictionaryEligibilityConsistently(string raw, int maxTokens, bool expected)
    {
        Assert.Equal(expected, TextLanguageDetector.IsDictionaryEligibleText(raw, maxTokens));
    }
}
