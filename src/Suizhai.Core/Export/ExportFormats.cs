using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Suizhai.Core.Markup;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Export;

public enum ExportFormat { Markdown, Html, Csv, Anki, Json }

/// <summary>导出用的完整数据：摘录，以及每条的图片（完整路径）。</summary>
public sealed record ExportSet(IReadOnlyList<Excerpt> Items, IReadOnlyDictionary<long, IReadOnlyList<string>> Images)
{
    public IReadOnlyList<string> ImagesOf(long id) => Images.TryGetValue(id, out var list) ? list : [];
}

/// <summary>把摘录正文（Markdown 子集）排成 HTML：导出读书笔记、Anki 卡片用。</summary>
public static class MarkupHtml
{
    public static string Render(string body, Func<long, string, string>? refText = null)
    {
        var sb = new StringBuilder();
        string? openList = null;
        foreach (var block in LiteMarkdown.Parse(body))
        {
            var listTag = block.Kind switch { MdBlockKind.Bullet => "ul", MdBlockKind.Ordered => "ol", _ => null };
            if (openList != listTag && openList is not null)
            {
                sb.Append("</").Append(openList).Append('>');
                openList = null;
            }
            if (listTag is not null)
            {
                if (openList is null)
                {
                    sb.Append('<').Append(listTag);
                    if (listTag == "ol" && block.Number > 1) sb.Append(" start=\"").Append(block.Number).Append('"');
                    sb.Append('>');
                    openList = listTag;
                }
                sb.Append("<li>");
                Lines(sb, block.Lines, refText);
                sb.Append("</li>");
                continue;
            }
            if (block.Kind == MdBlockKind.CodeBlock)
            {
                sb.Append("<pre><code");
                if (block.Language.Length > 0) sb.Append(" class=\"language-").Append(Escape(block.Language)).Append('"');
                sb.Append('>');
                for (var i = 0; i < block.Lines.Count; i++)
                {
                    if (i > 0) sb.Append('\n');
                    sb.Append(Escape(LiteMarkdown.PlainOf(block.Lines[i])));
                }
                sb.Append("</code></pre>");
                continue;
            }
            // 标题：读书笔记里每条摘录已经在文章的标题下面，所以 # 对应 h3，依次往下
            var tag = block.Kind switch
            {
                MdBlockKind.Quote => "blockquote",
                MdBlockKind.Heading => "h" + (Math.Clamp(block.Number, 1, 3) + 2),
                _ => "p",
            };
            sb.Append('<').Append(tag).Append('>');
            Lines(sb, block.Lines, refText);
            sb.Append("</").Append(tag).Append('>');
        }
        if (openList is not null) sb.Append("</").Append(openList).Append('>');
        return sb.ToString();
    }

    static void Lines(StringBuilder sb, IReadOnlyList<IReadOnlyList<MdInline>> lines, Func<long, string, string>? refText)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) sb.Append("<br>");
            Inlines(sb, lines[i], refText);
        }
    }

    static void Inlines(StringBuilder sb, IReadOnlyList<MdInline> inlines, Func<long, string, string>? refText)
    {
        foreach (var x in inlines)
        {
            switch (x.Kind)
            {
                case MdInlineKind.Bold:
                    sb.Append("<strong>"); Inlines(sb, x.Children ?? [], refText); sb.Append("</strong>");
                    break;
                case MdInlineKind.Highlight:
                    sb.Append("<mark>"); Inlines(sb, x.Children ?? [], refText); sb.Append("</mark>");
                    break;
                case MdInlineKind.Italic:
                    sb.Append("<em>"); Inlines(sb, x.Children ?? [], refText); sb.Append("</em>");
                    break;
                case MdInlineKind.Strike:
                    sb.Append("<del>"); Inlines(sb, x.Children ?? [], refText); sb.Append("</del>");
                    break;
                case MdInlineKind.Code:
                    sb.Append("<code>").Append(Escape(x.Text)).Append("</code>");
                    break;
                case MdInlineKind.Link:
                    sb.Append("<a href=\"").Append(Escape(x.Target ?? "")).Append("\">"); Inlines(sb, x.Children ?? [], refText); sb.Append("</a>");
                    break;
                case MdInlineKind.Ref:
                    var label = ExcerptRefs.TryParse(x.Text, out var id, out var l) ? refText?.Invoke(id, l) ?? (l.Length > 0 ? l : $"#{id}") : x.Text;
                    sb.Append("<span class=\"ref\">").Append(Escape(label)).Append("</span>");
                    break;
                default:
                    sb.Append(Escape(x.Text));
                    break;
            }
        }
    }

    public static string Escape(string s) => WebUtility.HtmlEncode(s);
}

