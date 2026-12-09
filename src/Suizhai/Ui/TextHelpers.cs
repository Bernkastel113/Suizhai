using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Suizhai.Core.Search;

namespace Suizhai.Ui;

/// <summary>输入框的占位提示文字（在共享 TextBox 模板里显示）。</summary>
public static class Placeholder
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(Placeholder), new FrameworkPropertyMetadata(""));

    public static string GetText(DependencyObject d) => (string)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string value) => d.SetValue(TextProperty, value);
}

/// <summary>
/// 在 TextBlock 里高亮搜索词：设置 Text 和 Query 后，命中的部分用"荧光笔"底色显示。
/// 与搜索规则一致：按空白拆词，忽略大小写。
/// </summary>
public static class TextHighlight
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(TextHighlight), new PropertyMetadata("", Update));

    public static readonly DependencyProperty QueryProperty = DependencyProperty.RegisterAttached(
        "Query", typeof(string), typeof(TextHighlight), new PropertyMetadata("", Update));

    public static string GetText(DependencyObject d) => (string)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string value) => d.SetValue(TextProperty, value);
    public static string GetQuery(DependencyObject d) => (string)d.GetValue(QueryProperty);
    public static void SetQuery(DependencyObject d, string value) => d.SetValue(QueryProperty, value);

    static void Update(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        var text = GetText(block) ?? "";
        var terms = SearchQuery.SplitTerms(GetQuery(block));
        block.Inlines.Clear();
        if (terms.Count == 0 || text.Length == 0)
        {
            block.Inlines.Add(new Run(text));
            return;
        }

        // 标出所有命中区间并合并重叠部分
        var marks = new bool[text.Length];
        foreach (var term in terms)
        {
            for (var i = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); i >= 0;
                 i = text.IndexOf(term, i + Math.Max(1, term.Length), StringComparison.OrdinalIgnoreCase))
            {
                for (var k = i; k < i + term.Length && k < text.Length; k++) marks[k] = true;
            }
        }

        var start = 0;
        while (start < text.Length)
        {
            var end = start;
            while (end < text.Length && marks[end] == marks[start]) end++;
            var run = new Run(text[start..end]);
            // 资源引用：换主题时高亮底色跟着变
            if (marks[start]) run.SetResourceReference(TextElement.BackgroundProperty, "MarkerSoftBrush");
            block.Inlines.Add(run);
            start = end;
        }
    }
}
