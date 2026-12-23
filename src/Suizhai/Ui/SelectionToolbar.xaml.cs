using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Suizhai.Capture;
using Button = System.Windows.Controls.Button;
using static Suizhai.Native.NativeMethods;

namespace Suizhai.Ui;

public enum ToolbarAction { Save, Inbox, Star, Category, Append, Copy, Search, Translate }

/// <summary>
/// 划词后出现在鼠标旁边的小工具条。窗口带 WS_EX_NOACTIVATE，点击时不会抢走焦点，
/// 原软件里的选区保持不变，之后发送的复制键仍然送到原软件。
/// </summary>
public partial class SelectionToolbar : Window
{
    readonly DispatcherTimer _timer;
    DateTime _lastActivity;
    DateTime? _messageUntil;
    TimeSpan _autoHide = TimeSpan.FromSeconds(4);
    bool _busy;

    /// <summary>选区所在的窗口。</summary>
    public SourceWindow? Source { get; private set; }

    /// <summary>弹出时在后台用 UIA 预读的选区，读不到为 null。</summary>
    public Task<string?>? Prefetch { get; private set; }

    /// <summary>点了按钮：操作，以及"存到…"选的分类 id（其他操作为 null）。</summary>
    public event Action<ToolbarAction, long?>? ActionInvoked;

    /// <summary>弹出时询问：这个来源能不能"追加到上一条"，返回按钮的提示文字，不能时返回 null。</summary>
    public Func<SourceWindow, string?>? AppendHint { get; set; }

    /// <summary>显示哪些按钮、是否只显示图标（每次弹出时读设置）。</summary>
    public Func<(IReadOnlyList<string> Ids, bool IconOnly)>? ButtonSettings { get; set; }

    /// <summary>"存到…"列出的分类（最近用过的、这个网站上次存的在前），最多 6 个。</summary>
    public Func<SourceWindow, IReadOnlyList<(long Id, string Name)>>? CategoryChoices { get; set; }

    /// <summary>每种按钮：图标、文字、提示。</summary>
    static readonly Dictionary<string, (ToolbarAction Action, string Icon, string Text, string Tip)> ButtonKinds = new()
    {
        ["save"] = (ToolbarAction.Save, "", "保存", "打开确认窗口，可以选分类、加标签和备注"),
        ["inbox"] = (ToolbarAction.Inbox, "", "存入收件箱", "不弹窗，直接存入收件箱"),
        ["star"] = (ToolbarAction.Star, "", "存入并加星标", "不弹窗，存入收件箱并加上星标"),
        ["category"] = (ToolbarAction.Category, "", "存到…", "选一个分类，不弹窗直接存进去"),
        ["append"] = (ToolbarAction.Append, "", "追加到上条", ""),
        ["copy"] = (ToolbarAction.Copy, "", "复制", "复制选中的文字"),
        ["search"] = (ToolbarAction.Search, "", "搜库", "在摘录库中搜索"),
        ["translate"] = (ToolbarAction.Translate, "", "翻译", "翻译选中的文字"),
    };

    /// <summary>按钮的显示名（设置页用）。</summary>
    public static string ButtonLabel(string id) => ButtonKinds.TryGetValue(id, out var k) ? k.Text : id;

    Button? _appendButton;
    IReadOnlyList<string> _builtFor = [];
    bool _builtIconOnly;

