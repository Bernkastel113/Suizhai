using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Suizhai.Core.Search;

namespace Suizhai.Ui.Editor;

/// <summary>正文为空时显示的灰色提示文字。</summary>
internal sealed class PlaceholderAdorner : Adorner
{
    readonly MarkupEditor _editor;

    public PlaceholderAdorner(MarkupEditor editor) : base(editor)
    {
        _editor = editor;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(_editor.Placeholder) || _editor.IsReadOnly || !_editor.IsEmpty) return;
        var brush = _editor.TryFindResource("MutedBrush") as Brush ?? Brushes.Gray;
        var text = new FormattedText(_editor.Placeholder, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(_editor.Document.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            _editor.Document.FontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(10, _editor.ActualWidth - 40),
            MaxTextHeight = Math.Max(10, _editor.ActualHeight - 20),
        };
        var origin = _editor.Document.ContentStart.GetCharacterRect(LogicalDirection.Forward);
        dc.DrawText(text, origin.IsEmpty ? new Point(16, 12) : new Point(origin.Left, origin.Top));
    }
}

/// <summary>
/// 在编辑器上方画"荧光笔"：标出搜索词在正文里的每一处命中，当前那一处颜色更深。
/// 不改文字的底色（底色是"划重点"格式），用装饰层按文字位置画半透明色块；只画看得见的部分。
/// </summary>
internal sealed class RichMatchHighlighter : Adorner
{
    readonly MarkupEditor _editor;
    readonly DispatcherTimer _recompute;
    IReadOnlyList<string> _terms = [];
    List<(TextPointer Start, TextPointer End)> _matches = [];
    Color _marker;
    Brush _fill = null!;
    Brush _currentFill = null!;
    Pen _currentPen = null!;

    public event Action? MatchesChanged;

    public int Current { get; private set; } = -1;
    public int Count => _matches.Count;

