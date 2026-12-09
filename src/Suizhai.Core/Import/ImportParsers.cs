using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Suizhai.Core.Import;

public enum ImportFormat { Kindle, WeRead, Text, Csv, Suizhai }

/// <summary>Markdown / TXT 怎么拆：按段落（空行分开）、按标题（每个 # 标题下面一段）、整个文件一条。</summary>
public enum TextSplit { Paragraph, Heading, WholeFile }

/// <summary>导入前的一条摘录。来源标题、程序名决定它归到哪个"来源"；Category 不为空时放进同名分类（没有就新建）。</summary>
public sealed class ImportItem
{
    public string Body { get; init; } = "";
    public string Translation { get; init; } = "";
    public string Note { get; init; } = "";
    public string Title { get; init; } = "";
    public string App { get; init; } = "";
    public string Url { get; init; } = "";
    public DateTime? CreatedAt { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Category { get; init; }
    public bool Starred { get; init; }
    public int? ColorLabel { get; init; }

    /// <summary>要一起导入的图片文件（完整路径）。</summary>
    public IReadOnlyList<string> Images { get; init; } = [];

    /// <summary>预览时标记：库里（或这一批前面）已经有同样的正文，导入时跳过。</summary>
    public bool IsDuplicate { get; set; }
}

/// <summary>认文件格式：Kindle 的 My Clippings.txt、微信读书导出的笔记、CSV、随摘的数据库或备份，其余按 Markdown / TXT。</summary>
public static class ImportDetector
{
    public static ImportFormat Detect(string path)
    {
        if (Directory.Exists(path)) return ImportFormat.Text;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".db" or ".zip") return ImportFormat.Suizhai;
        if (ext is ".csv" or ".tsv") return ImportFormat.Csv;
        var head = ReadHead(path);
        if (head.Contains("==========", StringComparison.Ordinal) && Regex.IsMatch(head, @"^- (您在|Your |La tua|Ihre|Votre)", RegexOptions.Multiline))
            return ImportFormat.Kindle;
        if (Regex.IsMatch(head, @"^《.+》", RegexOptions.Multiline) && (head.Contains("◆", StringComparison.Ordinal) || head.Contains(">> ", StringComparison.Ordinal)))
            return ImportFormat.WeRead;
        return ImportFormat.Text;
    }

    static string ReadHead(string path)
    {
        try
        {
            using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[8192];
            return new string(buffer, 0, reader.Read(buffer, 0, buffer.Length));
        }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }

    public static string Describe(ImportFormat format) => format switch
    {
        ImportFormat.Kindle => "Kindle 标注（My Clippings.txt）",
        ImportFormat.WeRead => "微信读书导出的笔记",
        ImportFormat.Csv => "CSV 表格",
        ImportFormat.Suizhai => "另一个随摘的数据或备份",
        _ => "Markdown / TXT 文件",
    };

    /// <summary>读文本文件：先按 UTF-8，读出乱码（替换字符）时改用 GBK（老的记事本文件）。</summary>
    public static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);
        try
        {
            var text = utf8.GetString(bytes);
            return text.TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936).GetString(bytes);
        }
    }
}

/// <summary>Kindle 的 My Clippings.txt：按书名生成来源，保留位置和添加日期；笔记接到同一位置的标注上，书签跳过。</summary>
public static partial class KindleClippings
{
    [GeneratedRegex(@"(\d{4})年(\d{1,2})月(\d{1,2})日.*?(上午|下午)?\s*(\d{1,2}):(\d{2})(?::(\d{2}))?")]
    private static partial Regex ChineseDate();

    [GeneratedRegex(@"(?:位置|Location|location|Pos\.?)\s*#?\s*([\d\-–]+)")]
    private static partial Regex LocationPattern();

    [GeneratedRegex(@"(?:第\s*(\d+)\s*页|page\s+(\d+))", RegexOptions.IgnoreCase)]
    private static partial Regex PagePattern();

