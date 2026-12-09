using Suizhai.Core;
using Suizhai.Library;

namespace Suizhai.Tests;

/// <summary>侧栏分组与子分类、拖动分类、筛选胶囊、排序分组、智能视图、全部来源页。</summary>
public sealed class SidebarAndSearchTests : IDisposable
{
    readonly LibraryFixture _f = new();

    public void Dispose() => _f.Dispose();

    NavItem Header(string group) => _f.Vm.NavItems.Single(n => n.Kind == NavKind.Header && n.Group == group);

    [Fact]
    public void SidebarHasGroupsAndTrashLast()
    {
        _f.Add("甲", tags: "读书", title: "文章", process: "p");
        _f.Add("乙", title: "文章", process: "p");
        var vm = _f.Open();

        Assert.Equal([NavKind.Overview, NavKind.All, NavKind.Starred, NavKind.Review, NavKind.Header], vm.NavItems.Take(5).Select(n => n.Kind));
        Assert.Equal(NavKind.Trash, vm.NavItems[^1].Kind);
        Assert.Equal([NavGroup.Categories, NavGroup.Tags, NavGroup.Sources],
            vm.NavItems.Where(n => n.IsHeader).Select(n => n.Group));
        Assert.Contains(vm.NavItems, n => n is { Kind: NavKind.ShowMore, Group: NavGroup.Sources });
    }

    [Fact]
    public void ClickingHeaderCollapsesGroupButKeepsCurrentView()
    {
        var cat = _f.Services.Categories.Create("技术");
        _f.Add("甲", category: cat);
        var vm = _f.Open();
        vm.TrySelectNav(_f.Nav(NavKind.Category, "技术"));

        Assert.False(vm.TrySelectNav(Header(NavGroup.Categories)));

        Assert.True(Header(NavGroup.Categories).IsCollapsed);
        Assert.DoesNotContain(vm.NavItems, n => n.Kind == NavKind.Category);
        // 当前视图在折叠的分组里，仍然停在它上面
        Assert.Equal("技术", vm.CurrentNav?.Name);
        Assert.Contains(NavGroup.Categories, _f.Services.Settings.SidebarCollapsedGroups);

        vm.TrySelectNav(Header(NavGroup.Categories));
        Assert.Contains(vm.NavItems, n => n.Kind == NavKind.Category && n.Name == "技术");
    }

    [Fact]
    public void SubCategoriesAreIndentedAndParentCountsChildren()
    {
        var read = _f.Services.Categories.Create("读书");
        var novel = _f.Services.Categories.Create("小说", read);
        _f.Add("甲", category: read);
        _f.Add("乙", category: novel);
        var vm = _f.Open();

        var parent = _f.Nav(NavKind.Category, "读书");
        var child = _f.Nav(NavKind.Category, "小说");
        Assert.Equal(2, parent.Count);
        Assert.True(parent.HasChildren);
        Assert.True(child.IsChildCategory);
        Assert.Equal(18, child.Indent.Left);

        vm.TrySelectNav(parent);
        Assert.Equal(2, vm.Items.Count);
    }

    [Fact]
    public void CategoryMenuCreatesSubCategoryAndMoves()
    {
        _f.Services.Categories.Create("读书");
        _f.Services.Categories.Create("电影");
        var vm = _f.Open();

        _f.Ui.TextAnswer = "小说";
        vm.CategoryMenu(_f.Nav(NavKind.Category, "读书")).Single(m => m.Header == "新建子分类…").Run();
        var novel = _f.Nav(NavKind.Category, "小说");
        Assert.True(novel.IsChildCategory);
        Assert.Equal("小说", vm.CurrentNav?.Name);

        var moveTo = vm.CategoryMenu(novel).Single(m => m.Header == "移到").Children!;
        Assert.Equal(["顶层", "电影"], moveTo.Select(m => m.Header));
        moveTo.Single(m => m.Header == "电影").Run();
        Assert.Equal(_f.Nav(NavKind.Category, "电影").Id, _f.Nav(NavKind.Category, "小说").ParentId);

        vm.Undo();
        Assert.Equal(_f.Nav(NavKind.Category, "读书").Id, _f.Nav(NavKind.Category, "小说").ParentId);
    }

    [Fact]
    public void DraggingCategoriesReordersAndNests()
    {
        _f.Services.Categories.Create("甲");
        _f.Services.Categories.Create("乙");
        _f.Services.Categories.Create("丙");
        var vm = _f.Open();
        string[] Order() => vm.NavItems.Where(n => n.Kind == NavKind.Category).Select(n => n.Name).ToArray();

        vm.DropCategory(_f.Nav(NavKind.Category, "丙"), _f.Nav(NavKind.Category, "甲"), LibraryViewModel.DropPosition.Before);
        Assert.Equal(["收件箱", "丙", "甲", "乙"], Order());

        // 收件箱固定在最前：放在它前面不行，后面 = 顶层第一个
        Assert.False(vm.CanDropCategory(_f.Nav(NavKind.Category, "乙"), _f.Nav(NavKind.Category, "收件箱"), LibraryViewModel.DropPosition.Before));
        vm.DropCategory(_f.Nav(NavKind.Category, "乙"), _f.Nav(NavKind.Category, "收件箱"), LibraryViewModel.DropPosition.After);
        Assert.Equal(["收件箱", "乙", "丙", "甲"], Order());

        vm.DropCategory(_f.Nav(NavKind.Category, "甲"), _f.Nav(NavKind.Category, "乙"), LibraryViewModel.DropPosition.Into);
        Assert.True(_f.Nav(NavKind.Category, "甲").IsChildCategory);
        // 有子分类的不能再放进别的分类
        Assert.False(vm.CanDropCategory(_f.Nav(NavKind.Category, "乙"), _f.Nav(NavKind.Category, "丙"), LibraryViewModel.DropPosition.Into));
    }

