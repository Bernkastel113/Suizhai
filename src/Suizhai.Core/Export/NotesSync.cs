using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Suizhai.Core.Export;

/// <summary>一次同步的结果。</summary>
public sealed record NotesSyncResult(int Written, int Unchanged, int Deleted, IReadOnlyList<string> SkippedModified)
{
    public int Total => Written + Unchanged + SkippedModified.Count;
}

/// <summary>
/// 同步到笔记文件夹（Obsidian、Logseq 或任意文件夹）：每个来源一个 Markdown 文件，
/// 没有来源的手动备忘合在一个文件里。
/// <para>
/// 只动自己写的文件：文件夹里的 <c>.suizhai-sync.json</c> 记录每个来源对应的文件名和上次写入内容的哈希。
/// 文件被用户改过（哈希对不上）就不再覆盖也不删除；来源下的摘录都删掉后，没改过的文件一起删除。
/// 同名的其他文件不会被覆盖，新文件名会加序号。
/// </para>
/// </summary>
public static class NotesSync
{
    public const string ManifestName = ".suizhai-sync.json";

    /// <summary>没有来源的手动备忘合成的那个文件的分组键。</summary>
    public const string MemoKey = "memo";
    public const string MemoTitle = "手动备忘";

    /// <summary>笔记文件夹里放图片的子文件夹。</summary>
    public const string ImageFolder = "附件";

    sealed class Manifest
    {
        public int Version { get; set; } = 1;
        public Dictionary<string, ManifestEntry> Files { get; set; } = [];
    }

