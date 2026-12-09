using System.Windows;
using System.Windows.Controls;
using Suizhai.Core.Settings;
using Suizhai.Translation;

namespace Suizhai.Ui;

public partial class SettingsWindow
{
    CancellationTokenSource? _translationTestCts;

    void LoadTranslationSettings()
    {
        var settings = _services.Settings.Translation;
        TranslationEnabledBox.IsChecked = settings.Enabled;
        TranslationEndpointBox.Text = settings.Endpoint;
        TranslationModelBox.Text = settings.Model;
        TranslationLanguageBox.ItemsSource = TranslationClient.Languages;
        TranslationLanguageBox.SelectedItem = TranslationClient.Languages.Contains(settings.TargetLanguage)
            ? settings.TargetLanguage : TranslationClient.Languages[0];
        TranslationKeyBox.Clear();
        ClearTranslationKeyBox.IsChecked = false;
        ClearTranslationKeyBox.Visibility = string.IsNullOrEmpty(settings.EncryptedKey) ? Visibility.Collapsed : Visibility.Visible;
        TranslationKeyHint.Text = string.IsNullOrEmpty(settings.EncryptedKey)
            ? "使用本机服务时可留空。"
            : "已加密保存。接口地址不变时，留空会沿用现有 Key。";
    }

    bool HasPendingTranslationChanges()
    {
        var saved = _services.Settings.Translation;
        var savedLanguage = TranslationClient.Languages.Contains(saved.TargetLanguage)
            ? saved.TargetLanguage : TranslationClient.Languages[0];
        return (TranslationEnabledBox.IsChecked == true) != saved.Enabled
            || !string.Equals(TranslationEndpointBox.Text.Trim(), saved.Endpoint?.Trim() ?? "", StringComparison.Ordinal)
            || !string.Equals(TranslationModelBox.Text.Trim(), saved.Model?.Trim() ?? "", StringComparison.Ordinal)
            || !string.Equals(TranslationLanguageBox.SelectedItem as string, savedLanguage, StringComparison.Ordinal)
            || TranslationKeyBox.Password.Trim().Length > 0
            || ClearTranslationKeyBox.IsChecked == true;
    }

    static bool SameNormalizedEndpoint(Uri? current, string? previousAddress)
    {
        if (current is null || string.IsNullOrWhiteSpace(previousAddress)) return false;
        try { return Uri.Equals(current, TranslationClient.ResolveEndpoint(previousAddress)); }
        catch (ArgumentException) { return false; }
    }

    void OnApplyTranslation(object sender, RoutedEventArgs e) => TryApplyTranslation();

