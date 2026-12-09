using System.Text;

namespace Suizhai.Core.Ocr;

/// <summary>
/// 把系统文字识别返回的"词"拼成正常文本。
/// Windows 识别中文时把每个字（或词）当作一个单词，自带的 Line.Text 会在汉字之间插入空格；
/// 这里只在两边都是西文字母/数字时保留空格，汉字、中文标点之间直接相连。
/// </summary>
public static class OcrText
{
    public static string JoinWords(IEnumerable<string> words)
    {
        var sb = new StringBuilder();
        foreach (var raw in words)
        {
            var word = raw.Trim();
            if (word.Length == 0) continue;
            if (sb.Length > 0 && NeedsSpace(sb[^1], word[0])) sb.Append(' ');
            sb.Append(word);
        }
        return sb.ToString();
    }

    /// <summary>把各行拼起来，行与行之间换行，去掉空行。</summary>
    public static string JoinLines(IEnumerable<IEnumerable<string>> lines) =>
        string.Join("\n", lines.Select(JoinWords).Where(l => l.Length > 0));

    static bool NeedsSpace(char left, char right) => IsWestern(left) && IsWestern(right)
        // 英文标点后面接单词也要空格，例如 "Hello, world"
        || left is ',' or '.' or ';' or ':' or '!' or '?' or ')' && IsWestern(right)
        || IsWestern(left) && right is '(';

    /// <summary>拉丁字母、数字和常见西文符号（不含汉字和全角标点）。</summary>
    static bool IsWestern(char c) =>
        c < 0x2E80 && !char.IsWhiteSpace(c) && !char.IsPunctuation(c) || c is '%' or '$' or '#' or '@' or '&' or '+' or '-' or '/';
}
