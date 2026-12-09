using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Suizhai.Hotkeys;

namespace Suizhai.Ui;

public partial class SettingsWindow
{
    // ---------- 快捷键 ----------

    bool IsEditingHotkey =>
        CaptureHotkeyBox.IsKeyboardFocused || LibraryHotkeyBox.IsKeyboardFocused || SearchHotkeyBox.IsKeyboardFocused || OcrHotkeyBox.IsKeyboardFocused;

    void ShowHotkeys()
    {
        CaptureHotkeyBox.Text = _capture?.ToString() ?? "";
        LibraryHotkeyBox.Text = _library?.ToString() ?? "";
        SearchHotkeyBox.Text = _search?.ToString() ?? "";
        OcrHotkeyBox.Text = _ocr?.ToString() ?? "";
    }

    void SetHotkeyStatus(string text, bool error)
    {
        HotkeyStatus.Text = text;
        HotkeyStatus.SetResourceReference(TextBlock.ForegroundProperty, error ? "ErrorInkBrush" : "BrandBrush");
    }

    // 编辑快捷键期间先注销全局快捷键，否则按下现有组合会被系统截走，触发提取
    void OnHotkeyFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        foreach (var id in App.HotkeyIds) App.Current.Hotkeys.Unregister(id);
        ((TextBox)sender).Text = "请按下组合键…";
    }

    void OnHotkeyBlur(object sender, KeyboardFocusChangedEventArgs e)
    {
        ShowHotkeys();
        // 从一个快捷键框换到另一个时先不生效，离开全部快捷键框时一起检查、注册
        if (!IsEditingHotkey) ApplyHotkeys();
    }

    void OnHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab) { e.Handled = false; return; }
        if (Hotkey.IsModifierKey(key) || key is Key.ImeProcessed or Key.DeadCharProcessed) return;

        var mods = Keyboard.Modifiers;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) mods |= ModifierKeys.Windows;
        var hotkey = new Hotkey(mods, key);
        if (!hotkey.IsValid)
        {
            SetHotkeyStatus($"“{hotkey}”不能用作全局快捷键，需要包含 Ctrl、Alt 或 Win。", error: true);
            return;
        }
        HotkeyStatus.Text = "";
        if (sender == CaptureHotkeyBox) _capture = hotkey;
        else if (sender == LibraryHotkeyBox) _library = hotkey;
        else if (sender == SearchHotkeyBox) _search = hotkey;
        else _ocr = hotkey;
        ((TextBox)sender).Text = hotkey.ToString();
    }

    void OnResetHotkeys(object sender, RoutedEventArgs e)
    {
        _capture = Hotkey.Parse("Ctrl+Alt+S");
        _library = Hotkey.Parse("Ctrl+Alt+K");
        _search = Hotkey.Parse("Ctrl+Alt+F");
        _ocr = Hotkey.Parse("Ctrl+Alt+O");
        ShowHotkeys();
        ApplyHotkeys();
    }

    /// <summary>检查并注册编辑后的快捷键；有重复或被占用就退回原来的组合并说明原因。</summary>
    void ApplyHotkeys()
    {
        var settings = _services.Settings;
        var old = (settings.CaptureHotkey, settings.LibraryHotkey, settings.SearchHotkey, settings.OcrHotkey);
        void Revert(string message)
        {
            (settings.CaptureHotkey, settings.LibraryHotkey, settings.SearchHotkey, settings.OcrHotkey) = old;
            App.Current.RegisterHotkeysFromSettings();
            (_capture, _library, _search, _ocr) = (Hotkey.Parse(old.Item1), Hotkey.Parse(old.Item2), Hotkey.Parse(old.Item3), Hotkey.Parse(old.Item4));
            ShowHotkeys();
            SetHotkeyStatus(message, error: true);
        }

        Hotkey?[] all = [_capture, _library, _search, _ocr];
        if (all.Any(h => h is null)) { Revert("请设置全部四个快捷键。"); return; }
        if (all.Distinct().Count() < all.Length) { Revert("快捷键不能重复，已恢复原来的组合。"); return; }
        var changed = (_capture!.ToString(), _library!.ToString(), _search!.ToString(), _ocr!.ToString()) != old;

        (settings.CaptureHotkey, settings.LibraryHotkey, settings.SearchHotkey, settings.OcrHotkey) =
            (_capture.ToString(), _library.ToString(), _search.ToString(), _ocr.ToString());
        var failed = App.Current.RegisterHotkeysFromSettings();
        if (failed.Count > 0)
        {
            Revert($"注册失败，可能已被其他程序占用：{string.Join("；", failed)}。已恢复原来的组合，请换一个。");
            return;
        }
        if (!changed) return;
        SetHotkeyStatus("已生效。", error: false);
        Save();
    }

    // ---------- 划词工具条 ----------

    void LoadToolbarSettings()
    {
        var s = _services.Settings;
        ToolbarEnabledBox.IsChecked = s.ToolbarEnabled;
        OnDragBox.IsChecked = s.ToolbarOnDrag;
        OnDoubleClickBox.IsChecked = s.ToolbarOnDoubleClick;
        SkipFullscreenBox.IsChecked = s.ToolbarSkipFullscreen;
        DelayBox.ItemsSource = DelayOptions;
        DelayBox.SelectedItem = DelayOptions.MinBy(o => Math.Abs(o.Value - s.ToolbarDelayMs));
        AutoHideBox.ItemsSource = AutoHideOptions;
        AutoHideBox.SelectedItem = AutoHideOptions.MinBy(o => Math.Abs(o.Value - s.ToolbarAutoHideSeconds));
        ExcludedBox.Text = string.Join("\n", s.ToolbarExcludedProcesses);
        ToolbarOptions.IsEnabled = s.ToolbarEnabled;
        IconOnlyBox.IsChecked = s.ToolbarIconOnly;
        BuildToolbarButtonList();
    }

    /// <summary>按钮列表：已选的按设置里的顺序在前，没选的在后；每行一个勾选框和上下箭头。</summary>
    void BuildToolbarButtonList()
    {
        var chosen = _services.Settings.ToolbarButtons;
        var order = chosen.Concat(Core.Settings.AppSettings.AllToolbarButtons.Where(b => !chosen.Contains(b))).ToList();
        ToolbarButtonList.Children.Clear();
        for (var i = 0; i < order.Count; i++)
        {
            var id = order[i];
            var index = i;
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            Button Arrow(string glyph, string tip, int delta, bool enabled)
            {
                var b = new Button { Content = glyph, ToolTip = tip, IsEnabled = enabled, Width = 28, Height = 28, FontSize = 10 };
                b.SetResourceReference(StyleProperty, "IconButton");
                b.Click += (_, _) => MoveToolbarButton(order, index, delta);
                DockPanel.SetDock(b, Dock.Right);
                return b;
            }
            row.Children.Add(Arrow("", "往后", 1, i < order.Count - 1));
            row.Children.Add(Arrow("", "往前", -1, i > 0));
            var check = new CheckBox { Content = SelectionToolbar.ButtonLabel(id), IsChecked = chosen.Contains(id), VerticalAlignment = VerticalAlignment.Center };
            check.Click += (_, _) => SaveToolbarButtons(order, ToolbarButtonList.Children.OfType<DockPanel>()
                .Select((r, k) => (order[k], r.Children.OfType<CheckBox>().First().IsChecked == true)));
            row.Children.Add(check);
            ToolbarButtonList.Children.Add(row);
        }
    }

    void MoveToolbarButton(List<string> order, int index, int delta)
    {
        var checkedIds = ToolbarButtonList.Children.OfType<DockPanel>()
            .Select((r, k) => (Id: order[k], On: r.Children.OfType<CheckBox>().First().IsChecked == true)).ToList();
        var target = Math.Clamp(index + delta, 0, checkedIds.Count - 1);
        var item = checkedIds[index];
        checkedIds.RemoveAt(index);
        checkedIds.Insert(target, item);
        SaveToolbarButtons(checkedIds.Select(x => x.Id).ToList(), checkedIds);
        BuildToolbarButtonList();
    }

    void SaveToolbarButtons(List<string> order, IEnumerable<(string Id, bool On)> state)
    {
        var on = state.Where(x => x.On).Select(x => x.Id).ToList();
        if (on.Count == 0)
        {
            BuildToolbarButtonList();
            return;
        }
        _services.Settings.ToolbarButtons = on;
        Save();
    }

    void OnToolbarChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        ApplyToolbar();
    }

    void OnExcludedChanged(object sender, KeyboardFocusChangedEventArgs e) => ApplyToolbar();

    void ApplyToolbar()
    {
        var s = _services.Settings;
        s.ToolbarEnabled = ToolbarEnabledBox.IsChecked == true;
        s.ToolbarOnDrag = OnDragBox.IsChecked == true;
        s.ToolbarOnDoubleClick = OnDoubleClickBox.IsChecked == true;
        s.ToolbarSkipFullscreen = SkipFullscreenBox.IsChecked == true;
        s.ToolbarIconOnly = IconOnlyBox.IsChecked == true;
        s.ToolbarDelayMs = (DelayBox.SelectedItem as Option)?.Value ?? 150;
        s.ToolbarAutoHideSeconds = (AutoHideBox.SelectedItem as Option)?.Value ?? 4;
        s.ToolbarExcludedProcesses = ExcludedBox.Text
            .Split([',', '，', ';', '；', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p[..^4] : p)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        ToolbarOptions.IsEnabled = s.ToolbarEnabled;
        App.Current.ApplyToolbarSettings();
        Save();
    }
}
