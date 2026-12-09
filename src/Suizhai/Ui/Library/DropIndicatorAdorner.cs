using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Suizhai.Library;

namespace Suizhai.Ui;

/// <summary>拖动分类时的落点提示：前面 / 后面画一条琥珀色的线，放进去时画一个框。</summary>
internal sealed class DropIndicatorAdorner : Adorner
{
    readonly AdornerLayer _layer;
    readonly LibraryViewModel.DropPosition _position;
    bool _removed;

    DropIndicatorAdorner(UIElement element, AdornerLayer layer, LibraryViewModel.DropPosition position) : base(element)
    {
        _layer = layer;
        _position = position;
        IsHitTestVisible = false;
    }

    public static DropIndicatorAdorner? Add(UIElement element, LibraryViewModel.DropPosition position)
    {
        if (AdornerLayer.GetAdornerLayer(element) is not { } layer) return null;
        var adorner = new DropIndicatorAdorner(element, layer, position);
        layer.Add(adorner);
        return adorner;
    }

    public void Remove()
    {
        if (_removed) return;
        _removed = true;
        _layer.Remove(this);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var brush = (AdornedElement as FrameworkElement)?.TryFindResource("MarkerBrush") as Brush ?? Brushes.Orange;
        var size = AdornedElement.RenderSize;
        var pen = new Pen(brush, 2);
        switch (_position)
        {
            case LibraryViewModel.DropPosition.Before:
                dc.DrawLine(pen, new Point(4, 1), new Point(size.Width - 4, 1));
                break;
            case LibraryViewModel.DropPosition.After:
                dc.DrawLine(pen, new Point(4, size.Height - 1), new Point(size.Width - 4, size.Height - 1));
                break;
            default:
                dc.DrawRoundedRectangle(null, pen, new Rect(1, 1, size.Width - 2, size.Height - 2), 7, 7);
                break;
        }
    }
}
