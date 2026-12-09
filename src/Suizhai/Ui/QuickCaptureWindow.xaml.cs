using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Suizhai.Capture;
using Suizhai.Core;
using Suizhai.Core.Storage;

namespace Suizhai.Ui;

public partial class QuickCaptureWindow : Window
{
    readonly AppServices _services;
    CaptureResult? _result;
    string _initialBody = "";
    string? _acknowledgedDuplicateHash;
    long? _duplicateId;
    string? _translatedBodyHash;
    string _translation = "";
    internal Func<CaptureResult, Func<string, string?>, Task>? TranslateOcrAsync { get; set; }

    /// <summary>整理前的正文；不为 null 时按钮显示"还原"。用户再改正文就清掉。</summary>
    string? _beforeTidy;
    bool _settingBody;
    bool _starred;
    /// <summary>连续收集模式：本次运行期间锁定的目标素材清单，每次保存自动收入该清单。</summary>
    long? _lockedMaterialListId;

    /// <summary>从某个来源窗口提取并保存成功（手动输入不触发），参数是新摘录的 id 和来源。</summary>
    public event Action<long, SourceWindow>? Saved;

    public QuickCaptureWindow(AppServices services)
    {
        _services = services;
        InitializeComponent();
    }

    /// <summary>窗口里有用户输入或提取到、还没保存的内容。</summary>
    public bool HasUnsavedContent => IsVisible && (!string.IsNullOrWhiteSpace(BodyText) || !string.IsNullOrWhiteSpace(NoteBox.Text));

    /// <summary>正文特别长时用纯文本框（排版太慢），平时用排版编辑器。</summary>
    bool UseRich => RichBox.Visibility == Visibility.Visible;

    /// <summary>正文（Markdown 子集）。</summary>
    string BodyText
    {
        get
        {
            if (!UseRich) return BodyBox.Text;
            RichBox.Flush();
            return RichBox.Markdown;
        }
    }

    void FocusBody(bool atStart = false)
    {
        if (UseRich)
        {
            if (atStart) RichBox.FocusStart();
            else RichBox.Focus();
            return;
        }
        BodyBox.Focus();
        if (!atStart) return;
        BodyBox.CaretIndex = 0;
        BodyBox.ScrollToHome();
    }

    /// <summary>启动时在屏幕外显示一次再隐藏，完成首次布局和渲染，之后唤起几乎无延迟。</summary>
    public void Prewarm()
    {
        var (left, top) = (Left, Top);
        ShowActivated = false;
        Left = -32000;
        Top = -32000;
        Show();
        Hide();
        ShowActivated = true;
        (Left, Top) = (left, top);
    }

    public void ShowFor(CaptureResult result, string translation = "")
    {
        _result = result;
        _acknowledgedDuplicateHash = null;

        var src = result.Source;
        LoadCategories(src.IsOwnProcess ? null : SourceMemoryStore.KeyFor(src.ProcessName, result.Url));
        ApplyCompact(_services.Settings.QuickCaptureCompact, resize: false);
        SourceText.Text = string.IsNullOrEmpty(src.AppName) || src.IsOwnProcess
            ? $"手动输入 · {DateTime.Now:HH:mm}"
            : $"{(result.Method == "ocr" ? "截图识字 · " : "")}来自 {src.AppName}{(src.Title.Length > 0 ? " · " + src.Title : "")}";
        SourceText.ToolTip = SourceText.Text;

        // 截图识字的结果按行断开，默认自动整理成段落（可以点"还原"看原样）
        var text = result.Text;
        var autoTidied = false;
        if (result.Method == "ocr" && _services.Settings.OcrAutoTidy && text.Length > 0)
        {
            var tidied = TextTidy.Tidy(text);
            autoTidied = tidied != text;
            text = tidied;
        }
        SetTranslation("", "");
        SetBody(text);
        SetTranslation(translation, translation.Length > 0 ? TextUtil.ContentHash(BodyText) : "");
        TranslateOcrButton.Visibility = result.Method == "ocr" ? Visibility.Visible : Visibility.Collapsed;
        _beforeTidy = autoTidied ? result.Text : null;
        UpdateTidyButton();
        _initialBody = text;
        // 截图识字：图片默认不存，没识别到文字时默认存（只存图）
        SetImage(result.Image, check: result.Image is not null && text.Trim().Length == 0);
        NoteBox.Text = "";
        TagsBox.Text = "";
        UrlBox.Text = result.Url;
        _starred = false;
        UpdateStarVisual();
        UpdateCollectListVisual();

        var message = result.Message;
        if (result.Status == CaptureStatus.Success && result.Note.Length > 0) message = result.Note;
        else if (result.Note.Length > 0) message += " " + result.Note;
        if (autoTidied) message = message.TrimEnd() + "已自动整理断行和标点，点“还原”可以看识别原样。";
        ShowStatus(message, result.Status == CaptureStatus.Success ? "info" : "warn",
            showPaste: result.Status is not (CaptureStatus.Success or CaptureStatus.OwnWindow));

        UpdateLengthState();
        CheckDuplicate(acknowledge: true);

        WindowHelper.PlaceOnMonitorOf(this, src.Hwnd);
        Show();
        WindowHelper.FitAndCenter(this, verticalRatio: 0.33);
        WindowHelper.ForceForeground(this);
        FocusBody(atStart: true);
    }