    public static List<ImportItem> Parse(string text)
    {
        var entries = TextUtil.NormalizeNewlines(text.TrimStart('﻿')).Split("==========");
        var highlights = new List<(string Book, string Author, string Location, DateTime? Date, string Body, List<string> Notes)>();
        foreach (var raw in entries)
        {
            var lines = raw.Split('\n').Select(l => l.TrimEnd()).SkipWhile(l => l.Trim().Length == 0).ToList();
            if (lines.Count < 2) continue;
            var (book, author) = SplitTitle(lines[0].Trim().TrimStart('﻿'));
            var meta = lines[1];
            if (!meta.TrimStart().StartsWith('-')) continue;
            var content = string.Join("\n", lines.Skip(2)).Trim();
            var isNote = meta.Contains("笔记", StringComparison.Ordinal) || meta.Contains("Note", StringComparison.OrdinalIgnoreCase);
            var isBookmark = meta.Contains("书签", StringComparison.Ordinal) || meta.Contains("Bookmark", StringComparison.OrdinalIgnoreCase);
            if (isBookmark || content.Length == 0) continue;
            var location = Location(meta);
            var date = ParseDate(meta);
            if (isNote)
            {
                // 笔记接到同一本书、位置相同（或在标注范围里）的最近一条标注上
                var target = highlights.FindLastIndex(h => h.Book == book && LocationContains(h.Location, location));
                if (target >= 0)
                {
                    highlights[target].Notes.Add(content);
                    continue;
                }
                highlights.Add((book, author, location, date, content, ["（这是一条笔记）"]));
                continue;
            }
            highlights.Add((book, author, location, date, content, []));
        }
        return highlights.Select(h => new ImportItem
        {
            Body = h.Body,
            Note = string.Join("\n", h.Notes.Concat(h.Location.Length > 0 ? [$"Kindle {h.Location}"] : [])),
            Title = h.Author.Length > 0 ? $"{h.Book}（{h.Author}）" : h.Book,
            App = "Kindle",
            CreatedAt = h.Date,
        }).ToList();
    }

    static (string Book, string Author) SplitTitle(string line)
    {
        // "书名 (作者)"：最后一对括号是作者
        var m = Regex.Match(line, @"^(.*)\s*[（(]([^()（）]*)[)）]\s*$");
        return m.Success && m.Groups[1].Value.Trim().Length > 0 ? (m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim()) : (line, "");
    }

    static string Location(string meta)
    {
        var parts = new List<string>();
        if (PagePattern().Match(meta) is { Success: true } p) parts.Add($"第 {(p.Groups[1].Success ? p.Groups[1].Value : p.Groups[2].Value)} 页");
        if (LocationPattern().Match(meta) is { Success: true } l) parts.Add($"位置 {l.Groups[1].Value.Replace('–', '-')}");
        return string.Join("，", parts);
    }

    static bool LocationContains(string highlight, string note)
    {
        static (int, int)? Range(string s)
        {
            var m = Regex.Match(s, @"位置 (\d+)(?:-(\d+))?");
            if (!m.Success) return null;
            var a = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var b = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : a;
            return (a, Math.Max(a, b));
        }
        if (Range(highlight) is not { } h || Range(note) is not { } n) return highlight == note && highlight.Length > 0;
        return n.Item1 >= h.Item1 && n.Item1 <= h.Item2;
    }

    public static DateTime? ParseDate(string meta)
    {
        if (ChineseDate().Match(meta) is { Success: true } m)
        {
            var hour = int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture);
            if (m.Groups[4].Value == "下午" && hour < 12) hour += 12;
            if (m.Groups[4].Value == "上午" && hour == 12) hour = 0;
            try
            {
                return new DateTime(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture),
                    int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), hour, int.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture),
                    m.Groups[7].Success ? int.Parse(m.Groups[7].Value, CultureInfo.InvariantCulture) : 0, DateTimeKind.Local);
            }
            catch (ArgumentOutOfRangeException) { return null; }
        }
        var added = meta.IndexOf("Added on ", StringComparison.OrdinalIgnoreCase);
        if (added < 0) return null;
        var text = meta[(added + 9)..].Trim();
        // 去掉开头的星期："Thursday, March 4, 2021 9:30:12 PM"
        var comma = text.IndexOf(", ", StringComparison.Ordinal);
        if (comma > 0 && comma < 12 && !char.IsDigit(text[0])) text = text[(comma + 2)..];
        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var d) ? d : null;
    }
}

