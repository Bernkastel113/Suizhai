namespace Suizhai.Core.Selection;

/// <summary>鼠标操作时的光标形状。</summary>
public enum CursorKind
{
    /// <summary>文本光标（I 形），通常表示在可选中的文字上。</summary>
    Text,

    /// <summary>箭头、手形、调整大小等明确不是选字的光标。</summary>
    Pointer,

    /// <summary>程序自绘的光标，无法判断，需要进一步确认是否有选区。</summary>
    Other,

    /// <summary>系统当前隐藏了光标（例如打字触发“键入时隐藏指针”）。</summary>
    Hidden,
}

public enum SelectionGesture { Drag, DoubleClick, TripleClick }

/// <summary>
/// 根据左键按下、拖动与松开的位置、时间和光标形状，判断用户是不是刚选中了文字。
/// 拖动窗口、拖文件、拉滚动条、点按钮时全程为箭头或手形，这类操作直接排除；
/// 从行首留白或已选文本起手、拖过文字后松手的操作仍会被正确识别。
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
    CursorKind _effectiveCursor;
    bool _isDown;
    bool _sawTextDuringDrag;
    int _clickCount;

    /// <summary>最近一次按下左键时的屏幕坐标（物理像素）。</summary>
    public int DownX => _downX;
    public int DownY => _downY;

    /// <summary>最近一次按下左键时的光标形状。</summary>
    public CursorKind LastDownCursor => _downCursor;

    /// <summary>最近一次识别出手势的综合光标类型（过程或起止任意时刻见到文本光标即为 Text，否则为 Other）。</summary>
    public CursorKind EffectiveCursor => _effectiveCursor;

    public void MouseDown(int x, int y, long time, CursorKind cursor)
    {
        var sameSpot = Math.Abs(x - _downX) <= DoubleClickDistance && Math.Abs(y - _downY) <= DoubleClickDistance;
        _clickCount = _downTime != long.MinValue && time - _downTime <= DoubleClickTime && sameSpot ? _clickCount + 1 : 1;
        (_downX, _downY, _downTime, _downCursor, _isDown, _sawTextDuringDrag) = (x, y, time, cursor, true, cursor == CursorKind.Text);
    }

    /// <summary>拖动过程中采样到文本光标时记录，兼容从行首留白拖到行尾留白的选字手势。</summary>
    public void NoteDragCursor(CursorKind cursor)
    {
        if (_isDown && cursor == CursorKind.Text) _sawTextDuringDrag = true;
    }

    /// <summary>松开左键。识别为选字操作时返回操作类型，否则返回 null。</summary>
    public SelectionGesture? MouseUp(int x, int y, long time, CursorKind? upCursor = null)
    {
        if (!_isDown) return null;
        _isDown = false;

        var up = upCursor ?? _downCursor;
        var hasText = _sawTextDuringDrag || _downCursor == CursorKind.Text || up == CursorKind.Text;
        // 起手是箭头/手形/缩放且全程未见到文本光标，或隐藏态起手落在明确的非文本指针上：直接排除
        var clearlyPointer = _downCursor == CursorKind.Pointer
            || (_downCursor == CursorKind.Hidden && up == CursorKind.Pointer);
        if (!hasText && clearlyPointer) return null;
        _effectiveCursor = hasText ? CursorKind.Text : CursorKind.Other;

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
        _sawTextDuringDrag = false;
        _clickCount = 0;
        _downTime = long.MinValue;
    }
}
