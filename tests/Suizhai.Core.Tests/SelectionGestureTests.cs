using Suizhai.Core.Selection;

namespace Suizhai.Core.Tests;

public class SelectionGestureTests
{
    static SelectionGesture? Click(SelectionGestureDetector d, int x, int y, long t, CursorKind c = CursorKind.Text)
    {
        d.MouseDown(x, y, t, c);
        return d.MouseUp(x, y, t + 80);
    }

    [Fact]
    public void Drag_with_text_cursor_is_selection()
    {
        var d = new SelectionGestureDetector();
        d.MouseDown(100, 100, 0, CursorKind.Text);
        Assert.Equal(SelectionGesture.Drag, d.MouseUp(180, 104, 400));
    }

    [Fact]
    public void Drag_with_custom_cursor_is_selection()
    {
        var d = new SelectionGestureDetector();
        d.MouseDown(100, 100, 0, CursorKind.Other);
        Assert.Equal(SelectionGesture.Drag, d.MouseUp(100, 140, 400));
    }

    [Fact]
    public void Drag_with_arrow_cursor_is_ignored()
    {
        // 拖动窗口标题栏、拖文件、框选桌面图标
        var d = new SelectionGestureDetector();
        d.MouseDown(100, 100, 0, CursorKind.Pointer);
        Assert.Null(d.MouseUp(400, 300, 400));
    }

    [Fact]
    public void Small_movement_is_a_click_not_a_drag()
    {
        var d = new SelectionGestureDetector();
        d.MouseDown(100, 100, 0, CursorKind.Text);
        Assert.Null(d.MouseUp(104, 103, 100));
    }

    [Fact]
    public void Double_and_triple_click()
    {
        var d = new SelectionGestureDetector();
        Assert.Null(Click(d, 50, 50, 0));
        Assert.Equal(SelectionGesture.DoubleClick, Click(d, 51, 50, 200));
        Assert.Equal(SelectionGesture.TripleClick, Click(d, 51, 51, 400));
    }

    [Fact]
    public void Slow_or_distant_clicks_are_not_double_click()
    {
        var d = new SelectionGestureDetector();
        Click(d, 50, 50, 0);
        Assert.Null(Click(d, 50, 50, 900));
        Assert.Null(Click(d, 90, 50, 1000));
    }

    [Fact]
    public void Double_click_on_arrow_cursor_is_ignored()
    {
        // 双击标题栏最大化、双击打开文件
        var d = new SelectionGestureDetector();
        Click(d, 50, 50, 0, CursorKind.Pointer);
        Assert.Null(Click(d, 50, 50, 200, CursorKind.Pointer));
    }

    [Fact]
    public void Disabled_triggers_return_nothing()
    {
        var d = new SelectionGestureDetector { DetectDrag = false, DetectMultiClick = false };
        d.MouseDown(0, 0, 0, CursorKind.Text);
        Assert.Null(d.MouseUp(100, 0, 300));
        Click(d, 10, 10, 1000);
        Assert.Null(Click(d, 10, 10, 1200));
    }

    [Fact]
    public void Drag_breaks_click_sequence_and_reset_clears_state()
    {
        var d = new SelectionGestureDetector();
        Click(d, 50, 50, 0);
        d.MouseDown(50, 50, 100, CursorKind.Text);
        Assert.Equal(SelectionGesture.Drag, d.MouseUp(150, 50, 300));
        Assert.Null(Click(d, 150, 50, 400));

        Click(d, 10, 10, 2000);
        d.Reset();
        Assert.Null(Click(d, 10, 10, 2100));
        Assert.Null(d.MouseUp(10, 10, 2200));
    }

    [Fact]
    public void Drag_starting_from_margin_or_selected_text_into_text_is_recognized()
    {
        var d = new SelectionGestureDetector();
        d.MouseDown(100, 100, 0, CursorKind.Pointer);
        Assert.Equal(SelectionGesture.Drag, d.MouseUp(220, 100, 300, CursorKind.Text));
        Assert.Equal(CursorKind.Text, d.EffectiveCursor);
        Assert.Equal(100, d.DownX);
        Assert.Equal(100, d.DownY);
    }

