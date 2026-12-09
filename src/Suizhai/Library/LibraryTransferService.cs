using Suizhai.Core;
using Suizhai.Core.Export;

namespace Suizhai.Library;

/// <summary>摘录库导入导出、附件打包与 2.1 旧格式兼容扫描服务（剥离自 LibraryViewModel）。</summary>
internal sealed class LibraryTransferService(AppServices services, ILibraryUi ui)
{
    int _exporting;

    public static readonly (ExportFormat Format, string Label)[] ExportFormats =
    [
        (ExportFormat.Markdown, "Markdown"),
        (ExportFormat.Html, "网页（HTML 读书笔记，可打印成 PDF）"),
        (ExportFormat.Csv, "表格（CSV）"),
        (ExportFormat.Anki, "Anki 卡片（CSV）"),
    ];

    public ExportSet BuildExportSet(IReadOnlyList<Excerpt> items)
    {
        var ids = items.Select(e => e.Id).ToHashSet();
        var images = services.Attachments.All().Where(a => ids.Contains(a.ExcerptId)).GroupBy(a => a.ExcerptId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(services.Attachments.PathOf).ToList());
        return new ExportSet(items, images);
    }

    /// <summary>按格式导出：选文件夹，后台写文件（Markdown 的图片复制到旁边的"随摘-附件"文件夹），不卡住界面。</summary>
    public async Task ExportAsAsync(string scopeName, ExcerptFilter filter, ExportFormat format, bool sourceNote = false, Action<string>? onProgress = null)
    {
        if (Interlocked.Exchange(ref _exporting, 1) == 1)
        {
            ui.Inform("导出", "正在导出中，请稍候。", DialogIcon.Information);
            return;
        }
        try
        {
            var items = await Task.Run(() => services.Excerpts.QueryFull(filter));
            if (items.Count == 0)
            {
                ui.Inform("导出", "没有可导出的摘录。", DialogIcon.Information);
                return;
            }
            if (ui.PickFolder("选择导出位置") is not { } folder) return;
            onProgress?.Invoke($"正在导出 {items.Count} 条摘录…");
            var path = await Task.Run(() =>
            {
                var now = DateTime.UtcNow;
                var set = BuildExportSet(items);
                return format switch
                {
                    ExportFormat.Html => Exporters.Write(folder, scopeName, "html", Exporters.Html(scopeName, set, now), now),
                    ExportFormat.Csv => Exporters.Write(folder, scopeName, "csv", Exporters.Csv(items), now, bom: true),
                    ExportFormat.Anki => Exporters.Write(folder, scopeName + "-Anki", "csv", Exporters.Anki(items), now),
                    _ => ExportMarkdown(folder, scopeName, set, now, sourceNote),
                };
            });
            services.Log.Event("export", $"{format} count={items.Count}");
            var what = format switch
            {
                ExportFormat.Html => "网页",
                ExportFormat.Csv => "表格",
                ExportFormat.Anki => "Anki 卡片（在 Anki 里选“文件 → 导入”）",
                _ => sourceNote ? "读书笔记" : "Markdown",
            };
            if (ui.AskYesNo("导出完成", $"已把 {items.Count} 条摘录导出为{what}：\n\n{path}\n\n要打开所在文件夹吗？", DialogIcon.Information))
                ui.RevealInExplorer(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ui.Inform("导出", $"导出失败：{ex.Message}", DialogIcon.Error);
        }
        catch (Exception ex)
        {
            services.Log.Event("export-error", ex.GetType().Name);
            ui.Inform("导出", "导出时遇到意外错误，请查看诊断日志。", DialogIcon.Error);
        }
        finally
        {
            Interlocked.Exchange(ref _exporting, 0);
        }
    }

    static string ExportMarkdown(string folder, string scopeName, ExportSet set, DateTime now, bool sourceNote)
    {
        const string imageFolder = "随摘-附件";
        IReadOnlyList<string> Images(long id)
        {
            var list = new List<string>();
            foreach (var source in set.ImagesOf(id).Where(File.Exists))
            {
                var name = Path.GetFileName(source);
                var target = Path.Combine(folder, imageFolder, name);
                if (!File.Exists(target))
                {
                    Directory.CreateDirectory(Path.Combine(folder, imageFolder));
                    File.Copy(source, target);
                }
                list.Add($"{imageFolder}/{name}");
            }
            return list;
        }
        var content = sourceNote
            ? MarkdownExporter.FormatSourceNote(scopeName, set.Items, now, Images)
            : MarkdownExporter.FormatMany(scopeName, set.Items, now, Images);
        return MarkdownExporter.WriteContent(folder, scopeName, content, now);
    }

    /// <summary>全部数据导出为 JSON：包括回收站里的摘录、回顾计划、关联、智能视图与素材清单（后台执行，不卡住界面）。</summary>
    public async Task ExportJsonAsync(Action<string>? onProgress = null)
    {
        if (Interlocked.Exchange(ref _exporting, 1) == 1)
        {
            ui.Inform("导出", "正在导出中，请稍候。", DialogIcon.Information);
            return;
        }
        try
        {
            if (ui.PickFolder("选择导出位置") is not { } folder) return;
            onProgress?.Invoke("正在导出全部数据…");
            var (count, imageCount, path) = await Task.Run(() =>
            {
                var now = DateTime.UtcNow;
                var items = services.Excerpts.QueryFull(new ExcerptFilter()).Concat(services.Excerpts.QueryFull(new ExcerptFilter { Trash = true }))
                    .OrderBy(e => e.CreatedAt).ToList();
                var set = BuildExportSet(items);
                var reviews = services.Reviews.Get(items.Select(e => e.Id).ToList()).ToDictionary(r => r.ExcerptId);
                var json = Exporters.Json(services.Categories.List(), set, services.Links.All(), reviews,
                    services.SavedViews.List(), now, services.MaterialLists);
                var written = Exporters.Write(folder, "全部数据", "json", json, now);
                var imageFolder = Path.Combine(folder, Path.GetFileNameWithoutExtension(written) + "-图片");
                var images = set.Images.Values.SelectMany(x => x).Where(File.Exists).Distinct().ToList();
                foreach (var image in images)
                {
                    Directory.CreateDirectory(imageFolder);
                    File.Copy(image, Path.Combine(imageFolder, Path.GetFileName(image)), overwrite: true);
                }
                return (items.Count, images.Count, written);
            });
            services.Log.Event("export", $"json count={count}");
            if (ui.AskYesNo("导出完成", $"已把全部 {count} 条摘录（包括回收站里的）导出为 JSON" +
                                     (imageCount > 0 ? $"，{imageCount} 张图片在旁边的“-图片”文件夹里" : "") + $"：\n\n{path}\n\n要打开所在文件夹吗？",
                    DialogIcon.Information))
                ui.RevealInExplorer(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ui.Inform("导出", $"导出失败：{ex.Message}", DialogIcon.Error);
        }
        catch (Exception ex)
        {
            services.Log.Event("export-error", ex.GetType().Name);
            ui.Inform("导出", "导出时遇到意外错误，请查看诊断日志。", DialogIcon.Error);
        }
        finally
        {
            Interlocked.Exchange(ref _exporting, 0);
        }
    }

    /// <summary>扫描 2.0 升级后受 2.1 新格式规则影响的旧摘录。</summary>
    public (List<(long Id, string Body, string Escaped)> Changes, int Unfixable) ScanMarkupRuleChanges()
    {
        List<(long, string, string)> changes = [];
        var unfixable = 0;
        foreach (var (id, body) in services.Excerpts.AllBodies())
        {
            if (!Core.Markup.LiteMarkdown.ChangedByNewRules(body)) continue;
            if (Core.Markup.LiteMarkdown.EscapeForNewRules(body) is { } escaped) changes.Add((id, body, escaped));
            else unfixable++;
        }
        return (changes, unfixable);
    }
}
