using Suizhai.Library;

namespace Suizhai.Tests;

public class M3ViewModelTests
{
    [Fact]
    public void Overview_is_the_default_home()
    {
        using var f = new LibraryFixture(home: "overview");
        f.Add("一条摘录", tags: "读书", title: "文章");
        var vm = f.Open();
        Assert.Equal(NavKind.Overview, vm.CurrentNav!.Kind);
        Assert.True(vm.IsOverview);
        Assert.Empty(vm.Items);
        Assert.False(vm.Overview.IsEmpty);
        Assert.Equal("1", vm.Overview.Stats[0].Value);
        Assert.Equal(1, vm.Overview.Calendar[DateTime.Today]);
        Assert.Single(vm.Overview.RecentSources);
        Assert.Equal("读书", vm.Overview.TopTags.Single().Name);

        // 点日历里的今天：到"全部"里列出今天存的
        vm.Overview.OpenDay(DateTime.Today);
        Assert.Equal(NavKind.All, vm.CurrentNav.Kind);
        Assert.False(vm.IsOverview);
        Assert.Single(vm.Items);
    }

    [Fact]
    public void Empty_library_overview_shows_welcome()
    {
        using var f = new LibraryFixture(home: "overview");
        var vm = f.Open();
        Assert.True(vm.Overview.IsEmpty);
        Assert.False(vm.Overview.CanStartReview);
    }

    [Fact]
    public void Toggle_review_adds_lists_and_undoes()
    {
        using var f = new LibraryFixture();
        var a = f.Add("要记住的");
        var vm = f.Open();
        f.Click(a);
        Assert.False(vm.Detail.InReview);
        vm.ToggleReviewCommand.Execute(null);
        Assert.True(vm.Detail.InReview);
        Assert.Equal(1, f.Nav(NavKind.Review).Count);
        Assert.Equal(1, f.Nav(NavKind.Overview).Count);   // 今天就可以复习

        vm.TrySelectNav(f.Nav(NavKind.Review));
        Assert.Equal([a], vm.Items.Select(i => i.Id));

        vm.Undo();
        Assert.False(f.Services.Reviews.Contains(a));
        Assert.Empty(vm.Items);
    }

    [Fact]
    public void Review_session_records_answers_and_can_undo()
    {
        using var f = new LibraryFixture();
        var a = f.Add("第一条");
        var b = f.Add("第二条");
        f.Services.Reviews.Add([a, b], DateTime.Today);
        var vm = f.Open();
        var s = vm.ReviewSession;

        vm.StartReview();
        Assert.True(s.IsOpen);
        Assert.Equal(a, s.CurrentId);
        Assert.False(s.Revealed);
        s.RememberCommand.Execute(null);     // 还没翻面：先翻过来
        Assert.True(s.Revealed);
        Assert.Equal(a, s.CurrentId);
        s.RememberCommand.Execute(null);
        Assert.Equal(b, s.CurrentId);
        Assert.Equal(DateTime.Today.AddDays(1), f.Services.Reviews.Get(a)!.Due);

        s.UndoCommand.Execute(null);
        Assert.Equal(a, s.CurrentId);
        Assert.Equal(DateTime.Today, f.Services.Reviews.Get(a)!.Due);

        s.RevealCommand.Execute(null);
        s.AgainCommand.Execute(null);
        s.StopCommand.Execute(null);
        Assert.True(s.Finished);
        Assert.False(f.Services.Reviews.Contains(b));
        Assert.Contains("明天再看", s.FinishedText);

        s.CloseCommand.Execute(null);
        Assert.False(s.IsOpen);
        Assert.Equal(1, f.Nav(NavKind.Review).Count);
    }

    [Fact]
    public void Color_labels_from_detail_and_batch_can_be_undone()
    {
        using var f = new LibraryFixture();
        var a = f.Add("甲");
        var b = f.Add("乙");
        var vm = f.Open();
        f.Click(a);
        vm.ColorShortcutCommand.Execute("2");
        Assert.Equal(2, vm.Detail.ColorLabel);
        Assert.Equal(2, vm.Items.Single(i => i.Id == a).ColorLabel);

        f.Click(a, b);
        vm.Batch.SetColorCommand.Execute("5");
        Assert.All(vm.Items, i => Assert.Equal(5, i.ColorLabel));

        vm.Undo();
        Assert.Equal(2, f.Services.Excerpts.Get(a)!.ColorLabel);
        Assert.Null(f.Services.Excerpts.Get(b)!.ColorLabel);
    }

