using System.Text.RegularExpressions;

namespace Suizhai.Core;

/// <summary>把窗口标题整理成适合显示的来源名称。</summary>
public static partial class SourceNames
{
    static readonly string[] Browsers =
    [
        "Microsoft Edge", "Google Chrome", "Chrome", "Mozilla Firefox", "Firefox", "Brave", "Opera", "Vivaldi",
        "360安全浏览器", "360极速浏览器", "QQ浏览器", "搜狗高速浏览器", "夸克", "Arc",
    ];

    /// <summary>
    /// "文章标题 - 个人 - Microsoft Edge" → "文章标题"；"笔记.txt - 记事本" → "笔记.txt"。
    /// 标题为空时用网址的域名，再没有就用程序名。
    /// </summary>
    public static string Display(string title, string app, string url)
    {
        var t = Clean(title, app);
        if (t.Length > 0) return t;
        if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Host.Length > 0) return uri.Host;
        return app.Trim();
    }

    public static string Clean(string title, string app)
    {
        var t = Normalize(title);
        if (t.Length == 0) return "";
        var appName = Normalize(app);

        var parts = SeparatorRegex().Split(t).ToList();
        if (parts.Count < 2) return t;

        var last = parts[^1];
        var isBrowser = Browsers.Any(b => last.Equals(b, StringComparison.OrdinalIgnoreCase));
        var isApp = appName.Length > 0 && (last.Equals(appName, StringComparison.OrdinalIgnoreCase)
                                           || last.Length >= 2 && appName.Contains(last, StringComparison.OrdinalIgnoreCase)
                                           || last.StartsWith(appName, StringComparison.OrdinalIgnoreCase));
        if (!isBrowser && !isApp) return t;
        parts.RemoveAt(parts.Count - 1);

        // Edge 会在中间加上个人资料名称
        if (isBrowser && parts.Count >= 2 && ProfileRegex().IsMatch(parts[^1])) parts.RemoveAt(parts.Count - 1);

        var result = string.Join(" - ", parts).Trim();
        // 一个窗口开着多个标签页时 Edge 会加上 "和另外 3 个页面"
        result = MorePagesRegex().Replace(result, "").Trim();
        return result.Length > 0 ? result : t;
    }

    static string Normalize(string s) => string.Join(" ", s.Replace("​", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [GeneratedRegex(@"\s+[-—–]\s+")]
    private static partial Regex SeparatorRegex();

    [GeneratedRegex(@"^(个人|工作|Personal|Work|配置文件\s*\d+|Profile\s*\d+|InPrivate)$", RegexOptions.IgnoreCase)]
    private static partial Regex ProfileRegex();

    [GeneratedRegex(@"\s*(和另外\s*\d+\s*个页面|and \d+ more pages?)$", RegexOptions.IgnoreCase)]
    private static partial Regex MorePagesRegex();
}