    /// <summary>这次摘录的来源记忆键（网站或程序），保存时记下选的分类。</summary>
    string? _memoryKey;

    /// <summary>
    /// 分类默认进收件箱；从同一个网站 / 程序摘录过的，默认选上次存的分类（可以在设置里关掉）。
    /// 下拉框旁边列出最近用过的几个分类。
    /// </summary>
    void LoadCategories(string? memoryKey)
    {
        _memoryKey = memoryKey;
        var categories = _services.Categories.List();
        CategoryBox.ItemsSource = categories;
        Category? pick = null;
        CategoryHint.Visibility = Visibility.Collapsed;
        if (memoryKey is not null && _services.Settings.RememberSourceCategory)
        {
            try
            {
                if (_services.SourceMemory.Recall(memoryKey) is { } remembered && categories.FirstOrDefault(c => c.Id == remembered) is { } c && !c.IsInbox)
                {
                    pick = c;
                    CategoryHint.Text = memoryKey.StartsWith("d:", StringComparison.Ordinal) ? "上次从这个网站存在这里" : "上次从这个程序存在这里";
                    CategoryHint.Visibility = Visibility.Visible;
                }
            }
            catch (Exception) { }
        }
        CategoryBox.SelectedItem = pick ?? categories.FirstOrDefault(c => c.IsInbox) ?? categories.FirstOrDefault();
        BuildRecent(categories);
    }

    void BuildRecent(IReadOnlyList<Category> categories)
    {
        var recent = _services.Settings.RecentCategoryIds
            .Select(id => categories.FirstOrDefault(c => c.Id == id)).OfType<Category>().Take(3).ToList();
        var chips = recent.Select(c =>
        {
            var chip = new System.Windows.Controls.RadioButton
            {
                Content = c.Name, Tag = c, GroupName = "RecentCategory", ToolTip = $"存到「{c.Name}」",
                IsChecked = (CategoryBox.SelectedItem as Category)?.Id == c.Id,
            };
            chip.SetResourceReference(StyleProperty, "RecentChip");
            chip.Checked += (_, _) =>
            {
                var match = ((IEnumerable<Category>)CategoryBox.ItemsSource).FirstOrDefault(x => x.Id == c.Id);
                if (match is not null && CategoryBox.SelectedItem != match) CategoryBox.SelectedItem = match;
            };
            return chip;
        }).ToList();
        RecentPanel.ItemsSource = chips;
    }

