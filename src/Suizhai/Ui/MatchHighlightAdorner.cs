using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Suizhai.Core.Search;

namespace Suizhai.Ui;

/// <summary>
/// 在 TextBox 上方画"荧光笔"：标出搜索词在正文里的每一处命中，当前那一处颜色更深。
/// TextBox 本身不支持部分文字的底色，所以用装饰层按字符位置画半透明色块；
/// 只画可见的几行，滚动、改字、改大小时重画。
/// </summary>
public sealed class MatchHighlightAdorner : Adorner
{
    readonly TextBox _box;
    Color _marker;
    Brush _fill = null!;
    Brush _currentFill = null!;
    Pen _currentPen = null!;
    List<(int Start, int Length)> _matches = [];
    IReadOnlyList<string> _terms = [];

    /// <summary>命中位置变化（数量或当前项）时触发，用来更新"第几处"提示。</summary>
    public event Action? MatchesChanged;

    public int Current { get; private set; } = -1;
    public int Count => _matches.Count;

    MatchHighlightAdorner(TextBox box) : base(box)
    {
        _box = box;
        IsHitTestVisible = false;
        UpdateBrushes();

        box.TextChanged += (_, _) => Recompute(keepCurrent: true);
        box.SizeChanged += (_, _) => InvalidateVisual();
        box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => InvalidateVisual()));
    }

    /// <summary>按当前主题的琥珀色生成画刷；换主题后颜色变了才重新生成。</summary>
    void UpdateBrushes()
    {
        var marker = (_box.TryFindResource("MarkerBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0xE9, 0xA2, 0x3B);
        if (_fill is not null && marker == _marker) return;
        _marker = marker;
        _fill = Freeze(new SolidColorBrush(Color.FromArgb(0x55, marker.R, marker.G, marker.B)));
        _currentFill = Freeze(new SolidColorBrush(Color.FromArgb(0x99, marker.R, marker.G, marker.B)));
        _currentPen = new Pen(Freeze(new SolidColorBrush(marker)), 2);
        _currentPen.Freeze();
    }

    static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }

    /// <summary>给 TextBox 装上（装过就返回已有的）。需要在窗口加载、有装饰层之后调用。</summary>
    public static MatchHighlightAdorner? Attach(TextBox box)
    {
        var layer = AdornerLayer.GetAdornerLayer(box);
        if (layer is null) return null;
        if (layer.GetAdorners(box)?.OfType<MatchHighlightAdorner>().FirstOrDefault() is { } existing) return existing;
        var adorner = new MatchHighlightAdorner(box);
        layer.Add(adorner);
        return adorner;
    }

    /// <summary>设置搜索词（和搜索规则一样按空白拆词、忽略大小写）。</summary>
    public void SetQuery(string query)
    {
        _terms = SearchQuery.SplitTerms(query);
        Current = -1;
        Recompute(keepCurrent: false);
    }

    void Recompute(bool keepCurrent)
    {
        var text = _box.Text;
        var marks = new List<(int, int)>();
        if (_terms.Count > 0 && text.Length > 0)
        {
            // 标出所有命中区间并合并重叠、相邻的部分
            var hit = new bool[text.Length];
            foreach (var term in _terms)
                for (var i = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); i >= 0;
                     i = text.IndexOf(term, i + Math.Max(1, term.Length), StringComparison.OrdinalIgnoreCase))
                    for (var k = i; k < i + term.Length && k < text.Length; k++) hit[k] = true;
            for (var i = 0; i < text.Length;)
            {
                if (!hit[i]) { i++; continue; }
                var start = i;
                while (i < text.Length && hit[i]) i++;
                marks.Add((start, i - start));
            }
        }
        _matches = marks;
        // 改字后命中可能变少：当前项超出范围就落到最后一处
        Current = keepCurrent ? Math.Min(Current, _matches.Count - 1) : -1;
        InvalidateVisual();
        MatchesChanged?.Invoke();
    }

    /// <summary>跳到下一处（delta = 1）或上一处（delta = -1），滚动到那一行并把光标放过去。</summary>
    public bool Go(int delta)
    {
        if (_matches.Count == 0) return false;
        Current = Current < 0
            ? delta > 0 ? FirstAfterCaret() : _matches.Count - 1
            : ((Current + delta) % _matches.Count + _matches.Count) % _matches.Count;
        var (start, _) = _matches[Current];
        _box.CaretIndex = start;
        var line = _box.GetLineIndexFromCharacterIndex(start);
        if (line >= 0 && _box.LineCount > 0)
        {
            var first = _box.GetFirstVisibleLineIndex();
            var last = Math.Min(_box.GetLastVisibleLineIndex(), _box.LineCount - 1);
            if (line <= first || line >= last)
            {
                // 先滚到能看见这一行，再把它挪到视野上方三分之一处，而不是贴着边
                _box.ScrollToLine(line);
                _box.UpdateLayout();
                var rect = _box.GetRectFromCharacterIndex(start);
                if (!rect.IsEmpty) _box.ScrollToVerticalOffset(Math.Max(0, _box.VerticalOffset + rect.Top - _box.ViewportHeight / 3));
            }
        }
        InvalidateVisual();
        MatchesChanged?.Invoke();
        return true;
    }

    int FirstAfterCaret()
    {
        var caret = _box.CaretIndex;
        var i = _matches.FindIndex(m => m.Start >= caret);
        return i >= 0 ? i : 0;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_matches.Count == 0 || _box.Text.Length == 0) return;
        UpdateBrushes();
        // 滚动、排版进行到一半时，可见行号可能超出实际行数，先夹到范围内
        var lineCount = _box.LineCount;
        if (lineCount <= 0) return;
        var firstLine = Math.Clamp(_box.GetFirstVisibleLineIndex(), 0, lineCount - 1);
        var lastLine = Math.Clamp(_box.GetLastVisibleLineIndex(), firstLine, lineCount - 1);
        if (_box.GetFirstVisibleLineIndex() < 0 || _box.GetLastVisibleLineIndex() < 0) return;
        var from = _box.GetCharacterIndexFromLineIndex(firstLine);
        var to = _box.GetCharacterIndexFromLineIndex(lastLine) + _box.GetLineLength(lastLine);

        // 只在文字的可见区域里画，避免盖到边框、内边距外和滚动条上
        var viewport = new Rect(0, 0, _box.ActualWidth, _box.ActualHeight);
        if (_box.Template?.FindName("PART_ContentHost", _box) is ScrollViewer host && host.IsLoaded)
        {
            var origin = host.TranslatePoint(new Point(0, 0), _box);
            viewport = new Rect(origin, new Size(host.ViewportWidth, host.ViewportHeight));
        }
        dc.PushClip(new RectangleGeometry(viewport));

        for (var m = 0; m < _matches.Count; m++)
        {
            var (start, length) = _matches[m];
            if (start + length < from || start > to) continue;
            var isCurrent = m == Current;
            foreach (var rect in RectsFor(start, length))
            {
                // 只露出一半的行，TextBox 不画文字，这里也不画色块
                if (rect.Top < viewport.Top - 1 || rect.Bottom > viewport.Bottom + 1) continue;
                dc.DrawRoundedRectangle(isCurrent ? _currentFill : _fill, null, rect, 2, 2);
                if (isCurrent) dc.DrawLine(_currentPen, rect.BottomLeft, rect.BottomRight);
            }
        }
        dc.Pop();
    }

    /// <summary>一段文字可能折到好几行：逐个字符取位置，同一行的连成一块。</summary>
    IEnumerable<Rect> RectsFor(int start, int length)
    {
        Rect? run = null;
        for (var k = start; k < start + length; k++)
        {
            if (_box.Text[k] is '\n' or '\r') continue;
            var lead = _box.GetRectFromCharacterIndex(k);
            var trail = _box.GetRectFromCharacterIndex(k, trailingEdge: true);
            if (lead.IsEmpty || trail.IsEmpty) continue;
            var ch = new Rect(new Point(Math.Min(lead.Left, trail.Left), lead.Top), new Point(Math.Max(lead.Left, trail.Left), lead.Bottom));
            if (run is { } r && Math.Abs(r.Top - ch.Top) < 0.5 && ch.Left <= r.Right + 1)
                run = Rect.Union(r, ch);
            else
            {
                if (run is { } done) yield return done;
                run = ch;
            }
        }
        if (run is { } last) yield return last;
    }
}
