using System.Text.RegularExpressions;
using System.Text;
using Suizhai.Core.Markup;

namespace Suizhai.Core.Export;

public static partial class WebTextFragment
{
    public static Uri? Create(Uri page, string excerpt)
    {
        var text = Whitespace().Replace(LiteMarkdown.ToPlainText(excerpt), " ").Trim();
        if (text.Length == 0) return null;

        const int maxRunes = 120;
        var size = 0;
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count++ == maxRunes) break;
            size += rune.Utf16SequenceLength;
        }
        if (size < text.Length)
        {
            var lastSpace = text.LastIndexOf(' ', size - 1);
            if (lastSpace >= size / 2) size = lastSpace;
        }

        var fragment = page.GetComponents(UriComponents.Fragment, UriFormat.UriEscaped);
        var directive = fragment.IndexOf(":~:", StringComparison.Ordinal);
        if (directive >= 0) fragment = fragment[..directive];
        // 连字符和逗号在 text 指令中有语法含义。
        var quote = Uri.EscapeDataString(text[..size]).Replace("-", "%2D", StringComparison.Ordinal);
        return new Uri(page.GetLeftPart(UriPartial.Query) + "#" + fragment + ":~:text=" + quote);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