    [Fact]
    public void Drag_from_left_margin_across_text_to_right_margin_is_recognized()
    {
        var d = new SelectionGestureDetector();
        d.MouseDown(80, 100, 0, CursorKind.Pointer);
        d.NoteDragCursor(CursorKind.Text);
        Assert.Equal(SelectionGesture.Drag, d.MouseUp(320, 100, 350, CursorKind.Pointer));
        Assert.Equal(CursorKind.Text, d.EffectiveCursor);
    }

    [Fact]
    public void Drag_with_vanished_cursor_that_becomes_text_skips_uia_gate()
    {
        var d = new SelectionGestureDetector();
        d.MouseDown(100, 100, 0, CursorKind.Hidden);
        Assert.Equal(SelectionGesture.Drag, d.MouseUp(220, 100, 300, CursorKind.Text));
        Assert.Equal(CursorKind.Text, d.EffectiveCursor);
    }

    [Fact]
    public void Drag_with_vanished_cursor_onto_pointer_or_pointer_to_custom_is_ignored()
    {
        // 打完字光标隐藏时立刻拖滚动条/窗口标题栏，或拖文件出现自定义拖拽光标：均不得误弹
        var d = new SelectionGestureDetector();
        d.MouseDown(100, 100, 0, CursorKind.Hidden);
        Assert.Null(d.MouseUp(220, 100, 300, CursorKind.Pointer));

        d.MouseDown(100, 100, 1000, CursorKind.Pointer);
        Assert.Null(d.MouseUp(220, 100, 1300, CursorKind.Other));
    }

    [Fact]
    public void Drag_starting_on_custom_ibeam_and_ending_in_margin_stays_uia_verified()
    {
        var d = new SelectionGestureDetector();
        d.MouseDown(100, 100, 0, CursorKind.Other);
        Assert.Equal(SelectionGesture.Drag, d.MouseUp(220, 100, 300, CursorKind.Pointer));
        Assert.Equal(CursorKind.Other, d.EffectiveCursor);
    }

    [Fact]
    public void Double_click_starting_on_selected_text_still_recognizes_second_click()
    {
        // 第一次点击落在已选文本上（箭头光标）清除旧选区，第二次点击落回文本光标，应识别为双击
        var d = new SelectionGestureDetector();
        d.MouseDown(50, 50, 0, CursorKind.Pointer);
        Assert.Null(d.MouseUp(50, 50, 60, CursorKind.Text));
        d.MouseDown(51, 50, 180, CursorKind.Text);
        Assert.Equal(SelectionGesture.DoubleClick, d.MouseUp(51, 50, 240, CursorKind.Text));
        Assert.Equal(CursorKind.Text, d.EffectiveCursor);
    }

    [Fact]
    public void HookHealthMonitor_detects_silent_drop_and_respects_uipi_and_cooldown()
    {
        var monitor = new HookHealthMonitor(missedThreshold: 2, cooldownMs: 15_000);

        // 首次初始化不触发
        Assert.False(monitor.Check(100, 100, lastHookTick: 1000, nowTick: 1000, skipCheck: false));
        // 正常移动且钩子时间戳推进：健康
        Assert.False(monitor.Check(150, 100, lastHookTick: 3500, nowTick: 4000, skipCheck: false));
        // 停在原地不动：不触发
        Assert.False(monitor.Check(150, 100, lastHookTick: 3500, nowTick: 7000, skipCheck: false));
        // 管理员窗口（UIPI 阻断低级钩子）上移动：跳过且清零计数
        Assert.False(monitor.Check(200, 100, lastHookTick: 3500, nowTick: 10000, skipCheck: true));
        // 普通窗口上连续 2 次移动且钩子时间戳纹丝不动：判定静默脱钩
        Assert.False(monitor.Check(250, 100, lastHookTick: 3500, nowTick: 13000, skipCheck: false));
        Assert.True(monitor.Check(300, 100, lastHookTick: 3500, nowTick: 16000, skipCheck: false));
        // 冷却期内即使继续移动也不反复重装
        Assert.False(monitor.Check(350, 100, lastHookTick: 3500, nowTick: 19000, skipCheck: false));
        Assert.False(monitor.Check(400, 100, lastHookTick: 3500, nowTick: 22000, skipCheck: false));
        // 超过冷却期后再满足阈值才再次恢复
        Assert.True(monitor.Check(450, 100, lastHookTick: 3500, nowTick: 32000, skipCheck: false));
    }
}
