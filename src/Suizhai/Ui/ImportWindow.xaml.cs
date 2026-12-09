using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Suizhai.Core;
using Suizhai.Core.Import;
using Suizhai.Core.Storage;

namespace Suizhai.Ui;

/// <summary>
/// 导入窗口：选文件（或文件夹）后自动认格式并读出来，显示预览和去重统计（已有的会跳过），确认后写进摘录库。
/// 读和写都在后台线程做，大文件不卡界面。
/// </summary>
public partial class ImportWindow : Window
{
    sealed record Option<T>(T Value, string Label);

    sealed record PreviewRow(string Text, string Meta, double Opacity);

    readonly AppServices _services;
    readonly string _tempFolder = Path.Combine(Path.GetTempPath(), "suizhai-import-" + Guid.NewGuid().ToString("N"));
    string? _path;
    ImportPreview? _preview;
    bool _loading;
    bool _importing;
    bool _closed;
    int _readVersion;

    /// <summary>导入成功后新建的摘录。</summary>
    public IReadOnlyList<long> Added { get; private set; } = [];

    static readonly Option<ImportFormat>[] Formats =
        Enum.GetValues<ImportFormat>().Select(f => new Option<ImportFormat>(f, ImportDetector.Describe(f))).ToArray();

    static readonly Option<TextSplit>[] Splits =
    [
        new(TextSplit.Paragraph, "按段落（空行分开的每一段一条）"),
        new(TextSplit.Heading, "按标题（每个 # 标题下面的内容一条）"),
        new(TextSplit.WholeFile, "整个文件一条"),
    ];

