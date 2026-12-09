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
}
