using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;
using Suizhai.Core.Settings;

namespace Suizhai.Ui;

/// <summary>
/// 外观：配色（浅色 / 深色 / 跟随 Windows）、阅读字体与字号行距、列表密度。
/// 配色字典（Themes\Light.xaml、Themes\Dark.xaml）合并在 App.xaml 里，界面里的颜色一律用 DynamicResource 引用，
/// 替换这个字典后所有打开的窗口立即变色。合并列表里还有 WPF 按 ThemeMode 自动加入的 Fluent 字典，
/// 所以按 ThemePaletteName 键找配色字典，不按位置；并保证我们的字典排在 Fluent 之后（后面的优先）。
/// </summary>
internal static class ThemeService
{
    const string PaletteKey = "ThemePaletteName";

    /// <summary>界面字体（微软雅黑），阅读字体留空时也用它。</summary>
    public const string DefaultReadingFont = "Microsoft YaHei UI, Segoe UI";

    static string _setting = "system";
    static bool _listening;

    /// <summary>当前实际使用的配色：Light 或 Dark。</summary>
    public static string Current { get; private set; } = "Light";

    public static bool IsDark => Current == "Dark";

    /// <summary>按设置应用全部外观（启动时、设置改动后调用）。</summary>
    public static void ApplyAppearance(AppSettings settings)
    {
        ApplyTheme(settings.Theme);
        ApplyReading(settings);
    }

    /// <summary>"system" / "light" / "dark"。跟随系统时监听 Windows 的深浅色切换。</summary>
    public static void ApplyTheme(string setting)
    {
        _setting = setting;
        if (setting == "system" && !_listening)
        {
            _listening = true;
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color && _setting == "system")
                    Application.Current?.Dispatcher.BeginInvoke(() => Apply(Resolve(_setting)));
            };
        }
        Apply(Resolve(setting));
    }

    static string Resolve(string setting) => setting switch
    {
        "dark" => "Dark",
        "light" => "Light",
        _ => SystemUsesDarkApps() ? "Dark" : "Light",
    };

    /// <summary>Windows"选择默认应用模式"是否为深色。读不到时按浅色。</summary>
    public static bool SystemUsesDarkApps()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>换成 Themes\{name}.xaml（Light 或 Dark）。</summary>
    static void Apply(string name)
    {
        if (name == Current && FindPalette() >= 0 && Application.Current.ThemeMode == ToMode(name)) return;
        Replace(new ResourceDictionary { Source = new Uri($"pack://application:,,,/Suizhai;component/Themes/{name}.xaml", UriKind.Absolute) }, name);
    }

    static ThemeMode ToMode(string name) => name == "Dark" ? ThemeMode.Dark : ThemeMode.Light;

#if DEBUG
    /// <summary>调试：从一个松散的 XAML 文件加载配色（检查是否还有写死的颜色）。</summary>
    public static void ApplyFile(string path)
    {
        using var stream = File.OpenRead(path);
        Replace((ResourceDictionary)XamlReader.Load(stream), Current);
    }
#endif

    static int FindPalette() =>
        Application.Current.Resources.MergedDictionaries.ToList().FindIndex(d => d.Contains(PaletteKey));

    static void Replace(ResourceDictionary palette, string name)
    {
        if (!palette.Contains(PaletteKey)) throw new ArgumentException("配色字典缺少 ThemePaletteName 键。", nameof(palette));
        var app = Application.Current;
        // 先换 Fluent 的深浅（复选框、滚动条、下拉框等系统控件），它会重新加入自己的字典
        if (app.ThemeMode != ToMode(name)) app.ThemeMode = ToMode(name);

        var merged = app.Resources.MergedDictionaries;
        var oldPalette = merged.FirstOrDefault(d => d.Contains(PaletteKey))
                         ?? throw new InvalidOperationException("找不到配色字典（缺少 ThemePaletteName 键）。");
        var controls = merged.FirstOrDefault(d => d.Source?.OriginalString.EndsWith("Controls.xaml", StringComparison.OrdinalIgnoreCase) == true)
                       ?? throw new InvalidOperationException("找不到控件样式字典（Themes/Controls.xaml）。");
        // 我们的配色和控件样式要排在 Fluent 字典后面（后面的优先），才能覆盖它的强调色和默认样式
        merged.Remove(oldPalette);
        merged.Remove(controls);
        merged.Add(palette);
        merged.Add(controls);

        Current = name;
        foreach (Window window in app.Windows) WindowHelper.ApplyCaptionColor(window);
        Changed?.Invoke();
    }

    /// <summary>配色换了（托盘菜单等不在 WPF 资源体系里的界面据此重画）。</summary>
    public static event Action? Changed;

    /// <summary>阅读字体、字号、行高和列表密度写成应用级资源，界面里用 DynamicResource 引用。</summary>
    public static void ApplyReading(AppSettings settings)
    {
        var resources = Application.Current.Resources;
        var font = string.IsNullOrWhiteSpace(settings.ReadingFont) ? DefaultReadingFont : settings.ReadingFont + ", " + DefaultReadingFont;
        resources["ReadingFont"] = new FontFamily(font);
        resources["ReadingFontSize"] = settings.ReadingFontSize;
        resources["ReadingLineHeight"] = Math.Round(settings.ReadingFontSize * settings.ReadingLineSpacing);
        // 正文里的三级标题
        for (var level = 1; level <= 3; level++) resources[$"ReadingH{level}Size"] = HeadingSize(settings.ReadingFontSize, level);

        var compact = settings.ListDensity == "compact";
        resources["ListItemPadding"] = compact ? new Thickness(14, 7, 14, 7) : new Thickness(14, 10, 14, 10);
        resources["ListPreviewMaxHeight"] = compact ? 20.0 : 40.0;
        ReadingChanged?.Invoke();
    }

    /// <summary>阅读字体、字号、行高改了（正文编辑器据此重新排版）。</summary>
    public static event Action? ReadingChanged;

    /// <summary>正文标题的字号相对正文的倍数：一级 1.5、二级 1.3、三级 1.15。</summary>
    public static readonly double[] HeadingScale = [1, 1.5, 1.3, 1.15];

    public static double HeadingSize(double bodySize, int level) => Math.Round(bodySize * HeadingScale[Math.Clamp(level, 1, 3)], 1);

    /// <summary>本机装了的中文阅读字体（显示名, 字体名）。微软雅黑始终在第一个，对应空字符串。</summary>
    public static IReadOnlyList<(string Label, string Value)> ReadingFontOptions()
    {
        var installed = Fonts.SystemFontFamilies.Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var options = new List<(string, string)> { ("微软雅黑（和界面一样）", "") };
        foreach (var (label, value) in new[]
                 {
                     ("宋体", "SimSun"), ("仿宋", "FangSong"), ("楷体", "KaiTi"), ("等线", "DengXian"),
                     ("思源宋体", "Source Han Serif SC"), ("思源宋体", "Noto Serif SC"), ("思源宋体", "Noto Serif CJK SC"),
                     ("思源黑体", "Source Han Sans SC"), ("思源黑体", "Noto Sans SC"),
                     ("霞鹜文楷", "LXGW WenKai"), ("霞鹜文楷", "LXGW WenKai Screen"),
                 })
        {
            if (installed.Contains(value) && options.All(o => o.Item1 != label)) options.Add((label, value));
        }
        return options;
    }
}
