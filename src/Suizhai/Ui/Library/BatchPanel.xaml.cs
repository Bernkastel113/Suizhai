using System.Windows.Controls;
using Suizhai.Library;

namespace Suizhai.Ui;

public partial class BatchPanel : UserControl
{
    BatchViewModel? _vm;

    public BatchPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.FocusTagsRequested -= FocusTags;
            _vm = DataContext as BatchViewModel;
            if (_vm is not null) _vm.FocusTagsRequested += FocusTags;
        };
    }

    void FocusTags() => TagsBox.FocusInput();
}