    sealed class ManifestEntry
    {
        public string File { get; set; } = "";
        public string Hash { get; set; } = "";
    }

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <param name="folder">笔记文件夹，不存在时创建。</param>
    /// <param name="excerpts">全部未删除的摘录及来源分组键，按保存时间正序。</param>
    /// <param name="customTitles">用户重命名过的来源：分组键 → 名称。</param>
    /// <param name="imagesOf">每条摘录的图片（完整路径）：复制到笔记文件夹的"附件"子文件夹，笔记里用相对路径引用。</param>
    public static NotesSyncResult Run(string folder, IReadOnlyList<(string SourceKey, Excerpt Excerpt)> excerpts,
        IReadOnlyDictionary<string, string>? customTitles = null, Func<long, IReadOnlyList<string>>? imagesOf = null)
    {
        folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(folder);
        var manifestPath = Path.Combine(folder, ManifestName);
        var manifest = LoadManifest(manifestPath, folder);

        var groups = excerpts
            .GroupBy(x => x.SourceKey.Length == 0 ? MemoKey : "s:" + x.SourceKey, x => x.Excerpt)
            .ToDictionary(g => g.Key, g => g.ToList());

        int written = 0, unchanged = 0, deleted = 0;
        var skipped = new List<string>();
        var usedNames = new HashSet<string>(manifest.Files.Values.Select(f => f.File), StringComparer.OrdinalIgnoreCase);

        // 先删除已无摘录的旧来源文件，释放其文件名，避免重命名或新建来源被迫多出 "(2)"
        foreach (var key in manifest.Files.Keys.Where(k => !groups.ContainsKey(k)).ToList())
        {
            var entry = manifest.Files[key];
            var path = Path.Combine(folder, entry.File);
            try
            {
                if (File.Exists(path))
                {
                    if (string.Equals(Hash(File.ReadAllText(path, Encoding.UTF8)), entry.Hash, StringComparison.Ordinal))
                    {
                        File.Delete(path);
                        deleted++;
                    }
                }
                usedNames.Remove(entry.File);
                manifest.Files.Remove(key);
            }
            catch (IOException)
            {
                // 被外部占用时留待下次重试，不破坏清单一致性
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        string TitleFor(string key, List<Excerpt> items) => key == MemoKey ? MemoTitle
            : customTitles?.TryGetValue(key[2..], out var custom) == true && custom.Length > 0 ? custom
            : TitleOf(items);

        // 第一阶段：先确定每个来源本轮最终落盘的文件名与是否被用户改过，再构建 noteOf 映射
        // 这样重命名或同名冲突产生 "(2)" 时，其他笔记里的 [[笔记名#^s编号]] 都会准确指向最终文件名
        var orderedGroups = groups.OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        var plan = new Dictionary<string, (string Title, string TargetFile, bool Modified, bool Renamed, string? OldFile)>(StringComparer.Ordinal);
        foreach (var (key, items) in orderedGroups)
        {
            var title = TitleFor(key, items);
            if (manifest.Files.TryGetValue(key, out var entry))
            {
                var path = Path.Combine(folder, entry.File);
                if (File.Exists(path))
                {
                    if (!string.Equals(Hash(File.ReadAllText(path, Encoding.UTF8)), entry.Hash, StringComparison.Ordinal))
                    {
                        plan[key] = (title, entry.File, Modified: true, Renamed: false, OldFile: null);
                        continue;
                    }
                    if (!NameMatches(entry.File, title))
                    {
                        usedNames.Remove(entry.File);
                        var renamed = UniqueFileName(folder, title, usedNames);
                        usedNames.Add(renamed);
                        plan[key] = (title, renamed, Modified: false, Renamed: true, OldFile: entry.File);
                        continue;
                    }
                }
                plan[key] = (title, entry.File, Modified: false, Renamed: false, OldFile: null);
            }
            else
            {
                var name = UniqueFileName(folder, title, usedNames);
                usedNames.Add(name);
                plan[key] = (title, name, Modified: false, Renamed: false, OldFile: null);
            }
        }

        // 摘录之间的引用 [[#编号]]：换成 Obsidian 的块引用 [[笔记名#^s编号|文字]]，被引用的那条后面加上 ^s编号
        var noteOf = new Dictionary<long, string>();
        foreach (var (key, items) in orderedGroups)
        {
            var noteName = Path.GetFileNameWithoutExtension(plan[key].TargetFile);
            foreach (var e in items) noteOf[e.Id] = noteName;
        }
        var referenced = excerpts.SelectMany(x => Markup.ExcerptRefs.Find(x.Excerpt.Body + "\n" + x.Excerpt.Note)).Where(noteOf.ContainsKey).ToHashSet();
        string? RefLink(long id, string label) => noteOf.TryGetValue(id, out var note) ? $"[[{note}#^s{id}{(label.Length > 0 ? "|" + label : "")}]]" : null;

        // 图片：按哈希命名，已经复制过的不再复制
        Func<long, IReadOnlyList<string>>? images = null;
        if (imagesOf is not null)
        {
            var imageFolder = Path.Combine(folder, ImageFolder);
            images = id =>
            {
                var list = new List<string>();
                foreach (var source in imagesOf(id))
                {
                    if (!File.Exists(source)) continue;
                    var name = Path.GetFileName(source);
                    if (!Storage.AttachmentStore.IsValidFileName(name)) continue;
                    var target = Storage.AttachmentStore.SafeCombine(imageFolder, name);
                    if (!File.Exists(target))
                    {
                        Directory.CreateDirectory(imageFolder);
                        var temp = $"{target}.{Guid.NewGuid():N}.suizhai-tmp";
                        try
                        {
                            File.Copy(source, temp, overwrite: true);
                            File.Move(temp, target, overwrite: true);
                        }
                        catch
                        {
                            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
                            throw;
                        }
                    }
                    list.Add($"{ImageFolder}/{name}");
                }
                return list;
            };
        }

        Exception? firstFailure = null;
        try
        {
            // 第二阶段：按最终文件名写入；任一文件失败时尽量保留已成功项的清单，避免下次误判大量文件被用户改过
            foreach (var (key, items) in orderedGroups)
            {
                var p = plan[key];
                if (p.Modified)
                {
                    skipped.Add(p.TargetFile);
                    continue;
                }
                try
                {
                    var content = FormatNote(p.Title, items, isMemo: key == MemoKey, images, referenced, RefLink);
                    var hash = Hash(content);
                    if (manifest.Files.TryGetValue(key, out var entry))
                    {
                        var targetPath = Path.Combine(folder, p.TargetFile);
                        if (p.Renamed && p.OldFile is not null)
                        {
                            WriteAtomic(targetPath, content);
                            var oldPath = Path.Combine(folder, p.OldFile);
                            try { if (File.Exists(oldPath)) File.Delete(oldPath); }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                            entry.File = p.TargetFile;
                            entry.Hash = hash;
                            written++;
                            continue;
                        }
                        if (File.Exists(targetPath) && entry.Hash == hash)
                        {
                            unchanged++;
                            continue;
                        }
                        WriteAtomic(targetPath, content);
                        entry.Hash = hash;
                        written++;
                        continue;
                    }

                    WriteAtomic(Path.Combine(folder, p.TargetFile), content);
                    manifest.Files[key] = new ManifestEntry { File = p.TargetFile, Hash = hash };
                    written++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    firstFailure ??= ex;
                }
            }
        }
        finally
        {
            SaveManifest(manifestPath, manifest);
        }
        if (firstFailure is not null) throw firstFailure;
        return new NotesSyncResult(written, unchanged, deleted, skipped);
    }

    /// <summary>标题取这个来源里最近一条有标题的摘录，和侧栏"来源"一致。</summary>
    static string TitleOf(List<Excerpt> items)
    {
        var titled = items.LastOrDefault(e => e.SourceTitle.Length > 0) ?? items[^1];
        var url = items.Select(e => e.SourceUrl.Trim()).LastOrDefault(u => u.Length > 0) ?? "";
        var title = SourceNames.Display(titled.SourceTitle, titled.SourceApp, url);
        return title.Length > 0 ? title : "未命名来源";
    }

    /// <summary>
    /// 笔记内容：开头是 YAML 属性（标题、链接、标签、条数、日期），然后按保存顺序列出每段摘录和备注。
    /// 内容只取决于摘录本身，摘录没变时文件内容不变，不会被反复改写。
    /// </summary>
    public static string FormatNote(string title, IReadOnlyList<Excerpt> items, bool isMemo = false,
        Func<long, IReadOnlyList<string>>? images = null, ISet<long>? anchors = null, Func<long, string, string?>? refLink = null)
    {
        string Refs(string text) => refLink is null ? text : Markup.ExcerptRefs.Replace(text, refLink);
        var sb = new StringBuilder();
        var url = items.Select(e => e.SourceUrl.Trim()).LastOrDefault(u => u.Length > 0);
        var app = items.Select(e => e.SourceApp).LastOrDefault(a => a.Length > 0 && a != "手动输入");
        var tags = items.SelectMany(e => e.Tags).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var updated = items.Max(e => e.UpdatedAt > e.CreatedAt ? e.UpdatedAt : e.CreatedAt);

        sb.Append("---\n");
        sb.Append("title: ").Append(Yaml(title)).Append('\n');
        if (!isMemo && url is not null) sb.Append("source: ").Append(Yaml(url)).Append('\n');
        if (!isMemo && app is not null) sb.Append("app: ").Append(Yaml(app)).Append('\n');
        if (tags.Count > 0) sb.Append("tags: [").Append(string.Join(", ", tags.Select(Yaml))).Append("]\n");
        sb.Append("excerpts: ").Append(items.Count).Append('\n');
        sb.Append("created: ").Append(LocalDate(items.Min(e => e.CreatedAt))).Append('\n');
        sb.Append("updated: ").Append(LocalTime(updated)).Append('\n');
        sb.Append("generator: ").Append(Yaml("随摘自动生成。直接修改这个文件后，随摘就不再更新它")).Append('\n');
        sb.Append("---\n\n");
        sb.Append("# ").Append(OneLine(title)).Append('\n');
        if (!isMemo && url is not null) sb.Append('\n').Append('<').Append(url).Append(">\n");

        foreach (var e in items)
        {
            sb.Append('\n');
            foreach (var line in Refs(TextUtil.NormalizeNewlines(e.Body)).Trim('\n').Split('\n'))
                sb.Append('>').Append(line.Length > 0 ? " " : "").Append(line).Append('\n');
            if (e.Translation.Length > 0)
            {
                sb.Append("\n**译文：**\n\n");
                foreach (var line in TextUtil.NormalizeNewlines(e.Translation).Split('\n'))
                    sb.Append('>').Append(line.Length > 0 ? " " : "").Append(line).Append('\n');
            }
            if (images?.Invoke(e.Id) is { Count: > 0 } pictures)
            {
                sb.Append('\n');
                foreach (var picture in pictures) sb.Append("![[").Append(picture).Append("]]\n");
            }
            if (!string.IsNullOrWhiteSpace(e.Note))
            {
                var note = Refs(TextUtil.NormalizeNewlines(e.Note)).Trim().Split('\n');
                sb.Append('\n').Append("**备注：**").Append(note[0]).Append('\n');
                foreach (var line in note.Skip(1)) sb.Append(line).Append('\n');
            }
            var meta = new List<string> { LocalTime(e.CreatedAt) };
            if (e.IsStarred) meta.Add("★ 星标");
            if (e.Tags.Count > 0) meta.Add(string.Join("、", e.Tags));
            if (isMemo && e.SourceUrl.Trim().Length > 0) meta.Add($"<{e.SourceUrl.Trim()}>");
            sb.Append('\n').Append('*').Append(string.Join(" · ", meta)).Append('*');
            // 被别的摘录引用的：加上块标识，Obsidian 里的 [[笔记#^s编号]] 就能跳到这里
            if (anchors?.Contains(e.Id) == true) sb.Append(" ^s").Append(e.Id);
            sb.Append('\n');
        }
        return sb.ToString();
    }

    static string BaseName(string title) =>
        MarkdownExporter.SafeFileName(title.Replace('#', '＃').Replace('[', '［').Replace(']', '］').Replace('|', '｜').Replace('^', '＾'));

    /// <summary>文件名是否就是按这个标题起的（可能带着重名时加的序号）。</summary>
    static bool NameMatches(string file, string title)
    {
        var baseName = BaseName(title);
        if (string.Equals(file, baseName + ".md", StringComparison.OrdinalIgnoreCase)) return true;
        return file.StartsWith(baseName + " (", StringComparison.OrdinalIgnoreCase) && file.EndsWith(").md", StringComparison.OrdinalIgnoreCase)
               && int.TryParse(file[(baseName.Length + 2)..^4], out _);
    }

    /// <summary>文件名用标题；和文件夹里已有的文件（包括用户自己的）重名时加序号。</summary>
    static string UniqueFileName(string folder, string title, HashSet<string> used)
    {
        var baseName = BaseName(title);
        for (var i = 1; ; i++)
        {
            var name = i == 1 ? $"{baseName}.md" : $"{baseName} ({i}).md";
            if (!used.Contains(name) && !File.Exists(Path.Combine(folder, name))) return name;
        }
    }

    static bool IsSafeNoteFileName(string folder, string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return false;
        if (file is "." or "..") return false;
        if (file.IndexOfAny(['/', '\\', ':', '\0']) >= 0) return false;
        if (!string.Equals(Path.GetFileName(file), file, StringComparison.Ordinal)) return false;
        if (!file.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) return false;
        var root = Path.GetFullPath(folder);
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, file));
        return full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
    }

    static Manifest LoadManifest(string path, string folder)
    {
        try
        {
            if (File.Exists(path))
            {
                var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path, Encoding.UTF8)) ?? new Manifest();
                manifest.Files ??= [];
                foreach (var key in manifest.Files.Keys.ToList())
                {
                    var entry = manifest.Files[key];
                    if (entry is null || !IsSafeNoteFileName(folder, entry.File))
                        manifest.Files.Remove(key);
                    else
                        entry.Hash ??= "";
                }
                return manifest;
            }
        }
        catch (JsonException) { }
        return new Manifest();
    }

    static void SaveManifest(string path, Manifest manifest) =>
        WriteAtomic(path, JsonSerializer.Serialize(manifest, JsonOptions));

    /// <summary>先写临时文件再替换，笔记软件不会读到写了一半的文件。</summary>
    static void WriteAtomic(string path, string content)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.suizhai-tmp";
        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
            throw;
        }
    }

    static string Hash(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(TextUtil.NormalizeNewlines(content))));

    static string Yaml(string s) => "\"" + OneLine(s).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    static string OneLine(string s) => string.Join(" ", s.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();

    static string LocalTime(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    static string LocalDate(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