/// <summary>
/// 微信读书"导出笔记"复制出来的文字：第一行《书名》，"◆ 章节"分章，"&gt;&gt; 划线"是一段摘录，
/// "发表想法"后面是想法、"原文："后面是被评论的原文（想法放进备注）。
/// </summary>
public static class WeReadNotes
{
    public static List<ImportItem> Parse(string text)
    {
        var lines = TextUtil.NormalizeNewlines(text.TrimStart('﻿')).Split('\n').Select(l => l.Trim()).ToList();
        var items = new List<ImportItem>();
        var book = "";
        var author = "";
        var chapter = "";
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Length == 0) continue;
            if (book.Length == 0 && line.StartsWith('《') && line.Contains('》'))
            {
                book = line[1..line.IndexOf('》')];
                // 下一行一般是作者（不能是章节、划线、想法等标记行）
                if (i + 1 < lines.Count && lines[i + 1].Length > 0 && !IsMarker(lines[i + 1]) && !lines[i + 1].Contains("个笔记"))
                    author = lines[++i];
                continue;
            }
            if (line.StartsWith('◆'))
            {
                chapter = line.TrimStart('◆', ' ');
                continue;
            }
            if (line.StartsWith(">>"))
            {
                // 一段划线可能有好几行（下一行不是新的划线、章节或想法就接上）
                var body = new StringBuilder(line[2..].Trim());
                while (i + 1 < lines.Count && lines[i + 1].Length > 0 && !IsMarker(lines[i + 1])) body.Append('\n').Append(lines[++i]);
                items.Add(Item(body.ToString(), "", chapter, book, author));
                continue;
            }
            if (line.EndsWith("发表想法", StringComparison.Ordinal))
            {
                var thought = new StringBuilder();
                var original = new StringBuilder();
                var inOriginal = false;
                while (i + 1 < lines.Count && !IsMarker(lines[i + 1]))
                {
                    var next = lines[++i];
                    if (!inOriginal && (next.StartsWith("原文：", StringComparison.Ordinal) || next.StartsWith("原文:", StringComparison.Ordinal)))
                    {
                        inOriginal = true;
                        var first = next[3..].Trim();
                        if (first.Length > 0) original.Append(first);
                        continue;
                    }
                    if (inOriginal)
                    {
                        if (next.Length == 0) break;
                        original.Append(original.Length > 0 ? "\n" : "").Append(next);
                    }
                    else if (next.Length > 0)
                    {
                        thought.Append(thought.Length > 0 ? "\n" : "").Append(next);
                    }
                }
                var date = DateTime.TryParse(line.Replace("发表想法", "").Trim(), CultureInfo.GetCultureInfo("zh-CN"), DateTimeStyles.AssumeLocal, out var d) ? d : (DateTime?)null;
                if (original.Length > 0) items.Add(Item(original.ToString(), thought.ToString(), chapter, book, author, date));
                else if (thought.Length > 0) items.Add(Item(thought.ToString(), "（这是一条想法）", chapter, book, author, date));
            }
        }
        return items;
    }

    static bool IsMarker(string line) => line.StartsWith(">>") || line.StartsWith('◆') || line.EndsWith("发表想法", StringComparison.Ordinal);

    static ImportItem Item(string body, string note, string chapter, string book, string author, DateTime? date = null) => new()
    {
        Body = body,
        Note = string.Join("\n", new[] { note, chapter.Length > 0 ? $"章节：{chapter}" : "" }.Where(s => s.Length > 0)),
        Title = author.Length > 0 ? $"{book}（{author}）" : book,
        App = "微信读书",
        CreatedAt = date,
    };
}

/// <summary>Markdown / TXT：按段落、按标题拆，或者整个文件一条。来源标题是文件名。</summary>
public static class TextSplitter
{
    public static List<ImportItem> Parse(string text, string title, TextSplit split)
    {
        text = TextUtil.NormalizeNewlines(text.TrimStart('﻿'));
        // Markdown 文件开头的 YAML 属性不算正文
        if (text.StartsWith("---\n", StringComparison.Ordinal) && text.IndexOf("\n---\n", 4, StringComparison.Ordinal) is var end and > 0)
            text = text[(end + 5)..];
        IEnumerable<string> pieces = split switch
        {
            TextSplit.WholeFile => [text],
            TextSplit.Heading => SplitByHeading(text),
            _ => SplitByParagraph(text),
        };
        return pieces.Select(p => p.Trim('\n', ' ')).Where(p => p.Trim().Length > 0)
            .Select(p => new ImportItem { Body = p, Title = title, App = "导入的文件" }).ToList();
    }

