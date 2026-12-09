using System.Windows;

namespace Suizhai.Ui;

/// <summary>
/// 设置窗口的搜索：给每一节设置标上标题和关键词，搜索时按标题、关键词和这一节里的文字匹配。
/// </summary>
public static class SettingsSearch
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.RegisterAttached(
        "Title", typeof(string), typeof(SettingsSearch), new PropertyMetadata(null));

    public static readonly DependencyProperty KeywordsProperty = DependencyProperty.RegisterAttached(
        "Keywords", typeof(string), typeof(SettingsSearch), new PropertyMetadata(""));

    public static string? GetTitle(DependencyObject d) => (string?)d.GetValue(TitleProperty);
    public static void SetTitle(DependencyObject d, string? value) => d.SetValue(TitleProperty, value);
    public static string GetKeywords(DependencyObject d) => (string)d.GetValue(KeywordsProperty);
    public static void SetKeywords(DependencyObject d, string value) => d.SetValue(KeywordsProperty, value);
}