    async void OnTestTranslation(object sender, RoutedEventArgs e)
    {
        if (_translationTestCts is { } running)
        {
            running.Cancel();
            return;
        }
        var address = TranslationEndpointBox.Text.Trim();
        var model = TranslationModelBox.Text.Trim();
        var suppliedKey = TranslationKeyBox.Password.Trim();
        var clearKey = ClearTranslationKeyBox.IsChecked == true;
        var saved = _services.Settings.Translation;
        string? fallbackEncrypted = null;
        if (suppliedKey.Length == 0 && !clearKey)
        {
            try
            {
                var endpoint = TranslationClient.ResolveEndpoint(address);
                if (SameNormalizedEndpoint(endpoint, saved.Endpoint) || string.Equals(address, saved.Endpoint?.Trim(), StringComparison.Ordinal))
                    fallbackEncrypted = saved.EncryptedKey;
            }
            catch (ArgumentException) { }
        }

        using var cts = new CancellationTokenSource();
        _translationTestCts = cts;
        TestTranslationButton.Content = "取消测试";
        ShowTranslationSettingsStatus("正在测试连接…");
        try
        {
            var latency = await TranslationClient.TestConnectionAsync(address, model, suppliedKey, fallbackEncrypted, cts.Token);
            if (_closed) return;
            ShowTranslationSettingsStatus($"连接成功（耗时 {Math.Max(1, (long)latency.TotalMilliseconds)} ms，模型响应正常）。");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (!_closed) ShowTranslationSettingsStatus("已取消测试。");
        }
        catch (OperationCanceledException)
        {
            if (!_closed) ShowTranslationSettingsStatus("连接超时，请检查网络、代理或接口地址。", error: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Net.Http.HttpRequestException or InvalidDataException)
        {
            if (!_closed) ShowTranslationSettingsStatus($"连接失败：{ex.Message}", error: true);
        }
        finally
        {
            if (ReferenceEquals(_translationTestCts, cts)) _translationTestCts = null;
            if (!_closed) TestTranslationButton.Content = "测试连接";
        }
    }

    bool TryApplyTranslation()
    {
        var settings = _services.Settings;
        var previous = settings.Translation;
        var buttons = settings.ToolbarButtons;
        var enabled = TranslationEnabledBox.IsChecked == true;
        var address = TranslationEndpointBox.Text.Trim();
        var model = TranslationModelBox.Text.Trim();
        var language = (string)TranslationLanguageBox.SelectedItem;
        var suppliedKey = TranslationKeyBox.Password.Trim();
        var clearKey = ClearTranslationKeyBox.IsChecked == true;
        TranslationSettings updated;
        try
        {
            Uri? endpoint = enabled || address.Length > 0 || suppliedKey.Length > 0 ? TranslationClient.ResolveEndpoint(address) : null;
            var addressUnchanged = SameNormalizedEndpoint(endpoint, previous.Endpoint)
                || string.Equals(address, previous.Endpoint?.Trim(), StringComparison.Ordinal);
            if (enabled && model.Length == 0) throw new ArgumentException("请填写模型名。");
            if (enabled && !endpoint!.IsLoopback && (clearKey || suppliedKey.Length == 0 &&
                (!addressUnchanged || string.IsNullOrEmpty(previous.EncryptedKey))))
                throw new ArgumentException("请为这个接口填写 API Key。");

            var encryptedKey = clearKey ? "" : suppliedKey.Length > 0 ? TranslationClient.ProtectKey(suppliedKey, endpoint!)
                : addressUnchanged ? previous.EncryptedKey : "";
            updated = new TranslationSettings
            {
                Enabled = enabled, Endpoint = address, Model = model, TargetLanguage = language, EncryptedKey = encryptedKey,
            };
        }
        catch (ArgumentException ex)
        {
            ShowTranslationSettingsStatus(ex.Message, error: true);
            return false;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            ShowTranslationSettingsStatus("Windows 无法加密 API Key，请重试。", error: true);
            return false;
        }

        settings.Translation = updated;
        if (updated.Enabled && !previous.Enabled && !buttons.Contains("translate"))
            settings.ToolbarButtons = [.. buttons, "translate"];
        if (!updated.Enabled && buttons.Contains("translate"))
        {
            var remaining = buttons.Where(id => id != "translate").ToList();
            settings.ToolbarButtons = remaining.Count > 0 ? remaining : ["save"];
        }

        if (!App.Current.TrySaveSettings())
        {
            settings.Translation = previous;
            settings.ToolbarButtons = buttons;
            ShowTranslationSettingsStatus("翻译设置保存失败，请检查数据目录后重试。", error: true);
            return false;
        }
        LoadTranslationSettings();
        BuildToolbarButtonList();
        _services.NotifySettingsChanged();
        ShowTranslationSettingsStatus(!updated.Enabled ? "已保存，划词翻译已关闭。"
            : !settings.ToolbarEnabled || !settings.ToolbarButtons.Contains("translate")
                ? "已保存。请在“划词工具条”设置里启用工具条并勾选“翻译”。"
                : "已保存。框选文字后可从划词工具条打开翻译。");
        return true;
    }

    void ShowTranslationSettingsStatus(string status, bool error = false)
    {
        TranslationSettingsStatus.Text = status;
        TranslationSettingsStatus.SetResourceReference(TextBlock.ForegroundProperty, error ? "ErrorInkBrush" : "BrandBrush");
    }
}
