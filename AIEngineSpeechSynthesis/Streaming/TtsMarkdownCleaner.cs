using System.Net;
using System.Text.RegularExpressions;

namespace AIEngineSpeechSynthesis.Streaming;

public sealed class TtsMarkdownCleaner
{
    private static readonly Regex FencedCodeBlockRegex = new(@"(?ms)^[ \t]*(```|~~~).*?^[ \t]*\1[ \t]*$", RegexOptions.Compiled);
    private static readonly Regex UnclosedCodeBlockRegex = new(@"(?m)^[ \t]*(```|~~~).*$[\s\S]*\z", RegexOptions.Compiled);
    private static readonly Regex HtmlBlockRegex = new(@"(?is)<(script|style)[^>]*>.*?</\1\s*>", RegexOptions.Compiled);
    private static readonly Regex MarkdownImageRegex = new(@"!\[([^\]]*)\]\([^)]+\)", RegexOptions.Compiled);
    private static readonly Regex MarkdownLinkRegex = new(@"\[([^\]]+)\]\([^)]+\)", RegexOptions.Compiled);
    private static readonly Regex ReferenceLinkRegex = new(@"\[([^\]]+)\]\[[^\]]*\]", RegexOptions.Compiled);
    private static readonly Regex InlineCodeRegex = new(@"(`+)(.*?)\1", RegexOptions.Compiled);
    private static readonly Regex HtmlTagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex BareUrlRegex = new(@"https?://\S+|www\.\S+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex HeadingRegex = new(@"(?m)^[ \t]{0,3}#{1,6}[ \t]*", RegexOptions.Compiled);
    private static readonly Regex BlockQuoteRegex = new(@"(?m)^[ \t]*>[ \t]?", RegexOptions.Compiled);
    private static readonly Regex ListMarkerRegex = new(@"(?m)^[ \t]*(?:[-*+]|[0-9]+[.)])[ \t]*", RegexOptions.Compiled);
    private static readonly Regex HorizontalRuleRegex = new(@"(?m)^[ \t]*(?:[-*_][ \t]*){3,}$", RegexOptions.Compiled);
    private static readonly Regex TableSeparatorRegex = new(@"(?m)^[ \t|:]*-+[ \t|:]*$", RegexOptions.Compiled);
    private static readonly Regex MarkdownFormattingRegex = new(@"(\*\*|__|\*|_|~~)", RegexOptions.Compiled);
    private static readonly Regex MultipleSpacesRegex = new(@"[ \t]+", RegexOptions.Compiled);
    private static readonly Regex MultipleNewLinesRegex = new(@"\n{3,}", RegexOptions.Compiled);

    public string Clean(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        text = FencedCodeBlockRegex.Replace(text, " ");
        text = UnclosedCodeBlockRegex.Replace(text, " ");
        text = HtmlBlockRegex.Replace(text, " ");
        text = MarkdownImageRegex.Replace(text, "$1");
        text = MarkdownLinkRegex.Replace(text, "$1");
        text = ReferenceLinkRegex.Replace(text, "$1");
        text = InlineCodeRegex.Replace(text, "$2");
        text = HtmlTagRegex.Replace(text, " ");
        text = BareUrlRegex.Replace(text, " ");
        text = HeadingRegex.Replace(text, string.Empty);
        text = BlockQuoteRegex.Replace(text, string.Empty);
        text = ListMarkerRegex.Replace(text, string.Empty);
        text = HorizontalRuleRegex.Replace(text, " ");
        text = TableSeparatorRegex.Replace(text, " ");
        text = MarkdownFormattingRegex.Replace(text, string.Empty);
        text = text.Replace("|", " ");
        text = WebUtility.HtmlDecode(text);
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
            lines[i] = MultipleSpacesRegex.Replace(lines[i], " ").Trim();

        text = string.Join("\n", lines);
        text = MultipleNewLinesRegex.Replace(text, "\n\n");
        return text.Trim();
    }
}