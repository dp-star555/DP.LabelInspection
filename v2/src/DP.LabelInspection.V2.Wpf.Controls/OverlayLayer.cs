using System.Windows;
using System.Windows.Controls;

namespace DP.LabelInspection.V2.Wpf.Controls;

/// <summary>只读标记层：把 <see cref="OverlayItem"/> 画在图像像素坐标上（放在 <see cref="ImageViewport"/> 内）。不参与鼠标命中。</summary>
public class OverlayLayer : ItemsControl
{
    public static readonly DependencyProperty ShowLabelsProperty = DependencyProperty.Register(
        nameof(ShowLabels), typeof(bool), typeof(OverlayLayer), new PropertyMetadata(true));

    static OverlayLayer()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OverlayLayer), new FrameworkPropertyMetadata(typeof(OverlayLayer)));
        IsHitTestVisibleProperty.OverrideMetadata(typeof(OverlayLayer), new UIPropertyMetadata(false));
    }

    public bool ShowLabels
    {
        get { return (bool)GetValue(ShowLabelsProperty); }
        set { SetValue(ShowLabelsProperty, value); }
    }
}
