using System.Windows;
using VideoRetentionPro.Presentation.ViewModels;

namespace VideoRetentionPro.Presentation.Views;

public partial class ManualAnalysisEditorWindow : Window
{
    public ManualAnalysisEditorWindow(ManualAnalysisEditorViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseAction = () =>
        {
            this.DialogResult = viewModel.DialogResult;
            this.Close();
        };
    }
}
