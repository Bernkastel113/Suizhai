using System.Globalization;
using System.Text;

namespace Suizhai.Core.Export;

public static class MarkdownExporter
{
    public static string FormatOne(Excerpt e, int headingLevel = 2, Func<long, IReadOnlyList<string>>? images = null)
    {
        var sb = new StringBuilder();
        var title = !string.IsNullOrWhiteSpace(e.SourceTitle) ? e.SourceTitle.Trim() : TextUtil.Preview(e.Body, 40);
        sb.Append('#', headingLevel).Append(' ').Append(LocalTime(e.CreatedAt)).Append(" · ").AppendLine(OneLine(title));
        sb.AppendLine();
        sb.Append("- 分类：").AppendLine(e.CategoryName);
        if (e.IsStarred) sb.AppendLine("- 星标：★");
        if (e.Tags.Count > 0) sb.Append("- 标签：").AppendLine(string.Join("、", e.Tags));
        var source = string.Join(" — ", new[] { e.SourceApp, e.SourceTitle }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(OneLine));
        if (source.Length > 0) sb.Append("- 来源：").AppendLine(source);
        if (!string.IsNullOrWhiteSpace(e.SourceUrl)) sb.Append("- 链接：<").Append(e.SourceUrl.Trim()).AppendLine(">");
        sb.Append("- 保存时间：").AppendLine(LocalTime(e.CreatedAt));
        sb.AppendLine();
        foreach (var line in TextUtil.NormalizeNewlines(e.Body).TrimEnd('\n').Split('\n'))
            sb.Append('>').Append(line.Length > 0 ? " " : "").AppendLine(line);
        AppendImages(sb, images?.Invoke(e.Id));
        AppendTranslation(sb, e.Translation);
        if (!string.IsNullOrWhiteSpace(e.Note))
        {
            sb.AppendLine();
            sb.AppendLine("**备注：**");
            sb.AppendLine();
            sb.AppendLine(TextUtil.NormalizeNewlines(e.Note).Trim().Replace("\n", Environment.NewLine));
        }
        return sb.ToString();
    }

