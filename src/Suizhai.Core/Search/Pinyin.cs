using System.Text;

namespace Suizhai.Core.Search;

/// <summary>
/// 汉字的拼音首字母（用于"ds"找到"读书"）。
/// GB2312 的一级汉字（3755 个常用字）是按拼音排序的，每个首字母对应一段连续的编码，
/// 所以不需要拼音表：把汉字转成 GB2312 编码，看落在哪一段。二级汉字（不常用）按部首排序，取不到首字母。
/// 多音字只有一个读音（例如"重"按 zhong），够用来做补全和跳转。
/// </summary>
public static class Pinyin
{
    static readonly Encoding Gb2312;

    /// <summary>每个首字母在 GB2312 里的起始编码（高字节 × 256 + 低字节）。没有 i、u、v 开头的拼音。</summary>
    static readonly (int Start, char Letter)[] Ranges =
    [
        (0xB0A1, 'a'), (0xB0C5, 'b'), (0xB2C1, 'c'), (0xB4EE, 'd'), (0xB6EA, 'e'), (0xB7A2, 'f'), (0xB8C1, 'g'),
        (0xB9FE, 'h'), (0xBBF7, 'j'), (0xBFA6, 'k'), (0xC0AC, 'l'), (0xC2E8, 'm'), (0xC4C3, 'n'), (0xC5B6, 'o'),
        (0xC5BE, 'p'), (0xC6DA, 'q'), (0xC8BB, 'r'), (0xC8F6, 's'), (0xCBFA, 't'), (0xCDDA, 'w'), (0xCEF4, 'x'),
        (0xD1B9, 'y'), (0xD4D1, 'z'),
    ];

    /// <summary>一级汉字的最后一个编码。</summary>
    const int LevelOneEnd = 0xD7F9;

    static Pinyin()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Gb2312 = Encoding.GetEncoding(936);
    }

    /// <summary>一个字的首字母：英文字母、数字是它本身（小写），常用汉字是拼音首字母，其他返回 null。</summary>
    public static char? Initial(char c)
    {
        if (char.IsAsciiLetterOrDigit(c)) return char.ToLowerInvariant(c);
        if (c < 0x4E00 || c > 0x9FFF) return null;
        Span<byte> bytes = stackalloc byte[4];
        var n = Gb2312.GetBytes([c], bytes);
        if (n != 2) return null;
        // 仅校验严格 GB2312 区间（低字节 0xA1..0xFE），避免 GBK 扩展区繁体/生僻字（如 讀、習、網）错判声母
        if (bytes[1] is < 0xA1 or > 0xFE) return null;
        var code = bytes[0] << 8 | bytes[1];
        if (code < Ranges[0].Start || code > LevelOneEnd) return null;
        var letter = Ranges[0].Letter;
        foreach (var (start, l) in Ranges)
        {
            if (code < start) break;
            letter = l;
        }
        return letter;
    }

    /// <summary>每个字的首字母连起来（跳过标点、空格和取不到首字母的字），例如"读书 笔记"→"dsbj"。</summary>
    public static string Initials(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            if (Initial(c) is { } i) sb.Append(i);
        return sb.ToString();
    }
}

/// <summary>
/// 补全、命令面板用的模糊匹配：直接包含查询文字，或者拼音首字母包含（只有字母数字的查询才按首字母比）。
/// 查询里用空格分开的几个词都要匹配。分数越高越靠前，不匹配返回 -1。
/// </summary>
public static class FuzzyMatch
{
    public static int Score(string candidate, string query)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return 0;
        string? initials = null;
        var total = 0;
        foreach (var term in terms)
        {
            var score = TermScore(candidate, term, ref initials);
            if (score < 0) return -1;
            total += score;
        }
        // 同样匹配时，短的（更接近查询的）排前面
        return total * 100 - Math.Min(99, candidate.Length);
    }

    static int TermScore(string candidate, string term, ref string? initials)
    {
        if (candidate.StartsWith(term, StringComparison.OrdinalIgnoreCase)) return 40;
        if (candidate.Contains(term, StringComparison.OrdinalIgnoreCase)) return 30;
        if (!term.All(char.IsAsciiLetterOrDigit)) return -1;
        initials ??= Pinyin.Initials(candidate);
        var lower = term.ToLowerInvariant();
        if (initials.StartsWith(lower, StringComparison.Ordinal)) return 20;
        if (initials.Contains(lower, StringComparison.Ordinal)) return 10;
        return -1;
    }
}
