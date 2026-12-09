using System.Windows;
using System.Windows.Input;
using Microsoft.Data.Sqlite;
using Suizhai.Core;
using Suizhai.Core.Storage;

namespace Suizhai.Ui;

public partial class MaterialPickerWindow : Window
{
    readonly AppServices _services;
    readonly IReadOnlyList<long> _ids;

    internal string? Result { get; private set; }

    internal MaterialPickerWindow(AppServices services, IReadOnlyList<long> ids)
    {
        _services = services;
        _ids = ids;
        InitializeComponent();
        ExcerptCount.Text = $"加入 {ids.Count} 条摘录";
        Loaded += (_, _) => LoadLists();
    }

    void LoadLists()
    {
        try
        {
            var lists = _services.MaterialLists.List();
            if (_ids.Count == 1 && _services.Excerpts.Summary(_ids[0]) is { } excerpt)
            {
                var title = SourceNames.Clean(excerpt.SourceTitle, excerpt.SourceApp);
                ExcerptLabel.Text = title.Length > 0 ? title : excerpt.Preview;
                ExcerptLabel.ToolTip = ExcerptLabel.Text;
                ExcerptLabel.Visibility = Visibility.Visible;
            }
            ListsBox.ItemsSource = lists;
            if (lists.Count > 0) ListsBox.SelectedIndex = 0;
            UpdateAddButton();
            ExistingSection.Visibility = lists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (lists.Count == 0)
            {
                CreateButton.Style = (Style)FindResource("PrimaryButton");
                NewListLabel.Text = "还没有清单。输入名称即可新建并加入。";
                NewNameBox.Focus();
            }
            else ListsBox.Focus();
        }
        catch (SqliteException ex)
        {
            _services.Log.Event("material-picker", ex.GetType().Name);
            ExistingSection.Visibility = Visibility.Collapsed;
            ShowError("无法读取已有清单，请稍后重试。");
        }
    }

    void OnListsSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateAddButton();

    void UpdateAddButton()
    {
        var count = ListsBox.SelectedItems.Count;
        AddButton.IsEnabled = count > 0;
        AddButton.Content = count > 1 ? $"加入已选 {count} 份清单" : "加入清单";
    }

    void OnAdd(object sender, RoutedEventArgs e)
    {
        var selected = ListsBox.SelectedItems.OfType<MaterialList>().ToList();
        if (selected.Count == 0) return;
        if (selected.Count == 1)
        {
            Add(selected[0].Name, () => _services.MaterialLists.Add(selected[0].Id, _ids));
            return;
        }
        try
        {
            var addedLists = 0;
            var totalAdded = 0;
            foreach (var list in selected)
            {
                var n = _services.MaterialLists.Add(list.Id, _ids);
                if (n > 0)
                {
                    addedLists++;
                    totalAdded += n;
                }
            }
            if (addedLists == 0)
            {
                ShowError("所选清单里都已经包含这些摘录。");
                return;
            }
            Result = $"已加入 {addedLists} 份素材清单（共新增 {totalAdded} 项）。";
            DialogResult = true;
        }
        catch (InvalidOperationException ex) { ShowError(ex.Message); }
        catch (SqliteException ex)
        {
            _services.Log.Event("material-picker", ex.GetType().Name);
            ShowError("无法加入清单，请稍后重试。");
        }
    }

    void OnCreate(object sender, RoutedEventArgs e) => Create();

    void OnNameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Create();
    }

    void Create()
    {
        var name = NewNameBox.Text.Trim();
        Add(name, () => _services.MaterialLists.CreateAndAdd(name, _ids));
    }

    void Add(string name, Func<int> save)
    {
        try
        {
            var count = save();
            if (count == 0)
            {
                ShowError($"没有可加入「{name}」的新摘录。");
                return;
            }
            Result = $"已将 {count} 条摘录加入「{name}」。";
            DialogResult = true;
        }
        catch (InvalidOperationException ex) { ShowError(ex.Message); }
        catch (SqliteException ex)
        {
            _services.Log.Event("material-picker", ex.GetType().Name);
            ShowError("无法加入清单，请稍后重试。");
        }
    }

    void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