    [Fact]
    public void Merge_selection_keeps_oldest_and_undo_restores()
    {
        using var f = new LibraryFixture();
        var a = f.Add("早的");
        var b = f.Add("晚的");
        var vm = f.Open();
        f.Click(a, b);
        vm.Batch.MergeCommand.Execute(null);
        Assert.Equal([a], vm.Items.Select(i => i.Id));
        Assert.Equal(a, vm.Detail.CurrentId);
        Assert.Equal("早的\n\n晚的", vm.Detail.Body);
        vm.Undo();
        Assert.Equal(2, vm.Items.Count);
        Assert.Equal("早的", f.Services.Excerpts.Get(a)!.Body);
    }

    [Fact]
    public void Split_selection_creates_new_excerpt()
    {
        using var f = new LibraryFixture();
        var a = f.Add("留下的\n\n拆走的");
        var vm = f.Open();
        f.Click(a);
        vm.Detail.SplitSelection("留下的\n\n".Length, "拆走的".Length);
        Assert.Equal(2, vm.Items.Count);
        Assert.Equal("拆走的", vm.Detail.Body);
        Assert.Equal("留下的", f.Services.Excerpts.Get(a)!.Body);
        vm.Undo();
        Assert.Single(vm.Items);
        Assert.Equal("留下的\n\n拆走的", f.Services.Excerpts.Get(a)!.Body);
    }

    [Fact]
    public void Detail_opens_in_rich_view_and_can_switch_to_source()
    {
        using var f = new LibraryFixture();
        var a = f.Add("**排好版**的正文");
        var vm = f.Open();
        f.Click(a);
        Assert.False(vm.Detail.IsSourceMode);
        vm.Detail.ToggleSourceModeCommand.Execute(null);
        Assert.True(vm.Detail.IsSourceMode);
        vm.Detail.ToggleSourceModeCommand.Execute(null);
        Assert.False(vm.Detail.IsSourceMode);

        // 新备忘也是排版视图
        vm.NewMemoCommand.Execute(null);
        Assert.False(vm.Detail.IsSourceMode);
    }

    [Fact]
    public void Very_long_body_stays_in_source_mode()
    {
        using var f = new LibraryFixture();
        var a = f.Add(new string('长', DetailViewModel.RichEditLimit + 1));
        var vm = f.Open();
        f.Click(a);
        Assert.True(vm.Detail.IsSourceMode);
        vm.Detail.ToggleSourceModeCommand.Execute(null);
        Assert.True(vm.Detail.IsSourceMode);
    }

    [Fact]
    public void Splitting_from_rich_editor_uses_given_texts()
    {
        using var f = new LibraryFixture();
        var a = f.Add("# 标题\n\n留下的\n\n拆走的");
        var vm = f.Open();
        f.Click(a);
        vm.Detail.SplitSelection("# 标题\n\n留下的", "拆走的");
        Assert.Equal(2, vm.Items.Count);
        Assert.Equal("# 标题\n\n留下的", f.Services.Excerpts.Get(a)!.Body);
        vm.Undo();
        Assert.Equal("# 标题\n\n留下的\n\n拆走的", f.Services.Excerpts.Get(a)!.Body);
    }

    [Fact]
    public void Old_texts_changed_by_new_rules_can_keep_their_look()
    {
        using var f = new LibraryFixture();
        var heading = f.Add("# 不是标题\n普通");
        var star = f.Add("那是 *重点* 吧");
        var plain = f.Add("**加粗**和 #话题");
        var before = f.Services.Excerpts.Get(heading)!.UpdatedAt;
        var vm = f.Open();
        vm.CheckMarkupRules();
        Assert.True(vm.MarkupNoticeVisible);
        Assert.Contains("2 条", vm.MarkupNoticeText);

        vm.KeepOldMarkupCommand.Execute(null);
        Assert.False(vm.MarkupNoticeVisible);
        Assert.Equal(Core.Settings.AppSettings.CurrentMarkupRules, f.Services.Settings.MarkupRulesVersion);
        Assert.Equal("\\# 不是标题\n普通", f.Services.Excerpts.Get(heading)!.Body);
        Assert.Equal("那是 \\*重点\\* 吧", f.Services.Excerpts.Get(star)!.Body);
        Assert.Equal("**加粗**和 #话题", f.Services.Excerpts.Get(plain)!.Body);
        // "修改于"不变
        Assert.Equal(before, f.Services.Excerpts.Get(heading)!.UpdatedAt);
        vm.Undo();
        Assert.Equal("# 不是标题\n普通", f.Services.Excerpts.Get(heading)!.Body);

        // 已经处理过：不再提示
        vm.CheckMarkupRules();
        Assert.False(vm.MarkupNoticeVisible);
    }