    public RichMatchHighlighter(MarkupEditor editor) : base(editor)
    {
        _editor = editor;
        IsHitTestVisible = false;
        _recompute = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        _recompute.Tick += (_, _) =>
        {
            _recompute.Stop();
            Recompute(keepCurrent: true);
        };
        editor.TextChanged += (_, _) =>
        {
            if (_terms.Count == 0) return;
            _recompute.Stop();
            _recompute.Start();
        };
        editor.SizeChanged += (_, _) => InvalidateVisual();
        editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => InvalidateVisual()));
    }

    void UpdateBrushes()
    {
        var marker = (_editor.TryFindResource("MarkerBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0xE9, 0xA2, 0x3B);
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

    public void SetQuery(string query)
    {
        _terms = SearchQuery.SplitTerms(query);
        Current = -1;
        Recompute(keepCurrent: false);
    }

    /// <summary>按段落找命中（搜索词不跨段落）：把段落里各段文字连起来找，再换算回位置。</summary>
    public void Recompute(bool keepCurrent)
    {
        var matches = new List<(TextPointer, TextPointer)>();
        if (_terms.Count > 0)
        {
            foreach (var p in Paragraphs(_editor.Document.Blocks))
            {
                var runs = new List<(Run Run, int Offset)>();
                var flat = new System.Text.StringBuilder();
                CollectRuns(p.Inlines, runs, flat);
                var text = flat.ToString();
                if (text.Length == 0) continue;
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
                    if (PointerAt(runs, start, forward: true) is { } a && PointerAt(runs, i, forward: false) is { } b) matches.Add((a, b));
                }
            }
        }
        _matches = matches;
        Current = keepCurrent ? Math.Min(Current, _matches.Count - 1) : -1;
        InvalidateVisual();
        MatchesChanged?.Invoke();
    }

    static IEnumerable<Paragraph> Paragraphs(BlockCollection blocks)
    {
        foreach (var block in blocks)
        {
            if (block is Paragraph p) yield return p;
            else if (block is List l)
                foreach (var item in l.ListItems)
                foreach (var inner in Paragraphs(item.Blocks))
                    yield return inner;
            else if (block is Section s)
                foreach (var inner in Paragraphs(s.Blocks))
                    yield return inner;
        }
    }

    static void CollectRuns(InlineCollection inlines, List<(Run, int)> runs, System.Text.StringBuilder flat)
    {
        foreach (var inline in inlines)
        {
            if (inline is Run run)
            {
                runs.Add((run, flat.Length));
                flat.Append(run.Text);
            }
            else if (inline is LineBreak) flat.Append('\n');
            else if (inline is Span span) CollectRuns(span.Inlines, runs, flat);
        }
    }

    /// <summary>连起来的文字里第 index 个字的位置。forward：取下一个字开头（起点）还是上一个字结尾（终点）。</summary>
    static TextPointer? PointerAt(List<(Run Run, int Offset)> runs, int index, bool forward)
    {
        for (var r = 0; r < runs.Count; r++)
        {
            var (run, offset) = runs[r];
            var end = offset + run.Text.Length;
            if (forward ? index >= offset && index < end : index > offset && index <= end)
                return run.ContentStart.GetPositionAtOffset(index - offset);
        }
        return null;
    }

    public bool Go(int delta)
    {
        if (_matches.Count == 0) return false;
        Current = Current < 0
            ? delta > 0 ? FirstAfterCaret() : _matches.Count - 1
            : ((Current + delta) % _matches.Count + _matches.Count) % _matches.Count;
        var (start, end) = _matches[Current];
        _editor.Selection.Select(start, start);
        Reveal(start);
        InvalidateVisual();
        MatchesChanged?.Invoke();
        return true;
    }

    int FirstAfterCaret()
    {
        var caret = _editor.CaretPosition;
        var i = _matches.FindIndex(m => m.Start.CompareTo(caret) >= 0);
        return i >= 0 ? i : 0;
    }

    /// <summary>不在眼前就滚过去，放在视野上方三分之一处。</summary>
    void Reveal(TextPointer p)
    {
        _editor.UpdateLayout();
        var rect = p.GetCharacterRect(LogicalDirection.Forward);
        if (rect.IsEmpty) return;
        if (rect.Top >= 0 && rect.Bottom <= _editor.ViewportHeight) return;
        _editor.ScrollToVerticalOffset(Math.Max(0, _editor.VerticalOffset + rect.Top - _editor.ViewportHeight / 3));
    }

    public void RevealFirstIfHidden()
    {
        if (_matches.Count == 0 || Current >= 0) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_matches.Count == 0 || Current >= 0) return;
            _editor.UpdateLayout();
            var rect = _matches[0].Start.GetCharacterRect(LogicalDirection.Forward);
            if (!rect.IsEmpty && rect.Bottom > _editor.ViewportHeight) Go(1);
        }, DispatcherPriority.Background);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_matches.Count == 0) return;
        UpdateBrushes();
        var viewport = new Rect(0, 0, _editor.ActualWidth, _editor.ActualHeight);
        dc.PushClip(new RectangleGeometry(viewport));
        for (var m = 0; m < _matches.Count; m++)
        {
            var (start, end) = _matches[m];
            var first = start.GetCharacterRect(LogicalDirection.Forward);
            if (first.IsEmpty || first.Top > viewport.Bottom) continue;
            var last = end.GetCharacterRect(LogicalDirection.Backward);
            if (!last.IsEmpty && last.Bottom < viewport.Top) continue;
            var isCurrent = m == Current;
            foreach (var rect in RectsFor(start, end))
            {
                dc.DrawRoundedRectangle(isCurrent ? _currentFill : _fill, null, rect, 2, 2);
                if (isCurrent) dc.DrawLine(_currentPen, rect.BottomLeft, rect.BottomRight);
            }
        }
        dc.Pop();
    }

    /// <summary>一段文字可能折到好几行：逐字取位置，同一行的连成一块。</summary>
    static IEnumerable<Rect> RectsFor(TextPointer start, TextPointer end)
    {
        Rect? run = null;
        for (var p = start; p is not null && p.CompareTo(end) < 0;)
        {
            var next = p.GetNextInsertionPosition(LogicalDirection.Forward);
            if (next is null || next.CompareTo(end) > 0) break;
            var lead = p.GetCharacterRect(LogicalDirection.Forward);
            var trail = next.GetCharacterRect(LogicalDirection.Backward);
            p = next;
            if (lead.IsEmpty || trail.IsEmpty || Math.Abs(lead.Top - trail.Top) > 1) continue;
            var ch = new Rect(new Point(Math.Min(lead.Left, trail.Left), lead.Top), new Point(Math.Max(lead.Left, trail.Left), lead.Bottom));
            if (run is { } r && Math.Abs(r.Top - ch.Top) < 0.5 && ch.Left <= r.Right + 1) run = Rect.Union(r, ch);
            else
            {
                if (run is { } done) yield return done;
                run = ch;
            }
        }
        if (run is { } final) yield return final;
    }
}
