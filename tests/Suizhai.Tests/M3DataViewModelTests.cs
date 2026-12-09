using Suizhai.Core;
using Suizhai.Core.Storage;
using Suizhai.Library;

namespace Suizhai.Tests;

public class M3DataViewModelTests
{
    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 9, 9];

    [Fact]
    public void Images_can_be_added_removed_and_undone()
    {
        using var f = new LibraryFixture();
        var a = f.Add("有文字");
        var vm = f.Open();
        f.Click(a);
        vm.Detail.AddImage(f.Services.Attachments.Save(Png, "png", 2, 2));
        Assert.Single(vm.Detail.Images);
        Assert.NotNull(vm.Items.Single().Thumbnail);

        vm.Detail.OpenImageCommand.Execute(vm.Detail.Images[0]);
        Assert.Equal(vm.Detail.Images[0].Path, f.Ui.ShownImage);

        vm.Detail.RemoveImageCommand.Execute(vm.Detail.Images[0]);
        Assert.Empty(vm.Detail.Images);
        vm.Undo();
        Assert.Single(f.Services.Attachments.ForExcerpt(a));
    }

    [Fact]
    public void Image_only_excerpt_opens_in_reading_view_and_can_keep_empty_body()
    {
        using var f = new LibraryFixture();
        var id = f.Services.Excerpts.Add(new ExcerptDraft { Body = "", Attachments = [f.Services.Attachments.Save(Png, "png", 1, 1)] });
        var vm = f.Open();
        Assert.Equal("（图片）", vm.Items.Single().Preview);
        f.Click(id);
        Assert.False(vm.Detail.IsSourceMode);
        vm.Detail.Note = "只改备注";
        Assert.True(vm.Detail.FlushAutoSave());
        // 唯一的一张图不能去掉（不然这条就空了）
        vm.Detail.RemoveImageCommand.Execute(vm.Detail.Images[0]);
        Assert.Single(vm.Detail.Images);
        Assert.True(vm.Detail.StatusIsError);
    }

    [Fact]
    public void Pasting_image_into_new_memo_saves_it()
    {
        using var f = new LibraryFixture();
        var vm = f.Open();
        vm.NewMemoCommand.Execute(null);
        vm.Detail.AddImage(f.Services.Attachments.Save(Png, "png", 1, 1));
        Assert.False(vm.Detail.IsNew);
        Assert.Single(vm.Items);
    }

    [Fact]
    public void Links_and_references_show_in_detail()
    {
        using var f = new LibraryFixture();
        var a = f.Add("甲");
        var b = f.Add("乙");
        var vm = f.Open();
        f.Click(a);
        f.Ui.PickedExcerpt = b;
        vm.Detail.AddLinkCommand.Execute(null);
        Assert.Equal([(b, RelationKind.Linked)], vm.Detail.Related.Select(r => (r.Id, r.Kind)));

        // 在备注里写引用，保存后出现在"关联"里
        vm.Detail.Note = $"参见 [[#{b}]]";
        vm.Detail.FlushAutoSave();
        Assert.Single(vm.Detail.Related);   // 已经手动关联，不重复列出

        vm.Detail.UnlinkCommand.Execute(vm.Detail.Related[0]);
        Assert.Equal([(b, RelationKind.References)], vm.Detail.Related.Select(r => (r.Id, r.Kind)));
        vm.Undo();
        Assert.Single(f.Services.Links.All());

        // 点关联的那条：在列表里选中它
        vm.Detail.OpenRelatedCommand.Execute(new RelatedItem(b, "乙", "", RelationKind.Linked));
        Assert.Equal(b, vm.Detail.CurrentId);
        Assert.Equal([(a, RelationKind.Linked)], vm.Detail.Related.Select(r => (r.Id, r.Kind)));
    }

    [Fact]
    public void Reference_labels_and_search()
    {
        using var f = new LibraryFixture();
        var a = f.Add("被引用的那一段很长的文字内容");
        var b = f.Add("另一条");
        var vm = f.Open();
        f.Click(b);
        Assert.Equal("写的文字", vm.Detail.RefLabel($"#{a} 写的文字"));
        Assert.StartsWith("被引用的", vm.Detail.RefLabel($"#{a}"));
        Assert.Equal("#999（已删除）", vm.Detail.RefLabel("#999"));
        Assert.Equal([a], vm.Detail.SearchForReference("被引用").Select(r => r.Id));
        Assert.DoesNotContain(vm.Detail.SearchForReference(""), r => r.Id == b);
        vm.Detail.OpenRef($"#{a}");
        Assert.Equal(a, vm.Detail.CurrentId);
    }

    [Fact]
    public void Import_result_is_refreshed_and_undoable()
    {
        using var f = new LibraryFixture();
        var vm = f.Open();
        var ids = new[] { f.Add("导入的一"), f.Add("导入的二") };
        f.Ui.ImportAnswer = ids;
        vm.ImportCommand.Execute(null);
        Assert.Equal(2, vm.Items.Count);
        vm.Undo();
        Assert.Empty(vm.Items);
    }

    [Fact]
    public void Export_menu_lists_formats_and_import()
    {
        using var f = new LibraryFixture();
        f.Add("甲", tags: "读书");
        var vm = f.Open();
        vm.TrySelectNav(f.Nav(NavKind.Tag, "读书"));
        var menu = vm.ExportMenu();
        Assert.Equal(["导出“读书”为", "导出全部为", "导入…"], menu.Select(m => m.Header));
        Assert.Equal(4, menu[0].Children!.Count);
        Assert.Contains(menu[1].Children!, m => m.Header.StartsWith("全部数据（JSON", StringComparison.Ordinal));
    }
}
