using System.Text;
using Suizhai.Core.Export;
using Suizhai.Core.Storage;

namespace Suizhai.Core.Tests;

public class SourceAliasTests
{
    static long Add(TestDb t, string body, string title = "", string url = "", string app = "Google Chrome", string process = "chrome") =>
        t.Excerpts.Add(new ExcerptDraft
        {
            Body = body,
            Source = new ExcerptSource { App = app, Process = process, Title = title, Url = url },
        });

    static SourceGroup GroupOf(TestDb t, long id) => t.Excerpts.SourceGroupOf(id)!;

    [Fact]
    public void Rename_overrides_display_title_and_empty_restores_auto()
    {
        using var t = new TestDb();
        var a = Add(t, "一", "无标题 - 记事本", app: "记事本", process: "notepad");
        Add(t, "二", "无标题 - 记事本", app: "记事本", process: "notepad");
        var g = GroupOf(t, a);
        Assert.Equal("无标题", g.DisplayTitle);

        t.Excerpts.RenameSource(g.Key, "  读书会记录  ");
        var renamed = GroupOf(t, a);
        Assert.Equal("读书会记录", renamed.DisplayTitle);
        Assert.Equal("无标题", renamed.AutoTitle);
        Assert.Equal("读书会记录", Assert.Single(t.Excerpts.SourceGroups()).DisplayTitle);

        t.Excerpts.RenameSource(g.Key, "");
        Assert.Equal("无标题", GroupOf(t, a).DisplayTitle);
        Assert.Empty(t.Excerpts.SourceTitleOverrides());
    }

    [Fact]
    public void Merge_moves_excerpts_including_future_ones_and_split_restores()
    {
        using var t = new TestDb();
        // 同一篇文章：一条读到了链接，一条没读到
        var withUrl = Add(t, "第一段", "好文章 - Google Chrome", "https://b.com/x");
        var noUrl = Add(t, "第二段", "好文章 - Google Chrome");
        var target = GroupOf(t, withUrl);
        var stray = GroupOf(t, noUrl);
        Assert.NotEqual(target.Key, stray.Key);

        t.Excerpts.MergeSource(stray.Key, target.Key);
        Assert.Equal(target.Key, GroupOf(t, noUrl).Key);
        var merged = Assert.Single(t.Excerpts.SourceGroups(minCount: 1));
        Assert.Equal((2, 1), (merged.Count, merged.MergedCount));
        Assert.Equal([noUrl, withUrl], t.Excerpts.Query(new ExcerptFilter { Source = target.Key }).Select(e => e.Id));

        // 以后从同一个（没有链接的）窗口再存的，也归到合并后的来源
        var later = Add(t, "第三段", "好文章 - Google Chrome");
        Assert.Equal(target.Key, GroupOf(t, later).Key);
        Assert.Equal(3, GroupOf(t, later).Count);

        Assert.Equal(1, t.Excerpts.SplitSource(target.Key));
        Assert.Equal(stray.Key, GroupOf(t, noUrl).Key);
        Assert.Equal(2, t.Excerpts.SourceGroups(minCount: 1).Count);
    }

    [Fact]
    public void Merge_chains_stay_one_level()
    {
        using var t = new TestDb();
        var a = Add(t, "甲", "A");
        var b = Add(t, "乙", "B");
        var c = Add(t, "丙", "C");
        var (ka, kb, kc) = (GroupOf(t, a).Key, GroupOf(t, b).Key, GroupOf(t, c).Key);

        t.Excerpts.MergeSource(ka, kb);      // A → B
        t.Excerpts.MergeSource(kb, kc);      // B → C，A 跟着到 C
        Assert.Equal(kc, GroupOf(t, a).Key);
        Assert.Equal(kc, GroupOf(t, b).Key);
        Assert.Equal(2, GroupOf(t, c).MergedCount);

        // 合并到一个已经被合并的来源时，落到它最终所在的来源
        var d = Add(t, "丁", "D");
        t.Excerpts.MergeSource(GroupOf(t, d).Key, ka);
        Assert.Equal(kc, GroupOf(t, d).Key);

        Assert.Throws<InvalidOperationException>(() => t.Excerpts.MergeSource(kc, ka));   // ka 已在 kc 里，等于合并到自己
        Assert.Throws<InvalidOperationException>(() => t.Excerpts.RenameSource("", "x"));
    }

    [Fact]
    public void Notes_sync_follows_rename_and_merge()
    {
        using var t = new TestDb();
        var folder = Path.Combine(t.Dir, "notes");
        var a = Add(t, "第一段", "好文章 - Google Chrome", "https://b.com/x");
        var b = Add(t, "第二段", "好文章 - Google Chrome");
        void Sync() => NotesSync.Run(folder, t.Excerpts.AllWithSourceKeys(), t.Excerpts.SourceTitleOverrides());
        string[] Files() => Directory.GetFiles(folder, "*.md").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;

        Sync();
        Assert.Equal(["好文章 (2).md", "好文章.md"], Files());

        // 合并后只剩一个文件，内容包含两段
        t.Excerpts.MergeSource(GroupOf(t, b).Key, GroupOf(t, a).Key);
        Sync();
        var only = Assert.Single(Files());
        var text = File.ReadAllText(Path.Combine(folder, only), Encoding.UTF8);
        Assert.Contains("> 第一段", text);
        Assert.Contains("> 第二段", text);

        // 重命名后文件名跟着变
        t.Excerpts.RenameSource(GroupOf(t, a).Key, "如何读书");
        Sync();
        Assert.Equal(["如何读书.md"], Files());
        Assert.Contains("title: \"如何读书\"", File.ReadAllText(Path.Combine(folder, "如何读书.md"), Encoding.UTF8));
    }

    [Fact]
    public void Upgrades_v2_database()
    {
        using var t = new TestDb(schemaVersion: 2);
        var a = Add(t, "一", "A");
        t.Db.Initialize();
        using (var conn = t.Db.Open()) Assert.Equal(Migrations.LatestVersion, Migrations.CurrentVersion(conn));
        t.Excerpts.RenameSource(GroupOf(t, a).Key, "新名字");
        Assert.Equal("新名字", GroupOf(t, a).DisplayTitle);
    }
}
