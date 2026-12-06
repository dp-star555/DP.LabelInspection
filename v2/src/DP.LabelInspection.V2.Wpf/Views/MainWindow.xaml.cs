using System;
using System.ComponentModel;
using System.Windows;
using DP.LabelInspection.V2.Wpf.ViewModels;

namespace DP.LabelInspection.V2.Wpf.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        Loaded += async (_, _) =>
        {
            await _vm.InitializeAsync();
            string[] args = Environment.GetCommandLineArgs();
            if (args.Length > 1 && System.IO.File.Exists(args[1]))
            {
                try
                {
                    await _vm.LoadImageAsync(args[1]);
                }
                catch (Exception ex)
                {
                    _vm.ShowError(ex);
                }
            }
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_vm.ConfirmDiscard())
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
