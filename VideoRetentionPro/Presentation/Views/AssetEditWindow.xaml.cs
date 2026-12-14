using System.Windows;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class AssetEditWindow : Window
{
    public AssetEditWindow()
    {
        InitializeComponent();
        Loaded += (s, e) =>
        {
            if (DataContext is AssetEditViewModel vm)
            {
                vm.CloseAction = () =>
                {
                    DialogResult = vm.DialogResult;
                    Close();
                };
            }
        };
    }
}
