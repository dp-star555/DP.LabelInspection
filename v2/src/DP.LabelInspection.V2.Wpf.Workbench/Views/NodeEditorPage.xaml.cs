using System.Windows.Controls;

namespace DP.LabelInspection.V2.Wpf.Workbench.Views;

/// <summary>节点配置页（DataContext 为 <see cref="ViewModels.NodeEditorViewModel"/>）。可以嵌入任意流程软件的节点属性窗口。</summary>
public partial class NodeEditorPage : UserControl
{
    public NodeEditorPage()
    {
        InitializeComponent();
    }
}
