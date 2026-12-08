using System;
using System.ComponentModel;
using System.Windows;

namespace DP.LabelInspection.V2.Studio;

public partial class MainWindow : Window
{
    private readonly ShellViewModel _vm;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new ShellViewModel();
        DataContext = _vm;
        _vm.ShowWizard = vm => new Wizard.RecipeWizardWindow(vm) { Owner = this }.ShowDialog();
        Loaded += async (_, _) => await _vm.StartAsync();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_vm.ConfirmClose())
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _vm.Dispose();
        base.OnClosed(e);
    }
}
