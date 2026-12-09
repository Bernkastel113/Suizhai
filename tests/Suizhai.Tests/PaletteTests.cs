using System.Text.RegularExpressions;

namespace Suizhai.Tests;

/// <summary>配色字典：深浅两套键名一致，正文与背景的对比度达到 WCAG AA（4.5:1）。</summary>
public sealed class PaletteTests
{
    static readonly string ThemesDir = FindThemesDir();

    static string FindThemesDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Suizhai.sln")))
                return Path.Combine(dir.FullName, "src", "Suizhai", "Themes");
        throw new DirectoryNotFoundException("找不到 Suizhai.sln");
    }

    /// <summary>键 → 颜色（只读带 Color 属性的画刷和 Color 元素）。</summary>
    static Dictionary<string, string> Load(string name)
    {
        var text = File.ReadAllText(Path.Combine(ThemesDir, name + ".xaml"));
        var map = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(text, @"x:Key=""(\w+)"" Color=""#([0-9A-Fa-f]{6})"""))
            map[m.Groups[1].Value] = m.Groups[2].Value;
        foreach (Match m in Regex.Matches(text, @"<Color x:Key=""(\w+)"">#([0-9A-Fa-f]{6})</Color>"))
            map[m.Groups[1].Value] = m.Groups[2].Value;
        return map;
    }

    static double Luminance(string hex)
    {
        double Channel(int i)
        {
            var v = Convert.ToInt32(hex.Substring(i * 2, 2), 16) / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(1) + 0.0722 * Channel(2);
    }

    static double Contrast(string a, string b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [Fact]
    public void DarkAndLightDefineTheSameKeys()
    {
        var light = File.ReadAllText(Path.Combine(ThemesDir, "Light.xaml"));
        var dark = File.ReadAllText(Path.Combine(ThemesDir, "Dark.xaml"));
        static HashSet<string> Keys(string xaml) =>
            Regex.Matches(xaml, @"x:Key=""([^""]+)""").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.Equal(Keys(light).Order(StringComparer.Ordinal), Keys(dark).Order(StringComparer.Ordinal));
    }

    /// <summary>文字色 / 背景色（键名去掉 Brush 后缀）。</summary>
    public static TheoryData<string, string, string> TextPairs()
    {
        var data = new TheoryData<string, string, string>();
        string[] pairs =
        [
            "Ink/Page", "Ink/Canvas", "Ink/Surface", "Ink/MarkerSoft",
            "InkSecondary/Page", "InkSecondary/Canvas",
            "Muted/Page", "Muted/Canvas", "Muted/Surface", "Muted/NoteBack",
            "OnBrand/BrandFill", "OnBrand/BrandFillHover", "OnBrand/BrandFillPressed",
            "Brand/Page", "Brand/Surface",
            "SidebarText/Sidebar", "SidebarText/SidebarSelected", "SidebarText/SidebarFocused", "SidebarMuted/Sidebar",
            "SidebarAccent/Sidebar",
            "SidebarCardInk/SidebarCard",
            "WarnInk/WarnBack", "WarnInk/Page", "WarnInk/Surface",
            "ErrorInk/ErrorBack", "ErrorInk/Page",
            "InfoInk/InfoBack", "InfoInk/BrandSoft",
        ];
        foreach (var theme in new[] { "Light", "Dark" })
            foreach (var pair in pairs)
            {
                var parts = pair.Split('/');
                data.Add(theme, parts[0], parts[1]);
            }
        return data;
    }

    [Theory]
    [MemberData(nameof(TextPairs))]
    public void TextMeetsAaContrast(string theme, string text, string background)
    {
        var palette = Load(theme);
        var ratio = Contrast(palette[text + "Brush"], palette[background + "Brush"]);
        Assert.True(ratio >= 4.5, $"{theme}: {text} 在 {background} 上的对比度只有 {ratio:F2}");
    }
}
