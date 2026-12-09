using Suizhai.Core.Storage;
using Suizhai.Library;

namespace Suizhai.Tests;

/// <summary>阶段 1 回归测试：验证拖拽/撤销与详情自动保存同步、以及无弹窗的素材清单与检索状态保留。</summary>
public sealed class Stage1UiAndViewModelTests : IDisposable
{
    readonly LibraryFixture _f = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public void DraggingOpenExcerptSyncsDetailMetadataSoAutoSaveDoesNotOverwrite()
    {
        var tech = _f.Services.Categories.Create("技术");
        var id = _f.Add("原始正文内容", tags: "旧标签");
        var vm = _f.Open();
        _f.Click(id);

        // 在「全部」视图中将当前打开的摘录拖到「技术」分类并加星标、加标签
        vm.DropExcerpts([id], _f.Nav(NavKind.Category, "技术"));
        Assert.Equal(tech, vm.Detail.Category?.Id);

        vm.DropExcerpts([id], _f.Nav(NavKind.Starred));
        Assert.True(vm.Detail.IsStarred);

        // 随后修改正文并触发保存：绝不能把刚拖拽的分类和星标覆盖回旧值
        vm.Detail.Body = "原始正文内容（已补充）";
        Assert.True(vm.Detail.FlushAutoSave());

        var latest = _f.Services.Excerpts.Get(id)!;
        Assert.Equal(tech, latest.CategoryId);
        Assert.True(latest.IsStarred);
        Assert.Equal("原始正文内容（已补充）", latest.Body);
    }

    [Fact]
    public void UndoingMetadataChangeSyncsDetailSoSubsequentSaveKeepsUndoneState()
    {
        var tech = _f.Services.Categories.Create("技术");
        var id = _f.Add("正文甲", tags: "初始");
        var vm = _f.Open();
        _f.Click(id);

        vm.DropExcerpts([id], _f.Nav(NavKind.Category, "技术"));
        Assert.Equal(tech, vm.Detail.Category?.Id);

        // 撤销移动：详情分类应立即恢复为收件箱
        vm.Undo();
        Assert.Equal(CategoryStore.InboxId, vm.Detail.Category?.Id);

        // 紧接着编辑正文保存：不能把已撤销的「技术」分类写回去
        vm.Detail.Body = "正文甲补充";
        Assert.True(vm.Detail.FlushAutoSave());
        Assert.Equal(CategoryStore.InboxId, _f.Services.Excerpts.Get(id)!.CategoryId);
    }

    [Fact]
    public void CreatingAndAddingMaterialListsPreservesSearchAndSelection()
    {
        var first = _f.Add("An index is an ordered view of the collection.", title: "给资料建索引");
        var second = _f.Add("A collection can grow faster than its taxonomy.", title: "设计笔记");
        var vm = _f.Open();

        vm.ShowExcerpt(first, "collection");
        Assert.Equal("collection", vm.SearchText);
        Assert.Equal(first, vm.Detail.CurrentId);

        var addedCount = _f.Services.MaterialLists.CreateAndAdd("资料索引", [first]);
        Assert.Equal(1, addedCount);
        var list = Assert.Single(_f.Services.MaterialLists.List());
        Assert.Equal(first, Assert.Single(_f.Services.MaterialLists.Entries(list.Id)).ExcerptId);
        Assert.Equal("collection", vm.SearchText);
        Assert.Equal(first, vm.Detail.CurrentId);

        vm.ShowExcerpt(second, "collection");
        Assert.Equal(1, _f.Services.MaterialLists.Add(list.Id, [second]));
        Assert.Equal([first, second], _f.Services.MaterialLists.Entries(list.Id).Select(e => e.ExcerptId).ToArray());
        Assert.Equal("collection", vm.SearchText);
        Assert.Equal(second, vm.Detail.CurrentId);
    }
}
