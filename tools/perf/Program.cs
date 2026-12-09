using System.Diagnostics;
using System.Globalization;
using Suizhai.Core;
using Suizhai.Core.Review;
using Suizhai.Core.Search;
using Suizhai.Core.Storage;

// 性能回归工具（方案第四节的"性能底线"）：
//   seed <数据文件夹> [条数]   在一个空的数据文件夹里生成测试数据（默认 10000 条），结构和真实使用相近
//   bench <数据文件夹>          量摘录库打开、搜索、概览要用到的各项查询，每项跑几次取中位数
if (args.Length < 2 || args[0] is not ("seed" or "bench"))
{
    Console.WriteLine("用法：seed <数据文件夹> [条数] | bench <数据文件夹>");
    return 1;
}
var dir = Path.GetFullPath(args[1]);
var db = new Database(Path.Combine(dir, "suizhai.db"));
db.Initialize();
var excerpts = new ExcerptStore(db);
var categories = new CategoryStore(db);
var reviews = new ReviewStore(db);
var links = new LinkStore(db);
var views = new SavedViewStore(db);
var attachments = new AttachmentStore(db, Path.Combine(dir, "attachments"));

if (args[0] == "seed")
{
    var count = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 10000;
    if (categories.TotalCount() > 0)
    {
        Console.WriteLine("数据文件夹里已经有摘录了，请换一个空文件夹。");
        return 1;
    }
    Seed(count);
    return 0;
}
Bench();
return 0;

void Seed(int count)
{
    var random = new Random(20261107);
    var sw = Stopwatch.StartNew();
    string[] sentences =
    [
        "缓存击穿是指一个热点 key 在过期的瞬间，大量并发请求直接打到数据库。", "写作时先写骨架，再填血肉。", "每天写一点，比偶尔写很多更有用。",
        "地方政府的财政收入很大程度上依赖土地出让。", "注意力是最稀缺的资源，比时间更稀缺。", "好的产品让用户感觉不到它的存在。",
        "The best way to predict the future is to invent it.", "读书不是为了记住，而是为了改变看问题的方式。", "复利需要时间，也需要耐心。",
        "设计接口时先想调用方怎么用，再想怎么实现。", "人们高估一年能做成的事，低估十年能做成的事。", "日志里不要记录用户的正文和密码。",
        "数据库索引要建在过滤条件和排序字段上。", "历史不会重复，但会押韵。", "不要在没有测量之前优化。", "一个函数只做一件事。",
    ];
    string[] tagPool = Enumerable.Range(0, 60).Select(i => i < 12 ? new[] { "读书", "技术", "写作", "面试", "产品", "历史", "经济", "心理", "设计", "数据库", "效率", "待办" }[i] : $"标签{i}").ToArray();
    var catIds = new List<long> { CategoryStore.InboxId };
    foreach (var name in new[] { "技术", "读书", "工作", "生活", "写作", "学习", "收藏", "项目", "灵感", "摘抄" })
    {
        var id = categories.Create(name);
        catIds.Add(id);
        if (name is "技术" or "读书" or "工作")
            for (var k = 0; k < 2; k++) catIds.Add(categories.Create($"{name}子类{k + 1}", id));
    }
    // 400 个来源：网页（按链接）和文档（按程序 + 窗口标题），少数来源特别多（真实使用里常见）
    var sources = Enumerable.Range(0, 400).Select(i => i % 3 == 0
        ? new ExcerptSource { App = "记事本", Process = "notepad", Title = $"文档{i}.txt - 记事本", CaptureMethod = "uia" }
        : new ExcerptSource { App = "Microsoft Edge", Process = "msedge", Title = $"文章标题 {i} - Microsoft Edge", Url = $"https://example{i % 37}.com/post/{i}", CaptureMethod = "clipboard" })
        .ToArray();
    var start = DateTime.UtcNow.AddDays(-730);
    var ids = new List<long>(count);
    for (var i = 0; i < count; i++)
    {
        var length = random.NextDouble() < 0.05 ? random.Next(20, 120) : random.Next(1, 8);
        var body = string.Join(random.Next(4) == 0 ? "\n\n" : "", Enumerable.Range(0, length).Select(_ => sentences[random.Next(sentences.Length)]));
        if (random.Next(10) == 0) body = "这是**重点**：" + body + "\n\n- 第一点\n- ==第二点==";
        var tags = Enumerable.Range(0, random.Next(0, 4)).Select(_ => tagPool[(int)Math.Min(tagPool.Length - 1, Math.Abs(random.NextDouble() * random.NextDouble()) * tagPool.Length)]).ToList();
        var source = sources[(int)(Math.Pow(random.NextDouble(), 2) * sources.Length)];
        var draft = new ExcerptDraft
        {
            Body = body + $"（{i}）",
            Note = random.Next(7) == 0 ? "这一段值得再看，和之前读到的观点可以对照。" : "",
            CategoryId = catIds[random.Next(catIds.Count)],
            Tags = tags,
            Source = random.Next(20) == 0 ? new ExcerptSource { App = "手动输入", CaptureMethod = "manual" } : source,
            CreatedAt = start.AddMinutes(random.NextDouble() * 730 * 24 * 60),
            Starred = random.Next(33) == 0,
            ColorLabel = random.Next(10) == 0 ? random.Next(1, 6) : null,
            Attachments = random.Next(50) == 0 ? [attachments.Save(BitConverter.GetBytes(i).Concat(new byte[200]).ToArray(), "png", 360, 200)] : [],
        };
        ids.Add(excerpts.Add(draft));
        if ((i + 1) % 1000 == 0) Console.WriteLine($"  已生成 {i + 1} 条（{sw.Elapsed.TotalSeconds:F1} 秒）");
    }
    excerpts.MoveToTrashMany(ids.Where((_, k) => k % 50 == 7).ToList());
    reviews.Add(ids.Where((_, k) => k % 20 == 3).ToList(), DateTime.Today.AddDays(-3));
    for (var k = 0; k < 300; k++)
    {
        try { links.Link(ids[random.Next(ids.Count)], ids[random.Next(ids.Count)]); }
        catch (InvalidOperationException) { }
    }
    views.Create("本月读书", "tag:读书 after:本月");
    views.Create("技术星标", "in:技术 is:star");
    views.Create("有备注", "has:note");
    Console.WriteLine($"完成：{count} 条，用时 {sw.Elapsed.TotalSeconds:F1} 秒，数据库 {new FileInfo(db.FilePath).Length / 1024 / 1024.0:F1} MB");
}

