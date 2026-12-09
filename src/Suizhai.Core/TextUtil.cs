using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Suizhai.Core;

public static class TextUtil
{
    /// <summary>正文上限：1 MB（按 UTF-8 字节计）。</summary>
    public const int MaxBodyBytes = 1024 * 1024;

    static readonly char[] TagSeparators = [',', '，', ';', '；', '、', ' ', '\t', '\r', '\n', '　'];

    public static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n');

    public static string ContentHash(string body)
    {
        var normalized = NormalizeNewlines(body).Trim();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    public static bool ExceedsLimit(string body) => Encoding.UTF8.GetByteCount(body) > MaxBodyBytes;

    /// <summary>截断到不超过上限，并且不切断代理对。</summary>
    public static string TruncateToLimit(string body)
    {
        if (!ExceedsLimit(body)) return body;
        var enumerator = StringInfo.GetTextElementEnumerator(body);
        int bytes = 0, end = 0;
        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();
            var size = Encoding.UTF8.GetByteCount(element);
            if (bytes + size > MaxBodyBytes) break;
            bytes += size;
            end = enumerator.ElementIndex + element.Length;
        }
        return body[..end];
    }

    public static List<string> ParseTags(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        foreach (var raw in text.Split(TagSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            var tag = raw.TrimStart('#', '＃').Trim();
            if (tag.Length == 0) continue;
            if (!result.Contains(tag, StringComparer.OrdinalIgnoreCase)) result.Add(tag);
        }
        return result;
    }

    public static int VisibleLength(string text) => new StringInfo(text).LengthInTextElements;

    /// <summary>中英混合计数：汉字按字计、英文/数字按词计；纯英文返回"N 词"，含中文返回"N 字"。</summary>
    public static string FormatWordCount(string text)
    {
        if (string.IsNullOrEmpty(text)) return "0 字";
        int cjk = 0, words = 0;
        var inWord = false;
        foreach (var c in text)
        {
            if (c is >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF' or >= '\uF900' and <= '\uFAFF'
                or >= '\u3040' and <= '\u30FF' or >= '\uAC00' and <= '\uD7AF')
            {
                cjk++;
                inWord = false;
            }
            else if (char.IsLetterOrDigit(c))
            {
                if (!inWord) { words++; inWord = true; }
            }
            else if (c is '\'' or '’' && inWord)
            {
                // don't / it's 保持为一个英文词
            }
            else
            {
                inWord = false;
            }
        }
        if (cjk == 0 && words > 0) return $"{words:N0} 词";
        var total = cjk + words;
        return total > 0 ? $"{total:N0} 字" : $"{text.Length:N0} 字";
    }

    /// <summary>取前几行做列表预览。</summary>
    public static string Preview(string body, int maxChars = 160)
    {
        var flat = string.Join(" ", NormalizeNewlines(body).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
        if (flat.Length <= maxChars) return flat;
        if (char.IsHighSurrogate(flat[maxChars - 1])) maxChars--;
        return flat[..maxChars] + "…";
    }
}