    /// <summary>按设置生成按钮（设置没变就不重建）。</summary>
    public void ApplyButtons(IReadOnlyList<string> ids, bool iconOnly)
    {
        if (_builtFor.SequenceEqual(ids) && _builtIconOnly == iconOnly && ButtonsPanel.Children.Count > 0) return;
        (_builtFor, _builtIconOnly) = (ids.ToList(), iconOnly);
        ButtonsPanel.Children.Clear();
        _appendButton = null;
        foreach (var id in ids)
        {
            if (!ButtonKinds.TryGetValue(id, out var kind)) continue;
            var icon = new System.Windows.Controls.TextBlock { Text = kind.Icon };
            icon.SetResourceReference(StyleProperty, "Icon");
            var content = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            content.Children.Add(icon);
            if (iconOnly) icon.Margin = new Thickness(0, 1, 0, 0);
            else content.Children.Add(new System.Windows.Controls.TextBlock { Text = kind.Text });
            var button = new Button { Content = content, ToolTip = iconOnly ? $"{kind.Text}：{kind.Tip}".TrimEnd('：') : kind.Tip.Length > 0 ? kind.Tip : null };
            System.Windows.Automation.AutomationProperties.SetName(button, kind.Text);
            button.SetResourceReference(StyleProperty, "ToolButton");
            var action = kind.Action;
            button.Click += (_, _) =>
            {
                if (action == ToolbarAction.Category) ShowCategories();
                else Invoke(action);
            };
            if (action == ToolbarAction.Append) _appendButton = button;
            ButtonsPanel.Children.Add(button);
        }
    }

