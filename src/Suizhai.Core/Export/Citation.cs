using System.Text;

namespace Suizhai.Core.Export;

/// <summary>"带出处复制"：正文后面附上来源标题和链接。</summary>
public static class Citation
{
    public const string TextStyle = "text";
    public const string MarkdownStyle = "markdown";

    /// <summary>
    /// text：正文，换行后接"——《标题》 链接"。
    /// markdown：引用块，最后一行"—— [标题](链接)"。
    /// 没有标题也没有链接（手动输入）时只返回正文。
    /// </summary>
    public static string Format(Excerpt e, string style)
    {
        var body = TextUtil.NormalizeNewlines(e.Body).Trim('\n');
        var title = SourceNames.Clean(e.SourceTitle, e.SourceApp);
        var url = e.SourceUrl.Trim();
        var nl = Environment.NewLine;

        if (style == MarkdownStyle)
        {
            var sb = new StringBuilder();
            foreach (var line in body.Split('\n')) sb.Append('>').Append(line.Length > 0 ? " " : "").Append(line).Append(nl);
            var credit = (title.Length > 0, url.Length > 0) switch
            {
                (true, true) => $"[{EscapeLinkText(title)}]({MarkdownUrl(url)})",
                (true, false) => $"《{title}》",
                (false, true) => $"<{url}>",
                _ => "",
            };
            if (credit.Length > 0) sb.Append('>').Append(nl).Append("> —— ").Append(credit).Append(nl);
            return sb.ToString().TrimEnd('\r', '\n');
        }

        var source = title.Length > 0
            ? $"《{title}》" + (url.Length > 0 ? " " + url : "")
            : url.Length > 0 ? " " + url : "";
        var text = body.Replace("\n", nl);
        return source.Length > 0 ? $"{text}{nl}——{source}" : text;
    }

    static string EscapeLinkText(string s) => s.Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]");

    /// <summary>链接里有空格或括号时用尖括号包起来，避免 Markdown 解析断开。</summary>
    static string MarkdownUrl(string url) => url.IndexOfAny([' ', '(', ')', '<', '>']) >= 0 ? $"<{url.Replace(">", "%3E")}>" : url;
}
