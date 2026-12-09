namespace Suizhai.Core.Selection;

/// <summary>按下鼠标时的光标形状。</summary>
public enum CursorKind
{
    /// <summary>文本光标（I 形），通常表示在可选中的文字上。</summary>
    Text,

    /// <summary>箭头、手形、调整大小等明确不是选字的光标。</summary>
    Pointer,

    /// <summary>程序自绘的光标，无法判断，按可能是文字处理。</summary>
    Other,
}

public enum SelectionGesture { Drag, DoubleClick, TripleClick }

/// <summary>
/// 根据左键按下、松开的位置、时间和光标形状，判断用户是不是刚选中了文字。
/// 拖动窗口、拖文件、点按钮时光标是箭头或手形，这类操作直接排除。
/// 坐标为屏幕物理像素，时间为毫秒。
/// </summary>
public sealed class SelectionGestureDetector
{
    public bool DetectDrag { get; set; } = true;
    public bool DetectMultiClick { get; set; } = true;

    /// <summary>移动超过这个距离（像素）才算拖选。</summary>
    public int DragThreshold { get; set; } = 8;

    public int DoubleClickTime { get; set; } = 500;
    public int DoubleClickDistance { get; set; } = 6;

    int _downX, _downY;
    long _downTime = long.MinValue;
    CursorKind _downCursor;
    bool _isDown;
    int _clickCount;

    /// <summary>最近一次按下左键时的光标形状。</summary>
    public CursorKind LastDownCursor => _downCursor;

    public void MouseDown(int x, int y, long time, CursorKind cursor)
    {
        var sameSpot = Math.Abs(x - _downX) <= DoubleClickDistance && Math.Abs(y - _downY) <= DoubleClickDistance;
        _clickCount = _downTime != long.MinValue && time - _downTime <= DoubleClickTime && sameSpot ? _clickCount + 1 : 1;
        (_downX, _downY, _downTime, _downCursor, _isDown) = (x, y, time, cursor, true);
    }

    /// <summary>松开左键。识别为选字操作时返回操作类型，否则返回 null。</summary>
    public SelectionGesture? MouseUp(int x, int y, long time)
    {
        if (!_isDown) return null;
        _isDown = false;
        if (_downCursor == CursorKind.Pointer) return null;

        var dx = x - _downX;
        var dy = y - _downY;
        if (dx * dx + dy * dy >= DragThreshold * DragThreshold)
        {
            // 拖选之后不再参与连击计数
            _clickCount = 0;
            _downTime = long.MinValue;
            return DetectDrag ? SelectionGesture.Drag : null;
        }

        if (!DetectMultiClick) return null;
        return _clickCount switch
        {
            2 => SelectionGesture.DoubleClick,
            >= 3 => SelectionGesture.TripleClick,
            _ => null,
        };
    }

    /// <summary>右键、滚轮等其他操作会打断连击。</summary>
    public void Reset()
    {
        _isDown = false;
        _clickCount = 0;
        _downTime = long.MinValue;
    }
}