    public ImportWindow(AppServices services, long defaultCategory)
    {
        _services = services;
        InitializeComponent();
        _loading = true;
        FormatBox.ItemsSource = Formats;
        SplitBox.ItemsSource = Splits;
        SplitBox.SelectedIndex = 0;
        var categories = services.Categories.List();
        CategoryBox.ItemsSource = categories;
        CategoryBox.SelectedItem = categories.FirstOrDefault(c => c.Id == defaultCategory) ?? categories.FirstOrDefault(c => c.IsInbox);
        _loading = false;
        Closing += (_, e) =>
        {
            if (_importing) e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _readVersion++;
            try { if (Directory.Exists(_tempFolder)) Directory.Delete(_tempFolder, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }

    void OnPickFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要导入的文件",
            Filter = "可以导入的文件|*.txt;*.md;*.markdown;*.csv;*.tsv;*.db;*.zip|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) == true) Open(dialog.FileName);
    }

    void OnPickFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择要导入的文件夹（里面的 .md、.txt）" };
        if (dialog.ShowDialog(this) == true) Open(dialog.FolderName);
    }

    void Open(string path)
    {
        _path = path;
        PathText.Text = path;
        OptionsPanel.IsEnabled = true;
        _loading = true;
        FormatBox.SelectedItem = Formats.First(f => f.Value == ImportDetector.Detect(path));
        // 文件夹只能按文本导入
        FormatBox.IsEnabled = !Directory.Exists(path);
        _loading = false;
        _ = ReadAsync();
    }

    void OnOptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && _path is not null) _ = ReadAsync();
    }

    ImportFormat Format => (FormatBox.SelectedItem as Option<ImportFormat>)?.Value ?? ImportFormat.Text;

    async Task ReadAsync()
    {
        if (_path is not { } path) return;
        var version = ++_readVersion;
        var format = Format;
        var split = (SplitBox.SelectedItem as Option<TextSplit>)?.Value ?? TextSplit.Paragraph;
        var isText = format == ImportFormat.Text;
        SplitLabel.Visibility = SplitBox.Visibility = isText ? Visibility.Visible : Visibility.Collapsed;
        CategoryHint.Visibility = format is ImportFormat.Csv or ImportFormat.Suizhai ? Visibility.Visible : Visibility.Collapsed;
        ImportButton.IsEnabled = false;
        BusyText.Text = "正在读取…";
        var readFolder = Path.Combine(_tempFolder, $"read-{version}");
        try
        {
            var preview = await Task.Run(() => ImportService.Preview(_services.Excerpts, ImportService.Read(path, format, split, readFolder)));
            if (_closed || version != _readVersion)
            {
                TryDeleteDirectory(readFolder);
                if (_closed) TryDeleteDirectory(_tempFolder);
                return;
            }
            ShowPreview(preview);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException
                                       or InvalidDataException or System.Text.DecoderFallbackException)
        {
            TryDeleteDirectory(readFolder);
            if (_closed) TryDeleteDirectory(_tempFolder);
            if (_closed || version != _readVersion) return;
            _preview = null;
            PreviewList.ItemsSource = null;
            ShowSummary($"读不出来：{ex.Message}", "error");
        }
        finally
        {
            if (!_closed && version == _readVersion) BusyText.Text = "";
        }
    }

    static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void ShowPreview(ImportPreview preview)
    {
        _preview = preview;
        if (preview.Items.Count == 0)
        {
            ShowSummary(Format switch
            {
                ImportFormat.Kindle => "没有找到标注。请确认选的是 Kindle 里 documents 文件夹下的 My Clippings.txt。",
                ImportFormat.WeRead => "没有找到划线。微信读书里打开一本书的笔记，点“导出”，复制到一个文本文件里再导入。",
                _ => "没有找到可以导入的内容。",
            }, "warn");
            PreviewList.ItemsSource = null;
            return;
        }
        var books = preview.Items.Select(i => i.Title).Where(t => t.Length > 0).Distinct().Count();
        var parts = new List<string> { $"共 {preview.Items.Count} 条" };
        if (books > 1) parts.Add($"来自 {books} 个来源");
        var summary = string.Join("，", parts) + $"。将导入 {preview.New} 条";
        if (preview.Duplicates > 0) summary += $"，{preview.Duplicates} 条已经存在（跳过）";
        if (preview.TooLong > 0) summary += $"，{preview.TooLong} 条超过 1 MB（跳过）";
        ShowSummary(summary + "。", preview.New > 0 ? "info" : "warn");
        PreviewList.ItemsSource = preview.Items.Take(100).Select(i => new PreviewRow(
            TextUtil.Preview(Core.Markup.LiteMarkdown.ToPlainText(i.Body), 120) is { Length: > 0 } p ? p : i.Images.Count > 0 ? "（图片）" : "（空白）",
            string.Join(" · ", new[]
            {
                i.IsDuplicate ? "已存在，跳过" : "",
                i.Title, i.CreatedAt is { } d ? d.ToLocalTime().ToString("yyyy-MM-dd") : "",
                i.Category ?? "", i.Tags.Count > 0 ? string.Join("、", i.Tags) : "", i.Note.Length > 0 ? "有备注" : "",
                i.Images.Count > 0 ? $"{i.Images.Count} 张图片" : "",
            }.Where(s => s.Length > 0)),
            i.IsDuplicate ? 0.5 : 1)).ToList();
        ImportButton.Content = $"导入 {preview.New} 条";
        ImportButton.IsEnabled = preview.New > 0;
    }

    void ShowSummary(string text, string kind)
    {
        SummaryBanner.Visibility = Visibility.Visible;
        SummaryBanner.Tag = kind;
        SummaryText.Text = text;
    }

    async void OnImport(object sender, RoutedEventArgs e)
    {
        if (_importing || _preview is not { } preview) return;
        var category = (CategoryBox.SelectedItem as Category)?.Id ?? CategoryStore.InboxId;
        var method = "import-" + Format.ToString().ToLowerInvariant();
        _importing = true;
        ImportButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        PickFileButton.IsEnabled = false;
        PickFolderButton.IsEnabled = false;
        OptionsPanel.IsEnabled = false;
        BusyText.Text = "正在导入…";
        try
        {
            var result = await Task.Run(() => ImportService.Import(_services.Excerpts, _services.Categories, _services.Attachments, preview, category, method));
            _services.Log.Event("import", $"{Format} added={result.Added.Count} skipped={result.Skipped} problems={result.Problems.Count}");
            Added = result.Added;
            _importing = false;
            if (_closed) return;
            if (result.Problems.Count > 0)
                MessageBox.Show(this, $"已导入 {result.Added.Count} 条，下面这些没有导入：\n\n" + string.Join("\n", result.Problems.Take(12)), "导入",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            _importing = false;
            if (_closed) return;
            BusyText.Text = "";
            OptionsPanel.IsEnabled = true;
            PickFileButton.IsEnabled = true;
            PickFolderButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
            ImportButton.IsEnabled = true;
            ShowSummary($"导入失败：{ex.Message}", "error");
        }
    }

    /// <summary>打开导入窗口；返回新建的摘录 id，取消返回 null。</summary>
    public static IReadOnlyList<long>? Run(Window owner, AppServices services, long defaultCategory)
    {
        var window = new ImportWindow(services, defaultCategory) { Owner = owner };
        return window.ShowDialog() == true ? window.Added : null;
    }
}
