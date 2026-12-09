using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Suizhai.Core;
using Suizhai.Core.Search;

namespace Suizhai.Ui;

/// <summary>
/// 胶囊式标签输入。对外只有一个 Text 属性（用空格分隔的标签，和以前的输入框一样），可以直接双向绑定：
/// 已经变成胶囊的标签，加上正在输入、还没确认的那个词。
/// 回车：有补全项时选中补全；没有时把正在输入的词变成胶囊，并让回车继续往外传（批量面板里的"回车添加"照常工作）。
/// </summary>
public partial class TagInput : UserControl
{
    /// <summary>补全的候选标签（名称和使用次数），程序启动时设置。</summary>
    public static Func<IReadOnlyList<TagCount>>? Suggestions { get; set; }

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(TagInput),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextChanged)
        { DefaultUpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });

    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly), typeof(bool), typeof(TagInput), new PropertyMetadata(false, (d, _) => ((TagInput)d).Rebuild()));

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(TagInput), new PropertyMetadata("", (d, _) => ((TagInput)d).UpdatePlaceholder()));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    readonly List<string> _tags = [];

    /// <summary>自己在改 Text（不要再把它拆回胶囊）。</summary>
    bool _updating;

    public TagInput()
    {
        InitializeComponent();
        Rebuild();
    }

    /// <summary>让输入框获得焦点。</summary>
    public void FocusInput() => Input.Focus();

    static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var input = (TagInput)d;
        if (input._updating) return;
        // 外面换了内容（例如打开另一条摘录）：重新拆成胶囊
        input._tags.Clear();
        input._tags.AddRange(TextUtil.ParseTags((string?)e.NewValue ?? ""));
        input.SetInput("");
        input.Rebuild();
    }

    void SetInput(string text)
    {
        _updating = true;
        Input.Text = text;
        _updating = false;
    }

    /// <summary>把胶囊和正在输入的词写回 Text。</summary>
    void PushText()
    {
        var pending = Input.Text.Trim();
        var all = pending.Length > 0 ? _tags.Append(pending) : _tags;
        _updating = true;
        SetCurrentValue(TextProperty, string.Join(" ", all));
        _updating = false;
    }

    void Rebuild()
    {
        // 胶囊在前，输入框在最后
        while (Panel.Children.Count > 1) Panel.Children.RemoveAt(0);
        for (var i = 0; i < _tags.Count; i++) Panel.Children.Insert(i, MakeChip(_tags[i]));
        Input.IsReadOnly = IsReadOnly;
        Input.Visibility = IsReadOnly && _tags.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdatePlaceholder();
    }

    void UpdatePlaceholder() => global::Suizhai.Ui.Placeholder.SetText(Input, _tags.Count == 0 ? Placeholder : "");

    FrameworkElement MakeChip(string tag)
    {
        var text = new TextBlock { Text = tag, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        text.SetResourceReference(TextBlock.ForegroundProperty, "InfoInkBrush");
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(text);
        if (!IsReadOnly)
        {
            var remove = new Button
            {
                Content = "", FontSize = 8, Width = 18, Height = 18, MinHeight = 0, Padding = new Thickness(0),
                Margin = new Thickness(3, 0, 0, 0), ToolTip = "去掉这个标签", Focusable = false,
            };
            remove.SetResourceReference(StyleProperty, "IconButton");
            remove.SetResourceReference(ForegroundProperty, "InfoInkBrush");
            remove.Click += (_, _) =>
            {
                _tags.Remove(tag);
                Rebuild();
                PushText();
                Input.Focus();
            };
            content.Children.Add(remove);
        }
        var chip = new Border
        {
            CornerRadius = new CornerRadius(11), Padding = new Thickness(9, 2, IsReadOnly ? 9 : 2, 2),
            Margin = new Thickness(0, 2, 5, 2), Child = content, Cursor = Cursors.Arrow,
        };
        chip.SetResourceReference(Border.BackgroundProperty, "BrandSoftBrush");
        return chip;
    }

    /// <summary>把正在输入的词（或选中的补全项）变成胶囊。返回是否加了新标签。</summary>
    bool Commit(string? picked = null)
    {
        var parts = TextUtil.ParseTags(picked ?? Input.Text);
        SetInput("");
        var added = false;
        foreach (var part in parts)
        {
            if (_tags.Contains(part, StringComparer.OrdinalIgnoreCase)) continue;
            _tags.Add(part);
            added = true;
        }
        Rebuild();
        PushText();
        CloseSuggestions();
        return added;
    }

    // ---------- 输入 ----------

    void OnInputChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating) return;
        var text = Input.Text;
        // 打了空格或逗号：前面的词变成胶囊
        if (text.IndexOfAny([' ', ',', '，', '、', ';', '；']) >= 0)
        {
            var last = text.LastIndexOfAny([' ', ',', '，', '、', ';', '；']);
            var rest = text[(last + 1)..];
            Commit(text[..last]);
            SetInput(rest);
            Input.CaretIndex = rest.Length;
        }
        PushText();
        ShowSuggestions();
    }

    void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        var open = SuggestPopup.IsOpen && SuggestList.Items.Count > 0;
        switch (e.Key)
        {
            case Key.Down when open:
                SuggestList.SelectedIndex = Math.Min(SuggestList.Items.Count - 1, SuggestList.SelectedIndex + 1);
                SuggestList.ScrollIntoView(SuggestList.SelectedItem);
                e.Handled = true;
                break;
            case Key.Down when !IsReadOnly:
                ShowSuggestions(all: true);
                e.Handled = SuggestPopup.IsOpen;
                break;
            case Key.Up when open:
                SuggestList.SelectedIndex = Math.Max(0, SuggestList.SelectedIndex - 1);
                SuggestList.ScrollIntoView(SuggestList.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter or Key.Tab when open && SuggestList.SelectedItem is TagCount pick:
                Commit(pick.Name);
                e.Handled = true;
                break;
            case Key.Enter:
                // 没有补全项：确认正在输入的词，回车继续往外传
                if (Input.Text.Trim().Length > 0) Commit();
                break;
            case Key.Escape when SuggestPopup.IsOpen:
                CloseSuggestions();
                e.Handled = true;
                break;
            case Key.Back when Input.Text.Length == 0 && Input.CaretIndex == 0 && _tags.Count > 0 && !IsReadOnly:
                // 退格：把最后一个胶囊拿回来接着改
                var last = _tags[^1];
                _tags.RemoveAt(_tags.Count - 1);
                Rebuild();
                SetInput(last);
                Input.CaretIndex = last.Length;
                PushText();
                e.Handled = true;
                break;
        }
    }

    void OnInputLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // 焦点去了补全列表以外的地方：正在输入的词也变成胶囊
        if (e.NewFocus is DependencyObject target && IsAncestorOf(target)) return;
        if (Input.Text.Trim().Length > 0) Commit();
        CloseSuggestions();
    }

    void OnInputGotFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        Frame.SetResourceReference(Border.BorderBrushProperty, "BrandBrush");

    protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusWithinChanged(e);
        if (!(bool)e.NewValue) Frame.SetResourceReference(Border.BorderBrushProperty, "ControlLineBrush");
    }

    void OnFrameClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == Frame || e.OriginalSource == Panel)
        {
            Input.Focus();
            Input.CaretIndex = Input.Text.Length;
            e.Handled = true;
        }
    }

    // ---------- 补全 ----------

    /// <summary>按正在输入的词找已有的标签（包含或拼音首字母），已经加上的不再列出。all：没输入时列出最常用的。</summary>
    void ShowSuggestions(bool all = false)
    {
        var query = Input.Text.Trim();
        if (IsReadOnly || Suggestions is null || (query.Length == 0 && !all))
        {
            CloseSuggestions();
            return;
        }
        var candidates = Suggestions().Where(t => !_tags.Contains(t.Name, StringComparer.OrdinalIgnoreCase));
        var matches = (query.Length == 0
                ? candidates
                : candidates.Select(t => (Tag: t, Score: FuzzyMatch.Score(t.Name, query)))
                    .Where(x => x.Score >= 0).OrderByDescending(x => x.Score).ThenByDescending(x => x.Tag.Count).Select(x => x.Tag))
            .Take(8).ToList();
        // 只有一个、而且就是正在输入的词：不用再提示
        if (matches.Count == 0 || matches.Count == 1 && string.Equals(matches[0].Name, query, StringComparison.OrdinalIgnoreCase))
        {
            CloseSuggestions();
            return;
        }
        SuggestList.ItemsSource = matches;
        SuggestList.SelectedIndex = query.Length > 0 ? 0 : -1;
        SuggestPopup.IsOpen = true;
    }

    void CloseSuggestions() => SuggestPopup.IsOpen = false;

    void OnSuggestionClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject hit && ItemsControl.ContainerFromElement(SuggestList, hit) is ListBoxItem { DataContext: TagCount pick })
        {
            Commit(pick.Name);
            Input.Focus();
        }
    }
}
