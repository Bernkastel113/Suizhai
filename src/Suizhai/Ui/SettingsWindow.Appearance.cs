using System.Windows;

namespace Suizhai.Ui;

public partial class SettingsWindow
{
    void LoadAppearance()
    {
        var s = _services.Settings;
        ThemeSystem.IsChecked = s.Theme == "system";
        ThemeLight.IsChecked = s.Theme == "light";
        ThemeDark.IsChecked = s.Theme == "dark";
        UpdateThemeHint();

        var fonts = ThemeService.ReadingFontOptions().Select(f => new FontOption(f.Value, f.Label)).ToList();
        // 设置里是一个本机没装的字体（例如从别的电脑复制过来）：也列出来，避免被悄悄改掉
        if (s.ReadingFont.Length > 0 && fonts.All(f => f.Value != s.ReadingFont)) fonts.Add(new FontOption(s.ReadingFont, s.ReadingFont + "（未安装）"));
        FontBox.ItemsSource = fonts;
        FontBox.SelectedItem = fonts.FirstOrDefault(f => f.Value == s.ReadingFont) ?? fonts[0];
        FontSizeSlider.Value = s.ReadingFontSize;
        FontSizeText.Text = $"{s.ReadingFontSize:0.#}";
        SpacingBox.ItemsSource = SpacingOptions;
        SpacingBox.SelectedItem = SpacingOptions.MinBy(o => Math.Abs(o.Value - s.ReadingLineSpacing));

        DensityComfortable.IsChecked = s.ListDensity != "compact";
        DensityCompact.IsChecked = s.ListDensity == "compact";
    }

    void UpdateThemeHint() =>
        ThemeHint.Text = ThemeSystem.IsChecked == true
            ? $"跟随 Windows 的“默认应用模式”，现在是{(ThemeService.SystemUsesDarkApps() ? "深色" : "浅色")}。"
            : "深色主题适合夜里阅读。";

    void OnThemeChanged(object sender, RoutedEventArgs e)
    {
        var theme = ThemeDark.IsChecked == true ? "dark" : ThemeLight.IsChecked == true ? "light" : "system";
        _services.Settings.Theme = theme;
        ThemeService.ApplyTheme(theme);
        UpdateThemeHint();
        Save();
    }

    void OnReadingChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = _services.Settings;
        s.ReadingFont = (FontBox.SelectedItem as FontOption)?.Value ?? "";
        s.ReadingFontSize = FontSizeSlider.Value;
        s.ReadingLineSpacing = (SpacingBox.SelectedItem as SpacingOption)?.Value ?? 1.8;
        FontSizeText.Text = $"{s.ReadingFontSize:0.#}";
        ThemeService.ApplyReading(s);
        Save();
    }

    void OnDensityChanged(object sender, RoutedEventArgs e)
    {
        _services.Settings.ListDensity = DensityCompact.IsChecked == true ? "compact" : "comfortable";
        ThemeService.ApplyReading(_services.Settings);
        Save();
    }
}