    [Fact]
    public void Accepting_new_rules_changes_nothing()
    {
        using var f = new LibraryFixture();
        var heading = f.Add("# 标题");
        var vm = f.Open();
        vm.CheckMarkupRules();
        Assert.True(vm.MarkupNoticeVisible);
        vm.AcceptNewMarkupCommand.Execute(null);
        Assert.False(vm.MarkupNoticeVisible);
        Assert.Equal("# 标题", f.Services.Excerpts.Get(heading)!.Body);
        Assert.Equal(Core.Settings.AppSettings.CurrentMarkupRules, f.Services.Settings.MarkupRulesVersion);
    }

    [Fact]
    public void Saving_flushes_pending_editor_changes_first()
    {
        using var f = new LibraryFixture();
        var a = f.Add("原文");
        var vm = f.Open();
        f.Click(a);
        vm.Detail.FlushPendingEdits = () => vm.Detail.Body = "编辑器里还没写回的";
        Assert.True(vm.Detail.FlushAutoSave());
        Assert.Equal("编辑器里还没写回的", f.Services.Excerpts.Get(a)!.Body);
    }

    [Fact]
    public void New_memo_in_review_view_joins_review()
    {
        using var f = new LibraryFixture();
        var vm = f.Open();
        vm.TrySelectNav(f.Nav(NavKind.Review));
        vm.NewMemoCommand.Execute(null);
        vm.Detail.Body = "复习用的备忘";
        Assert.True(vm.Detail.FlushAutoSave());
        Assert.True(f.Services.Reviews.Contains(vm.Detail.CurrentId!.Value));
        Assert.Single(vm.Items);
    }

    [Fact]
    public void Dropping_excerpts_on_review_adds_them()
    {
        using var f = new LibraryFixture();
        var a = f.Add("甲");
        var vm = f.Open();
        vm.DropExcerpts([a], f.Nav(NavKind.Review));
        Assert.True(f.Services.Reviews.Contains(a));
    }

    [Fact]
    public void Tag_menu_adds_tag_to_review()
    {
        using var f = new LibraryFixture();
        f.Add("甲", tags: "背诵");
        f.Add("乙", tags: "背诵");
        f.Add("丙");
        var vm = f.Open();
        vm.TagMenu(f.Nav(NavKind.Tag, "背诵"))[0].Run();
        Assert.Equal(2, f.Services.Reviews.Count());
    }

    [Fact]
    public void Body_only_autosave_updates_the_row_in_place()
    {
        using var f = new LibraryFixture();
        var a = f.Add("原来的正文", tags: "甲");
        f.Add("另一条");
        var vm = f.Open();
        f.Click(a);
        var rows = vm.Items;
        var row = rows.Single(r => r.Id == a);
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.Detail.Body = "改过的**正文**";
        Assert.True(vm.Detail.FlushAutoSave());
        Assert.Same(rows, vm.Items);              // 没有重建整个列表
        Assert.Equal("改过的正文", row.Preview);
        Assert.Contains(string.Empty, changed);

        // 改了标签：侧栏数量会变，整体刷新
        vm.Detail.Tags = "甲 乙";
        Assert.True(vm.Detail.FlushAutoSave());
        Assert.NotSame(rows, vm.Items);
        Assert.Contains(vm.NavItems, n => n is { Kind: NavKind.Tag, Name: "乙" });
    }

    [Fact]
    public void Hidden_library_refreshes_once_when_shown_again()
    {
        using var f = new LibraryFixture();
        f.Add("甲");
        var vm = f.Open();
        vm.IsShown = false;
        f.Add("乙");
        f.Services.NotifyDataChanged();
        Assert.Single(vm.Items);          // 藏着的时候不刷新
        vm.IsShown = true;
        Assert.Equal(2, vm.Items.Count);  // 显示出来时补一次
    }

    [Fact]
    public void Palette_offers_review_actions()
    {
        using var f = new LibraryFixture();
        var a = f.Add("甲");
        var vm = f.Open();
        f.Click(a);
        vm.Palette.Open();
        vm.Palette.Query = "kshg";   // 开始回顾
        Assert.Contains(vm.Palette.Results, r => r.Title.StartsWith("开始回顾", StringComparison.Ordinal));
        vm.Palette.Query = "加入回顾";
        Assert.Contains(vm.Palette.Results, r => r.Title == "加入回顾");
    }
}