/// <summary>Markdown 之外的导出格式：HTML 读书笔记、CSV、Anki 卡片、JSON 全量。</summary>
public static class Exporters
{
    static string LocalTime(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    static string SourceLine(Excerpt e) =>
        string.Join(" — ", new[] { e.SourceApp, SourceNames.Clean(e.SourceTitle, e.SourceApp) }.Where(s => !string.IsNullOrWhiteSpace(s)));

    // ---------- HTML 读书笔记 ----------

    const string Css = """
        :root { --ink:#1E2422; --muted:#626B66; --line:#E4E0D5; --brand:#2F6F5E; --mark:#FBE3B1; --page:#FAF8F3; }
        @media (prefers-color-scheme: dark) { :root { --ink:#E4E6E1; --muted:#959D97; --line:#303634; --brand:#5FA58F; --mark:#5B4521; --page:#1C1F1E; } }
        * { box-sizing: border-box; }
        body { margin: 0; background: var(--page); color: var(--ink); font: 16px/1.8 "Source Han Serif SC", "Noto Serif SC", "Songti SC", SimSun, serif; }
        main { max-width: 760px; margin: 0 auto; padding: 48px 24px 64px; }
        header { border-bottom: 1px solid var(--line); padding-bottom: 16px; margin-bottom: 8px; }
        h1 { font: 600 28px/1.35 "Microsoft YaHei UI", system-ui, sans-serif; margin: 0 0 8px; }
        .meta, .about { color: var(--muted); font: 13px/1.6 "Microsoft YaHei UI", system-ui, sans-serif; }
        article { padding: 24px 0 20px; border-bottom: 1px solid var(--line); break-inside: avoid; }
        article .body { border-left: 3px solid #E9A23B; padding-left: 16px; }
        article p, article ul, article ol, article blockquote { margin: 0 0 10px; }
        article h3, article h4, article h5 { font-family: "Microsoft YaHei UI", system-ui, sans-serif; line-height: 1.4; margin: 14px 0 8px; }
        article h3 { font-size: 21px; } article h4 { font-size: 18px; } article h5 { font-size: 16px; }
        blockquote { color: var(--muted); border-left: 3px solid var(--line); padding-left: 12px; margin-left: 0; }
        mark { background: var(--mark); color: inherit; padding: 0 2px; border-radius: 2px; }
        code { font-family: "Cascadia Mono", Consolas, monospace; font-size: .9em; background: rgba(127,127,127,.12); padding: 0 4px; border-radius: 3px; }
        pre { margin: 0 0 10px; padding: 10px 14px; background: rgba(127,127,127,.10); border: 1px solid var(--line); border-radius: 8px; overflow-x: auto; line-height: 1.55; }
        pre code { background: none; padding: 0; font-size: .88em; }
        a { color: var(--brand); }
        .note { margin-top: 12px; background: rgba(127,127,127,.08); border-radius: 8px; padding: 10px 14px; font-size: 15px; }
        .note b { font-family: "Microsoft YaHei UI", system-ui, sans-serif; font-size: 12px; color: var(--muted); font-weight: 600; display: block; }
        .tags span { display: inline-block; background: rgba(47,111,94,.12); color: var(--brand); border-radius: 4px; padding: 0 6px; margin-right: 4px; }
        .ref { color: var(--brand); border-bottom: 1px dotted var(--brand); }
        img { max-width: 100%; border-radius: 6px; margin-top: 10px; display: block; }
        footer { color: var(--muted); font: 12px "Microsoft YaHei UI", system-ui, sans-serif; margin-top: 32px; text-align: center; }
        @media print { body { background: #fff; color: #000; } main { padding: 0; } }
        """;

    /// <summary>
    /// 单文件网页：自带样式（适合打印成 PDF 或发给别人），图片直接嵌在网页里（单张超过 4 MB 的不嵌，只写一句说明）。
    /// </summary>
    public static string Html(string title, ExportSet set, DateTime exportedAt)
    {
        var items = set.Items;
        var sb = new StringBuilder();
        sb.Append("<!doctype html>\n<html lang=\"zh-CN\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        sb.Append("<title>").Append(MarkupHtml.Escape(title)).Append("</title>\n<style>\n").Append(Css).Append("\n</style>\n</head>\n<body>\n<main>\n<header>\n");
        sb.Append("<h1>").Append(MarkupHtml.Escape(title)).Append("</h1>\n");
        var url = items.Select(e => e.SourceUrl.Trim()).Distinct().ToList() is [{ Length: > 0 } single] ? single : null;
        var range = items.Count == 0 ? "" : $"{items.Min(e => e.CreatedAt).ToLocalTime():yyyy-MM-dd} 至 {items.Max(e => e.CreatedAt).ToLocalTime():yyyy-MM-dd}";
        sb.Append("<div class=\"about\">共 ").Append(items.Count).Append(" 条摘录");
        if (range.Length > 0) sb.Append(" · ").Append(range);
        if (url is not null && Markup.LiteMarkdown.IsSafeUrl(url)) sb.Append(" · <a href=\"").Append(MarkupHtml.Escape(url)).Append("\">原文链接</a>");
        sb.Append("</div>\n</header>\n");
        foreach (var e in items)
        {
            sb.Append("<article>\n<div class=\"body\">").Append(MarkupHtml.Render(e.Body)).Append("</div>\n");
            if (e.Translation.Length > 0)
                sb.Append("<div class=\"note\"><b>译文</b>").Append(MarkupHtml.Render(e.Translation)).Append("</div>\n");
            foreach (var image in set.ImagesOf(e.Id))
            {
                var info = new FileInfo(image);
                if (!info.Exists) continue;
                if (info.Length > 4 * 1024 * 1024)
                {
                    sb.Append("<div class=\"meta\">（这里有一张较大的图片没有放进网页）</div>\n");
                    continue;
                }
                var mime = AttachmentStore.KindOf(image) switch { "jpg" => "image/jpeg", "gif" => "image/gif", "webp" => "image/webp", "bmp" => "image/bmp", _ => "image/png" };
                sb.Append("<img alt=\"图片\" src=\"data:").Append(mime).Append(";base64,").Append(Convert.ToBase64String(File.ReadAllBytes(image))).Append("\">\n");
            }
            if (!string.IsNullOrWhiteSpace(e.Note))
                sb.Append("<div class=\"note\"><b>备注</b>").Append(MarkupHtml.Render(e.Note)).Append("</div>\n");
            sb.Append("<div class=\"meta\">").Append(LocalTime(e.CreatedAt));
            if (e.IsStarred) sb.Append(" · ★");
            var source = SourceLine(e);
            if (source.Length > 0 && url is null) sb.Append(" · ").Append(MarkupHtml.Escape(source));
            var itemUrl = e.SourceUrl.Trim();
            if (url is null && itemUrl.Length > 0 && Markup.LiteMarkdown.IsSafeUrl(itemUrl))
                sb.Append(" · <a href=\"").Append(MarkupHtml.Escape(itemUrl)).Append("\">原文链接</a>");
            if (e.Tags.Count > 0) sb.Append(" <span class=\"tags\">").Append(string.Concat(e.Tags.Select(t => $"<span>{MarkupHtml.Escape(t)}</span>"))).Append("</span>");
            sb.Append("</div>\n</article>\n");
        }
        sb.Append("<footer>随摘导出 · ").Append(LocalTime(exportedAt)).Append("</footer>\n</main>\n</body>\n</html>\n");
        return sb.ToString();
    }

    // ---------- CSV ----------

    static string Cell(string s) => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    /// <summary>表格：每条一行，适合在 Excel、WPS 里统计（写文件时带 BOM，Excel 才认得中文）。</summary>
    public static string Csv(IReadOnlyList<Excerpt> items)
    {
        var sb = new StringBuilder();
        sb.Append("保存时间,修改时间,分类,标签,星标,颜色,来源,程序,链接,正文,备注,译文\r\n");
        foreach (var e in items)
        {
            sb.AppendJoin(',', new[]
            {
                LocalTime(e.CreatedAt), LocalTime(e.UpdatedAt), e.CategoryName, string.Join(" ", e.Tags), e.IsStarred ? "★" : "",
                e.ColorLabel is { } c ? ColorLabels.Name(c) : "", SourceNames.Clean(e.SourceTitle, e.SourceApp), e.SourceApp, e.SourceUrl.Trim(),
                TextUtil.NormalizeNewlines(e.Body), TextUtil.NormalizeNewlines(e.Note), TextUtil.NormalizeNewlines(e.Translation),
            }.Select(Cell)).Append("\r\n");
        }
        return sb.ToString();
    }

    // ---------- Anki ----------

    /// <summary>
    /// Anki 卡片（CSV，"文件 → 导入"）：正面是来源和备注，背面是正文（带格式）；标签照搬（空格换成下划线）。
    /// 开头几行是 Anki 认得的说明：逗号分隔、内容是 HTML、第三列是标签。
    /// </summary>
    public static string Anki(IReadOnlyList<Excerpt> items)
    {
        var sb = new StringBuilder();
        sb.Append("#separator:Comma\r\n#html:true\r\n#tags column:3\r\n");
        foreach (var e in items.Where(e => e.Body.Trim().Length > 0))
        {
            var source = SourceNames.Display(e.SourceTitle, e.SourceApp, e.SourceUrl);
            var front = new StringBuilder();
            front.Append(MarkupHtml.Escape(source.Length > 0 ? source : "摘录"));
            if (!string.IsNullOrWhiteSpace(e.Note)) front.Append("<br><br>").Append(MarkupHtml.Render(e.Note));
            var back = new StringBuilder(MarkupHtml.Render(e.Body));
            if (e.Translation.Length > 0)
                back.Append("<hr><div><b>译文</b><br>").Append(MarkupHtml.Render(e.Translation)).Append("</div>");
            var tags = string.Join(" ", e.Tags.Select(t => t.Replace(' ', '_')).Append("随摘"));
            sb.Append(Cell(front.ToString())).Append(',').Append(Cell(back.ToString())).Append(',').Append(Cell(tags)).Append("\r\n");
        }
        return sb.ToString();
    }

    // ---------- JSON 全量 ----------

    /// <summary>
    /// 全部数据（"数据可以完整带走"）：分类、全部摘录（包括回收站里的）的每个字段、标签、图片文件名、回顾计划、关联、智能视图。
    /// </summary>
    public static string Json(IReadOnlyList<Category> categories, ExportSet set, IReadOnlyList<(long From, long To)> links,
        IReadOnlyDictionary<long, Review.ReviewItem> reviews, IReadOnlyList<SavedView> views, DateTime exportedAt,
        MaterialListStore? materialLists = null)
    {
        var data = new
        {
            format = "suizhai-export",
            version = 1,
            exportedAt = exportedAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            categories = categories.Select(c => new { id = c.Id, name = c.Name, parentId = c.ParentId, isInbox = c.IsInbox }),
            excerpts = set.Items.Select(e => new
            {
                id = e.Id,
                body = e.Body,
                translation = e.Translation,
                note = e.Note,
                categoryId = e.CategoryId,
                category = e.CategoryName,
                tags = e.Tags,
                source = new { app = e.SourceApp, process = e.SourceProcess, title = e.SourceTitle, url = e.SourceUrl, method = e.CaptureMethod },
                createdAt = e.CreatedAt.ToString("o", CultureInfo.InvariantCulture),
                updatedAt = e.UpdatedAt.ToString("o", CultureInfo.InvariantCulture),
                deletedAt = e.DeletedAt?.ToString("o", CultureInfo.InvariantCulture),
                starredAt = e.StarredAt?.ToString("o", CultureInfo.InvariantCulture),
                colorLabel = e.ColorLabel,
                images = set.ImagesOf(e.Id).Select(Path.GetFileName),
                review = reviews.TryGetValue(e.Id, out var r)
                    ? new { due = r.Due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), intervalDays = r.IntervalDays, reviews = r.Reviews }
                    : null,
            }),
            links = links.Select(l => new[] { l.From, l.To }),
            savedViews = views.Select(v => new { name = v.Name, query = v.Query }),
            materialLists = materialLists?.List().Select(list => new
            {
                name = list.Name,
                excerptIds = materialLists.Entries(list.Id).Select(entry => entry.ExcerptId),
            }).ToList(),
        };
        return JsonSerializer.Serialize(data, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    /// <summary>写到"随摘-名称-时间.扩展名"，已存在时追加序号，不覆盖。bom：CSV 给 Excel 用时要带。返回实际路径。</summary>
    public static string Write(string directory, string name, string extension, string content, DateTime exportedAt, bool bom = false)
    {
        Directory.CreateDirectory(directory);
        var baseName = $"随摘-{MarkdownExporter.SafeFileName(name)}-{exportedAt.ToLocalTime():yyyyMMdd-HHmmss}";
        for (var i = 1; ; i++)
        {
            var path = Path.Combine(directory, i == 1 ? $"{baseName}.{extension}" : $"{baseName} ({i}).{extension}");
            try
            {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                using var writer = new StreamWriter(stream, new UTF8Encoding(bom));
                writer.Write(content);
                return path;
            }
            catch (IOException) when (File.Exists(path) && i < 1000)
            {
            }
        }
    }
}
