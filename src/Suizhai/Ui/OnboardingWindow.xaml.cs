using System.Windows;
using Suizhai.Core;

namespace Suizhai.Ui;

/// <summary>
/// 首次使用引导，三步：① 在示例文字里选一句、按保存快捷键试一次（保存后自动提示成功）；
/// ② 介绍划词工具条，可以开关；③ 选主题、开机自启。关闭或跳过都算看过，之后在"设置 → 关于"里可以重新打开。
/// </summary>
public partial class OnboardingWindow : Window
{
    readonly AppServices _services;
    readonly DateTime _openedAt = DateTime.UtcNow;
    int _step;

    /// <summary>示例文字里选中的部分（按保存快捷键时由提取流程读取）。</summary>
    public string? SelectedSample => IsActive && SampleBox.SelectionLength > 0 ? SampleBox.SelectedText : null;

    /// <param name="hotkeyConflicts">启动时注册失败的快捷键（被别的程序占用），在第一步提示。</param>
    public OnboardingWindow(AppServices services, IReadOnlyList<string> hotkeyConflicts)
    {
        _services = services;
        InitializeComponent();
        var s = services.Settings;
        HotkeyRun.Text = s.CaptureHotkey;
        SearchRun.Text = s.SearchHotkey;
        OcrRun.Text = s.OcrHotkey;
        if (hotkeyConflicts.Count > 0)
        {
            ConflictText.Text = $"有快捷键被别的程序占用了，按了可能没反应（{string.Join("；", hotkeyConflicts)}）。";
            ConflictBanner.Visibility = Visibility.Visible;
        }
        ToolbarBox.IsChecked = s.ToolbarEnabled;
        ThemeSystem.IsChecked = s.Theme == "system";
        ThemeLight.IsChecked = s.Theme == "light";
        ThemeDark.IsChecked = s.Theme == "dark";
        AutoStartBox.IsChecked = SystemIntegration.IsAutoStartEnabled();
        services.DataChanged += OnDataChanged;
        Closed += (_, _) =>
        {
            services.DataChanged -= OnDataChanged;
            Finish();
        };
        ShowStep(0);
    }

    void ShowStep(int step)
    {
        _step = step;
        Step0.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
        Step1.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (dot, i) in new[] { (Dot0, 0), (Dot1, 1), (Dot2, 2) })
            dot.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, i == step ? "BrandBrush" : "ControlLineBrush");
        BackButton.Visibility = step > 0 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = step == 2 ? "开始使用" : "下一步";
        Animations.FadeIn((UIElement)(step switch { 0 => Step0, 1 => Step1, _ => Step2 }), 140);
    }

    /// <summary>示例文字被保存了：提示成功。</summary>
    void OnDataChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (SuccessBanner.Visibility == Visibility.Visible) return;
        try
        {
            var sample = SampleBox.Text;
            var saved = _services.Excerpts.Query(new ExcerptFilter { Limit = 5 })
                .Where(e => e.CreatedAt >= _openedAt)
                .Select(e => _services.Excerpts.Get(e.Id)?.Body?.Trim())
                .Any(body => body is { Length: > 0 } b && sample.Contains(b, StringComparison.Ordinal));
            if (saved)
            {
                SuccessBanner.Visibility = Visibility.Visible;
                Animations.SlideUpIn(SuccessBanner);
            }
        }
        catch (Exception) { }
    });

    void OnNext(object sender, RoutedEventArgs e)
    {
        if (_step < 2)
        {
            if (_step == 1) ApplyToolbar();
            ShowStep(_step + 1);
            return;
        }
        Close();
    }

    void OnBack(object sender, RoutedEventArgs e) => ShowStep(Math.Max(0, _step - 1));

    void OnSkip(object sender, RoutedEventArgs e) => Close();

    void OnOpenHotkeys(object sender, RoutedEventArgs e) => App.Current.ShowSettings(2);

    void OnThemeChanged(object sender, RoutedEventArgs e)
    {
        var theme = ThemeDark.IsChecked == true ? "dark" : ThemeLight.IsChecked == true ? "light" : "system";
        _services.Settings.Theme = theme;
        ThemeService.ApplyTheme(theme);
        App.Current.TrySaveSettings();
    }

    void ApplyToolbar()
    {
        if (_services.Settings.ToolbarEnabled == (ToolbarBox.IsChecked == true)) return;
        _services.Settings.ToolbarEnabled = ToolbarBox.IsChecked == true;
        App.Current.TrySaveSettings();
        App.Current.ApplyToolbarSettings();
    }

#if DEBUG
    public void DebugStep(int step) => ShowStep(step);
#endif

    bool _finished;

    /// <summary>关掉窗口时：记下看过引导，应用工具条和开机自启的选择。</summary>
    void Finish()
    {
        if (_finished) return;
        _finished = true;
        if (_step >= 1) ApplyToolbar();
        if (_step == 2 && AutoStartBox.IsChecked != SystemIntegration.IsAutoStartEnabled())
        {
            try { SystemIntegration.SetAutoStart(AutoStartBox.IsChecked == true); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                _services.Log.Event("autostart", "failed " + ex.GetType().Name);
            }
        }
        _services.Settings.OnboardingDone = true;
        App.Current.TrySaveSettings();
    }
}
