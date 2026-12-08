using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using DP.LabelInspection.V2.Wpf.Workbench.Imaging;
using DP.LabelInspection.V2.Wpf.Workbench.ViewModels;

namespace DP.LabelInspection.V2.Wpf.Workbench.Views;

/// <summary>
/// 检测编辑器：工作台主界面，也是节点配置页“配置”页签的内容（同一个控件，DataContext 为 <see cref="EditorSession"/>）。
/// </summary>
public partial class LabelInspectionEditor : UserControl
{
    public LabelInspectionEditor()
    {
        InitializeComponent();
    }

    private EditorSession? Session
    {
        get { return DataContext as EditorSession; }
    }

    private static string? DroppedImage(DragEventArgs e)
    {
        return (e.Data.GetData(DataFormats.FileDrop) as string[])?.FirstOrDefault(f => BitmapIO.ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedImage(e) != null && Session?.IsEditable == true ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        string? file = DroppedImage(e);
        if (file == null || Session == null || !Session.IsEditable)
        {
            return;
        }

        try
        {
            await Session.LoadImageAsync(file);
        }
        catch (Exception ex)
        {
            Session.ShowError(ex);
        }
    }
}
