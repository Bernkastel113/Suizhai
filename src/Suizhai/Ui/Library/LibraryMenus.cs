using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Suizhai.Library;

namespace Suizhai.Ui;

internal static class LibraryMenus
{
    /// <summary>在 anchor 下方弹出菜单（支持子菜单、打勾、不可用的项）。</summary>
    public static void Show(IReadOnlyList<MenuEntry> entries, FrameworkElement anchor, PlacementMode placement = PlacementMode.Bottom)
    {
        if (entries.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = placement };
        Fill(menu.Items, entries);
        menu.IsOpen = true;
    }

    static void Fill(ItemCollection items, IReadOnlyList<MenuEntry> entries)
    {
        foreach (var entry in entries)
        {
            if (entry.SeparatorBefore && items.Count > 0) items.Add(new Separator());
            var item = new MenuItem { Header = entry.Header, IsChecked = entry.IsChecked, IsEnabled = entry.IsEnabled, InputGestureText = entry.Gesture ?? "" };
            // 颜色标签：前面画一个色点（资源引用，换主题时跟着变）
            if (entry.Swatch is { } swatch)
            {
                var dot = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12 };
                if (swatch.Length > 0) dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, swatch);
                else
                {
                    dot.StrokeThickness = 1.2;
                    dot.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "MutedBrush");
                }
                item.Icon = dot;
            }
            if (entry.Children is { } children) Fill(item.Items, children);
            else item.Click += (_, _) => entry.Run();
            items.Add(item);
        }
    }
}
