using Suizhai.Core.Storage;
using Suizhai.Library;

namespace Suizhai.Tests;

/// <summary>命令面板、拖动摘录到侧栏、拖进窗口的文字和文件。</summary>
public sealed class PaletteAndDropTests : IDisposable
{
    readonly LibraryFixture _f = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public void PaletteFindsByPinyinInitialsAndJumps()
    {
        var tech = _f.Services.Categories.Create("技术");
        _f.Services.Categories.Create("数据库", tech);
        _f.Add("甲", category: tech, tags: "读书");
        var vm = _f.Open();

        vm.OpenPaletteCommand.Execute(null);
        Assert.True(vm.Palette.IsOpen);
        vm.Palette.Query = "js";
        Assert.Equal("技术", vm.Palette.Results[0].Title);
        Assert.Contains(vm.Palette.Results, r => r.Title == "技术 / 数据库");

        vm.Palette.Execute();
        Assert.False(vm.Palette.IsOpen);
        Assert.Equal("技术", vm.CurrentNav?.Name);

        vm.Palette.Open();
        vm.Palette.Query = "ds";
        Assert.Equal("# 读书", vm.Palette.Results[0].Title);
        vm.Palette.Execute();
        Assert.Equal(NavKind.Tag, vm.CurrentNav?.Kind);
    }

    [Fact]
    public void PaletteActionsUseUi()
    {
        var vm = _f.Open();
        vm.Palette.Open();
        vm.Palette.Query = "深色";
        vm.Palette.Execute();
        Assert.Equal("dark", _f.Ui.Theme);

        vm.Palette.Open();
        vm.Palette.Query = "设置 快捷键";
        vm.Palette.Execute();
        Assert.Equal(SettingsPage.Hotkeys, _f.Ui.OpenedSettingsPage);

        vm.Palette.Open();
        vm.Palette.Query = "设置 翻译";
        vm.Palette.Execute();
        Assert.Equal(SettingsPage.Translation, _f.Ui.OpenedSettingsPage);

        vm.Palette.Open();
        vm.Palette.Query = "设置 关于";
        vm.Palette.Execute();
        Assert.Equal(SettingsPage.About, _f.Ui.OpenedSettingsPage);

        var workspaceOpened = false;
        var pickerRequested = false;
        vm.OpenMaterialListsWorkspaceRequested += () => workspaceOpened = true;
        vm.MaterialListsRequested += _ => pickerRequested = true;
        vm.Palette.Open();
        vm.Palette.Query = "素材清单";
        vm.Palette.Execute();
        Assert.True(workspaceOpened);
        Assert.False(pickerRequested);
    }

    [Fact]
    public void PaletteMovesOpenExcerptAndCanUndo()
    {
        var tech = _f.Services.Categories.Create("技术");
        var a = _f.Add("甲");
        var vm = _f.Open();
        _f.Click(a);

        vm.Palette.Open();
        vm.Palette.Query = "移到 技术";
        vm.Palette.Execute();
        Assert.Equal(tech, _f.Services.Excerpts.Get(a)!.CategoryId);

        vm.Undo();
        Assert.Equal(CategoryStore.InboxId, _f.Services.Excerpts.Get(a)!.CategoryId);
    }

    [Fact]
    public void DroppingExcerptsOnSidebarMovesTagsStarsAndTrashes()
    {
        var tech = _f.Services.Categories.Create("技术");
        var a = _f.Add("甲", tags: "旧");
        var b = _f.Add("乙");
        var vm = _f.Open();
        _f.Click(a, b);
        Assert.Equal([a, b], vm.DragIds(a));
        Assert.Equal([a, b], vm.DragIds(b).Order());

        vm.DropExcerpts([a, b], _f.Nav(NavKind.Category, "技术"));
        Assert.All([a, b], id => Assert.Equal(tech, _f.Services.Excerpts.Get(id)!.CategoryId));

        vm.DropExcerpts([a, b], _f.Nav(NavKind.Tag, "旧"));
        Assert.Contains("旧", _f.Services.Excerpts.Get(b)!.Tags);
        vm.Undo();   // 只去掉新加的
        Assert.Empty(_f.Services.Excerpts.Get(b)!.Tags);
        Assert.Contains("旧", _f.Services.Excerpts.Get(a)!.Tags);

        vm.DropExcerpts([b], _f.Nav(NavKind.Starred));
        Assert.True(_f.Services.Excerpts.Get(b)!.IsStarred);

        vm.DropExcerpts([a], _f.Nav(NavKind.Trash));
        Assert.NotNull(_f.Services.Excerpts.Get(a)!.DeletedAt);
        vm.Undo();
        Assert.Null(_f.Services.Excerpts.Get(a)!.DeletedAt);

        Assert.False(LibraryViewModel.CanDropExcerpts(_f.Nav(NavKind.All)));
    }

    [Fact]
    public void DroppedFilesBecomeExcerptsInCurrentCategory()
    {
        var read = _f.Services.Categories.Create("读书");
        var vm = _f.Open();
        vm.TrySelectNav(_f.Nav(NavKind.Category, "读书"));

        vm.ImportDropped([("笔记一", "第一段内容", "file"), ("空文件", " ", "file"), ("", "拖进来的一句话", "drop-text")], ["图片.webp：不支持这种文件"]);

        Assert.Equal(2, vm.Items.Count);
        var bodies = vm.Items.Select(i => _f.Services.Excerpts.Get(i.Id)!).ToList();
        Assert.All(bodies, e => Assert.Equal(read, e.CategoryId));
        Assert.Contains(bodies, e => e is { Body: "第一段内容", SourceTitle: "笔记一", SourceApp: "文件" });
        Assert.Contains(bodies, e => e is { Body: "拖进来的一句话", SourceApp: "拖入的文字" });
        // 没导入的告诉用户
        var message = Assert.Single(_f.Ui.Messages);
        Assert.Contains("空文件", message);
        Assert.Contains("图片.webp", message);

        vm.Undo();
        Assert.Empty(vm.Items);
    }
}
