using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Suizhai.Core;
using Suizhai.Core.Export;
using Suizhai.Core.Storage;

namespace Suizhai.Library;

/// <summary>摘录库右侧的单条详情：正文、备注、分类、标签、链接，以及星标、复制、删除等操作。</summary>
public sealed partial class DetailViewModel : ObservableObject
{
    readonly LibraryViewModel _owner;

    /// <summary>程序在填充字段时置位，避免把加载当成用户修改。</summary>
    bool _loading;

    /// <summary>停止输入约 0.8 秒后自动保存。</summary>
    readonly System.Windows.Threading.DispatcherTimer _autoSave;

    internal DetailViewModel(LibraryViewModel owner)
    {
        _owner = owner;
        _autoSave = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _autoSave.Tick += (_, _) => FlushAutoSave();
    }

    /// <summary>有未保存的修改就立即保存（自动保存的计时到了、切换条目、关闭窗口、Ctrl+S）。成功或没有修改时返回 true。</summary>
    public bool FlushAutoSave()
    {
        // 正文很长时编辑器会攒一会儿再写回：先让它写回
        FlushPendingEdits?.Invoke();
        _autoSave.Stop();
        return !IsDirty || Save();
    }

    /// <summary>界面上的正文编辑器还没写回 Body 的修改，保存前先写回（由详情界面设置）。</summary>
    public Action? FlushPendingEdits { get; set; }

    AppServices Services => _owner.Services;

    /// <summary>打开着的摘录；新建备忘还没保存时为 null。</summary>
    public long? CurrentId { get; private set; }

