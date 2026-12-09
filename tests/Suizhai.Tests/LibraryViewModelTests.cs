using Suizhai.Core;
using Suizhai.Core.Storage;
using Suizhai.Library;

namespace Suizhai.Tests;

/// <summary>摘录库视图模型：选择、编辑与未保存修改、新建、批量、删除、星标、搜索、来源。</summary>
public sealed class LibraryViewModelTests : IDisposable
{
    readonly LibraryFixture _f = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public void OpensOnAllWithEmptyDetail()
    {
        _f.Add("第一条");
        _f.Add("第二条");
        var vm = _f.Open();

        Assert.Equal(NavKind.All, vm.CurrentNav?.Kind);
        Assert.Equal(2, vm.Items.Count);
        Assert.Equal("2 条", vm.ListCount);
        Assert.Equal(LibraryPane.Empty, vm.Pane);
    }

    [Fact]
    public void SelectingLoadsDetailWithoutMarkingDirty()
    {
        var id = _f.Add("正文内容", tags: "读书 笔记");
        var vm = _f.Open();

        Assert.True(_f.Click(id));

        Assert.Equal(LibraryPane.Detail, vm.Pane);
        Assert.Equal("正文内容", vm.Detail.Body);
        Assert.Equal("读书 笔记", vm.Detail.Tags);
        Assert.Equal("收件箱", vm.Detail.Category?.Name);
        Assert.False(vm.Detail.IsDirty);
        Assert.Equal("4 字", vm.Detail.CountText);
    }

    [Fact]
    public void EditingMarksDirtyAndSaveWritesToDatabase()
    {
        var id = _f.Add("原文");
        var vm = _f.Open();
        _f.Click(id);

        vm.Detail.Body = "改过的正文";
        vm.Detail.Note = "备注";
        Assert.True(vm.Detail.IsDirty);

        vm.SaveDetailCommand.Execute(null);

        Assert.False(vm.Detail.IsDirty);
        var saved = _f.Services.Excerpts.Get(id)!;
        Assert.Equal("改过的正文", saved.Body);
        Assert.Equal("备注", saved.Note);
        Assert.StartsWith("已保存", vm.Detail.Status);
        Assert.False(vm.Detail.StatusIsError);
        // 保存后不重新填输入框（正在输入的光标位置不受影响）
        Assert.Equal("改过的正文", vm.Detail.Body);
    }

    [Fact]
    public void ChangingBackAndForthDoesNotTouchUpdatedTime()
    {
        var id = _f.Add("原文");
        var vm = _f.Open();
        _f.Click(id);
        var before = _f.Services.Excerpts.Get(id)!.UpdatedAt;

        vm.Detail.Body = "临时";
        vm.Detail.Body = "原文";
        Assert.True(vm.Detail.FlushAutoSave());

        Assert.False(vm.Detail.IsDirty);
        Assert.Equal(before, _f.Services.Excerpts.Get(id)!.UpdatedAt);
    }

    [Fact]
    public void EmptyBodyIsNotSaved()
    {
        var id = _f.Add("原文");
        var vm = _f.Open();
        _f.Click(id);

        vm.Detail.Body = "  ";
        Assert.False(vm.Detail.Save());

        Assert.True(vm.Detail.StatusIsError);
        Assert.Equal("原文", _f.Services.Excerpts.Get(id)!.Body);
    }

    [Fact]
    public void SwitchingSavesEditsWithoutAsking()
    {
        var a = _f.Add("甲");
        var b = _f.Add("乙");
        var vm = _f.Open();
        _f.Click(a);
        vm.Detail.Body = "甲（改过）";

        Assert.True(_f.Click(b));

        Assert.Equal(0, _f.Ui.DiscardQuestions);
        Assert.Equal("甲（改过）", _f.Services.Excerpts.Get(a)!.Body);
        Assert.Equal(b, vm.Detail.CurrentId);
        Assert.False(vm.Detail.IsDirty);
    }

