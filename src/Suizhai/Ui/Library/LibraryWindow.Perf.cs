using Suizhai.Library;

namespace Suizhai.Ui;

public partial class LibraryWindow
{
#if DEBUG || PERF
    /// <summary>测速时额外记下的说明（例如长正文改成了停顿后写回）。</summary>
    public List<string> PerfNotes { get; } = [];

    /// <summary>测速完成后删掉临时加的测试摘录。</summary>
    public Action? PerfCleanup { get; private set; }

    /// <summary>性能回归要量的操作：（名称，不计时的准备，计时的操作）。</summary>
    public IReadOnlyList<(string Name, Action? Prepare, Action Run)> PerfSteps()
    {
        var vm = _vm;
        NavItem Nav(NavKind kind) => vm.NavItems.First(n => n.Kind == kind);
        void Search(string text)
        {
            vm.SearchText = text;
            vm.FlushSearch();
        }
        void ToAll()
        {
            if (vm.CurrentNav?.Kind != NavKind.All) vm.TrySelectNav(Nav(NavKind.All));
            Search("");
        }
        var pick = 0;
        var longIds = new Dictionary<int, long>();
        long LongExcerpt(int chars)
        {
            if (longIds.TryGetValue(chars, out var id)) return id;
            var sb = new System.Text.StringBuilder("## 性能测试用的长正文\n\n");
            for (var i = 1; sb.Length < chars; i++)
            {
                sb.Append(i % 10 == 0 ? $"### 第 {i / 10} 节\n\n" : "");
                sb.Append(i % 7 == 0 ? $"- 列表项 {i}：**要点**和 ==划重点==\n- 另一项 {i}\n\n" : "");
                sb.Append($"第 {i} 段：缓存要设置**合理的过期时间**，*并且*监控命中率，~~不要~~忘记 `SETNX`，详见 https://example.com/p{i} 。\n\n");
            }
            id = vm.Services.Excerpts.Add(new Core.ExcerptDraft { Body = sb.ToString().TrimEnd(), Source = new Core.ExcerptSource { App = "性能测试" } });
            longIds[chars] = id;
            return id;
        }
        IEnumerable<(string, Action?, Action)> LongSteps(int chars)
        {
            var label = chars >= 10000 ? $"{chars / 10000} 万字" : $"{chars} 字";
            void Open()
            {
                vm.Palette.Close();
                ToAll();
                vm.OnViewSelectionChanged([LongExcerpt(chars)]);
            }
            yield return ($"打开 {label}带格式的正文（排版）", () => { ToAll(); vm.OnViewSelectionChanged([vm.Items[0].Id]); LongExcerpt(chars); }, Open);
            void OpenAndSave()
            {
                Open();
                vm.Detail.FlushAutoSave();
            }
            yield return ($"{label}正文里打一个字（含重新排版，不含停顿后的写回和自动保存）", OpenAndSave, () =>
            {
                DetailView.PerfType();
            });
            yield return ($"{label}正文自动保存一次（写数据库和搜索索引）", () =>
            {
                OpenAndSave();
                DetailView.PerfType();
                DetailView.PerfCommit();
            }, () => vm.Detail.FlushAutoSave());
            yield return ($"{label}正文写回一次（读出 + 写成 Markdown）", OpenAndSave, () =>
            {
                var (ms, deferred) = DetailView.PerfCommit();
                if (deferred && !PerfNotes.Any(n => n.StartsWith(label + "：", StringComparison.Ordinal))) PerfNotes.Add($"{label}：写回超过 20 ms，打字时改成停顿 0.3 秒再写回");
            });
        }
        PerfNotes.Clear();
        PerfCleanup = () =>
        {
            vm.Detail.DiscardChanges();
            foreach (var id in longIds.Values)
            {
                vm.Services.Excerpts.MoveToTrash(id);
                vm.Services.Excerpts.DeletePermanently(id);
            }
        };
        return
        [
            ("切到“全部”（1 万条列表）", () => vm.TrySelectNav(Nav(NavKind.Overview)), () => vm.TrySelectNav(Nav(NavKind.All))),
            ("搜索“缓存”（列表重绘）", ToAll, () => Search("缓存")),
            ("搜索“注意力是”", ToAll, () => Search("注意力是")),
            ("搜索 tag:读书 after:去年", ToAll, () => Search("tag:读书 after:去年")),
            ("清除搜索（回到 1 万条）", () => Search("缓存"), () => Search("")),
            ("打开一条摘录（排版）", ToAll, () => vm.OnViewSelectionChanged([vm.Items[pick++ * 7 % vm.Items.Count].Id])),
            ("打开最长的一条", () => { ToAll(); Search(""); }, () =>
            {
                var longest = vm.Services.Excerpts.Query(new Core.ExcerptFilter { Sort = Core.ExcerptSort.Length, Limit = 1 })[0].Id;
                vm.OnViewSelectionChanged([longest]);
            }),
            ("数据变动后整体刷新（新存一条、改分类标签之后）", ToAll, () => vm.RefreshAll()),
            ("自动保存（只改了正文）", () => { ToAll(); vm.OnViewSelectionChanged([vm.Items[3].Id]); }, () =>
            {
                vm.Detail.Body += "。";
                vm.Detail.FlushAutoSave();
            }),
            ("切到概览", ToAll, () => vm.TrySelectNav(Nav(NavKind.Overview))),
            ("打开命令面板并输入“js”", () => vm.Palette.Close(), () => { vm.Palette.Open(); vm.Palette.Query = "js"; }),
            .. LongSteps(20_000),
            .. LongSteps(60_000),
            .. LongSteps(150_000),
        ];
    }
#endif

#if DEBUG
    public void DebugSelect(int sourceIndex, int excerptIndex, string? query = null)
    {
        _vm.DebugSelect(sourceIndex, excerptIndex, query);
        OpenSelection();
    }

    public void DebugOpenPicker() => _vm.DebugOpenPicker();

    public void DebugPalette(string query)
    {
        _vm.Palette.Open();
        _vm.Palette.Query = query;
    }

    public void DebugLayout(bool collapsed, bool focus, bool sources = false)
    {
        if (sources) _vm.DebugShowSources();
        if (collapsed) _vm.IsSidebarCollapsed = true;
        if (focus) _vm.IsFocusMode = true;
    }

    public void DebugReview(bool reveal)
    {
        _vm.StartReview();
        if (reveal) _vm.ReviewSession.RevealCommand.Execute(null);
    }

    public void DebugEdit() => _vm.Detail.IsSourceMode = true;

    public void DebugNextMatch(int n)
    {
        for (var i = 0; i < n; i++) DetailView.GoMatch(1);
    }
#endif
}