    /// <summary>这条摘录的来源（手动输入的备忘没有来源）。</summary>
    public SourceGroup? Source { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanActOnSaved))]
    bool _isNew;

    [ObservableProperty] bool _isDirty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    bool _inTrash;

    [ObservableProperty] string _body = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTranslation))]
    string _translation = "";

    public bool HasTranslation => Translation.Trim().Length > 0;

    CancellationTokenSource? _translateCts;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TranslateActionLabel))]
    bool _isTranslating;

    public string TranslateActionLabel => IsTranslating ? "取消翻译" : HasTranslation ? "重新翻译" : "生成译文";
    [ObservableProperty] string _note = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagChips))]
    string _tags = "";
    [ObservableProperty] string _url = "";
    [ObservableProperty] IReadOnlyList<Category> _categories = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CategoryName))]
    Category? _category;
    [ObservableProperty] string _meta = "";
    [ObservableProperty] string _readingTitle = "摘录";

    public string CategoryName => Category?.Name ?? "收件箱";
    public IReadOnlyList<string> TagChips => TextUtil.ParseTags(Tags).Take(5).ToList();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StarGlyph), nameof(StarTip))]
    bool _isStarred;

    [ObservableProperty] string _status = "";
    [ObservableProperty] bool _statusIsError;
    [ObservableProperty] string _countText = "";
    [ObservableProperty] bool _canOpenUrl;

    [ObservableProperty] bool _showSourceActions;
    [ObservableProperty] bool _showSourceLink;
    [ObservableProperty] string _sourceLinkText = "";
    [ObservableProperty] string? _sourceLinkTip;

    /// <summary>
    /// 正文显示成源码（纯文本 + 标记）还是排好版直接改（默认）。正文太长（超过 <see cref="RichEditLimit"/>）时只能看源码。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceGlyph), nameof(SourceTip))]
    bool _isSourceMode;

    /// <summary>源码模式时显示"排版"图标（E8D2 带格式的文字），排版时显示"源码"图标（EA37 纯文本的几行）。</summary>
    public string SourceGlyph => IsSourceMode ? "" : "";
    public string SourceTip => IsSourceMode
        ? Body.Length > RichEditLimit ? "正文太长，只能按源码编辑" : "回到排版视图（直接改排好版的文字）"
        : "查看源码：显示 **加粗**、# 标题 这些标记，直接改标记";

    /// <summary>这条摘录在回顾里。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReviewTip))]
    bool _inReview;

    public string ReviewTip => InReview ? "在回顾里：点一下移出回顾（Ctrl+R）" : "加入回顾（Ctrl+R）：按 1、3、7、15、30、60 天的间隔出现在概览里，帮你记住";

    /// <summary>颜色标签 1–5，0 表示没有。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ColorTip), nameof(HasColorDot))]
    int _colorLabel;

    public string ColorTip => ColorLabel == 0 ? "颜色标签" : $"颜色标签：{ColorLabels.Name(ColorLabel)}";
    public bool HasColorDot => ColorLabel is >= 1 and <= ColorLabels.Count;

    /// <summary>这条摘录的图片（截图摘录、粘贴的图片）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImages))]
    IReadOnlyList<ImageItem> _images = [];

    public bool HasImages => Images.Count > 0;

    /// <summary>关联的摘录、引用了的、引用了这条的。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRelated), nameof(RelatedBadge))]
    IReadOnlyList<RelatedItem> _related = [];

    public bool HasRelated => Related.Count > 0;
    public string RelatedBadge => Related.Count > 0 ? $"{Related.Count} 条关联" : "";

    /// <summary>正文太长时（超过 30 万字）排版编辑会很慢，一直用源码编辑框显示。</summary>
    public const int RichEditLimit = 300_000;

    public bool IsEditable => !InTrash;

    /// <summary>已经保存过的摘录才能加星标、复制为 Markdown、删除。</summary>
    public bool CanActOnSaved => !IsNew;

    public string StarGlyph => IsStarred ? "" : "";
    public string StarTip => IsStarred ? "取消星标（Ctrl+D）" : "加星标（Ctrl+D）：常用的内容集中在“星标”里，快速搜索中也排在最前";

    partial void OnBodyChanged(string value)
    {
        if (MarkChanged()) UpdateCount();
    }

    partial void OnTranslationChanged(string value)
    {
        OnPropertyChanged(nameof(TranslateActionLabel));
        MarkChanged();
    }

    partial void OnNoteChanged(string value) => MarkChanged();
    partial void OnTagsChanged(string value) => MarkChanged();
    partial void OnCategoryChanged(Category? value) => MarkChanged();

    partial void OnUrlChanged(string value)
    {
        MarkChanged();
        CanOpenUrl = TryGetWebUri(value, out _);
    }

    /// <summary>用户改了内容：标记为未保存。返回是否算作修改。</summary>
    bool MarkChanged()
    {
        if (_loading || _owner.Pane != LibraryPane.Detail || InTrash) return false;
        IsDirty = true;
        Status = "";
        _autoSave.Stop();
        _autoSave.Start();
        return true;
    }

    void UpdateCount()
    {
        var count = TextUtil.FormatWordCount(Body);
        CountText = TextUtil.ExceedsLimit(Body) ? $"{count}（超过 1 MB 上限）" : count;
        CanOpenUrl = TryGetWebUri(Url, out _);
    }

    static bool TryGetWebUri(string text, out Uri uri) =>
        Uri.TryCreate(text.Trim(), UriKind.Absolute, out uri!) && uri.Scheme is "http" or "https";

    /// <summary>底部状态文字：成功用墨绿，出错用红色。</summary>
    internal void SetStatus(string message, bool error = false)
    {
        StatusIsError = error;
        Status = message;
    }

    // ---------- 载入 ----------

    /// <summary>分类列表变了（新建、重命名分类）：保持当前选择，不算修改。</summary>
    internal void ReplaceCategories(IReadOnlyList<Category> categories)
    {
        var selected = Category?.Id;
        _loading = true;
        Categories = categories;
        Category = categories.FirstOrDefault(c => c.Id == selected);
        _loading = false;
    }

    internal void Clear()
    {
        CancelTranslation();
        _autoSave.Stop();
        CurrentId = null;
        IsNew = false;
        IsDirty = false;
    }

    internal void DiscardChanges()
    {
        CancelTranslation();
        _autoSave.Stop();
        IsDirty = false;
        IsNew = false;
    }

    internal void Dispose()
    {
        CancelTranslation();
        _autoSave.Stop();
    }

    void CancelTranslation()
    {
        if (_translateCts is { } cts)
        {
            _translateCts = null;
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        IsTranslating = false;
    }

    internal bool Load(long id)
    {
        CancelTranslation();
        _autoSave.Stop();
        var e = Services.Excerpts.Get(id);
        if (e is null) return false;

        _loading = true;
        CurrentId = id;
        IsNew = false;
        InTrash = e.DeletedAt is not null;
        Body = e.Body;
        Translation = e.Translation;
        Note = e.Note;
        Tags = string.Join(" ", e.Tags);
        Url = e.SourceUrl;
        Category = Categories.FirstOrDefault(c => c.Id == e.CategoryId);
        UpdateMeta(e);
        _loading = false;

        UpdateSourceLink(e);
        IsStarred = e.IsStarred;
        ColorLabel = e.ColorLabel ?? 0;
        InReview = Services.Reviews.Contains(id);
        LoadImages();
        LoadRelated();
        IsSourceMode = e.Body.Length > RichEditLimit;
        IsDirty = false;
        Status = "";
        UpdateCount();
        return true;
    }

    /// <summary>在排版视图和源码之间切换。</summary>
    [RelayCommand]
    void ToggleSourceMode()
    {
        FlushPendingEdits?.Invoke();
        if (IsSourceMode && Body.Length > RichEditLimit) return;
        IsSourceMode = !IsSourceMode;
    }

    [RelayCommand]
    void ToggleReview() => _owner.ToggleReviewCommand.Execute(null);

    /// <summary>颜色标签菜单。</summary>
    public IReadOnlyList<MenuEntry> ColorMenu() => CurrentId is { } id && !IsNew ? _owner.ColorMenu([id], ColorLabel) : [];

    /// <summary>阅读视图里点了链接。</summary>
    public void OpenLink(string url)
    {
        if (!Core.Markup.LiteMarkdown.IsSafeUrl(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (_owner.Ui.OpenUrl(uri) is { } error) SetStatus($"无法打开链接：{error}", error: true);
    }

    [RelayCommand]
    void SetColorLabel(string? parameter)
    {
        if (int.TryParse(parameter, out var label)) SetColor(label);
    }

    public void SetColor(int label)
    {
        if (CurrentId is { } id && !IsNew && label != ColorLabel) _owner.SetColor([id], label);
    }

    /// <summary>把正文（源码）里选中的一段拆成新摘录。</summary>
    public void SplitSelection(int start, int length) => _owner.SplitCurrent(start, length);

    /// <summary>排版视图里拆分：编辑器已经算好了剩下的正文和拆出去的正文。</summary>
    public void SplitSelection(string remaining, string piece)
    {
        // 先把编辑器里的修改存下来（剩下的部分以保存后的正文为准）
        FlushPendingEdits?.Invoke();
        _owner.SplitCurrent(remaining, piece);
    }

    /// <summary>保存时间、修改时间、来源。</summary>
    void UpdateMeta(Excerpt e)
    {
        // 标题去掉"- 个人 - Microsoft Edge"这类后缀，程序名已经写在前面了
        var sourceTitle = SourceNames.Clean(e.SourceTitle, e.SourceApp);
        ReadingTitle = string.IsNullOrWhiteSpace(sourceTitle) ? string.IsNullOrWhiteSpace(e.SourceApp) ? "摘录" : e.SourceApp : sourceTitle;
        var meta = $"保存于 {LibraryFormat.Time(e.CreatedAt)}";
        if (e.UpdatedAt - e.CreatedAt > TimeSpan.FromSeconds(1)) meta += $" · 修改于 {LibraryFormat.Time(e.UpdatedAt)}";
        if (e.DeletedAt is { } deleted) meta += $" · 删除于 {LibraryFormat.Time(deleted)}";
        if (!string.IsNullOrWhiteSpace(e.SourceApp) && ReadingTitle != e.SourceApp) meta = $"{e.SourceApp} · {meta}";
        Meta = meta;
    }

    internal bool IsStaleComparedTo(Excerpt latest)
    {
        if (latest.Body != Body || latest.Translation != Translation || latest.Note != Note ||
            latest.CategoryId != Category?.Id || latest.SourceUrl != Url ||
            latest.IsStarred != IsStarred || (latest.ColorLabel ?? 0) != ColorLabel ||
            (latest.DeletedAt is not null) != InTrash)
            return true;
        var latestTags = string.Join(" ", latest.Tags);
        if (!string.Equals(latestTags, Tags, StringComparison.Ordinal)) return true;
        if (Services.Reviews.Contains(latest.Id) != InReview) return true;
        var latestImages = Services.Attachments.ForExcerpt(latest.Id);
        if (latestImages.Count != Images.Count || latestImages.Zip(Images).Any(p => p.First.Id != p.Second.Attachment.Id)) return true;
        var latestLinks = Services.Links.Related(latest.Id);
        if (latestLinks.Count != Related.Count || latestLinks.Zip(Related).Any(p => p.First.Id != p.Second.Id || p.First.Kind != p.Second.Kind)) return true;
        return false;
    }

    /// <summary>新建备忘：在标签、来源、分类视图里新建时，预先带上对应的标签、链接、分类。</summary>
    internal void BeginNew(NavItem? view)
    {
        CancelTranslation();
        _autoSave.Stop();
        _loading = true;
        CurrentId = null;
        IsNew = true;
        InTrash = false;
        Body = "";
        Translation = "";
        Note = "";
        // 在某个标签下新建，就预先带上这个标签
        Tags = view?.Kind == NavKind.Tag ? view.Name : "";
        // 在某个网页来源下新建，就预先填上这个网页的链接，新备忘也会归到这个来源里
        Url = view is { Kind: NavKind.Source, Source: { } src } ? src.Url : "";
        Source = null;
        ShowSourceActions = false;
        ShowSourceLink = false;
        Category = Categories.FirstOrDefault(c => view?.Kind == NavKind.Category && c.Id == view.Id)
                   ?? Categories.FirstOrDefault(c => c.IsInbox);
        ReadingTitle = "新建备忘";
        Meta = "";
        IsStarred = false;
        ColorLabel = 0;
        InReview = false;
        Images = [];
        Related = [];
        IsSourceMode = false;
        _loading = false;

        IsDirty = false;
        Status = "";
        UpdateCount();
    }

    /// <summary>这条摘录的来源下还有别的摘录时，显示"同一来源的 N 条"。已经在这个来源视图里就不显示。</summary>
    internal void UpdateSourceLink(Excerpt e)
    {
        Source = e.DeletedAt is null ? Services.Excerpts.SourceGroupOf(e.Id) : null;
        var show = Source is { Count: >= 2 } s && !(_owner.CurrentNav is { Kind: NavKind.Source } v && v.Source?.Key == s.Key);
        ShowSourceLink = show;
        // 有来源（不是手动输入）就可以整理来源
        ShowSourceActions = Source is not null;
        if (show)
        {
            SourceLinkText = $"同一来源的 {Source!.Count} 条摘录";
            SourceLinkTip = $"查看来自「{Source.DisplayTitle}」的全部摘录";
        }
    }

    // ---------- 保存 ----------

    /// <summary>
    /// 保存修改（或新建备忘）。成功（或没有修改）返回 true；正文为空、超过上限或写入失败时返回 false，原因写在 Status 里，修改保留。
    /// 保存后只更新"修改于"等信息，不重新填正文等输入框，正在输入的光标位置不受影响。
    /// </summary>
    public bool Save()
    {
        _autoSave.Stop();
        if (!IsDirty) return true;
        var body = Body;
        var translation = Translation.Trim();
        if (string.IsNullOrWhiteSpace(body) && Images.Count == 0) { SetStatus("正文不能为空。", error: true); return false; }
        if (TextUtil.ExceedsLimit(body)) { SetStatus("正文超过 1 MB 上限，请删减后再保存。", error: true); return false; }
        if (TextUtil.ExceedsLimit(translation)) { SetStatus("译文超过 1 MB 上限，请删减后再保存。", error: true); return false; }

        var categoryId = Category?.Id ?? CategoryStore.InboxId;
        var tags = TextUtil.ParseTags(Tags);
        // 新建、改了分类/标签或双语状态变化：侧栏和列表双语标记都可能变，要整体刷新
        var structural = true;
        try
        {
            if (IsNew)
            {
                CurrentId = Services.Excerpts.Add(new ExcerptDraft
                {
                    Body = body,
                    Translation = translation,
                    Note = Note,
                    CategoryId = categoryId,
                    Tags = tags,
                    Source = new ExcerptSource { App = "手动输入", Url = Url, CaptureMethod = "manual" },
                });
                IsNew = false;
                // 在"星标"里新建的备忘直接加上星标，保存后还留在这个列表里
                if (_owner.CurrentNav?.Kind == NavKind.Starred) Services.Excerpts.SetStarred(CurrentId.Value, true);
                // 在"回顾"里新建的直接加入回顾
                if (_owner.CurrentNav?.Kind == NavKind.Review)
                {
                    Services.Reviews.Add([CurrentId.Value], DateTime.Today);
                    InReview = true;
                }
            }
            else if (CurrentId is { } id)
            {
                // 改了又改回去（内容和数据库里一样）：不算修改，"修改于"不变
                var saved = Services.Excerpts.Get(id);
                var sameTags = saved is not null && saved.Tags.Order(StringComparer.Ordinal).SequenceEqual(tags.Order(StringComparer.Ordinal));
                if (saved is not null && saved.Body == body && saved.Translation == translation && saved.Note == Note.Trim() && saved.CategoryId == categoryId
                    && saved.SourceUrl == Url.Trim() && sameTags)
                {
                    IsDirty = false;
                    return true;
                }
                structural = saved is null || saved.CategoryId != categoryId || !sameTags
                             || (saved.Translation.Length > 0) != (translation.Length > 0);
                Services.Excerpts.Update(id, body, Note, categoryId, tags, Url, translation);
            }
        }
        catch (Exception ex)
        {
            Services.Log.Event("save-error", ex.GetType().Name);
            SetStatus($"保存失败：{ex.Message}", error: true);
            return false;
        }

        IsDirty = false;
        if (CurrentId is { } savedId && Services.Excerpts.Get(savedId) is { } latest)
        {
            UpdateMeta(latest);
            UpdateSourceLink(latest);
            // 备注、正文里可能新写了 [[#编号]] 引用
            LoadRelated();
        }
        SetStatus($"已保存 · {DateTime.Now:HH:mm}");
        if (CurrentId is { } notifyId) _owner.NotifyDetailSaved(notifyId, structural);
        else Services.NotifyDataChanged();
        return true;
    }

    // ---------- 操作 ----------

    [RelayCommand]
    void ToggleStar() => _owner.ToggleStarCommand.Execute(null);

    [RelayCommand]
    void CopyBody() => CopyText(Body, "已复制原文");

    [RelayCommand]
    void CopyTranslation() => CopyText(Translation.Trim(), "已复制译文");

    /// <summary>在摘录库内直接为当前摘录生成或更新译文；再次点击可取消。</summary>
    [RelayCommand]
    async Task GenerateTranslationAsync()
    {
        if (InTrash) return;
        if (IsTranslating)
        {
            CancelTranslation();
            SetStatus("已取消翻译。");
            return;
        }
        FlushPendingEdits?.Invoke();
        var source = Body.Trim();
        if (source.Length == 0)
        {
            SetStatus("没有可翻译的正文。", error: true);
            return;
        }
        var settings = Services.Settings.Translation;
        if (!settings.Enabled)
        {
            SetStatus("请先在「设置 → 翻译」里启用并配置翻译服务。");
            _owner.Ui.OpenSettings(SettingsPage.Translation);
            return;
        }
        var targetId = CurrentId;
        var targetIsNew = IsNew;
        var targetLang = Suizhai.Translation.TranslationClient.Languages.Contains(settings.TargetLanguage)
            ? settings.TargetLanguage : Suizhai.Translation.TranslationClient.Languages[0];
        using var cts = new CancellationTokenSource();
        _translateCts = cts;
        IsTranslating = true;
        SetStatus("正在生成译文…");
        try
        {
            var translated = await Suizhai.Translation.TranslationClient.TranslateAsync(settings, source, targetLang, cts.Token);
            if (cts.IsCancellationRequested || CurrentId != targetId || IsNew != targetIsNew) return;
            Translation = translated;
            if (Save()) SetStatus("已生成并保存译文");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (CurrentId == targetId && IsNew == targetIsNew) SetStatus("已取消翻译。");
        }
        catch (OperationCanceledException)
        {
            if (CurrentId == targetId && IsNew == targetIsNew) SetStatus("翻译超时，请检查网络或接口状态。", error: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Net.Http.HttpRequestException or InvalidDataException)
        {
            if (CurrentId == targetId && IsNew == targetIsNew) SetStatus($"翻译失败：{ex.Message}", error: true);
        }
        finally
        {
            if (ReferenceEquals(_translateCts, cts))
            {
                _translateCts = null;
                IsTranslating = false;
            }
        }
    }

    [RelayCommand]
    void CopyMarkdown()
    {
        // 先把正在编辑的内容存下来，复制出去的才是最新的
        var saved = FlushAutoSave();
        if (CurrentId is not { } id || Services.Excerpts.Get(id) is not { } excerpt) return;
        CopyText(MarkdownExporter.FormatOne(excerpt), saved ? "已复制为 Markdown" : "已复制（不含没能保存的修改）");
    }

    void CopyText(string text, string done)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (_owner.Ui.SetClipboard(text)) SetStatus(done);
        else SetStatus("剪贴板正被其他程序占用，请稍后再试。", error: true);
    }

    [RelayCommand]
    void Delete()
    {
        if (CurrentId is not { } id || IsNew) return;
        var index = _owner.IndexOfCurrent();
        _autoSave.Stop();
        try { Services.Excerpts.MoveToTrash(id); }
        catch (Exception ex) { SetStatus($"删除失败：{ex.Message}", error: true); return; }
        IsDirty = false;
        _owner.SelectNeighborAfterRemoval(index);
        _owner.PushUndo("已移到回收站", () => Services.Excerpts.Restore(id));
    }

    [RelayCommand]
    void Restore()
    {
        if (CurrentId is not { } id) return;
        var index = _owner.IndexOfCurrent();
        try { Services.Excerpts.Restore(id); }
        catch (Exception ex) { SetStatus($"恢复失败：{ex.Message}", error: true); return; }
        _owner.SelectNeighborAfterRemoval(index);
        _owner.PushUndo("已恢复", () => Services.Excerpts.MoveToTrash(id));
    }

    [RelayCommand]
    void Purge()
    {
        if (CurrentId is not { } id) return;
        if (!_owner.Ui.Confirm("彻底删除", "彻底删除这条摘录？删除后无法恢复。", DialogIcon.Warning, defaultOk: false)) return;
        var index = _owner.IndexOfCurrent();
        try { Services.Excerpts.DeletePermanently(id); }
        catch (Exception ex) { SetStatus($"删除失败：{ex.Message}", error: true); return; }
        _owner.SelectNeighborAfterRemoval(index);
    }

    [RelayCommand]
    void OpenUrl()
    {
        if (!TryGetWebUri(Url, out var uri)) return;
        if (_owner.Ui.OpenUrl(uri) is { } error) SetStatus($"无法打开链接：{error}", error: true);
    }

    [RelayCommand]
    void LocateOriginal()
    {
        FlushPendingEdits?.Invoke();
        if (!TryGetWebUri(Url, out var page)) return;
        var link = WebTextFragment.Create(page, Body);
        var error = link is null ? _owner.Ui.OpenUrl(page) : _owner.Ui.OpenTextFragment(link);
        if (error is not null)
            SetStatus($"无法打开原文：{error}", error: true);
    }

    [RelayCommand]
    void CopyParagraphLink()
    {
        FlushPendingEdits?.Invoke();
        if (!TryGetWebUri(Url, out var page)) return;
        if (WebTextFragment.Create(page, Body) is not { } link)
        {
            SetStatus("这条摘录没有可定位的正文。", error: true);
            return;
        }
        CopyText(link.OriginalString, "已复制段落链接");
    }

    [RelayCommand]
    void AddToMaterialList()
    {
        if (InTrash || !FlushAutoSave() || CurrentId is not { } id) return;
        _owner.RequestMaterialLists([id]);
    }

    // ---------- 图片 ----------

    void LoadImages() =>
        Images = CurrentId is { } id ? Services.Attachments.ForExcerpt(id).Select(a => new ImageItem(a, Services.Attachments.PathOf(a))).ToList() : [];

    [RelayCommand]
    void OpenImage(ImageItem? image)
    {
        if (image is not null) _owner.Ui.ShowImage(image.Path, Source?.DisplayTitle ?? "图片");
    }

    /// <summary>把一张已经存进附件文件夹的图片加到这条摘录上（粘贴、拖入图片），可以撤销。新建备忘时先保存。</summary>
    public void AddImage(Core.Storage.AttachmentFile file)
    {
        if (InTrash) return;
        if (IsNew)
        {
            // 还没保存的新备忘：正文为空也可以，图片就是内容
            try
            {
                CurrentId = Services.Excerpts.Add(new ExcerptDraft
                {
                    Body = Body, Note = Note, CategoryId = Category?.Id ?? CategoryStore.InboxId, Tags = TextUtil.ParseTags(Tags),
                    Source = new ExcerptSource { App = "手动输入", Url = Url, CaptureMethod = "manual" }, Attachments = [file],
                });
            }
            catch (Exception ex)
            {
                SetStatus($"保存失败：{ex.Message}", error: true);
                return;
            }
            IsNew = false;
            IsDirty = false;
            _autoSave.Stop();
            LoadImages();
            Services.NotifyDataChanged();
            SetStatus("已保存（含图片）");
            return;
        }
        if (CurrentId is not { } id) return;
        Core.Storage.Attachment added;
        try { added = Services.Attachments.AddTo(id, file); }
        catch (Exception ex)
        {
            SetStatus($"添加图片失败：{ex.Message}", error: true);
            return;
        }
        LoadImages();
        Services.NotifyDataChanged();
        _owner.PushUndo("已添加图片", () => Services.Attachments.Remove(added.Id));
    }

    [RelayCommand]
    void RemoveImage(ImageItem? image)
    {
        if (image is null || InTrash) return;
        // 去掉最后一张图、正文又是空的：这条摘录就什么都没有了，先拦下来
        if (Images.Count == 1 && string.IsNullOrWhiteSpace(Body))
        {
            SetStatus("这条只有这一张图。要删除整条摘录，请点右上角的删除。", error: true);
            return;
        }
        var removed = Services.Attachments.Remove(image.Attachment.Id);
        LoadImages();
        Services.NotifyDataChanged();
        if (removed is not null) _owner.PushUndo("已去掉图片", () => Services.Attachments.Restore(removed));
    }

    // ---------- 关联摘录与引用 ----------

    internal void LoadRelated() =>
        Related = CurrentId is { } id && !IsNew
            ? Services.Links.Related(id).Select(r => new RelatedItem(r.Id, r.Preview, r.CategoryName, r.Kind)).ToList()
            : [];

    /// <summary>"+ 关联摘录"：选一条，和这条互相关联，可以撤销。</summary>
    [RelayCommand]
    void AddLink()
    {
        if (CurrentId is not { } id || IsNew || InTrash) return;
        if (_owner.Ui.PickExcerpt("关联一条摘录", id) is not { } other) return;
        try
        {
            if (!Services.Links.Link(id, other))
            {
                SetStatus("已经关联过了。");
                return;
            }
        }
        catch (InvalidOperationException ex)
        {
            SetStatus(ex.Message, error: true);
            return;
        }
        LoadRelated();
        _owner.PushUndo("已关联", () => Services.Links.Unlink(id, other));
    }

    [RelayCommand]
    void Unlink(RelatedItem? item)
    {
        if (item is null || CurrentId is not { } id || item.Kind != Core.Storage.RelationKind.Linked) return;
        Services.Links.Unlink(id, item.Id);
        LoadRelated();
        _owner.PushUndo("已取消关联", () => Services.Links.Link(id, item.Id));
    }

    [RelayCommand]
    void OpenRelated(RelatedItem? item)
    {
        if (item is not null) _owner.OpenExcerpt(item.Id);
    }

    /// <summary>阅读视图里点了 [[#编号]]：打开那一条。</summary>
    public void OpenRef(string raw)
    {
        if (!Core.Markup.ExcerptRefs.TryParse(raw, out var id, out _)) return;
        if (Services.Excerpts.Get(id) is not { DeletedAt: null }) SetStatus("引用的那条摘录已经删除了。", error: true);
        else _owner.OpenExcerpt(id);
    }

    /// <summary>[[#编号]] 显示成什么：写了文字就用写的，没写就用那一条的开头。</summary>
    public string? RefLabel(string raw)
    {
        if (!Core.Markup.ExcerptRefs.TryParse(raw, out var id, out var label)) return null;
        if (label.Length > 0) return label;
        return Services.Excerpts.Get(id) is { } e ? TextUtil.Preview(Core.Markup.LiteMarkdown.ToPlainText(e.Body), 16) : $"#{id}（已删除）";
    }

    /// <summary>[[ 补全：按搜索词找摘录（不含这一条），返回（编号, 开头）。</summary>
    public IReadOnlyList<(long Id, string Preview)> SearchForReference(string query)
    {
        try
        {
            return Services.Excerpts.Query(new ExcerptFilter { Search = query, Limit = 12 })
                .Where(e => e.Id != CurrentId)
                .Select(e => (e.Id, e.Preview.Length > 0 ? e.Preview : "（图片）")).ToList();
        }
        catch (Exception) { return []; }
    }

    /// <summary>"整理来源"菜单。</summary>
    public IReadOnlyList<MenuEntry> SourceMenu() => Source is { } source ? _owner.SourceMenu(source) : [];

    /// <summary>点"同一来源的 N 条摘录"。</summary>
    [RelayCommand]
    void OpenSource()
    {
        if (Source is { } source) _owner.OpenSource(source);
    }
}