    [Fact]
    public void UnsavableEditAsksAndCanStay()
    {
        var a = _f.Add("甲");
        var b = _f.Add("乙");
        var vm = _f.Open();
        _f.Click(a);
        vm.Detail.Body = "";

        _f.Ui.DiscardAnswer = false;
        Assert.False(_f.Click(b));

        Assert.Equal(1, _f.Ui.DiscardQuestions);
        Assert.Equal("正文不能为空。", _f.Ui.LastDiscardReason);
        Assert.Equal(a, vm.Detail.CurrentId);
        Assert.True(vm.Detail.IsDirty);
        // 视图里的选择恢复到原来那条
        Assert.Equal([a], _f.ViewSelection);
    }

    [Fact]
    public void UnsavableEditCanBeDiscarded()
    {
        var a = _f.Add("甲");
        var b = _f.Add("乙");
        var vm = _f.Open();
        _f.Click(a);
        vm.Detail.Body = " ";

        _f.Ui.DiscardAnswer = true;
        Assert.True(_f.Click(b));

        Assert.Equal(b, vm.Detail.CurrentId);
        Assert.Equal("乙", vm.Detail.Body);
        Assert.Equal("甲", _f.Services.Excerpts.Get(a)!.Body);
    }

    [Fact]
    public void SwitchingViewWithUnsavableEditCanStay()
    {
        var a = _f.Add("甲");
        var vm = _f.Open();
        _f.Click(a);
        vm.Detail.Body = "";

        Assert.False(vm.TrySelectNav(_f.Nav(NavKind.Trash)));
        Assert.Equal(NavKind.All, vm.CurrentNav?.Kind);
        Assert.True(vm.Detail.IsDirty);
    }