void Bench()
{
    var total = categories.TotalCount();
    Console.WriteLine($"数据：{total} 条（回收站 {categories.TrashCount()} 条），数据库 {new FileInfo(db.FilePath).Length / 1024 / 1024.0:F1} MB");
    var today = DateTime.Today;
    var results = new List<(string Name, double Ms)>();

    void Measure(string name, Action action, int runs = 7)
    {
        action();   // 预热（第一次打开连接、编译语句）
        var times = new List<double>();
        for (var i = 0; i < runs; i++)
        {
            var sw = Stopwatch.StartNew();
            action();
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        var median = times[times.Count / 2];
        results.Add((name, median));
        Console.WriteLine($"  {median,8:F1} ms  {name}");
    }

    if (args.Length > 2 && args[2] == "parts")
    {
        // 拆开看"全部"列表的查询里各部分花多少时间
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db.FilePath}");
        conn.Open();
        void Sql(string name, string sql) => Measure(name, () =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            using var r = cmd.ExecuteReader();
            while (r.Read()) for (var i = 0; i < r.FieldCount; i++) r.GetValue(i);
        });
        const string From = "FROM excerpts e JOIN categories c ON c.id = e.category_id WHERE e.deleted_at IS NULL ORDER BY e.created_at DESC, e.id DESC";
        using (var plan = conn.CreateCommand())
        {
            plan.CommandText = $"EXPLAIN QUERY PLAN SELECT e.id, e.created_at {From}";
            using var r = plan.ExecuteReader();
            while (r.Read()) Console.WriteLine("  计划：" + r.GetString(3));
        }
        Sql("只取 id（不连分类表、不排序）", "SELECT e.id FROM excerpts e WHERE e.deleted_at IS NULL");
        Sql("只取 id、时间", $"SELECT e.id, e.created_at {From}");
        Sql("+ 正文开头", $"SELECT e.id, e.created_at, substr(e.body, 1, 400) {From}");
        Sql("+ 标签", $"SELECT e.id, e.created_at, substr(e.body, 1, 400), (SELECT group_concat(t.name, ' · ') FROM excerpt_tags et JOIN tags t ON t.id = et.tag_id WHERE et.excerpt_id = e.id) {From}");
        Sql("+ 缩略图", $"SELECT e.id, e.created_at, substr(e.body, 1, 400), (SELECT group_concat(t.name, ' · ') FROM excerpt_tags et JOIN tags t ON t.id = et.tag_id WHERE et.excerpt_id = e.id), (SELECT a.hash FROM attachments a WHERE a.excerpt_id = e.id LIMIT 1) {From}");
        const string FromScan = "FROM excerpts e JOIN categories c ON c.id = e.category_id WHERE e.deleted_at IS NULL ORDER BY +e.created_at DESC, e.id DESC";
        Sql("全表扫描再排序：只取 id、时间", $"SELECT e.id, e.created_at {FromScan}");
        Sql("全表扫描再排序：+ 正文、标签、缩略图", $"SELECT e.id, e.created_at, substr(e.body, 1, 400), (SELECT group_concat(t.name, ' · ') FROM excerpt_tags et JOIN tags t ON t.id = et.tag_id WHERE et.excerpt_id = e.id), (SELECT a.hash FROM attachments a WHERE a.excerpt_id = e.id LIMIT 1) {FromScan}");
        Sql("全表扫描再排序：前 50 条", $"SELECT e.id, e.created_at, substr(e.body, 1, 400) {FromScan} LIMIT 50");
        Sql("走索引：前 50 条", $"SELECT e.id, e.created_at, substr(e.body, 1, 400) {From} LIMIT 50");
        Measure("Query 全部（含预览处理）", () => excerpts.Query(new ExcerptFilter()));
        var previews = excerpts.Query(new ExcerptFilter()).Select(e => e.Preview).ToList();
        Measure("只做预览处理（去标记 + 截断）", () => { foreach (var p in previews) TextUtil.Preview(Suizhai.Core.Markup.LiteMarkdown.ToPlainText(p)); });
        Measure("数量：has:note（完整查询再数）", () => _ = excerpts.Query(new ExcerptFilter { Search = "has:note" }).Count);
        return;
    }

    Console.WriteLine("— 打开摘录库（侧栏 + 列表）");
    Measure("分类列表（含数量）", () => categories.List());
    Measure("总数 + 回收站数 + 星标数", () => { categories.TotalCount(); categories.TrashCount(); excerpts.StarredCount(); });
    Measure("标签及数量", () => excerpts.TagCounts());
    Measure("来源分组（全部）", () => excerpts.SourceGroups(minCount: 1));
    Measure("智能视图数量（3 个）", () => { foreach (var v in views.List()) excerpts.Query(new ExcerptFilter { Search = v.Query }); });
    Measure("回顾数 + 今天到期数", () => { reviews.Count(); reviews.DueCount(today); });
    Measure("列表：全部（1 万条）", () => excerpts.Query(new ExcerptFilter()));
    Measure("列表：一个分类", () => excerpts.Query(new ExcerptFilter { CategoryId = 2 }));

    Console.WriteLine("— 搜索（搜索框每次输入停顿后跑一次）");
    foreach (var q in new[] { "缓存", "注意力是", "the best", "tag:读书", "in:技术 is:star", "after:本月", "缓存 -tag:面试", "\"不要在没有测量之前优化\"", "has:image" })
        Measure($"搜索：{q}", () => excerpts.Query(new ExcerptFilter { Search = q }));
    Measure("快速搜索：缓存（前 50 条，星标在前）", () => excerpts.Query(new ExcerptFilter { Search = "缓存", Limit = 50, StarredFirst = true }));

    Console.WriteLine("— 概览");
    var calendarStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)).AddDays(-52 * 7);
    Measure("摘录日历（一年每天的条数）", () => excerpts.DailyCounts(calendarStart.ToUniversalTime()));
    Measure("最近在读（这一周的来源）", () => excerpts.SourceGroupsSince(today.AddDays(-6).ToUniversalTime(), 5));
    Measure("今日回顾（全部日期 + 挑 3 条）", () =>
        ReviewPicker.PickMany(excerpts.AllDates().Select(d => (d.Id, d.CreatedAt.ToLocalTime())).ToList(), today, 3));
    Measure("本月新增", () => excerpts.CountSince(new DateTime(today.Year, today.Month, 1).ToUniversalTime()));

    Console.WriteLine("— 打开一条摘录");
    var someId = excerpts.Query(new ExcerptFilter { Limit = 1 })[0].Id;
    Measure("读取完整内容", () => excerpts.Get(someId));
    Measure("同一来源", () => excerpts.SourceGroupOf(someId));
    Measure("关联与引用", () => links.Related(someId));
    Measure("图片", () => attachments.ForExcerpt(someId));
    Measure("查重（保存时）", () => excerpts.FindDuplicate("不要在没有测量之前优化。"));

    Console.WriteLine("— 笔记同步、导出要读的全部数据");
    Measure("全部摘录完整内容 + 来源键", () => excerpts.AllWithSourceKeys(), runs: 3);

    var slow = results.Where(r => r.Ms > 100).ToList();
    Console.WriteLine(slow.Count == 0 ? "没有超过 100 ms 的查询。" : $"超过 100 ms：{string.Join("、", slow.Select(s => $"{s.Name}（{s.Ms:F0} ms）"))}");
}
