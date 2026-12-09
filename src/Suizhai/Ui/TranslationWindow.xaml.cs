using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Suizhai.Core.Settings;
using Suizhai.Translation;

namespace Suizhai.Ui;

public partial class TranslationWindow : Window
{
    readonly Func<TranslationSettings> _getSettings;
    readonly Func<string, string?> _save;
    CancellationTokenSource? _request;
    bool _closed;

    internal TranslationWindow(TranslationSettings settings, string source, Func<string, string?> save)
        : this(() => settings, source, save) { }

    internal TranslationWindow(Func<TranslationSettings> getSettings, string source, Func<string, string?> save)
    {
        _getSettings = getSettings;
        _save = save;
        var settings = _getSettings();
        InitializeComponent();
        SizeChanged += (_, e) => ArrangeText(e.NewSize.Width < 620);
        OriginalBox.Text = source;
        LanguageBox.ItemsSource = TranslationClient.Languages;
        LanguageBox.SelectedItem = TranslationClient.Languages.Contains(settings.TargetLanguage)
            ? settings.TargetLanguage : TranslationClient.Languages[0];
        LanguageBox.SelectionChanged += (_, _) =>
        {
            TranslatedBox.Clear();
            SyncActionButtons();
            ShowStatus("");
        };
        TranslatedBox.TextChanged += (_, _) => SyncActionButtons();
        RefreshDestination(settings);
        SyncActionButtons();
    }

    void RefreshDestination(TranslationSettings settings)
    {
        if (Uri.TryCreate(settings.Endpoint, UriKind.Absolute, out var endpoint))
        {
            DestinationText.Text = endpoint.IsLoopback ? $"本机服务 · {endpoint.Authority}" : $"发送至 {endpoint.Authority}";
            DestinationText.ToolTip = DestinationText.Text;
        }
        else DestinationText.Text = "请检查翻译接口";
    }

    void SyncActionButtons()
    {
        var ready = _request is null && !string.IsNullOrWhiteSpace(TranslatedBox.Text);
        CopyButton.IsEnabled = SaveBilingualButton.IsEnabled = ready;
    }

    void ArrangeText(bool stacked)
    {
        SecondColumn.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        SecondRow.Height = stacked ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(TranslatedPane, stacked ? 0 : 1);
        Grid.SetRow(TranslatedPane, stacked ? 1 : 0);
        OriginalPane.Margin = stacked ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 8, 0);
        TranslatedPane.Margin = stacked ? new Thickness(0, 6, 0, 0) : new Thickness(8, 0, 0, 0);
    }

    internal async Task TranslateAsync()
    {
        if (_request is not null) return;
        var settings = _getSettings();
        RefreshDestination(settings);
        using var request = new CancellationTokenSource();
        _request = request;
        TranslateButton.IsEnabled = LanguageBox.IsEnabled = false;
        TranslatedBox.Clear();
        SyncActionButtons();
        ShowStatus("正在翻译…");
        try
        {
            var result = await TranslationClient.TranslateAsync(settings, OriginalBox.Text,
                (string)LanguageBox.SelectedItem, request.Token);
            if (_closed) return;
            TranslatedBox.Text = result;
            ShowStatus("");
        }
        catch (OperationCanceledException)
        {
            if (!_closed) ShowStatus(request.IsCancellationRequested ? "已取消翻译。" : "翻译超时，请检查服务后重试。", error: !request.IsCancellationRequested);
        }
        catch (HttpRequestException ex)
        {
            if (!_closed) ShowStatus(ex.StatusCode is null ? "无法连接翻译服务，请检查网络和接口地址。" : ex.Message, error: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
        {
            if (!_closed) ShowStatus(ex.Message, error: true);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            if (!_closed) ShowStatus("无法读取翻译服务的响应，请检查接口后重试。", error: true);
        }
        finally
        {
            _request = null;
            if (!_closed)
            {
                TranslateButton.IsEnabled = LanguageBox.IsEnabled = true;
                SyncActionButtons();
            }
        }
    }

    async void OnTranslate(object sender, RoutedEventArgs e) => await TranslateAsync();

    void OnSaveBilingual(object sender, RoutedEventArgs e)
    {
        if (Core.TextUtil.ExceedsLimit(TranslatedBox.Text))
        {
            ShowStatus("译文超过 1 MB，无法加入摘录。", error: true);
            return;
        }
        if (_save(TranslatedBox.Text) is { } problem)
        {
            ShowStatus(problem, error: true);
            return;
        }
        Close();
    }

    void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetDataObject(TranslatedBox.Text, true);
            ShowStatus("已复制译文。");
        }
        catch (COMException) { ShowStatus("剪贴板正被其他程序占用，请再试一次。", error: true); }
    }

    void ShowStatus(string message, bool error = false)
    {
        StatusText.Text = message;
        StatusText.SetResourceReference(ForegroundProperty, error ? "ErrorInkBrush" : "InkSecondaryBrush");
    }

    void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || LanguageBox.IsDropDownOpen) return;
        e.Handled = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _request?.Cancel();
        base.OnClosed(e);
    }
}