    [Fact]
    public void FilterChipsReflectSearchAndCanBeRemoved()
    {
        var a = _f.Add("缓存击穿", tags: "redis");
        _f.Add("缓存雪崩广告", tags: "redis");
        var vm = _f.Open();

        vm.SearchText = "缓存 tag:redis -广告";
        vm.FlushSearch();

        Assert.Equal(["标签：redis", "不含：广告"], vm.FilterChips.Select(c => c.Label));
        Assert.Equal([a], vm.Items.Select(i => i.Id));
        // 列表项带着完整的搜索文字，高亮时只取普通搜索词
        Assert.Equal(["缓存"], Core.Search.SearchQuery.SplitTerms(vm.Items[0].Query));

        vm.RemoveFilterChipCommand.Execute(vm.FilterChips[1]);
        Assert.Equal("缓存 tag:redis", vm.SearchText);
        Assert.Equal(2, vm.Items.Count);

        vm.AddFilter("is:star");
        Assert.Equal("缓存 tag:redis is:star", vm.SearchText);
        Assert.Empty(vm.Items);
    }

    [Fact]
    public void SortingAndGroupingByDate()
    {
        var a = _f.Add("短");
        var b = _f.Add("长一些的正文");
        var vm = _f.Open();

        vm.Sort = ExcerptSort.Length;
        Assert.Equal([b, a], vm.Items.Select(i => i.Id));
        Assert.Equal("Length", _f.Services.Settings.LibrarySort);
        Assert.False(vm.IsGrouped);

        vm.Sort = ExcerptSort.Default;
        vm.GroupByDate = true;
        Assert.True(vm.IsGrouped);
        Assert.All(vm.Items, i => Assert.Equal("今天", i.Group));
        Assert.True(vm.SortMenu().Last().IsEnabled);
        // 按字数排序时不分组，"按日期分组"变灰
        vm.Sort = ExcerptSort.Length;
        Assert.False(vm.IsGrouped);
        Assert.False(vm.SortMenu().Last().IsEnabled);
    }

    [Fact]
    public void SaveSearchAsSmartViewAndEditIt()
    {
        _f.Add("甲", tags: "读书");
        _f.Add("乙");
        var vm = _f.Open();
        vm.SearchText = "tag:读书";
        vm.FlushSearch();
        Assert.True(vm.CanSaveView);

        _f.Ui.TextAnswer = "读书摘录";
        vm.SaveSearchAsViewCommand.Execute(null);

        Assert.Equal(NavKind.SavedView, vm.CurrentNav?.Kind);
        Assert.Equal("", vm.SearchText);
        Assert.Single(vm.Items);
        Assert.Equal(1, _f.Nav(NavKind.SavedView).Count);

        // 在智能视图里再搜索：两个条件同时满足
        vm.SearchText = "乙";
        vm.FlushSearch();
        Assert.Empty(vm.Items);
        vm.SearchText = "";
        vm.FlushSearch();

        _f.Ui.TextAnswer = "-tag:读书";
        vm.ViewMenu(_f.Nav(NavKind.SavedView)).Single(m => m.Header == "修改条件…").Run();
        Assert.Equal("乙", _f.Services.Excerpts.Get(vm.Items.Single().Id)!.Body);

        vm.ViewMenu(_f.Nav(NavKind.SavedView)).Single(m => m.Header == "删除").Run();
        Assert.DoesNotContain(vm.NavItems, n => n.Kind == NavKind.SavedView);
        vm.Undo();
        Assert.Single(_f.Services.SavedViews.List());
    }

    [Fact]
    public void SourceIndexListsAllSourcesAndOpensOne()
    {
        _f.Add("一", title: "文章甲", process: "p");
        _f.Add("二", title: "文章乙", process: "p");
        _f.Add("三", title: "文章乙", process: "p");
        var vm = _f.Open();
        // 只有一条的来源不在侧栏里，但在"全部来源"里
        Assert.DoesNotContain(vm.NavItems, n => n.Kind == NavKind.Source && n.Name == "文章甲");

        vm.TrySelectNav(vm.NavItems.Single(n => n is { Kind: NavKind.ShowMore, Group: NavGroup.Sources }));
        Assert.True(vm.IsSourceIndex);
        Assert.Equal(2, vm.SourceCards.Count);
        Assert.Equal("2 个来源", vm.ListCount);

        vm.SearchText = "甲";
        vm.FlushSearch();
        var card = Assert.Single(vm.SourceCards);

        vm.OpenSourceCard(card);
        Assert.Equal(NavKind.Source, vm.CurrentNav?.Kind);
        Assert.False(vm.IsSourceIndex);
        Assert.Equal("一", _f.Services.Excerpts.Get(vm.Items.Single().Id)!.Body);
    }
}