    public static string FormatMaterialList(string name, IReadOnlyList<Excerpt> items, Func<long, IReadOnlyList<string>>? images = null)
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(OneLine(name));
        foreach (var excerpt in items)
        {
            sb.AppendLine();
            sb.Append(FormatOne(excerpt, images: images));
        }
        return sb.ToString();
    }

    public static string FormatMany(string scopeName, IReadOnlyList<Excerpt> items, DateTime exportedAt, Func<long, IReadOnlyList<string>>? images = null)
    {
        var sb = new StringBuilder();
        sb.Append("# 随摘导出：").AppendLine(scopeName);
        sb.AppendLine();
        sb.Append("导出时间：").Append(LocalTime(exportedAt)).Append("，共 ").Append(items.Count).AppendLine(" 条。");
        foreach (var e in items)
        {
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine();
            sb.Append(FormatOne(e, images: images));
        }
        return sb.ToString();
    }

    /// <summary>
    /// 一个来源的读书笔记：开头写标题、链接和摘录时间范围，下面按保存顺序列出每段摘录和备注。
    /// </summary>
    public static string FormatSourceNote(string title, IReadOnlyList<Excerpt> items, DateTime exportedAt, Func<long, IReadOnlyList<string>>? images = null)
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(OneLine(title));
        sb.AppendLine();
        var latest = items.Count > 0 ? items[^1] : null;
        if (latest is not null && !string.IsNullOrWhiteSpace(latest.SourceApp)) sb.Append("- 来源：").AppendLine(OneLine(latest.SourceApp));
        var url = items.Select(e => e.SourceUrl.Trim()).LastOrDefault(u => u.Length > 0);
        if (url is not null) sb.Append("- 链接：<").Append(url).AppendLine(">");
        if (items.Count > 0)
        {
            var (first, last) = (LocalDate(items.Min(e => e.CreatedAt)), LocalDate(items.Max(e => e.CreatedAt)));
            sb.Append("- 摘录：").Append(items.Count).Append(" 段，").AppendLine(first == last ? first : $"{first} 至 {last}");
        }
        var tags = items.SelectMany(e => e.Tags).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (tags.Count > 0) sb.Append("- 标签：").AppendLine(string.Join("、", tags));
        sb.Append("- 导出时间：").AppendLine(LocalTime(exportedAt));

        foreach (var e in items)
        {
            sb.AppendLine();
            foreach (var line in TextUtil.NormalizeNewlines(e.Body).Trim('\n').Split('\n'))
                sb.Append('>').Append(line.Length > 0 ? " " : "").AppendLine(line);
            AppendImages(sb, images?.Invoke(e.Id));
            AppendTranslation(sb, e.Translation);
            if (!string.IsNullOrWhiteSpace(e.Note))
            {
                sb.AppendLine();
                var note = TextUtil.NormalizeNewlines(e.Note).Trim().Split('\n');
                sb.Append("**备注：**").AppendLine(note[0]);
                foreach (var line in note.Skip(1)) sb.AppendLine(line);
            }
        }
        return sb.ToString();
    }

    internal static void AppendTranslation(StringBuilder sb, string translation)
    {
        if (translation.Length == 0) return;
        sb.AppendLine().AppendLine("**译文：**").AppendLine();
        foreach (var line in TextUtil.NormalizeNewlines(translation).Split('\n'))
            sb.Append('>').Append(line.Length > 0 ? " " : "").AppendLine(line);
    }

    /// <summary>图片：一行一张，路径是相对 Markdown 文件的（导出时复制到旁边的"附件"文件夹）。</summary>
    static void AppendImages(StringBuilder sb, IReadOnlyList<string>? images)
    {
        if (images is not { Count: > 0 }) return;
        sb.AppendLine();
        foreach (var image in images) sb.Append("![图片](").Append(image.Replace('\\', '/').Replace(" ", "%20")).AppendLine(")");
    }

    /// <summary>写到目录下，文件名已存在时追加序号，不覆盖。返回实际路径。</summary>
    public static string WriteFile(string directory, string scopeName, IReadOnlyList<Excerpt> items, DateTime exportedAt) =>
        WriteContent(directory, scopeName, FormatMany(scopeName, items, exportedAt), exportedAt);

    /// <summary>把已经排好的内容写到"随摘-名称-时间.md"，文件名已存在时追加序号，不覆盖。返回实际路径。</summary>
    public static string WriteContent(string directory, string name, string content, DateTime exportedAt)
    {
        Directory.CreateDirectory(directory);
        var baseName = $"随摘-{SafeFileName(name)}-{exportedAt.ToLocalTime():yyyyMMdd-HHmmss}";
        for (var i = 1; ; i++)
        {
            var path = Path.Combine(directory, i == 1 ? $"{baseName}.md" : $"{baseName} ({i}).md");
            try
            {
                // CreateNew：文件已存在时抛异常，不会覆盖
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.Write(content);
                return path;
            }
            catch (IOException) when (File.Exists(path) && i < 1000)
            {
            }
        }
    }

    static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length > 60)
        {
            var cut = 60;
            if (char.IsHighSurrogate(cleaned[cut - 1])) cut--;
            cleaned = cleaned[..cut].Trim().TrimEnd('.');
        }
        if (cleaned.Length == 0) return "未命名";
        // 避免 Windows 保留设备名（如 CON、NUL、COM1）触发文件 IO 异常或写入系统设备
        var stem = cleaned.Split('.')[0];
        if (ReservedDeviceNames.Contains(stem)) cleaned = "_" + cleaned;
        return cleaned;
    }

    static string LocalTime(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    static string LocalDate(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    static string OneLine(string s) => string.Join(" ", s.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
}