    void OnCategoryChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var id = (CategoryBox.SelectedItem as Category)?.Id;
        if (RecentPanel.ItemsSource is IEnumerable<System.Windows.Controls.RadioButton> chips)
            foreach (var chip in chips) chip.IsChecked = (chip.Tag as Category)?.Id == id;
        // 用户自己换了分类："上次存在这里"的提示就不对了
        if (e.RemovedItems.Count > 0 && IsVisible) CategoryHint.Visibility = Visibility.Collapsed;
    }

    /// <summary>Ctrl+1 ~ Ctrl+9 选下拉框里的第几个分类；Ctrl+Shift+Enter 保存后接着录下一条。</summary>
    void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            Save(continueAfter: true);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.D)
        {
            _starred = !_starred;
            UpdateStarVisual();
            e.Handled = true;
            return;
        }
        var n = e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D1 : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1;
        if (n < 0 || CategoryBox.Items.Count <= n) return;
        CategoryBox.SelectedIndex = n;
        e.Handled = true;
    }

    void OnToggleStar(object sender, RoutedEventArgs e)
    {
        _starred = !_starred;
        UpdateStarVisual();
    }

    void UpdateStarVisual()
    {
        StarToggle.Content = _starred ? "\uE735" : "\uE734";
        StarToggle.SetResourceReference(ForegroundProperty, _starred ? "MarkerBrush" : "InkSecondaryBrush");
        StarToggle.ToolTip = _starred ? "已标记星标：保存时自动加星标（Ctrl+D 取消）" : "保存时加上星标（Ctrl+D）";
    }

    void OnPickCollectList(object sender, RoutedEventArgs e)
    {
        var lists = _services.MaterialLists.List();
        var entries = new List<Library.MenuEntry>();
        foreach (var list in lists)
        {
            var id = list.Id;
            var active = _lockedMaterialListId == id;
            entries.Add(new(active ? $"✓ 锁定：{list.Name}" : list.Name, () =>
            {
                _lockedMaterialListId = active ? null : id;
                UpdateCollectListVisual();
            }));
        }
        entries.Add(new("+ 新建并锁定清单…", () =>
        {
            Topmost = false;
            try
            {
                if (TextPromptWindow.Ask(this, "新建素材清单", "清单名称（保存后将自动连续收入此清单）") is { } name)
                {
                    _lockedMaterialListId = _services.MaterialLists.Create(name);
                    UpdateCollectListVisual();
                }
            }
            catch (InvalidOperationException ex) { ShowStatus(ex.Message, "warn"); }
            finally { Topmost = true; }
        }, SeparatorBefore: lists.Count > 0));
        if (_lockedMaterialListId is not null)
        {
            entries.Add(new("取消清单锁定", () =>
            {
                _lockedMaterialListId = null;
                UpdateCollectListVisual();
            }, SeparatorBefore: true));
        }
        LibraryMenus.Show(entries, CollectListButton);
    }

    void UpdateCollectListVisual()
    {
        MaterialList? locked = null;
        if (_lockedMaterialListId is { } id)
        {
            locked = _services.MaterialLists.List().FirstOrDefault(l => l.Id == id);
            if (locked is null) _lockedMaterialListId = null;
        }
        if (locked is not null)
        {
            var name = locked.Name.Length > 8 ? locked.Name[..8] + "…" : locked.Name;
            CollectListButton.Content = $"清单：{name} ⌄";
            CollectListButton.SetResourceReference(StyleProperty, "SoftAccentButton");
            CollectListButton.ToolTip = $"连续收集模式已开启：保存时自动收入「{locked.Name}」（点击切换或取消）";
        }
        else
        {
            CollectListButton.Content = "加入清单 ⌄";
            CollectListButton.SetResourceReference(StyleProperty, "GhostButton");
            CollectListButton.ToolTip = "连续收集模式：锁定目标素材清单，每次保存自动收入该清单";
        }
    }

    // ---------- 精简模式 ----------

    /// <summary>精简模式：标签、备注、链接收起来，窗口变矮。resize：同时调整窗口高度（用户点按钮时）。</summary>
    void ApplyCompact(bool compact, bool resize)
    {
        if (resize && IsLoaded)
        {
            var delta = MorePanel.ActualHeight + MorePanel.Margin.Top;
            if (compact && MorePanel.Visibility == Visibility.Visible) Height = Math.Max(MinHeight, Height - delta);
            else if (!compact && MorePanel.Visibility != Visibility.Visible)
            {
                MorePanel.Visibility = Visibility.Visible;
                MorePanel.UpdateLayout();
                Height += MorePanel.ActualHeight + MorePanel.Margin.Top;
            }
        }
        else if (!IsVisible)
            Height = compact ? 400 : 560;
        MorePanel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        MoreLabel.Text = compact ? "标签、备注与链接" : "收起附加信息";
        MoreIcon.Text = compact ? "" : "";
    }

    void OnToggleMore(object sender, RoutedEventArgs e)
    {
        var compact = MorePanel.Visibility == Visibility.Visible;
        _services.Settings.QuickCaptureCompact = compact;
        App.Current.TrySaveSettings();
        ApplyCompact(compact, resize: true);
        if (!compact) TagsBox.FocusInput();
    }

    void ShowStatus(string message, string kind, bool showPaste = false)
    {
        StatusBanner.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        StatusBanner.Tag = kind;
        StatusText.Text = message;
        PasteButton.Visibility = showPaste ? Visibility.Visible : Visibility.Collapsed;
        TruncateButton.Visibility = Visibility.Collapsed;
    }

    void OnBodyChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateLengthState();
        if (_duplicateId is not null && TextUtil.ContentHash(BodyText) != _acknowledgedDuplicateHash)
            HideDuplicate();
        // 整理之后用户又改了正文："还原"会丢掉这些修改，所以不再提供
        if (!_settingBody && _beforeTidy is not null)
        {
            _beforeTidy = null;
            UpdateTidyButton();
        }
    }

    void SetBody(string text)
    {
        _settingBody = true;
        try
        {
            var rich = text.Length <= Library.DetailViewModel.RichEditLimit;
            RichBox.Visibility = rich ? Visibility.Visible : Visibility.Collapsed;
            BodyBox.Visibility = rich ? Visibility.Collapsed : Visibility.Visible;
            RichBox.Markdown = rich ? text : "";
            BodyBox.Text = rich ? "" : text;
        }
        finally { _settingBody = false; }
        UpdateLengthState();
    }

    void UpdateTidyButton()
    {
        var undo = _beforeTidy is not null;
        TidyLabel.Text = undo ? "还原" : "整理文本";
        TidyIcon.Text = undo ? "" : "";
        TidyButton.ToolTip = undo
            ? "撤销整理，恢复整理前的原样"
            : "合并 PDF、扫描件里的断行，去掉多余空格，汉字旁的标点改成全角";
    }

    void OnTidy(object sender, RoutedEventArgs e)
    {
        if (_beforeTidy is { } original)
        {
            SetBody(original);
            _beforeTidy = null;
            UpdateTidyButton();
            ShowStatus("已还原为整理前的原样。", "info");
            FocusBody();
            return;
        }

        var text = BodyText;
        if (string.IsNullOrWhiteSpace(text)) return;
        var tidied = TextTidy.Tidy(text);
        if (tidied == text)
        {
            ShowStatus("没有需要整理的地方。", "info");
            return;
        }
        var lines = (text.Count(c => c == '\n'), tidied.Count(c => c == '\n'));
        SetBody(tidied);
        _beforeTidy = text;
        UpdateTidyButton();
        var merged = lines.Item1 - lines.Item2;
        ShowStatus(merged > 0 ? $"已整理：合并了 {merged} 处断行。不满意可以点“还原”。" : "已整理空格和标点。不满意可以点“还原”。", "info");
        FocusBody(atStart: true);
    }

    void UpdateLengthState()
    {
        var text = BodyText;
        var formatted = TextUtil.FormatWordCount(text);
        CountText.Text = formatted.Length > 0 ? formatted : "0 字";
        var tooLong = TextUtil.ExceedsLimit(text);
        SaveButton.IsEnabled = !tooLong;
        TranslateOcrButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
        if (!_settingBody && _translatedBodyHash is not null && TextUtil.ContentHash(text) != _translatedBodyHash)
        {
            SetTranslation("", "");
            ShowStatus("原文已修改，之前的译文已从草稿移除。", "info");
        }
        if (tooLong)
        {
            ShowStatus("正文超过 1 MB 上限，无法保存。可以截断后保存，或取消。", "error");
            TruncateButton.Visibility = Visibility.Visible;
        }
        else if (TruncateButton.Visibility == Visibility.Visible)
        {
            ShowStatus("", "info");
        }
    }

    /// <summary>检查是否已有相同正文。acknowledge 为 true 时提示一次后允许直接保存。</summary>
    bool CheckDuplicate(bool acknowledge)
    {
        var body = BodyText;
        DuplicateInfo? dup;
        var canAttach = false;
        try
        {
            dup = _services.Excerpts.FindDuplicate(body);
            canAttach = _translation.Length > 0 && dup is not null &&
                _services.Excerpts.Get(dup.Id) is { DeletedAt: null, Translation.Length: 0 };
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            _services.Log.Event("duplicate-check", ex.GetType().Name);
            dup = null;
        }

        if (dup is null)
        {
            HideDuplicate();
            return false;
        }
        var hash = TextUtil.ContentHash(body);
        var alreadySeen = _acknowledgedDuplicateHash == hash;
        DuplicateText.Text = $"相同内容已保存在「{dup.CategoryName}」（{dup.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}）。" +
                             (acknowledge || alreadySeen ? "仍要保存可以直接点保存。" : "再按一次保存将仍然保存。");
        var block = !acknowledge && !alreadySeen;
        _acknowledgedDuplicateHash = hash;
        _duplicateId = dup.Id;
        AttachTranslationButton.Visibility = canAttach ? Visibility.Visible : Visibility.Collapsed;
        DuplicateBanner.Visibility = Visibility.Visible;
        return block;
    }

    void HideDuplicate()
    {
        _duplicateId = null;
        DuplicateBanner.Visibility = Visibility.Collapsed;
    }

    void SetTranslation(string translation, string originalHash)
    {
        _translation = translation;
        _translatedBodyHash = translation.Length > 0 ? originalHash : null;
        DraftTranslationBox.Text = translation;
        TranslationPreview.IsExpanded = false;
        TranslationPreview.Visibility = translation.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AttachTranslationButton.Visibility = Visibility.Collapsed;
    }

    async void OnTranslateOcr(object sender, RoutedEventArgs e)
    {
        if (_result is not { Method: "ocr" } draft || TranslateOcrAsync is not { } translate) return;
        if (!_services.Settings.Translation.Enabled)
        {
            Topmost = false;
            App.Current.ShowTranslationSettings();
            return;
        }

        var body = BodyText;
        var originalHash = TextUtil.ContentHash(body);
        var plain = Core.Markup.LiteMarkdown.ToPlainText(body);
        if (string.IsNullOrWhiteSpace(plain) || plain.Length > Translation.TranslationClient.MaxTextLength)
        {
            ShowStatus($"请保留 1 至 {Translation.TranslationClient.MaxTextLength:N0} 字的识别文字。", "warn");
            return;
        }
        await translate(new CaptureResult { Status = CaptureStatus.Success, Method = "ocr", Source = draft.Source, Text = plain }, translation =>
        {
            if (!IsVisible || _result != draft || TextUtil.ContentHash(BodyText) != originalHash)
                return "截图摘录的草稿已修改或关闭，请从当前草稿重新翻译。";
            SetTranslation(translation, originalHash);
            CheckDuplicate(acknowledge: true);
            ShowStatus("译文已附上。点“保存”即可保存原文与译文。", "info");
            return null;
        });
    }

    void OnAttachTranslation(object sender, RoutedEventArgs e)
    {
        if (_duplicateId is not { } id || _translation.Length == 0) return;
        try
        {
            if (!_services.Excerpts.TryAddTranslation(id, BodyText, _translation))
            {
                CheckDuplicate(acknowledge: true);
                ShowStatus("已有摘录已改变或已有译文。仍可保存为新的双语摘录。", "warn");
                return;
            }
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            _services.Log.Event("translation-save", ex.GetType().Name);
            ShowStatus("暂时无法补译文，当前草稿仍可继续保存。", "error");
            return;
        }
        SetTranslation("", "");
        _services.NotifyDataChanged();
        ShowStatus("译文已补到已有摘录。可点“查看已有摘录”，或关闭当前草稿。", "info");
    }

    void OnViewDuplicate(object sender, RoutedEventArgs e)
    {
        if (_duplicateId is not { } id) return;

        Excerpt? existing;
        try { existing = _services.Excerpts.Get(id); }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            _services.Log.Event("duplicate-open", ex.SqliteErrorCode.ToString());
            ShowStatus("暂时无法打开已有摘录，请稍后重试。", "error");
            return;
        }

        if (existing is not { DeletedAt: null } || TextUtil.ContentHash(existing.Body) != _acknowledgedDuplicateHash)
        {
            HideDuplicate();
            _acknowledgedDuplicateHash = null;
            ShowStatus("已有摘录已修改或删除，可以继续保存当前内容。", "info");
            return;
        }

        Topmost = false;
        App.Current.OpenInLibrary(id, "");
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        Topmost = true;
    }

    void OnSave(object sender, RoutedEventArgs e) => Save(continueAfter: false);

    /// <summary>保存。continueAfter：保存后不关窗口，清空正文和备注（分类、标签、链接保留），接着录下一条。</summary>
    void Save(bool continueAfter)
    {
        if (!SaveButton.IsEnabled) return;
        var body = BodyText;
        if (_translatedBodyHash is not null && TextUtil.ContentHash(body) != _translatedBodyHash)
        {
            SetTranslation("", "");
            ShowStatus("原文已修改，之前的译文已从草稿移除。请确认后再保存。", "info");
            return;
        }
        var withImage = _image is not null && SaveImageBox.IsChecked == true;
        if (string.IsNullOrWhiteSpace(body) && !withImage)
        {
            ShowStatus("正文是空的，没有可保存的内容。", "warn", showPaste: true);
            FocusBody();
            return;
        }
        if (CheckDuplicate(acknowledge: false)) return;

        var category = CategoryBox.SelectedItem as Category;
        var src = _result?.Source;
        var manual = src is null || src.IsOwnProcess || src.Hwnd == IntPtr.Zero;
        var draft = new ExcerptDraft
        {
            Body = body,
            Translation = _translation,
            Note = NoteBox.Text,
            CategoryId = category?.Id ?? CategoryStore.InboxId,
            Tags = TextUtil.ParseTags(TagsBox.Text),
            Starred = _starred,
            Source = new ExcerptSource
            {
                App = manual ? "手动输入" : src!.AppName,
                Process = manual ? "" : src!.ProcessName,
                Title = manual ? "" : src!.Title,
                Url = UrlBox.Text,
                CaptureMethod = manual ? "manual" : body == _initialBody ? _result!.Method : _result!.Method + "+edited",
            },
        };

        long id;
        try
        {
            if (withImage) draft = new ExcerptDraft
            {
                Body = draft.Body, Translation = draft.Translation, Note = draft.Note,
                CategoryId = draft.CategoryId, Tags = draft.Tags, Starred = draft.Starred, Source = draft.Source,
                Attachments = [ImageHelper.Save(_services.Attachments, _image!)],
            };
            id = _services.Excerpts.Add(draft);
            if (_lockedMaterialListId is { } lockedListId)
            {
                try { _services.MaterialLists.Add(lockedListId, [id]); }
                catch (InvalidOperationException) { _lockedMaterialListId = null; UpdateCollectListVisual(); }
            }
        }
        catch (Exception ex)
        {
            // 写入失败（磁盘满、文件被锁、只读等）：保留窗口和内容，不提示成功
            _services.Log.Event("save-error", ex.GetType().Name);
            ShowStatus($"保存失败：{ex.Message}\n内容仍保留在窗口中，可以稍后重试或复制出来。", "error");
            return;
        }

        if (!manual) Saved?.Invoke(id, src!);
        RememberCategory(draft.CategoryId);
        _services.NotifyDataChanged();
        if (!continueAfter)
        {
            CloseAndReturnFocus();
            return;
        }
        SetBody("");
        SetTranslation("", "");
        _initialBody = "";
        _beforeTidy = null;
        _acknowledgedDuplicateHash = null;
        UpdateTidyButton();
        NoteBox.Clear();
        SetImage(null, check: false);
        HideDuplicate();
        ShowStatus("已保存。可以接着输入下一条，分类和标签不变。", "info");
        BuildRecent((IReadOnlyList<Category>)CategoryBox.ItemsSource);
        FocusBody();
    }

    /// <summary>记下最近用过的分类，以及这个网站 / 程序存到了哪个分类。</summary>
    void RememberCategory(long categoryId)
    {
        var recent = _services.Settings.RecentCategoryIds;
        recent.Remove(categoryId);
        recent.Insert(0, categoryId);
        if (recent.Count > 3) recent.RemoveRange(3, recent.Count - 3);
        App.Current.TrySaveSettings();
        if (_memoryKey is not null && _services.Settings.RememberSourceCategory)
        {
            try { _services.SourceMemory.Remember(_memoryKey, categoryId); }
            catch (Exception ex) { _services.Log.Event("source-memory", ex.GetType().Name); }
        }
    }

    void OnCancel(object sender, RoutedEventArgs e) => CloseAndReturnFocus();

    void CloseAndReturnFocus()
    {
        var target = _result?.Source.Hwnd ?? IntPtr.Zero;
        Hide();
        SetBody("");
        SetTranslation("", "");
        NoteBox.Clear();
        SetImage(null, check: false);
        _result = null;
        WindowHelper.ReturnFocus(target);
    }

    void OnPasteClipboard(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                var pasted = Clipboard.GetText();
                if (UseRich) RichBox.InsertPlainText(pasted);
                else
                {
                    BodyBox.SelectedText = pasted;
                    BodyBox.Focus();
                }
                ShowStatus("", "info");
            }
            else
            {
                ShowStatus("剪贴板里没有文字。", "warn", showPaste: true);
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            ShowStatus("剪贴板正被其他程序占用，请稍后再试。", "warn", showPaste: true);
        }
    }

    // ---------- 图片 ----------

    System.Windows.Media.Imaging.BitmapSource? _image;

    void SetImage(System.Windows.Media.Imaging.BitmapSource? image, bool check)
    {
        _image = image;
        ImagePanel.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        ImagePreview.Source = image;
        SaveImageBox.IsChecked = check;
        ImageInfo.Text = image is null ? "" : $"{image.PixelWidth} × {image.PixelHeight}";
    }

    /// <summary>正文里按 Ctrl+V，剪贴板里只有图片（没有文字）：把图片放进来，默认勾选保存。</summary>
    void OnBodyKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control) return;
        try { if (Clipboard.ContainsText()) return; }
        catch (System.Runtime.InteropServices.COMException) { return; }
        if (ImageHelper.ClipboardImage() is not { } image) return;
        SetImage(image, check: true);
        ShowStatus("已粘贴图片，保存时会一起存进摘录。", "info");
        e.Handled = true;
    }

    void OnImageOnly(object sender, RoutedEventArgs e)
    {
        SetBody("");
        _beforeTidy = null;
        UpdateTidyButton();
        SaveImageBox.IsChecked = true;
        ShowStatus("只保存图片。也可以在正文里写几句说明。", "info");
        FocusBody();
    }

    void OnRemoveImage(object sender, RoutedEventArgs e) => SetImage(null, check: false);

    void OnTruncate(object sender, RoutedEventArgs e)
    {
        SetBody(TextUtil.TruncateToLimit(BodyText));
        ShowStatus("已截断到 1 MB。", "info");
    }

    void OnNewCategory(object sender, RoutedEventArgs e)
    {
        var name = TextPromptWindow.Ask(this, "新建分类", "分类名称");
        if (name is null) return;
        try
        {
            var id = _services.Categories.Create(name);
            LoadCategories(_memoryKey);
            CategoryBox.SelectedItem = ((IEnumerable<Category>)CategoryBox.ItemsSource).First(c => c.Id == id);
            _services.NotifyDataChanged();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "随摘", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (App.Current.IsExiting) return;
        // 关闭按钮等同于取消；窗口只隐藏，下次直接复用
        e.Cancel = true;
        CloseAndReturnFocus();
    }
}
