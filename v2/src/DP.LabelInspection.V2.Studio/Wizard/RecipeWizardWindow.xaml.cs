using System.Windows;

namespace DP.LabelInspection.V2.Studio.Wizard;

/// <summary>新建配方向导（独立软件专有）。</summary>
public partial class RecipeWizardWindow : Window
{
    public RecipeWizardWindow(RecipeWizardViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
        vm.Completed += (_, ok) =>
        {
            DialogResult = ok;
            Close();
        };
    }
}