    /// <summary>"存到…"：按钮换成分类。</summary>
    void ShowCategories()
    {
        if (_busy || Source is null || CategoryChoices?.Invoke(Source) is not { Count: > 0 } choices) return;
        _lastActivity = DateTime.UtcNow;
        CategoryButtons.Children.Clear();
        foreach (var (id, name) in choices.Take(6))
        {
            var button = new Button { Content = new System.Windows.Controls.TextBlock { Text = name, MaxWidth = 120, TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = $"存到「{name}」" };
            button.SetResourceReference(StyleProperty, "ToolButton");
            button.Click += (_, _) => Invoke(ToolbarAction.Category, id);
            CategoryButtons.Children.Add(button);
        }
        ActionsPanel.Visibility = Visibility.Collapsed;
        CategoryPanel.Visibility = Visibility.Visible;
    }

    void OnCategoryBack(object sender, RoutedEventArgs e)
    {
        _lastActivity = DateTime.UtcNow;
        CategoryPanel.Visibility = Visibility.Collapsed;
        ActionsPanel.Visibility = Visibility.Visible;
    }

    public SelectionToolbar()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _timer.Tick += (_, _) => OnTick();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
            HwndSource.FromHwnd(hwnd)!.AddHook(WndProc);
        };
    }

    IntPtr Handle => new WindowInteropHelper(this).EnsureHandle();

    /// <summary>在屏幕物理坐标 (x, y)（鼠标松开处）附近显示。</summary>
    public void ShowAt(int x, int y, SourceWindow source, Task<string?> prefetch, int autoHideSeconds)
    {
        Source = source;
        Prefetch = prefetch;
        _autoHide = TimeSpan.FromSeconds(Math.Max(1, autoHideSeconds));
        _messageUntil = null;
        SetBusy(false);
        if (ButtonSettings?.Invoke() is { } buttons) ApplyButtons(buttons.Ids, buttons.IconOnly);
        ActionsPanel.Visibility = Visibility.Visible;
        CategoryPanel.Visibility = Visibility.Collapsed;
        MessagePanel.Visibility = Visibility.Collapsed;
        // "追加到上条"只在 10 分钟内从同一个窗口保存过时出现
        var appendHint = AppendHint?.Invoke(source);
        if (_appendButton is { } append)
        {
            append.Visibility = appendHint is null ? Visibility.Collapsed : Visibility.Visible;
            append.ToolTip = _builtIconOnly ? $"追加到上条：{appendHint}" : appendHint;
        }

        // 先移到目标显示器，让窗口按那块屏幕的缩放比例布局，再精确定位并重新置顶
        SetWindowPos(Handle, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        BeginAnimation(OpacityProperty, null);
        // 基础 Opacity 始终为 1，动画结束后释放属性控制，避免动画被跳过或中断时窗口停在完全透明状态
        Opacity = 1;
        if (!IsVisible) Show();
        UpdateLayout();
        PlaceNear(x, y);
        if (Animations.Enabled)
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) { FillBehavior = FillBehavior.Stop });

        _lastActivity = DateTime.UtcNow;
        _timer.Start();
    }

    void PlaceNear(int x, int y)
    {
        if (!GetWindowRect(Handle, out var rect)) return;
        int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
        var scale = GetDpiForWindow(Handle) / 96.0;
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfoW(MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST), ref info);
        var work = info.rcWork;

        // 窗口四周有 10 个逻辑像素的透明边距（放阴影），默认出现在鼠标右下方
        var left = x - (int)(18 * scale);
        var top = y + (int)(8 * scale);
        if (top + h > work.Bottom) top = y - h - (int)(4 * scale);
        left = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - w));
        top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - h));
        SetWindowPos(Handle, HWND_TOPMOST, left, top, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
    }

    public bool ContainsPoint(int x, int y)
    {
        if (!IsVisible || !GetWindowRect(Handle, out var r)) return false;
        // 外层有 10 逻辑像素的透明阴影留白，仅卡片可见区域算作命中浮条
        var pad = (int)(10 * GetDpiForWindow(Handle) / 96.0);
        var left = r.Right - r.Left > pad * 2 ? r.Left + pad : r.Left;
        var right = r.Right - r.Left > pad * 2 ? r.Right - pad : r.Right;
        var top = r.Bottom - r.Top > pad * 2 ? r.Top + pad : r.Top;
        var bottom = r.Bottom - r.Top > pad * 2 ? r.Bottom - pad : r.Bottom;
        return x >= left && x < right && y >= top && y < bottom;
    }

    /// <summary>在工具条以外的地方按下鼠标时关闭。</summary>
    public void OnMouseDownAt(int x, int y)
    {
        if (IsVisible && !ContainsPoint(x, y)) HideNow();
    }

    public void HideNow()
    {
        _timer.Stop();
        BeginAnimation(OpacityProperty, null);
        if (IsVisible) Hide();
        Source = null;
        Prefetch = null;
        _messageUntil = null;
        SetBusy(false);
    }

    /// <summary>把按钮换成一行结果提示，过一会儿自动消失。</summary>
    public void ShowMessage(string text, bool error = false, int milliseconds = 1600)
    {
        SetBusy(false);
        ActionsPanel.Visibility = Visibility.Collapsed;
        CategoryPanel.Visibility = Visibility.Collapsed;
        MessagePanel.Visibility = Visibility.Visible;
        MessageText.Text = text;
        MessageIcon.Text = error ? "" : "";
        MessageIcon.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, error ? "ErrorInkBrush" : "BrandBrush");
        _messageUntil = DateTime.UtcNow.AddMilliseconds(milliseconds);
        _timer.Start();
    }

    /// <summary>执行操作期间禁用按钮，也暂停自动消失。</summary>
    public void SetBusy(bool busy)
    {
        _busy = busy;
        ActionsPanel.IsEnabled = !busy;
        CategoryPanel.IsEnabled = !busy;
    }

    void OnTick()
    {
        var now = DateTime.UtcNow;
        if (_messageUntil is { } until)
        {
            if (now > until) HideNow();
            return;
        }
        if (_busy) return;
        if (IsMouseOver)
        {
            _lastActivity = now;
            return;
        }
        if (now - _lastActivity > _autoHide) { HideNow(); return; }

        // 鼠标已经远离，或者用户切到了别的窗口
        if (GetCursorPos(out var p) && GetWindowRect(Handle, out var r))
        {
            var margin = 260 * GetDpiForWindow(Handle) / 96.0;
            var dx = Math.Max(0, Math.Max(r.Left - p.X, p.X - r.Right));
            var dy = Math.Max(0, Math.Max(r.Top - p.Y, p.Y - r.Bottom));
            if (dx * dx + dy * dy > margin * margin) { HideNow(); return; }
        }
        var foreground = GetForegroundWindow();
        GetWindowThreadProcessId(foreground, out var pid);
        if (Source is not null && foreground != Source.Hwnd && GetAncestor(foreground, GA_ROOTOWNER) != Source.Hwnd && pid != Environment.ProcessId)
            HideNow();
    }

    void Invoke(ToolbarAction action, long? categoryId = null)
    {
        if (_busy) return;
        _lastActivity = DateTime.UtcNow;
        ActionInvoked?.Invoke(action, categoryId);
    }

    void OnClose(object sender, RoutedEventArgs e) => HideNow();

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }
}