    static IEnumerable<string> SplitByParagraph(string text)
    {
        var current = new List<string>();
        var inCode = false;
        foreach (var line in text.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) inCode = !inCode;
            if (!inCode && line.Trim().Length == 0)
            {
                if (current.Count > 0) yield return string.Join("\n", current);
                current.Clear();
                continue;
            }
            current.Add(line);
        }
        if (current.Count > 0) yield return string.Join("\n", current);
    }

    static IEnumerable<string> SplitByHeading(string text)
    {
        var current = new List<string>();
        var inCode = false;
        foreach (var line in text.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal)) inCode = !inCode;
            if (!inCode && line.StartsWith('#') && line.TrimStart('#').StartsWith(' ') && current.Any(l => l.Trim().Length > 0))
            {
                yield return string.Join("\n", current);
                current.Clear();
            }
            current.Add(line);
        }
        if (current.Count > 0) yield return string.Join("\n", current);
    }
}

/// <summary>
/// CSV：第一行是表头时按列名认（正文 / body / content / text、备注 / note、标签 / tags、分类 / category、
/// 来源 / 标题 / source / title、链接 / url / link、时间 / 日期 / date / created），没有认得的表头时第一列当正文。
/// </summary>
public static class CsvImport
{
    public static List<ImportItem> Parse(string text)
    {
        var clean = text.TrimStart('\uFEFF');
        var firstLineEnd = clean.IndexOfAny(['\r', '\n']);
        var firstLine = firstLineEnd >= 0 ? clean[..firstLineEnd] : clean;
        var sep = firstLine.Count(c => c == '\t') > firstLine.Count(c => c == ',') ? '\t' : ',';
        var rows = CsvReader.Parse(clean, sep);
        if (rows.Count == 0) return [];
        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Col(params string[] names) => header.FindIndex(h => names.Contains(h));
        var body = Col("正文", "内容", "摘录", "body", "content", "text", "highlight", "划线");
        var hasHeader = body >= 0;
        if (!hasHeader) body = 0;
        var note = hasHeader ? Col("备注", "笔记", "想法", "note", "notes", "comment") : -1;
        var translation = hasHeader ? Col("译文", "translation") : -1;
        var tags = hasHeader ? Col("标签", "tags", "tag") : -1;
        var category = hasHeader ? Col("分类", "category", "folder") : -1;
        var title = hasHeader ? Col("来源", "标题", "书名", "source", "title", "book") : -1;
        var app = hasHeader ? Col("程序", "应用", "app") : -1;
        var url = hasHeader ? Col("链接", "网址", "url", "link") : -1;
        var date = hasHeader ? Col("时间", "日期", "保存时间", "date", "created", "time") : -1;
        var star = hasHeader ? Col("星标", "star", "starred") : -1;
        var color = hasHeader ? Col("颜色", "color", "color_label") : -1;

        string Cell(List<string> row, int i) => i >= 0 && i < row.Count ? row[i].Trim() : "";
        return rows.Skip(hasHeader ? 1 : 0).Select(row => new ImportItem
        {
            Body = Cell(row, body),
            Translation = Cell(row, translation),
            Note = Cell(row, note),
            Tags = TextUtil.ParseTags(Cell(row, tags)),
            Category = Cell(row, category) is { Length: > 0 } c ? c : null,
            Title = Cell(row, title),
            Url = Cell(row, url),
            App = Cell(row, app) is { Length: > 0 } a ? a : "导入的表格",
            Starred = Cell(row, star) is "★" or "1" or "true" or "TRUE" or "是",
            ColorLabel = ColorLabels.Parse(Cell(row, color)),
            CreatedAt = DateTime.TryParse(Cell(row, date), CultureInfo.GetCultureInfo("zh-CN"), DateTimeStyles.AssumeLocal, out var d) ? d : null,
        }).Where(i => i.Body.Length > 0).ToList();
    }
}

/// <summary>RFC 4180 的 CSV：引号里的逗号、换行、两个引号表示一个引号。</summary>
public static class CsvReader
{
    public static List<List<string>> Parse(string text, char separator = ',')
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else quoted = false;
                }
                else cell.Append(c);
                continue;
            }
            if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == separator) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString());
                cell.Clear();
                if (row.Any(x => x.Length > 0)) rows.Add(row);
                row = [];
            }
            else cell.Append(c);
        }
        row.Add(cell.ToString());
        if (row.Any(x => x.Length > 0)) rows.Add(row);
        return rows;
    }
}