    [Fact]
    public void UndoDeleteRestoresExcerpt()
    {
        var a = _f.Add("甲");
        _f.Add("乙");
        var vm = _f.Open();
        _f.Click(a);

        vm.DeleteSelection();
        Assert.True(vm.ToastVisible && vm.ToastCanUndo);
        Assert.NotNull(_f.Services.Excerpts.Get(a)!.DeletedAt);

        vm.UndoCommand.Execute(null);

        Assert.Null(_f.Services.Excerpts.Get(a)!.DeletedAt);
        Assert.Equal(2, vm.Items.Count);
        Assert.False(vm.ToastCanUndo);
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public void UndoBatchMoveAndTagsRestoresEachExcerpt()
    {
        var tech = _f.Services.Categories.Create("技术");
        var read = _f.Services.Categories.Create("读书");
        var a = _f.Add("甲", category: tech, tags: "旧");
        var b = _f.Add("乙");
        var vm = _f.Open();
        _f.Click(a, b);

        vm.Batch.Category = vm.Batch.Categories.First(c => c.Id == read);
        vm.Batch.MoveCommand.Execute(null);
        vm.Batch.TagsText = "旧 新";
        vm.Batch.AddTagsCommand.Execute(null);
        Assert.Equal(read, _f.Services.Excerpts.Get(a)!.CategoryId);

        vm.Undo();   // 撤销加标签：只去掉新加的
        Assert.Equal(["旧"], _f.Services.Excerpts.Get(a)!.Tags);
        Assert.Empty(_f.Services.Excerpts.Get(b)!.Tags);

        vm.Undo();   // 撤销移动：各回各的分类
        Assert.Equal(tech, _f.Services.Excerpts.Get(a)!.CategoryId);
        Assert.Equal(CategoryStore.InboxId, _f.Services.Excerpts.Get(b)!.CategoryId);
    }

    [Fact]
    public void UndoDeleteCategoryRecreatesIt()
    {
        var cat = _f.Services.Categories.Create("临时");
        var a = _f.Add("甲", category: cat);
        var vm = _f.Open();
        vm.TrySelectNav(_f.Nav(NavKind.Category, "临时"));
        vm.DeleteCategoryCommand.Execute(null);

        vm.Undo();

        var restored = Assert.Single(_f.Services.Categories.List(), c => c.Name == "临时");
        Assert.Equal(restored.Id, _f.Services.Excerpts.Get(a)!.CategoryId);
    }

    [Fact]
    public void RefreshingCategoriesDoesNotMarkDirty()
    {
        var a = _f.Add("甲");
        var vm = _f.Open();
        _f.Click(a);

        _f.Services.Categories.Create("新分类");
        _f.Services.NotifyDataChanged();

        Assert.False(vm.Detail.IsDirty);
        Assert.Equal("收件箱", vm.Detail.Category?.Name);
        Assert.Contains(vm.Detail.Categories, c => c.Name == "新分类");
    }

    [Fact]
    public void ExternalAppendReloadsOpenExcerpt()
    {
        var a = _f.Add("第一段");
        var vm = _f.Open();
        _f.Click(a);

        _f.Services.Excerpts.AppendBody(a, "第二段");
        _f.Services.NotifyDataChanged();

        Assert.Contains("第二段", vm.Detail.Body);
        Assert.False(vm.Detail.IsDirty);
    }

    [Fact]
    public void NewMemoInCategoryUsesThatCategoryAndSaves()
    {
        var cat = _f.Services.Categories.Create("读书");
        var vm = _f.Open();
        Assert.True(vm.TrySelectNav(_f.Nav(NavKind.Category, "读书")));

        vm.NewMemoCommand.Execute(null);
        Assert.True(vm.Detail.IsNew);
        Assert.Equal(cat, vm.Detail.Category?.Id);
        Assert.False(vm.Detail.CanActOnSaved);

        vm.Detail.Body = "新备忘";
        vm.SaveDetailCommand.Execute(null);

        Assert.False(vm.Detail.IsNew);
        var id = Assert.Single(vm.Items).Id;
        Assert.Equal(id, vm.Detail.CurrentId);
        Assert.Equal(cat, _f.Services.Excerpts.Get(id)!.CategoryId);
        Assert.Equal("手动输入", _f.Services.Excerpts.Get(id)!.SourceApp);
    }

    [Fact]
    public void NewMemoInStarredIsStarred()
    {
        var vm = _f.Open();
        vm.TrySelectNav(_f.Nav(NavKind.Starred));
        vm.NewMemoCommand.Execute(null);
        vm.Detail.Body = "常用回复";
        vm.SaveDetailCommand.Execute(null);

        Assert.True(_f.Services.Excerpts.Get(vm.Detail.CurrentId!.Value)!.IsStarred);
        Assert.Single(vm.Items);
    }

    [Fact]
    public void NewMemoInTagViewPrefillsTag()
    {
        _f.Add("甲", tags: "读书");
        var vm = _f.Open();
        vm.TrySelectNav(_f.Nav(NavKind.Tag, "读书"));

        vm.NewMemoCommand.Execute(null);

        Assert.Equal("读书", vm.Detail.Tags);
        Assert.False(vm.Detail.IsDirty);
    }

    [Fact]
    public void ToggleStarUpdatesDatabaseAndList()
    {
        var a = _f.Add("甲");
        var vm = _f.Open();
        _f.Click(a);

        vm.ToggleStarCommand.Execute(null);

        Assert.True(vm.Detail.IsStarred);
        Assert.Equal("", vm.Detail.StarGlyph);
        Assert.True(_f.Services.Excerpts.Get(a)!.IsStarred);
        Assert.True(vm.Items.Single(r => r.Id == a).Starred);
        Assert.Equal(1, _f.Nav(NavKind.Starred).Count);
    }

    [Fact]
    public void MultiSelectShowsBatchAndMoveKeepsSelection()
    {
        var cat = _f.Services.Categories.Create("技术");
        var a = _f.Add("甲");
        var b = _f.Add("乙");
        _f.Add("丙");
        var vm = _f.Open();

        _f.Click(a, b);
        Assert.Equal(LibraryPane.Batch, vm.Pane);
        Assert.Equal("已选择 2 条", vm.Batch.Title);
        Assert.Equal("技术", vm.Batch.Category?.Name);   // 默认选第一个不是收件箱的分类

        vm.Batch.MoveCommand.Execute(null);

        Assert.Equal(cat, _f.Services.Excerpts.Get(a)!.CategoryId);
        Assert.Equal(cat, _f.Services.Excerpts.Get(b)!.CategoryId);
        Assert.Equal(LibraryPane.Batch, vm.Pane);
        Assert.Equal(2, vm.SelectedIds.Count);
        Assert.Contains("移到「技术」", vm.Batch.Status);
    }

    [Fact]
    public void BatchAddTagsRequiresTags()
    {
        var a = _f.Add("甲");
        var b = _f.Add("乙");
        var vm = _f.Open();
        _f.Click(a, b);
        var focused = false;
        vm.Batch.FocusTagsRequested += () => focused = true;

        vm.Batch.AddTagsCommand.Execute(null);
        Assert.True(vm.Batch.StatusIsError);
        Assert.True(focused);

        vm.Batch.TagsText = "读书，复习";
        vm.Batch.AddTagsCommand.Execute(null);
        Assert.Equal(new HashSet<string> { "读书", "复习" }, _f.Services.Excerpts.Get(a)!.Tags.ToHashSet());
        Assert.Equal("", vm.Batch.TagsText);
    }

    [Fact]
    public void BatchTrashClearsSelectionAndReportsOnEmptyPane()
    {
        var a = _f.Add("甲");
        var b = _f.Add("乙");
        var c = _f.Add("丙");
        var vm = _f.Open();
        _f.Click(a, b);

        vm.Batch.TrashCommand.Execute(null);

        Assert.Equal([c], vm.Items.Select(r => r.Id));
        Assert.Equal(LibraryPane.Empty, vm.Pane);
        Assert.Contains("移到回收站", vm.EmptyStatus);
        Assert.Equal(2, _f.Nav(NavKind.Trash).Count);
    }

    [Fact]
    public void CtrlDOnMultiSelectionStarsAllThenUnstarsAll()
    {
        var a = _f.Add("甲");
        var b = _f.Add("乙");
        var vm = _f.Open();
        _f.Click(a, b);

        vm.ToggleStarCommand.Execute(null);
        Assert.True(_f.Services.Excerpts.Get(a)!.IsStarred && _f.Services.Excerpts.Get(b)!.IsStarred);

        vm.ToggleStarCommand.Execute(null);
        Assert.False(_f.Services.Excerpts.Get(a)!.IsStarred || _f.Services.Excerpts.Get(b)!.IsStarred);
    }

    [Fact]
    public void DeleteSelectsNeighborAndRestoreBringsBack()
    {
        var ids = new[] { _f.Add("一"), _f.Add("二"), _f.Add("三") };
        var vm = _f.Open();
        var order = vm.Items.Select(r => r.Id).ToList();
        _f.Click(order[1]);

        vm.DeleteSelection();

        Assert.NotNull(_f.Services.Excerpts.Get(order[1])!.DeletedAt);
        Assert.Equal(2, vm.Items.Count);
        // 原位置的下一条被选中并打开
        Assert.Equal(order[2], vm.Detail.CurrentId);
        Assert.Equal([order[2]], _f.ViewSelection);

        vm.TrySelectNav(_f.Nav(NavKind.Trash));
        _f.Click(order[1]);
        Assert.True(vm.Detail.InTrash);
        Assert.False(vm.Detail.IsEditable);
        vm.Detail.RestoreCommand.Execute(null);

        Assert.Null(_f.Services.Excerpts.Get(order[1])!.DeletedAt);
        Assert.Empty(vm.Items);
        Assert.All(ids, id => Assert.NotNull(_f.Services.Excerpts.Get(id)));
    }

    [Fact]
    public void PurgeAsksFirst()
    {
        var a = _f.Add("甲");
        _f.Services.Excerpts.MoveToTrash(a);
        var vm = _f.Open();
        vm.TrySelectNav(_f.Nav(NavKind.Trash));
        _f.Click(a);

        _f.Ui.ConfirmAnswer = false;
        vm.DeleteSelection();
        Assert.NotNull(_f.Services.Excerpts.Get(a));

        _f.Ui.ConfirmAnswer = true;
        vm.DeleteSelection();
        Assert.Null(_f.Services.Excerpts.Get(a));
    }

    [Fact]
    public void EditingInTrashIsIgnored()
    {
        var a = _f.Add("甲");
        _f.Services.Excerpts.MoveToTrash(a);
        var vm = _f.Open();
        vm.TrySelectNav(_f.Nav(NavKind.Trash));
        _f.Click(a);

        vm.Detail.Body = "不应该算修改";

        Assert.False(vm.Detail.IsDirty);
    }

    [Fact]
    public void SearchFiltersAfterFlush()
    {
        _f.Add("缓存击穿");
        _f.Add("写作方法");
        var vm = _f.Open();

        vm.SearchText = "缓存";
        Assert.Equal(2, vm.Items.Count);   // 输入停顿后才刷新
        vm.FlushSearch();

        Assert.Single(vm.Items);
        Assert.Equal("1 条匹配", vm.ListCount);
        Assert.Equal("缓存", vm.Items[0].Query);
    }

    [Fact]
    public void ShowExcerptFallsBackWhenQueryDoesNotMatch()
    {
        var a = _f.Add("缓存击穿");
        _f.Add("写作方法");
        var vm = _f.Open();
        long? revealed = null;
        vm.RevealRequested += id => revealed = id;

        vm.ShowExcerpt(a, "找不到的词");

        Assert.Equal("", vm.SearchText);
        Assert.Equal(a, vm.Detail.CurrentId);
        Assert.Equal(a, revealed);
    }

    [Fact]
    public void HighlightUsesSearchOnlyForSavedDetail()
    {
        var a = _f.Add("缓存击穿");
        var vm = _f.Open();
        var calls = new List<(string Query, bool Jump)>();
        vm.HighlightRequested += (q, j) => calls.Add((q, j));
        vm.SearchText = "击穿";
        vm.FlushSearch();

        _f.Click(a);
        Assert.Equal(("击穿", true), calls[^1]);

        vm.NewMemoCommand.Execute(null);
        Assert.Equal("", calls[^1].Query);
    }

    [Fact]
    public void SourceLinkOpensSourceView()
    {
        var a = _f.Add("第一段", title: "文章 - 记事本", process: "notepad");
        _f.Add("第二段", title: "文章 - 记事本", process: "notepad");
        var vm = _f.Open();
        _f.Click(a);

        Assert.True(vm.Detail.ShowSourceActions);
        Assert.True(vm.Detail.ShowSourceLink);
        Assert.Equal("同一来源的 2 条摘录", vm.Detail.SourceLinkText);

        vm.Detail.OpenSourceCommand.Execute(null);

        Assert.Equal(NavKind.Source, vm.CurrentNav?.Kind);
        Assert.True(vm.IsSourceView);
        Assert.Equal(2, vm.Items.Count);
    }

    [Fact]
    public void DeleteCategoryMovesExcerptsToInbox()
    {
        var cat = _f.Services.Categories.Create("临时");
        var a = _f.Add("甲", category: cat);
        var vm = _f.Open();
        vm.TrySelectNav(_f.Nav(NavKind.Category, "临时"));
        Assert.True(vm.CanEditCategory);

        vm.DeleteCategoryCommand.Execute(null);

        Assert.Equal(CategoryStore.InboxId, _f.Services.Excerpts.Get(a)!.CategoryId);
        Assert.True(vm.CurrentNav is { Kind: NavKind.Category, IsInbox: true });
        Assert.DoesNotContain(vm.NavItems, n => n.Name == "临时");
    }

    [Fact]
    public void CopyMarkdownSavesEditsFirst()
    {
        var a = _f.Add("甲");
        var vm = _f.Open();
        _f.Click(a);
        vm.Detail.Body = "刚改的";

        vm.Detail.CopyMarkdownCommand.Execute(null);

        Assert.Contains("刚改的", _f.Ui.Clipboard);
        Assert.Equal("已复制为 Markdown", vm.Detail.Status);
        Assert.Equal("刚改的", _f.Services.Excerpts.Get(a)!.Body);
    }
}
